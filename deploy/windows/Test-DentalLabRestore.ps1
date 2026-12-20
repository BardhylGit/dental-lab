<#
.SYNOPSIS
  Verifies a restored DentalLab database together with its files (T34 restore test; D024, ADR 0005).

.DESCRIPTION
  Checks, against the backup's manifest.json:
    - the same row count in every table, the same constraints, indexes, triggers and functions, the same
      last migration; no NOT VALID constraint; every object owned by the database owner;
    - every referenced attachment (also logically removed ones), every recorded PDF and every referenced
      logo exists under <FilesRoot> with the SHA-256 and size stored in the database: the original PDFs
      are preserved byte for byte (they are never regenerated);
    - informational: pending PDFs (the API's recovery service generates them after start) and files no
      row refers to (harmless extras of a backup taken while the system was running).
  Prints a table, writes a JSON report next to the manifest unless -ReportPath is given, exits 1 on any
  failed check. Read-only: it changes nothing in the database or the files.

.EXAMPLE
  .\Test-DentalLabRestore.ps1 -FilesRoot D:\Restore\2026-12-20\files -ManifestPath D:\Restore\2026-12-20\backups\database\manifest.json `
      -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' -DataRoot D:\DentalLabData
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $FilesRoot,
    [Parameter(Mandatory = $true)] [string] $PostgresBin,
    [string] $ManifestPath,
    [string] $Server = 'localhost',
    [int] $Port = 5432,
    [string] $DatabaseName = 'dentallab',
    [string] $Username = 'dentallab',
    # The owner's password is read from this data root's secrets file; otherwise -Credential or a prompt.
    [string] $DataRoot,
    [System.Management.Automation.PSCredential] $Credential,
    [string] $ReportPath
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Operations.psm1') -Force

$FilesRoot = Get-NormalizedPath $FilesRoot
if (-not (Test-Path -LiteralPath $FilesRoot -PathType Container)) { throw "Files root not found: $FilesRoot" }
$password = $null
try {
    if ($Credential) { $password = $Credential.GetNetworkCredential().Password }
    elseif ($DataRoot) { $password = (ConvertFrom-ConnectionString -ConnectionString (Read-SecretsConnectionString -DataRoot (Get-NormalizedPath $DataRoot))).Password }
    else { $password = (New-Object System.Management.Automation.PSCredential('x', (Read-Host -AsSecureString -Prompt "$Username password"))).GetNetworkCredential().Password }
    $target = New-DatabaseTarget -Server $Server -Port $Port -Database $DatabaseName -Username $Username -Environment @{ PGPASSWORD = $password }

    $manifest = $null
    if ($ManifestPath) { $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json }
    else { Write-Host 'No -ManifestPath: counts and schema objects are not compared with a backup.' -ForegroundColor Yellow }
    $work = Join-Path (Split-Path -Parent $FilesRoot) ('_verify-work-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $started = Get-Date
    try { $checks = @(Test-RestoredData -Target $target -PostgresBin $PostgresBin -FilesRoot $FilesRoot -WorkDirectory $work -Manifest $manifest -ExpectedOwner $Username) }
    finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    $elapsed = ((Get-Date) - $started).TotalSeconds

    $checks | Format-Table -AutoSize -Wrap @{ Label = 'Result'; Expression = { if ($_.Passed) { 'PASS' } else { 'FAIL' } } }, Name, Detail | Out-Host
    $failed = @($checks | Where-Object { -not $_.Passed })
    if (-not $ReportPath) {
        $ReportPath = $(if ($ManifestPath) { Join-Path (Split-Path -Parent $ManifestPath) ('restore-verification-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.json') } else { $null })
    }
    if ($ReportPath) {
        $report = [ordered]@{
            verifiedAtUtc   = (ConvertTo-UtcText ([DateTime]::UtcNow))
            database        = "$($Server):$($Port)/$DatabaseName"
            filesRoot       = $FilesRoot
            backupCreatedAt = $(if ($manifest) { $manifest.createdAtUtc } else { $null })
            durationSeconds = [math]::Round($elapsed, 1)
            passed          = ($failed.Count -eq 0)
            checks          = $checks
        }
        Write-Utf8File -Path $ReportPath -Content ($report | ConvertTo-Json -Depth 4)
        Write-Host "Report: $ReportPath"
    }
    if ($failed.Count) { Write-Host ("RESTORE VERIFICATION FAILED: {0} check(s)." -f $failed.Count) -ForegroundColor Red; exit 1 }
    Write-Host ("RESTORE VERIFIED ({0} checks, {1:N1} s)." -f $checks.Count, $elapsed) -ForegroundColor Green
    exit 0
}
finally { $password = $null }
