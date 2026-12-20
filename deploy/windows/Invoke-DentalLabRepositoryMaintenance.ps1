<#
.SYNOPSIS
  Weekly restic repository maintenance (T34; D024, D031): integrity check, retention and safe pruning.

.DESCRIPTION
  Under the operations lock (never while a backup or a file cleanup runs):
    1. restic check --read-data-subset=<setting> (structure plus a sample of the data; a different sample
       each run). A failure stops here: nothing is forgotten or pruned in a repository that fails its check.
    2. restic forget --prune with the approved retention (7 daily, 4 weekly, 12 monthly) on the DentalLab
       snapshots only (--tag dentallab). restic keeps the newest snapshot of each kept period, so a period
       of failed backups never removes the last good snapshots.
    3. restic check again (structure) after pruning.
    4. The same for the secondary repository when configured (failures there are warnings).
  Result: {DataRoot}\status\repository.json, event 4110 (success) / 4111 (failure), log in logs\maintenance.

.EXAMPLE
  powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File C:\DentalLab\ops\Invoke-DentalLabRepositoryMaintenance.ps1 -DataRoot D:\DentalLabData
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    # Wait this long for a running backup to finish before giving up (operations_locked).
    [int] $LockTimeoutSeconds = 7200
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

$started = [DateTime]::UtcNow
$paths = Get-OperationsPaths -DataRoot $DataRoot
New-Item -ItemType Directory -Force -Path $paths.MaintenanceLogs | Out-Null
$log = Join-Path $paths.MaintenanceLogs ('repository-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.log')
$warnings = New-Object System.Collections.Generic.List[string]
$source = 'DentalLab'
$lock = $null
$stage = 'settings_invalid'

function Invoke-RepositoryPass {
    param($Settings, [switch] $Secondary)
    $label = $(if ($Secondary) { 'secondary' } else { 'primary' })
    $state = Test-ResticRepository -Settings $Settings -Secondary:$Secondary
    if ($state -ne 'ok') { New-OperationsError 'repository_unavailable' "The $label repository is $state." }

    $check = Invoke-Restic -Settings $Settings -Secondary:$Secondary -Arguments @('check', ('--read-data-subset=' + $Settings.CheckReadDataSubset))
    if ($check.ExitCode -ne 0) {
        $first = (($check.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        New-OperationsError 'repository_check_failed' ("restic check of the {0} repository failed (exit code {1}): {2}. Nothing was pruned." -f $label, $check.ExitCode, $first)
    }
    Write-OperationsLog $log "restic check ($label, read-data-subset $($Settings.CheckReadDataSubset)): no errors."

    $forget = Invoke-Restic -Settings $Settings -Secondary:$Secondary -Arguments @('forget', '--tag', 'dentallab', '--keep-daily', [string]$Settings.KeepDaily,
        '--keep-weekly', [string]$Settings.KeepWeekly, '--keep-monthly', [string]$Settings.KeepMonthly, '--prune')
    if ($forget.ExitCode -ne 0) {
        $first = (($forget.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        New-OperationsError 'prune_failed' ("restic forget --prune ({0}) failed (exit code {1}): {2}" -f $label, $forget.ExitCode, $first)
    }
    $removed = @($forget.StdOut -split "`r?`n" | Where-Object { $_ -match '^remove \d+ snapshots' })
    Write-OperationsLog $log ("Retention {0}/{1}/{2} applied to the {3} repository. {4}" -f $Settings.KeepDaily, $Settings.KeepWeekly, $Settings.KeepMonthly, $label, $(if ($removed.Count) { $removed -join ' ' } else { 'No snapshot removed.' }))

    $after = Invoke-Restic -Settings $Settings -Secondary:$Secondary -Arguments @('check')
    if ($after.ExitCode -ne 0) { New-OperationsError 'repository_check_failed' ("restic check after pruning the {0} repository failed (exit code {1})." -f $label, $after.ExitCode) }
    Write-OperationsLog $log "restic check after pruning ($label): no errors."
}

try {
    Write-OperationsLog $log ("DentalLab repository maintenance started on {0}." -f $env:COMPUTERNAME)
    $settings = Read-OperationsSettings -DataRoot $DataRoot
    $source = $settings.EventLogSource
    $stage = 'operations_locked'
    $lock = Enter-OperationsLock -Path $paths.Lock -TimeoutSeconds $LockTimeoutSeconds
    $stage = 'repository_check_failed'
    Invoke-RepositoryPass -Settings $settings
    if ($settings.SecondaryRepository) {
        try { Invoke-RepositoryPass -Settings $settings -Secondary }
        catch {
            $warnings.Add('secondary_' + (Get-OperationsErrorCode $_ 'repository_check_failed'))
            Write-OperationsLog $log ('Secondary repository: ' + $_.Exception.Message + ' (warning)') 'Yellow'
        }
    }
    $message = "DentalLab repository maintenance succeeded (check, retention, prune, check). Warnings: $(if ($warnings.Count) { $warnings -join ', ' } else { 'none' }). Log: $log"
    if (-not (Write-OperationsEvent -Source $source -EntryType $(if ($warnings.Count) { 'Warning' } else { 'Information' }) -EventId 4110 -Message $message)) { $warnings.Add('event_log_unavailable') }
    Write-OperationsStatus -StatusDirectory $paths.Status -Task 'repository' -Outcome 'succeeded' -StartedAtUtc $started -Warnings $warnings.ToArray()
    Write-OperationsLog $log 'REPOSITORY MAINTENANCE SUCCEEDED.' 'Green'
    $exitCode = 0
}
catch {
    $code = Get-OperationsErrorCode $_ $stage
    Write-OperationsLog $log ("REPOSITORY MAINTENANCE FAILED ({0}): {1}" -f $code, $_.Exception.Message) 'Red'
    if (-not (Write-OperationsEvent -Source $source -EntryType Error -EventId 4111 -Message "DentalLab repository maintenance FAILED ($code): $($_.Exception.Message) Log: $log")) { $warnings.Add('event_log_unavailable') }
    try { Write-OperationsStatus -StatusDirectory $paths.Status -Task 'repository' -Outcome 'failed' -StartedAtUtc $started -Code $code -Warnings $warnings.ToArray() }
    catch { Write-OperationsLog $log ('The status file could not be written: ' + $_.Exception.Message) 'Red' }
    $exitCode = 1
}
finally {
    Exit-OperationsLock $lock
}
exit $exitCode
