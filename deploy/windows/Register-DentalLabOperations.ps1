<#
.SYNOPSIS
  Sets up DentalLab backups and scheduled maintenance on the server (T34; D024, D029, D031): a dedicated
  least-privilege local account, the operations folder, NTFS rights, the restic repository, the event log
  source and three Task Scheduler tasks. Repeatable; -PreflightOnly changes nothing.

.DESCRIPTION
  Run elevated after Install-DentalLab.ps1 and the first backend deployment. Each run:
    1. checks the inputs (restic.exe from the offline media, optional SHA-256; PostgreSQL tools; the secrets
       file; the repository locations outside the data and application roots);
    2. copies the operations scripts and restic.exe to <AppRoot>\ops (fixed paths for Task Scheduler);
    3. registers the Application event log source "DentalLab";
    4. creates the local account (default svc-dentallab-ops) or resets its random password (never shown;
       Task Scheduler stores it). The account is in no group, its password never expires;
    5. creates <DataRoot>\ops (Administrators, SYSTEM; the account reads it): the restic repository password
       file (prompted twice the first time; keep the same password OFFLINE, two copies, with the lab owner),
       pgpass.conf (from the secrets file, for pg_dump as the application user, D029) and
       operations.settings.json (non-secret);
    6. grants the account: read on files, config, keys and backups\predeploy; modify on backups\database,
       status, logs\maintenance|install|deploy, ops\work and ops\restic-cache (modify on files only with
       -OrphanCleanupMode Delete). The API app pool keeps read-only access to status;
    7. initialises the repository if none exists at the location (restic init), or checks it; a local
       repository folder gets modify rights for the account (a network share must grant them itself);
    8. registers the tasks \DentalLab\Backup (daily), \DentalLab\Repository maintenance (weekly) and
       \DentalLab\Daily maintenance (daily, after the backup window), running as the account, not elevated.
  Stops at the first failure; nothing is undone.

.EXAMPLE
  .\Register-DentalLabOperations.ps1 -AppRoot C:\DentalLab -DataRoot D:\DentalLabData -ResticSource E:\media\restic_0.20.0_windows_amd64.exe `
      -ResticSha256 <sha256 from SHA256SUMS> -Repository F:\DentalLabBackup\restic -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' `
      -CertificateThumbprint <thumbprint> -PreflightOnly
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $AppRoot,
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [Parameter(Mandatory = $true)] [string] $ResticSource,
    [string] $ResticSha256,
    [Parameter(Mandatory = $true)] [string] $Repository,
    [string] $SecondaryRepository,
    [Parameter(Mandatory = $true)] [string] $PostgresBin,
    [string[]] $CertificateThumbprint = @(),
    [string] $AccountName = 'svc-dentallab-ops',
    [string] $BackupTime = '01:30',
    [System.DayOfWeek] $RepositoryMaintenanceDay = [System.DayOfWeek]::Sunday,
    [string] $RepositoryMaintenanceTime = '04:00',
    [string] $DailyMaintenanceTime = '06:30',
    [ValidateSet('Report', 'Delete')] [string] $OrphanCleanupMode = 'Report',
    [ValidateRange(1, 365)] [int] $OrphanGracePeriodDays = 7,
    [switch] $PreflightOnly
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

Assert-Administrator
$AppRoot = Get-NormalizedPath $AppRoot
$DataRoot = Get-NormalizedPath $DataRoot
Assert-SeparateRoots -AppRoot $AppRoot -DataRoot $DataRoot
Assert-ShellSafePath -Path $DataRoot -Name 'data root'
if ($AccountName -notmatch '^[A-Za-z][A-Za-z0-9_-]{2,19}$') { throw "Invalid account name '$AccountName' (3-20 letters, digits, - or _)." }
foreach ($time in @($BackupTime, $RepositoryMaintenanceTime, $DailyMaintenanceTime)) { if ($time -notmatch '^([01]\d|2[0-3]):[0-5]\d$') { throw "Invalid time '$time' (HH:mm)." } }

$paths = Get-OperationsPaths -DataRoot $DataRoot
$opsScripts = Join-Path $AppRoot 'ops'
$resticTarget = Join-Path $opsScripts 'tools\restic.exe'
$passwordFile = Join-Path $paths.Ops 'restic-password.txt'
$pgpassFile = Join-Path $paths.Ops 'pgpass.conf'
$cacheDirectory = Join-Path $paths.Ops 'restic-cache'
$account = "$env:COMPUTERNAME\$AccountName"
$taskPath = '\DentalLab\'
$tasks = [ordered]@{
    'Backup'                 = 'Backup-DentalLab.ps1'
    'Repository maintenance' = 'Invoke-DentalLabRepositoryMaintenance.ps1'
    'Daily maintenance'      = 'Invoke-DentalLabDailyMaintenance.ps1'
}
$opsFiles = @('DentalLab.Deployment.psm1', 'DentalLab.Operations.psm1', 'Backup-DentalLab.ps1', 'Invoke-DentalLabRepositoryMaintenance.ps1',
    'Invoke-DentalLabDailyMaintenance.ps1', 'Restore-DentalLabBackup.ps1', 'Restore-DentalLabDatabase.ps1', 'Test-DentalLabRestore.ps1')

foreach ($repo in @($Repository, $SecondaryRepository)) {
    if (-not $repo) { continue }
    if (-not [System.IO.Path]::IsPathRooted($repo)) { throw "The repository '$repo' must be an absolute local path or a UNC path (\\server\share\...)." }
    foreach ($root in @($DataRoot, $AppRoot)) {
        if ((Test-IsSameOrInside $repo $root) -or (Test-IsSameOrInside $root $repo)) { throw "The repository '$repo' must not overlap '$root'." }
    }
}

# ---- Preflight (read-only) --------------------------------------------------------------------------
$rows = @()
$add = { param($check, $ok, $detail) $script:rows += [pscustomobject]@{ Check = $check; Result = $(if ($ok -eq $true) { 'OK' } elseif ($ok -eq $false) { 'MISSING' } else { 'INFO' }); Detail = $detail } }
& $add 'restic source' (Test-Path -LiteralPath $ResticSource -PathType Leaf) $ResticSource
if (Test-Path -LiteralPath $ResticSource -PathType Leaf) {
    $version = (Invoke-NativeProcess -FilePath $ResticSource -Arguments @('version')).StdOut.Trim()
    & $add 'restic version' $null $version
    if ($ResticSha256) { & $add 'restic SHA-256 matches' ((Get-FileHash -LiteralPath $ResticSource -Algorithm SHA256).Hash -eq $ResticSha256.ToUpperInvariant()) $ResticSha256 }
}
& $add 'PostgreSQL tools' ((Test-Path (Join-Path $PostgresBin 'pg_dump.exe')) -and (Test-Path (Join-Path $PostgresBin 'psql.exe')) -and (Test-Path (Join-Path $PostgresBin 'pg_restore.exe'))) $PostgresBin
& $add 'Secrets file' (Test-Path -LiteralPath (Join-Path $paths.Config 'appsettings.Secrets.json')) (Join-Path $paths.Config 'appsettings.Secrets.json')
& $add 'Event log source DentalLab' ([System.Diagnostics.EventLog]::SourceExists('DentalLab')) 'Application log'
& $add "Local account $AccountName" ($null -ne (Get-LocalUser -Name $AccountName -ErrorAction SilentlyContinue)) $account
& $add 'Repository password file' (Test-Path -LiteralPath $passwordFile) $passwordFile
& $add 'Operations settings' (Test-Path -LiteralPath $paths.Settings) $paths.Settings
foreach ($name in $tasks.Keys) {
    $task = Get-ScheduledTask -TaskPath $taskPath -TaskName $name -ErrorAction SilentlyContinue
    & $add ("Task $taskPath$name") ($null -ne $task) $(if ($task) { "$($task.State), runs as $($task.Principal.UserId)" } else { 'not registered' })
}
foreach ($repo in @($Repository, $SecondaryRepository)) {
    if (-not $repo) { continue }
    & $add "Repository location reachable: $repo" (Test-Path -LiteralPath $repo) $(if ($repo.StartsWith('\\')) { 'network share: the account needs modify rights on the share' } else { 'local path' })
}
foreach ($t in @(Get-CertificateState -Thumbprints @($CertificateThumbprint | ForEach-Object { ($_ -replace '[^0-9A-Fa-f]', '').ToUpperInvariant() }) -WarningDays 30)) {
    & $add ("Certificate " + $t.Thumbprint) ($t.State -eq 'ok') $t.State
}
$rows | Format-Table -AutoSize -Wrap | Out-Host
if ($PreflightOnly) { Write-Host 'Preflight only: nothing was changed.' -ForegroundColor Yellow; return }

# ---- Steps ------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path (Join-Path $paths.Logs 'install') | Out-Null
$log = Join-Path $paths.Logs ('install\operations-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.log')
Start-Transcript -LiteralPath $log | Out-Null
$state = @{ Password = $null }

function Invoke-Icacls {
    param([string[]] $Arguments)
    & icacls.exe @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls $($Arguments -join ' ') failed with exit code $LASTEXITCODE." }
}

function New-AccountPassword {
    # Random, 40 characters, with upper, lower, digit and symbol (local password complexity policy).
    do { $p = New-DatabasePassword -Length 40 } until ($p -cmatch '[A-Z]' -and $p -cmatch '[a-z]' -and $p -match '\d' -and $p -match '[^A-Za-z0-9]')
    return $p
}

$steps = @(
    @{ Name = 'Check the inputs and prerequisites'; Action = {
        if (-not (Test-Path -LiteralPath $ResticSource -PathType Leaf)) { throw "restic not found: $ResticSource" }
        if ($ResticSha256 -and (Get-FileHash -LiteralPath $ResticSource -Algorithm SHA256).Hash -ne $ResticSha256.ToUpperInvariant()) { throw 'restic.exe does not match -ResticSha256.' }
        foreach ($tool in @('pg_dump', 'pg_restore', 'psql')) { [void](Resolve-PostgresTool -PostgresBin $PostgresBin -Name $tool) }
        Assert-ConnectionStringPolicy -ConnectionString (Read-SecretsConnectionString -DataRoot $DataRoot)
        foreach ($file in $opsFiles) { if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $file))) { throw "Missing $file next to this script." } }
    } },
    @{ Name = 'Install the operations scripts and restic'; Action = {
        New-Item -ItemType Directory -Force -Path (Join-Path $opsScripts 'tools') | Out-Null
        foreach ($file in $opsFiles) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $opsScripts $file) -Force }
        $same = (Test-Path -LiteralPath $resticTarget) -and ((Get-FileHash -LiteralPath $resticTarget).Hash -eq (Get-FileHash -LiteralPath $ResticSource).Hash)
        if (-not $same) { Copy-Item -LiteralPath $ResticSource -Destination $resticTarget -Force }
        Write-Host "    $opsScripts ($($opsFiles.Count) files, tools\restic.exe)."
    } },
    @{ Name = 'Event log source DentalLab'; Action = {
        if (-not [System.Diagnostics.EventLog]::SourceExists('DentalLab')) { New-EventLog -LogName Application -Source 'DentalLab'; Write-Host '    Registered.' }
        else { Write-Host '    Already registered.' }
    } },
    @{ Name = "Local account $AccountName (random password, no group)"; Action = {
        $state.Password = New-AccountPassword
        $secure = ConvertTo-SecureString $state.Password -AsPlainText -Force
        $user = Get-LocalUser -Name $AccountName -ErrorAction SilentlyContinue
        if (-not $user) {
            New-LocalUser -Name $AccountName -Password $secure -PasswordNeverExpires -UserMayNotChangePassword -AccountNeverExpires `
                -Description 'DentalLab backups and maintenance (Task Scheduler only)' | Out-Null
            Write-Host "    Created $account."
        }
        else {
            Set-LocalUser -Name $AccountName -Password $secure -PasswordNeverExpires $true -UserMayChangePassword $false
            Enable-LocalUser -Name $AccountName
            Write-Host "    $account exists; password reset (stored only by Task Scheduler)."
        }
    } },
    @{ Name = 'Operations folder, repository password, pgpass and settings'; Action = {
        foreach ($d in @($paths.Ops, $paths.Work, $cacheDirectory, $paths.Status, $paths.DatabaseBackup, $paths.Predeploy, $paths.MaintenanceLogs)) {
            if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
        }
        Invoke-Icacls @($paths.Ops, '/inheritance:r', '/grant:r', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "$account`:(OI)(CI)RX")
        if (-not (Test-Path -LiteralPath $passwordFile)) {
            Write-Host '    New repository: enter the restic repository password (at least 20 characters). Keep it OFFLINE (two copies, one with the lab owner): without it no backup can be restored.' -ForegroundColor Yellow
            $first = (New-Object System.Management.Automation.PSCredential('x', (Read-Host -AsSecureString 'restic password'))).GetNetworkCredential().Password
            $second = (New-Object System.Management.Automation.PSCredential('x', (Read-Host -AsSecureString 'repeat'))).GetNetworkCredential().Password
            try {
                if ($first -cne $second) { throw 'The passwords differ; nothing was written.' }
                if ($first.Length -lt 20) { throw 'The repository password must have at least 20 characters.' }
                [System.IO.File]::WriteAllText($passwordFile, $first, (New-Object System.Text.UTF8Encoding($false)))
            }
            finally { $first = $null; $second = $null }
            Write-Host "    $passwordFile written (value not shown)."
        }
        else { Write-Host "    $passwordFile exists (kept)." }
        $cs = ConvertFrom-ConnectionString -ConnectionString (Read-SecretsConnectionString -DataRoot $DataRoot)
        try { Write-Utf8File -Path $pgpassFile -Content ((ConvertTo-PgPassLine -Server $cs.Host -Port $cs.Port -Database $cs.Database -Username $cs.Username -Password $cs.Password) + "`n") }
        finally { $cs = $null }
        Write-Host "    $pgpassFile written from the secrets file (value not shown)."
        $parsed = ConvertFrom-ConnectionString -ConnectionString (Read-SecretsConnectionString -DataRoot $DataRoot)
        $content = New-OperationsSettingsContent -DataRoot $DataRoot -ResticPath $resticTarget -Repository $Repository -SecondaryRepository $SecondaryRepository `
            -PasswordFile $passwordFile -PostgresBin $PostgresBin -PgPassFile $pgpassFile -DatabaseHost $parsed.Host -DatabasePort ([int]$parsed.Port) `
            -DatabaseName $parsed.Database -DatabaseUser $parsed.Username -CertificateThumbprints $CertificateThumbprint -OrphanCleanupMode $OrphanCleanupMode `
            -OrphanGracePeriodDays $OrphanGracePeriodDays -CacheDirectory $cacheDirectory
        $parsed = $null
        Write-Utf8File -Path $paths.Settings -Content $content
        [void](Read-OperationsSettings -DataRoot $DataRoot)
        if (-not (Test-Path -LiteralPath $paths.Lock)) { Write-Utf8File -Path $paths.Lock -Content '' }
        Write-Host "    $($paths.Settings) written and validated."
    } },
    @{ Name = "NTFS rights for $AccountName (least privilege)"; Action = {
        Invoke-Icacls @($DataRoot, '/grant', "$account`:(RX)")
        Invoke-Icacls @((Join-Path $DataRoot 'backups'), '/grant', "$account`:(RX)")
        Invoke-Icacls @($paths.Logs, '/grant', "$account`:(RX)")
        foreach ($d in @($paths.Config, $paths.Keys, $paths.Predeploy)) { Invoke-Icacls @($d, '/grant:r', "$account`:(OI)(CI)RX") }
        Invoke-Icacls @($paths.Files, '/grant:r', $(if ($OrphanCleanupMode -eq 'Delete') { "$account`:(OI)(CI)M" } else { "$account`:(OI)(CI)RX" }))
        foreach ($d in @($paths.DatabaseBackup, $paths.Status, $paths.MaintenanceLogs, (Join-Path $paths.Logs 'install'), (Join-Path $paths.Logs 'deploy'), $paths.Work, $cacheDirectory)) {
            if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
            Invoke-Icacls @($d, '/grant:r', "$account`:(OI)(CI)M")
        }
        Invoke-Icacls @($paths.Lock, '/grant:r', "$account`:M")
        Invoke-Icacls @($opsScripts, '/grant:r', "$account`:(OI)(CI)RX")
        Write-Host "    Read: files$(if ($OrphanCleanupMode -eq 'Delete') { ' (modify: Delete mode)' }), config, keys, backups\predeploy, ops. Modify: backups\database, status, logs\maintenance|install|deploy, ops\work, ops\restic-cache, the lock file."
    } },
    @{ Name = 'Repository (init if missing, then check access)'; Action = {
        $settings = Read-OperationsSettings -DataRoot $DataRoot
        foreach ($secondary in @($false, $true)) {
            $repo = $(if ($secondary) { $SecondaryRepository } else { $Repository })
            if (-not $repo) { continue }
            if (-not $repo.StartsWith('\\') -and -not (Test-Path -LiteralPath $repo)) { New-Item -ItemType Directory -Force -Path $repo | Out-Null }
            $status = Test-ResticRepository -Settings $settings -Secondary:$secondary
            if ($status -eq 'missing') {
                $init = Invoke-Restic -Settings $settings -Secondary:$secondary -Arguments @('init')
                if ($init.ExitCode -ne 0) { throw "restic init failed for $repo (exit code $($init.ExitCode))." }
                Write-Host "    Initialised $repo (encrypted; the password file is in $($paths.Ops))."
            }
            elseif ($status -eq 'unavailable') { throw "The repository at $repo is unavailable (wrong password, missing disk or share)." }
            else { Write-Host "    $repo is a valid repository." }
            if (-not $repo.StartsWith('\\')) { Invoke-Icacls @($repo, '/grant:r', "$account`:(OI)(CI)M") }
            else { Write-Host "    Network share: grant $account modify rights on the share and folder (not changed by this script)." -ForegroundColor Yellow }
        }
    } },
    @{ Name = 'Scheduled tasks (\DentalLab\)'; Action = {
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $taskSettings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 8) -MultipleInstances IgnoreNew `
            -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
        $triggers = @{
            'Backup'                 = (New-ScheduledTaskTrigger -Daily -At $BackupTime)
            'Repository maintenance' = (New-ScheduledTaskTrigger -Weekly -DaysOfWeek $RepositoryMaintenanceDay -At $RepositoryMaintenanceTime)
            'Daily maintenance'      = (New-ScheduledTaskTrigger -Daily -At $DailyMaintenanceTime)
        }
        foreach ($name in $tasks.Keys) {
            $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -DataRoot "{1}"' -f (Join-Path $opsScripts $tasks[$name]), $DataRoot
            $action = New-ScheduledTaskAction -Execute $powershell -Argument $arguments -WorkingDirectory $opsScripts
            Register-ScheduledTask -TaskPath $taskPath -TaskName $name -Action $action -Trigger $triggers[$name] -Settings $taskSettings `
                -User $account -Password $state.Password -RunLevel Limited -Description "DentalLab (T34): $($tasks[$name])" -Force | Out-Null
            Write-Host "    $taskPath$name registered (runs as $account, not elevated)."
        }
    } }
)

$result = Invoke-DeploymentPlan -Steps $steps
$state.Password = $null
Write-Host ''
if ($result.Succeeded) {
    Write-Host 'BACKUP AND MAINTENANCE TASKS REGISTERED.' -ForegroundColor Green
    Write-Host '  Next (docs/runbooks/t34-backup-and-restore.md): run the backup once now'
    Write-Host "    Start-ScheduledTask -TaskPath '$taskPath' -TaskName 'Backup'"
    Write-Host "  then check $($paths.Status)\backup.json, the Application event log (source DentalLab) and the alert in the application."
    Write-Host '  Store the restic repository password offline (two copies) if not done yet.'
}
else {
    Write-Host 'REGISTRATION STOPPED. Nothing was undone automatically.' -ForegroundColor Red
    Write-Host ("  Failed step: {0}" -f $result.FailedStep)
    Write-Host ("  Error:       {0}" -f $result.Error)
}
Write-Host ("  Log: {0}" -f $log)
Stop-Transcript | Out-Null
if (-not $result.Succeeded) { exit 1 }
