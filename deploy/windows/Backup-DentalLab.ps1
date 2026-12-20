<#
.SYNOPSIS
  Nightly DentalLab backup (T34; D024, D029, D031): database first, then files, into an encrypted restic
  repository. Run by Task Scheduler as the least-privilege backup account.

.DESCRIPTION
  Steps (the first failure stops the run; nothing is deleted or rolled back):
    1. Read {DataRoot}\ops\operations.settings.json; take the operations lock (no other backup, repository
       maintenance, file cleanup or restore runs meanwhile).
    2. Check restic and the repository.
    3. pg_dump of the database from one exported snapshot, with the manifest (row counts, schema objects)
       computed in the same snapshot; verified with pg_restore --list; replaces
       {DataRoot}\backups\database\dentallab.dump and manifest.json only when complete.
    4. restic backup of backups\database, files, config, keys and backups\predeploy (relative to the data
       root; temporary *.tmp files excluded). A file that can't be read fails the backup (restic exit code 3).
    5. Check that the new snapshot contains the dump and its manifest.
    6. Optional: copy the snapshot to the secondary (off-site) repository; a failure there is a warning.
  The backup succeeds only if steps 2-5 succeed. The result goes to {DataRoot}\status\backup.json (codes
  only; read by the API for the administrators' alert), to the Application event log (source DentalLab,
  event 4100 success / 4101 failure) and to {DataRoot}\logs\maintenance\backup-<time>.log.

.EXAMPLE
  powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File C:\DentalLab\ops\Backup-DentalLab.ps1 -DataRoot D:\DentalLabData
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $DataRoot
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

$started = [DateTime]::UtcNow
$paths = Get-OperationsPaths -DataRoot $DataRoot
New-Item -ItemType Directory -Force -Path $paths.MaintenanceLogs | Out-Null
$log = Join-Path $paths.MaintenanceLogs ('backup-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.log')
$warnings = New-Object System.Collections.Generic.List[string]
$source = 'DentalLab'
$lock = $null
$snapshotId = $null
$code = $null
$stage = 'settings_invalid'

try {
    Write-OperationsLog $log ("DentalLab backup started on {0} as {1}." -f $env:COMPUTERNAME, [Security.Principal.WindowsIdentity]::GetCurrent().Name)
    $settings = Read-OperationsSettings -DataRoot $DataRoot
    $source = $settings.EventLogSource
    $lock = Enter-OperationsLock -Path $paths.Lock -TimeoutSeconds 0
    if (Test-RepositoryOnDataVolume -Settings $settings) { $warnings.Add('repository_on_data_volume') }

    $stage = 'repository_unavailable'
    $state = Test-ResticRepository -Settings $settings
    if ($state -ne 'ok') { New-OperationsError 'repository_unavailable' "The restic repository is $state (location from the settings; check the disk or share and the password file)." }
    Write-OperationsLog $log 'Repository reachable.'

    $stage = 'database_dump_failed'
    $target = New-DatabaseTarget -Server $settings.DatabaseHost -Port $settings.DatabasePort -Database $settings.DatabaseName -Username $settings.DatabaseUser `
        -Environment @{ PGPASSFILE = $settings.PgPassFile }
    $manifest = Invoke-ConsistentDatabaseDump -Target $target -PostgresBin $settings.PostgresBin -OutputDirectory $paths.DatabaseBackup -WorkDirectory $paths.Work
    $tables = @($manifest.inventory.tables.PSObject.Properties)
    Write-OperationsLog $log ("Database dump: {0:N0} bytes, {1} TOC entries, {2} tables, {3:N0} rows, last migration {4}." -f $manifest.dump.sizeBytes,
        $manifest.dump.tocEntries, $tables.Count, (($tables | ForEach-Object { [long]$_.Value } | Measure-Object -Sum).Sum), $manifest.inventory.lastMigration)

    $stage = 'file_backup_failed'
    $sources = @(Get-BackupSources -DataRoot $paths.DataRoot)
    $exclude = New-ResticExcludeFile -DataRoot $paths.DataRoot -Path (Join-Path $paths.Work 'restic-exclude.txt')
    $result = Invoke-Restic -Settings $settings -WorkingDirectory $paths.DataRoot -Arguments (@('backup', '--json', '--tag', 'dentallab', '--exclude-file', $exclude) + $sources)
    $summary = @(ConvertFrom-ResticJsonLines $result.StdOut | Where-Object { (Get-JsonValue $_ 'message_type') -eq 'summary' }) | Select-Object -Last 1
    if ($result.ExitCode -eq 3) { New-OperationsError 'file_backup_incomplete' 'restic could not read some files (exit code 3); the snapshot is incomplete and the backup counts as failed.' }
    if ($result.ExitCode -ne 0 -or $null -eq $summary) {
        $first = (($result.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        New-OperationsError 'file_backup_failed' ("restic backup failed (exit code {0}): {1}" -f $result.ExitCode, $first)
    }
    $snapshotId = [string]$summary.snapshot_id
    Write-OperationsLog $log ("Snapshot {0}: {1} new, {2} changed, {3} unchanged files; {4:N0} bytes added. Sources: {5}." -f $snapshotId.Substring(0, 8),
        $summary.files_new, $summary.files_changed, $summary.files_unmodified, $summary.data_added, ($sources -join ', '))

    $stage = 'snapshot_verification_failed'
    $listed = Get-SnapshotFilePaths -Settings $settings -SnapshotId $snapshotId -Path '/backups/database'
    foreach ($required in @('/backups/database/dentallab.dump', '/backups/database/manifest.json')) {
        if (-not $listed.Contains($required)) { New-OperationsError 'snapshot_verification_failed' "The new snapshot does not contain $required." }
    }
    Write-OperationsLog $log 'The snapshot contains the dump and its manifest.'

    if ($settings.SecondaryRepository) {
        $secondary = Test-ResticRepository -Settings $settings -Secondary
        if ($secondary -ne 'ok') {
            $warnings.Add('secondary_repository_unavailable')
            Write-OperationsLog $log "Secondary repository is $secondary; off-site copy skipped (warning)." 'Yellow'
        }
        else {
            $copy = Invoke-Restic -Settings $settings -Secondary -Arguments @('copy', '--from-repo', $settings.Repository, '--from-password-file', $settings.PasswordFile, $snapshotId)
            if ($copy.ExitCode -ne 0) { $warnings.Add('secondary_copy_failed'); Write-OperationsLog $log "Copy to the secondary repository failed (exit code $($copy.ExitCode)); warning." 'Yellow' }
            else { Write-OperationsLog $log 'Snapshot copied to the secondary repository.' }
        }
    }

    $message = "DentalLab backup succeeded. Snapshot $($snapshotId.Substring(0, 8)); dump $($manifest.dump.sizeBytes) bytes; warnings: $(if ($warnings.Count) { $warnings -join ', ' } else { 'none' }). Log: $log"
    if (-not (Write-OperationsEvent -Source $source -EntryType $(if ($warnings.Count) { 'Warning' } else { 'Information' }) -EventId 4100 -Message $message)) { $warnings.Add('event_log_unavailable') }
    Write-OperationsStatus -StatusDirectory $paths.Status -Task 'backup' -Outcome 'succeeded' -StartedAtUtc $started -Warnings $warnings.ToArray() -SnapshotId $snapshotId
    Write-OperationsLog $log 'BACKUP SUCCEEDED.' 'Green'
    $exitCode = 0
}
catch {
    $code = Get-OperationsErrorCode $_ $stage
    Write-OperationsLog $log ("BACKUP FAILED ({0}): {1}" -f $code, $_.Exception.Message) 'Red'
    $message = "DentalLab backup FAILED ($code): $($_.Exception.Message) Log: $log"
    if (-not (Write-OperationsEvent -Source $source -EntryType Error -EventId 4101 -Message $message)) { $warnings.Add('event_log_unavailable') }
    try { Write-OperationsStatus -StatusDirectory $paths.Status -Task 'backup' -Outcome 'failed' -StartedAtUtc $started -Code $code -Warnings $warnings.ToArray() }
    catch { Write-OperationsLog $log ('The status file could not be written: ' + $_.Exception.Message) 'Red' }
    $exitCode = 1
}
finally {
    Exit-OperationsLock $lock
}
exit $exitCode
