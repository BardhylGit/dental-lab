<#
.SYNOPSIS
  Restores a DentalLab restic snapshot into a NEW, empty folder and verifies it (T34; D024, ADR 0005).

.DESCRIPTION
  Never restores over live data: the target must not exist or be empty, and must not be (or be inside, or
  contain) the data root. After `restic restore --verify` it checks the restored dump against its manifest
  (SHA-256, size, pg_restore --list) and prints what the snapshot contains.

  Next steps (docs/runbooks/t34-backup-and-restore.md): restore the database with
  Restore-DentalLabDatabase.ps1, then verify database and files together with Test-DentalLabRestore.ps1;
  for a disaster recovery, copy files, config and keys into the new data root first.

  The repository password comes from -PasswordFile or is prompted (not shown; given only to restic's
  process environment).

.EXAMPLE
  .\Restore-DentalLabBackup.ps1 -ResticPath C:\DentalLab\ops\tools\restic.exe -Repository E:\DentalLabBackup\restic `
      -Target D:\Restore\2026-12-20 -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' -DataRoot D:\DentalLabData
.EXAMPLE
  .\Restore-DentalLabBackup.ps1 -ResticPath ... -Repository ... -ListSnapshots
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $ResticPath,
    [Parameter(Mandatory = $true)] [string] $Repository,
    [string] $PasswordFile,
    [string] $Target,
    [string] $Snapshot = 'latest',
    # The live data root, if this machine has one: the target must not overlap it.
    [string] $DataRoot,
    [string] $PostgresBin,
    [switch] $ListSnapshots
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

$access = New-ResticAccess -ResticPath $ResticPath -Repository $Repository -PasswordFile $PasswordFile
$extra = @{}
if (-not $PasswordFile) {
    $secure = Read-Host -AsSecureString -Prompt 'restic repository password'
    $extra['RESTIC_PASSWORD'] = (New-Object System.Management.Automation.PSCredential('restic', $secure)).GetNetworkCredential().Password
}

try {
    $state = Test-ResticRepository -Settings $access -ExtraEnvironment $extra
    if ($state -ne 'ok') { throw "The repository is $state (check the location and the password)." }
    $list = Invoke-Restic -Settings $access -Arguments @('snapshots', '--json', '--tag', 'dentallab') -ExtraEnvironment $extra
    if ($list.ExitCode -ne 0) { throw "restic snapshots failed (exit code $($list.ExitCode))." }
    $snapshots = @($list.StdOut | ConvertFrom-Json)
    if ($snapshots.Count -eq 0) { throw 'The repository has no DentalLab snapshot.' }
    if ($ListSnapshots) {
        $snapshots | Sort-Object time | ForEach-Object { [pscustomobject]@{ Id = $_.short_id; TimeUtc = (ConvertTo-UtcText ([DateTime]::Parse($_.time))); Host = $_.hostname; Paths = ($_.paths -join ', ') } } | Format-Table -AutoSize | Out-Host
        return
    }
    if (-not $Target) { throw '-Target is required (a new, empty folder).' }
    if ($Snapshot -ne 'latest' -and $Snapshot -notmatch '^[0-9a-f]{8,64}$') { throw "Invalid snapshot id '$Snapshot'." }

    $Target = Get-NormalizedPath $Target
    if (Test-IsDriveRoot $Target) { throw 'The target must not be a drive root.' }
    if ($DataRoot) {
        $live = Get-NormalizedPath $DataRoot
        if ((Test-IsSameOrInside $Target $live) -or (Test-IsSameOrInside $live $Target)) { throw "The target '$Target' overlaps the live data root '$live'. Restore into a separate folder." }
    }
    if ((Test-Path -LiteralPath $Target) -and @(Get-ChildItem -LiteralPath $Target -Force).Count -gt 0) { throw "The target '$Target' is not empty. Restore into a new, empty folder." }

    Write-Host ("Restoring snapshot {0} into {1} (with --verify)..." -f $Snapshot, $Target)
    $started = Get-Date
    $restore = Invoke-Restic -Settings $access -Arguments @('restore', $Snapshot, '--verify', '--target', $Target) -ExtraEnvironment $extra
    if ($restore.ExitCode -ne 0) {
        $first = (($restore.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        throw ("restic restore failed (exit code {0}): {1}" -f $restore.ExitCode, $first)
    }
    $elapsed = (Get-Date) - $started

    $manifestPath = Join-Path $Target 'backups\database\manifest.json'
    $dumpPath = Join-Path $Target 'backups\database\dentallab.dump'
    if (-not (Test-Path -LiteralPath $manifestPath) -or -not (Test-Path -LiteralPath $dumpPath)) { throw 'The restored snapshot has no backups\database\dentallab.dump with manifest.json.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $sha = (Get-FileHash -LiteralPath $dumpPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sha -ne [string]$manifest.dump.sha256 -or (Get-Item -LiteralPath $dumpPath).Length -ne [long]$manifest.dump.sizeBytes) { throw 'The restored dump does not match its manifest (SHA-256 or size).' }
    if ($PostgresBin) { [void](Test-DumpFile -DumpPath $dumpPath -PostgresBin $PostgresBin -ExpectedSha256 $manifest.dump.sha256 -RequireMigrationHistory) }

    $files = @{}
    foreach ($folder in @('attachments', 'documents', 'settings')) {
        $path = Join-Path $Target ('files\' + $folder)
        $files[$folder] = $(if (Test-Path -LiteralPath $path) { @(Get-ChildItem -LiteralPath $path -File).Count } else { 0 })
    }
    $tables = @($manifest.inventory.tables.PSObject.Properties)
    Write-Host ''
    Write-Host 'SNAPSHOT RESTORED AND VERIFIED.' -ForegroundColor Green
    Write-Host ("  Target:            {0}" -f $Target)
    Write-Host ("  Restore time:      {0:N0} s" -f $elapsed.TotalSeconds)
    Write-Host ("  Dump:              {0:N0} bytes, SHA-256 matches the manifest{1}" -f $manifest.dump.sizeBytes, $(if ($PostgresBin) { ', pg_restore --list OK' } else { '' }))
    Write-Host ("  Dump taken (UTC):  {0} on {1}" -f $manifest.createdAtUtc, $manifest.machine)
    Write-Host ("  Database:          {0} tables, {1:N0} rows, last migration {2}" -f $tables.Count, (($tables | ForEach-Object { [long]$_.Value } | Measure-Object -Sum).Sum), $manifest.inventory.lastMigration)
    Write-Host ("  Files:             {0} attachments, {1} PDFs, {2} logo files" -f $files.attachments, $files.documents, $files.settings)
    Write-Host ("  Config/keys:       {0} / {1}" -f (Test-Path -LiteralPath (Join-Path $Target 'config\appsettings.Secrets.json')), (@(Get-ChildItem -LiteralPath (Join-Path $Target 'keys') -Filter 'key-*.xml' -ErrorAction SilentlyContinue).Count))
    Write-Host '  Next: Restore-DentalLabDatabase.ps1 -DumpPath <Target>\backups\database\dentallab.dump -ManifestPath <Target>\backups\database\manifest.json ...'
}
finally {
    $extra = $null
}
