<#
.SYNOPSIS
  Daily DentalLab maintenance (T34; D024, D031): log cleanup, disk space, certificate expiry and
  unreferenced-file cleanup, outside the backup window.

.DESCRIPTION
  Under the operations lock (waits for a running backup; never overlaps one):
    1. Deletes transcripts and reports older than logRetentionDays in logs\install, logs\deploy and
       logs\maintenance (the API's own logs are rotated by Serilog, 31 files).
    2. Free space on the drives of the data root and of a local repository: warning disk_space_low below
       minimumFreeSpaceGb or minimumFreeSpacePercent.
    3. Certificates (certificateThumbprints) in LocalMachine\My: certificate_expiring within
       certificateWarningDays, certificate_expired, certificate_missing.
    4. Files in files\attachments|documents|settings not referenced by the database. Mode Report (default)
       only lists them (warning orphan_files_found when some are eligible); mode Delete removes only files
       that are unreferenced, older than the grace period and present in the last successful snapshot
       (temporary *.tmp files: older than the grace period). Referenced files, including logically removed
       attachments, are never deleted. A CSV report goes to logs\maintenance.
  Result: {DataRoot}\status\maintenance.json (warnings as codes), event 4120 (ok) / 4121 (warnings) / 4122
  (failure), log in logs\maintenance.

.EXAMPLE
  powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File C:\DentalLab\ops\Invoke-DentalLabDailyMaintenance.ps1 -DataRoot D:\DentalLabData
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [int] $LockTimeoutSeconds = 7200
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

$started = [DateTime]::UtcNow
$paths = Get-OperationsPaths -DataRoot $DataRoot
New-Item -ItemType Directory -Force -Path $paths.MaintenanceLogs | Out-Null
$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
$log = Join-Path $paths.MaintenanceLogs ('daily-' + $stamp + '.log')
$warnings = New-Object System.Collections.Generic.List[string]
$source = 'DentalLab'
$lock = $null
$stage = 'settings_invalid'

try {
    Write-OperationsLog $log ("DentalLab daily maintenance started on {0}." -f $env:COMPUTERNAME)
    $settings = Read-OperationsSettings -DataRoot $DataRoot
    $source = $settings.EventLogSource
    $stage = 'operations_locked'
    $lock = Enter-OperationsLock -Path $paths.Lock -TimeoutSeconds $LockTimeoutSeconds

    $stage = 'log_cleanup_failed'
    $removed = Remove-OldOperationLogs -LogsRoot $paths.Logs -RetentionDays $settings.LogRetentionDays
    Write-OperationsLog $log ("Log cleanup: {0} file(s) older than {1} days removed." -f $removed, $settings.LogRetentionDays)

    $stage = 'disk_check_failed'
    foreach ($disk in @(Get-DiskSpaceWarnings -Paths @($paths.DataRoot, $settings.Repository) -MinimumFreeGb $settings.MinimumFreeSpaceGb -MinimumFreePercent $settings.MinimumFreeSpacePercent)) {
        Write-OperationsLog $log ("Disk {0}: {1} GB free ({2}%){3}" -f $disk.Drive, $disk.FreeGb, $disk.FreePercent, $(if ($disk.Low) { ' - LOW' } else { '' })) $(if ($disk.Low) { 'Yellow' } else { $null })
        if ($disk.Low) { $warnings.Add('disk_space_low') }
    }

    $stage = 'certificate_check_failed'
    foreach ($cert in @(Get-CertificateState -Thumbprints $settings.CertificateThumbprints -WarningDays $settings.CertificateWarningDays)) {
        Write-OperationsLog $log ("Certificate {0}: {1}{2}" -f $cert.Thumbprint, $cert.State, $(if ($cert.NotAfterUtc) { ', expires ' + (ConvertTo-UtcText $cert.NotAfterUtc) } else { '' })) $(if ($cert.State -ne 'ok') { 'Yellow' } else { $null })
        if ($cert.State -ne 'ok') { $warnings.Add($cert.State) }
    }

    $stage = 'orphan_check_failed'
    $target = New-DatabaseTarget -Server $settings.DatabaseHost -Port $settings.DatabasePort -Database $settings.DatabaseName -Username $settings.DatabaseUser `
        -Environment @{ PGPASSFILE = $settings.PgPassFile }
    $report = Join-Path $paths.MaintenanceLogs ('orphans-' + $stamp + '.csv')
    $orphans = Invoke-OrphanFileCleanup -Settings $settings -Target $target -Mode $settings.OrphanCleanupMode -ReportPath $report
    Write-OperationsLog $log ("Stored files ({0} mode, grace {1} days, snapshot {2}): {3} total, {4} referenced, {5} eligible, {6} deleted, {7} too new, {8} not in the last snapshot, {9} unknown names. Report: {10}" -f
        $orphans.Mode, $settings.OrphanGracePeriodDays, $orphans.Snapshot, $orphans.Files, $orphans.Referenced, $orphans.Eligible, $orphans.Deleted, $orphans.TooNew,
        $orphans.NotInSnapshot, $orphans.Unknown, $orphans.Report)
    if ($orphans.Eligible -gt $orphans.Deleted) { $warnings.Add('orphan_files_found') }
    if ($orphans.Unknown -gt 0) { $warnings.Add('unknown_files_found') }

    $entry = $(if ($warnings.Count) { 'Warning' } else { 'Information' })
    $message = "DentalLab daily maintenance completed. Warnings: $(if ($warnings.Count) { ($warnings | Sort-Object -Unique) -join ', ' } else { 'none' }). Log: $log"
    if (-not (Write-OperationsEvent -Source $source -EntryType $entry -EventId $(if ($warnings.Count) { 4121 } else { 4120 }) -Message $message)) { $warnings.Add('event_log_unavailable') }
    Write-OperationsStatus -StatusDirectory $paths.Status -Task 'maintenance' -Outcome 'succeeded' -StartedAtUtc $started -Warnings $warnings.ToArray()
    Write-OperationsLog $log 'DAILY MAINTENANCE COMPLETED.' 'Green'
    $exitCode = 0
}
catch {
    $code = Get-OperationsErrorCode $_ $stage
    Write-OperationsLog $log ("DAILY MAINTENANCE FAILED ({0}): {1}" -f $code, $_.Exception.Message) 'Red'
    if (-not (Write-OperationsEvent -Source $source -EntryType Error -EventId 4122 -Message "DentalLab daily maintenance FAILED ($code): $($_.Exception.Message) Log: $log")) { $warnings.Add('event_log_unavailable') }
    try { Write-OperationsStatus -StatusDirectory $paths.Status -Task 'maintenance' -Outcome 'failed' -StartedAtUtc $started -Code $code -Warnings $warnings.ToArray() }
    catch { Write-OperationsLog $log ('The status file could not be written: ' + $_.Exception.Message) 'Red' }
    $exitCode = 1
}
finally {
    Exit-OperationsLock $lock
}
exit $exitCode
