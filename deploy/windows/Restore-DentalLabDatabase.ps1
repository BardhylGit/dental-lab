<#
.SYNOPSIS
  Manual database recovery (ADR 0005 as amended with T34): recreate the database, then restore a dump as
  its owner. Data entered after the dump is lost. Never run automatically.

.DESCRIPTION
  1. Target validation: local server only (localhost, 127.0.0.1, ::1); valid names; the database is not
     postgres/template0/template1; the owner role exists, can log in and is not a superuser; an existing
     database is owned by that role (ownership mismatch stops); no session is connected to it (stop the API
     app pool first).
  2. Backup verification: the dump exists and is non-empty, its SHA-256 matches the manifest (when given),
     and pg_restore --list reads it and finds the migration history.
  3. Explicit confirmation: -ConfirmDatabaseName must equal -DatabaseName, or the name is typed at the prompt.
  4. Safety copy: pg_dump of the current database (unless it doesn't exist or -SkipSafetyDump).
  5. As the superuser: DROP DATABASE ... WITH (FORCE); CREATE DATABASE ... OWNER <owner> ENCODING 'UTF8'
     TEMPLATE template0; REVOKE ALL ON DATABASE ... FROM PUBLIC (exactly as init-database.sql).
  6. As the owner: pg_restore --exit-on-error --single-transaction (objects stay owned by the owner), then ANALYZE.
  7. Verification: database owner, every object owned by it, no NOT VALID constraint and, with -ManifestPath,
     the same row counts, constraints, indexes, triggers, functions and last migration as the backup.
  The first failure stops the script; nothing is undone automatically.

  Why recreate instead of pg_restore --clean --if-exists: --clean drops only the objects contained in the
  dump, so objects created later (for example by a failed migration) would survive (reproduced in T33).

  Passwords: the superuser password is prompted (or -SuperuserCredential); the owner's comes from the
  secrets file of -DataRoot, -OwnerCredential or a prompt. They are given only to the child processes.

.EXAMPLE
  .\Restore-DentalLabDatabase.ps1 -DumpPath D:\Restore\2026-12-20\backups\database\dentallab.dump `
      -ManifestPath D:\Restore\2026-12-20\backups\database\manifest.json -DataRoot D:\DentalLabData `
      -PostgresBin 'C:\Program Files\PostgreSQL\17\bin'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $DumpPath,
    [Parameter(Mandatory = $true)] [string] $PostgresBin,
    [string] $ManifestPath,
    [string] $Server = 'localhost',
    [int] $Port = 5432,
    [string] $DatabaseName = 'dentallab',
    [string] $OwnerName = 'dentallab',
    [string] $SuperuserName = 'postgres',
    # Data root of this server: the owner's password is read from its secrets file, and the safety dump goes
    # to <DataRoot>\backups\prerestore unless -SafetyDumpDirectory is given.
    [string] $DataRoot,
    [System.Management.Automation.PSCredential] $SuperuserCredential,
    [System.Management.Automation.PSCredential] $OwnerCredential,
    [string] $ConfirmDatabaseName,
    [string] $SafetyDumpDirectory,
    [switch] $SkipSafetyDump,
    [string] $WorkDirectory
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

function Get-PlainPassword {
    param([string] $Prompt, [System.Management.Automation.PSCredential] $Credential)
    if ($Credential) { return $Credential.GetNetworkCredential().Password }
    $secure = Read-Host -AsSecureString -Prompt $Prompt
    return (New-Object System.Management.Automation.PSCredential('x', $secure)).GetNetworkCredential().Password
}

function Write-Step { param([string] $Text) Write-Host ''; Write-Host ('==> ' + $Text) -ForegroundColor Cyan }

# ---- 1. Inputs and target validation ------------------------------------------------------------------
if ($Server -notin @('localhost', '127.0.0.1', '::1')) { throw "Refusing a non-local server '$Server': recovery runs on the database server itself (D029)." }
foreach ($pair in @(@('database', $DatabaseName), @('owner', $OwnerName), @('superuser', $SuperuserName))) {
    if ($pair[1] -notmatch '^[a-z_][a-z0-9_]{0,62}$') { throw "Invalid $($pair[0]) name '$($pair[1])'." }
}
if ($DatabaseName -in @('postgres', 'template0', 'template1')) { throw "Refusing to replace the system database '$DatabaseName'." }
if ($OwnerName -eq $SuperuserName) { throw 'The database owner must be the application role, not the superuser (D029).' }
$DumpPath = Get-NormalizedPath $DumpPath
if (-not $WorkDirectory) { $WorkDirectory = Join-Path (Split-Path -Parent $DumpPath) '_restore-work' }
$WorkDirectory = Get-NormalizedPath $WorkDirectory
# The work directory is removed at the end only if this script created it (never an existing folder).
$createdWork = -not (Test-Path -LiteralPath $WorkDirectory)
if ($createdWork) { New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null }
if ($DataRoot) { $DataRoot = Get-NormalizedPath $DataRoot }
if (-not $SkipSafetyDump -and -not $SafetyDumpDirectory) {
    if (-not $DataRoot) { throw 'Give -DataRoot or -SafetyDumpDirectory for the safety copy of the current database (or -SkipSafetyDump).' }
    $SafetyDumpDirectory = Join-Path $DataRoot 'backups\prerestore'
}

$superPassword = $null; $ownerPassword = $null
try {
    $superPassword = Get-PlainPassword -Prompt "$SuperuserName password" -Credential $SuperuserCredential
    if ($OwnerCredential) { $ownerPassword = $OwnerCredential.GetNetworkCredential().Password }
    elseif ($DataRoot -and (Test-Path -LiteralPath (Join-Path $DataRoot 'config\appsettings.Secrets.json'))) {
        $ownerPassword = (ConvertFrom-ConnectionString -ConnectionString (Read-SecretsConnectionString -DataRoot $DataRoot)).Password
    }
    else { $ownerPassword = Get-PlainPassword -Prompt "$OwnerName password" }

    $super = New-DatabaseTarget -Server $Server -Port $Port -Database 'postgres' -Username $SuperuserName -Environment @{ PGPASSWORD = $superPassword }
    $owner = New-DatabaseTarget -Server $Server -Port $Port -Database $DatabaseName -Username $OwnerName -Environment @{ PGPASSWORD = $ownerPassword }

    Write-Step '1. Validate the target'
    $stateSql = @"
SELECT json_build_object(
    'ownerExists', EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '$OwnerName'),
    'ownerIsSuperuser', COALESCE((SELECT rolsuper FROM pg_roles WHERE rolname = '$OwnerName'), false),
    'ownerCanLogin', COALESCE((SELECT rolcanlogin FROM pg_roles WHERE rolname = '$OwnerName'), false),
    'databaseExists', EXISTS (SELECT 1 FROM pg_database WHERE datname = '$DatabaseName'),
    'databaseOwner', (SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = '$DatabaseName'),
    'connections', (SELECT count(*) FROM pg_stat_activity WHERE datname = '$DatabaseName' AND pid <> pg_backend_pid()),
    'serverVersion', current_setting('server_version'));
"@
    $state = (Invoke-Psql -Target $super -PostgresBin $PostgresBin -Sql $stateSql -WorkDirectory $WorkDirectory) | ConvertFrom-Json
    if (-not $state.ownerExists) { throw "The role '$OwnerName' does not exist (run init-database.sql first)." }
    if ($state.ownerIsSuperuser) { throw "The role '$OwnerName' is a superuser; the application role must not be (D029)." }
    if (-not $state.ownerCanLogin) { throw "The role '$OwnerName' cannot log in." }
    if ($state.databaseExists -and [string]$state.databaseOwner -ne $OwnerName) { throw "The existing database '$DatabaseName' is owned by '$($state.databaseOwner)', not '$OwnerName'. Ownership mismatch: stopping." }
    if ([int]$state.connections -gt 0) { throw "$($state.connections) session(s) are connected to '$DatabaseName'. Stop the API app pool (Stop-WebAppPool DentalLabApi) and other clients first." }
    Write-Host ("    Server {0} ({1}:{2}); role {3} (login, not superuser); database {4}." -f $state.serverVersion, $Server, $Port, $OwnerName, $(if ($state.databaseExists) { "exists, owned by $OwnerName, no connections" } else { 'does not exist yet' }))

    Write-Step '2. Verify the backup'
    $manifest = $null
    $expectedSha = $null
    if ($ManifestPath) {
        $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
        $expectedSha = [string]$manifest.dump.sha256
    }
    else { Write-Host '    No -ManifestPath: the checksum and the row counts are not compared (pre-deployment dumps have no manifest).' -ForegroundColor Yellow }
    $entries = Test-DumpFile -DumpPath $DumpPath -PostgresBin $PostgresBin -ExpectedSha256 $expectedSha -RequireMigrationHistory
    Write-Host ("    {0}: {1:N0} bytes, {2} TOC entries{3}." -f $DumpPath, (Get-Item -LiteralPath $DumpPath).Length, $entries, $(if ($expectedSha) { ', SHA-256 matches the manifest' } else { '' }))

    Write-Step '3. Confirm'
    Write-Host ("    This DROPS the database '{0}' on {1}:{2} and replaces it with the dump. Data entered after the dump is lost." -f $DatabaseName, $Server, $Port) -ForegroundColor Yellow
    if (-not $ConfirmDatabaseName) { $ConfirmDatabaseName = Read-Host -Prompt ("Type the database name ({0}) to continue" -f $DatabaseName) }
    if ($ConfirmDatabaseName -cne $DatabaseName) { throw 'Not confirmed: nothing was changed.' }

    Write-Step '4. Safety copy of the current database'
    $safety = $null
    if ($SkipSafetyDump -or -not $state.databaseExists) { Write-Host ('    Skipped ({0}).' -f $(if ($SkipSafetyDump) { '-SkipSafetyDump' } else { 'no current database' })) }
    else {
        if (-not (Test-Path -LiteralPath $SafetyDumpDirectory)) { New-Item -ItemType Directory -Force -Path $SafetyDumpDirectory | Out-Null }
        $safety = Join-Path $SafetyDumpDirectory ('prerestore-' + $DatabaseName + '-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.dump')
        $dump = Invoke-NativeProcess -FilePath (Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_dump') -Arguments @('-w', '-h', $Server, '-p', [string]$Port,
            '-U', $OwnerName, '-d', $DatabaseName, '--format=custom', '--file', $safety) -Environment $owner.Environment -Remove @('PGPASSFILE')
        if ($dump.ExitCode -ne 0) { throw "The safety dump failed (exit code $($dump.ExitCode)); nothing was changed. If the database is damaged beyond dumping, use -SkipSafetyDump deliberately." }
        [void](Test-DumpFile -DumpPath $safety -PostgresBin $PostgresBin -AllowEmpty)
        Write-Host "    $safety"
    }

    Write-Step '5. Recreate the database (superuser)'
    $recreate = @"
DROP DATABASE IF EXISTS "$DatabaseName" WITH (FORCE);
CREATE DATABASE "$DatabaseName" OWNER "$OwnerName" ENCODING 'UTF8' TEMPLATE template0;
REVOKE ALL ON DATABASE "$DatabaseName" FROM PUBLIC;
"@
    [void](Invoke-Psql -Target $super -PostgresBin $PostgresBin -Sql $recreate -WorkDirectory $WorkDirectory -ErrorCode 'database_recreate_failed')
    Write-Host "    Database $DatabaseName recreated, owned by $OwnerName, PUBLIC revoked."

    Write-Step '6. Restore as the owner (single transaction) and ANALYZE'
    $started = Get-Date
    $restore = Invoke-NativeProcess -FilePath (Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_restore') -Arguments @('-w', '-h', $Server, '-p', [string]$Port,
        '-U', $OwnerName, '-d', $DatabaseName, '--exit-on-error', '--single-transaction', $DumpPath) -Environment $owner.Environment -Remove @('PGPASSFILE')
    if ($restore.ExitCode -ne 0) {
        $first = (($restore.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        throw ("pg_restore failed (exit code {0}): {1}. The database is empty (single transaction); the safety copy is {2}." -f $restore.ExitCode, $first, $(if ($safety) { $safety } else { 'not taken' }))
    }
    [void](Invoke-Psql -Target $owner -PostgresBin $PostgresBin -Sql 'ANALYZE;' -WorkDirectory $WorkDirectory)
    Write-Host ("    Restored in {0:N0} s." -f ((Get-Date) - $started).TotalSeconds)

    Write-Step '7. Verify ownership, constraints and contents'
    $inventory = Get-DatabaseInventory -Target $owner -PostgresBin $PostgresBin -WorkDirectory $WorkDirectory
    $checks = @(Compare-DatabaseInventory -Actual $inventory -Expected $(if ($manifest) { $manifest.inventory } else { $null }) -ExpectedOwner $OwnerName)
    $checks | Format-Table -AutoSize -Wrap @{ Label = 'Result'; Expression = { if ($_.Passed) { 'PASS' } else { 'FAIL' } } }, Name, Detail | Out-Host
    $failed = @($checks | Where-Object { -not $_.Passed })
    if ($failed.Count) { throw ("{0} verification check(s) failed. Do not start the API; investigate (safety copy: {1})." -f $failed.Count, $(if ($safety) { $safety } else { 'not taken' })) }
    Write-Host 'DATABASE RESTORED AND VERIFIED.' -ForegroundColor Green
    Write-Host '  Next: copy the matching files if needed, run Test-DentalLabRestore.ps1, deploy the matching backend package, start the API and check /health/ready.'
}
finally {
    $superPassword = $null; $ownerPassword = $null
    if ($createdWork -and (Test-Path -LiteralPath $WorkDirectory)) { Remove-Item -LiteralPath $WorkDirectory -Recurse -Force -ErrorAction SilentlyContinue }
}
