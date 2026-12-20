<#
.SYNOPSIS
  Deploys a DentalLab API (backend) release package to the IIS site DentalLab.Api (T33, D030).

.DESCRIPTION
  Linear steps; the first failure stops the script and reports. Nothing is undone automatically: no
  application rollback, no reverse migration, no database restore. Manual procedures:
  docs/runbooks/t33-deployment-and-rollback.md.

    0. Check: elevated, paths, package manifest (SHA-256 of every file), secrets file (password policy,
       AllowedHosts = the API host name), PostgreSQL tools.
    1. Stop the DentalLabApi app pool and confirm no worker process is left (no more writes).
    2. pg_dump to {DataRoot}\backups\predeploy, preliminary check with pg_restore --list.
    3. Run the package's migration bundle with an explicit connection (application user).
    4. Mirror the package's app\ folder into {AppRoot}\api (robocopy /MIR, validated paths).
    5. Start the app pool.
    6. Check {ApiBaseUrl}/health/ready.
    7. Record the deployment ({AppRoot}\packages\api\current.json); the package copy is kept.

  App-only rollback: run this script with the previous package. Its bundle contains only migrations that
  are already applied, so step 3 changes nothing (allowed only when the release notes say so).

.EXAMPLE
  .\Deploy-DentalLabApi.ps1 -PackagePath D:\Releases\DentalLab.Api-1.0.0.zip -AppRoot C:\DentalLab -DataRoot D:\DentalLabData `
      -ApiBaseUrl https://api.dentallab.lan -PostgresBin 'C:\Program Files\PostgreSQL\17\bin'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $PackagePath,
    [Parameter(Mandatory = $true)] [string] $AppRoot,
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [Parameter(Mandatory = $true)] [string] $ApiBaseUrl,
    [Parameter(Mandatory = $true)] [string] $PostgresBin,
    [string] $AppPoolName = 'DentalLabApi',
    [string] $SiteName = 'DentalLab.Api'
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

Assert-Administrator
$AppRoot = Get-NormalizedPath $AppRoot
$DataRoot = Get-NormalizedPath $DataRoot
$PackagePath = Get-NormalizedPath $PackagePath
Assert-SeparateRoots -AppRoot $AppRoot -DataRoot $DataRoot

$apiDirectory = Join-Path $AppRoot 'api'
$packagesDirectory = Join-Path $AppRoot 'packages\api'
$stagingParent = Join-Path $packagesDirectory '_staging'
$predeployDirectory = Join-Path $DataRoot 'backups\predeploy'
$logDirectory = Join-Path $DataRoot 'logs\deploy'
New-Item -ItemType Directory -Force -Path $packagesDirectory, $stagingParent, $logDirectory | Out-Null

$log = Join-Path $logDirectory ('api-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.log')
Start-Transcript -LiteralPath $log | Out-Null

$context = @{ Staging = $null; Manifest = $null; Dump = $null; ConnectionString = $null; SavedPackage = $null }
$previous = Read-DeploymentState -PackagesDirectory $packagesDirectory
$apiOrigin = Get-HttpsOrigin -Url $ApiBaseUrl

$steps = @(
    @{ Name = 'Check the package, configuration and tools'; Action = {
        if (-not (Test-Path -LiteralPath $apiDirectory -PathType Container)) { throw "API directory '$apiDirectory' not found (run Install-DentalLab.ps1 first)." }
        Import-Module WebAdministration -ErrorAction Stop
        if (-not (Test-Path ("IIS:\AppPools\" + $AppPoolName))) { throw "App pool '$AppPoolName' not found." }
        if (-not (Test-Path ("IIS:\Sites\" + $SiteName))) { throw "Site '$SiteName' not found." }
        $context.Staging = Expand-ReleasePackage -PackagePath $PackagePath -StagingParent $stagingParent
        $context.Manifest = Test-PackageManifest -Root $context.Staging -ExpectedKind 'DentalLab.Api'
        foreach ($required in @('app\DentalLab.Api.dll', 'app\web.config', 'migrations\efbundle.exe')) {
            if (-not (Test-Path -LiteralPath (Join-Path $context.Staging $required))) { throw "The package has no $required." }
        }
        $context.ConnectionString = Read-SecretsConnectionString -DataRoot $DataRoot
        Assert-ConnectionStringPolicy -ConnectionString $context.ConnectionString
        Assert-AllowedHosts -AllowedHosts (Read-SecretsSettings -DataRoot $DataRoot).AllowedHosts -ApiHostName ([System.Uri]$apiOrigin).Host
        [void](Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_dump')
        [void](Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_restore')
        Write-Host ("    Package {0} {1} verified ({2} files). Previously deployed: {3}." -f $context.Manifest.kind, $context.Manifest.version,
            @($context.Manifest.files).Count, $(if ($previous) { $previous.version } else { 'none' }))
    } },
    @{ Name = 'Stop the API app pool and confirm writes stopped'; Action = { Stop-AppPoolAndWait -Name $AppPoolName } },
    @{ Name = 'Pre-deployment database backup (pg_dump, pg_restore --list)'; Action = {
        $context.Dump = Invoke-PreDeployDump -ConnectionString $context.ConnectionString -PostgresBin $PostgresBin `
            -OutputDirectory $predeployDirectory -Label ('api-' + $context.Manifest.version)
    } },
    @{ Name = 'Run the migrations (bundle, explicit connection)'; Action = {
        Invoke-MigrationBundle -BundlePath (Join-Path $context.Staging 'migrations\efbundle.exe') -ConnectionString $context.ConnectionString
    } },
    @{ Name = 'Copy the backend package into the API directory'; Action = {
        Invoke-Mirror -Source (Join-Path $context.Staging 'app') -Destination $apiDirectory -ProtectedPaths @($DataRoot, $packagesDirectory)
    } },
    @{ Name = 'Start the API app pool'; Action = { Start-AppPoolAndWait -Name $AppPoolName } },
    @{ Name = 'Check /health/ready'; Action = {
        $response = Invoke-HttpCheck -Url ($apiOrigin + '/health/ready') -ExpectedStatus 200 -Attempts 20 -DelaySeconds 3
        Write-Host ('    /health/ready: ' + $response.StatusCode)
    } },
    @{ Name = 'Record the deployment and keep the package'; Action = {
        $context.SavedPackage = Save-ReleasePackage -PackagePath $PackagePath -PackagesDirectory $packagesDirectory
        Write-DeploymentState -PackagesDirectory $packagesDirectory -Version $context.Manifest.version -Package $context.SavedPackage -Previous $previous
        Remove-Item -LiteralPath $context.Staging -Recurse -Force
    } }
)

$result = Invoke-DeploymentPlan -Steps $steps
$context.ConnectionString = $null

Write-Host ''
if ($result.Succeeded) {
    Write-Host ("DEPLOYED: DentalLab.Api {0}." -f $context.Manifest.version) -ForegroundColor Green
    Write-Host ("  Pre-deployment dump: {0}" -f $context.Dump)
    Write-Host ("  Previous version:    {0}" -f $(if ($previous) { "$($previous.version) ($($previous.package))" } else { 'none' }))
    Write-Host ("  Log:                 {0}" -f $log)
}
else {
    Write-Host 'DEPLOYMENT STOPPED. Nothing was undone automatically.' -ForegroundColor Red
    Write-Host ("  Failed step:         {0}" -f $result.FailedStep)
    Write-Host ("  Error:               {0}" -f $result.Error)
    Write-Host ("  Completed steps:     {0}" -f $(if ($result.Completed.Count) { $result.Completed -join '; ' } else { 'none' }))
    Write-Host ("  Pre-deployment dump: {0}" -f $(if ($context.Dump) { $context.Dump } else { 'not taken' }))
    Write-Host ("  Previous version:    {0}" -f $(if ($previous) { "$($previous.version) ($($previous.package))" } else { 'none' }))
    Write-Host ("  App pool state:      {0}" -f $(try { (Get-WebAppPoolState -Name $AppPoolName).Value } catch { 'unknown' }))
    Write-Host ("  Staging folder:      {0}" -f $(if ($context.Staging) { $context.Staging } else { 'none' }))
    Write-Host ("  Log:                 {0}" -f $log)
    Write-Host '  Next: decide manually (docs/runbooks/t33-deployment-and-rollback.md, "When a deployment stops").'
}

Stop-Transcript | Out-Null
if (-not $result.Succeeded) { exit 1 }
