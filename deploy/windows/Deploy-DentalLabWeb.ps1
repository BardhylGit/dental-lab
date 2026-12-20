<#
.SYNOPSIS
  Deploys a DentalLab frontend release package to the IIS site DentalLab.Web (T33, D030).

.DESCRIPTION
  No database backup and no migrations. Linear steps; the first failure stops the script and reports.
  Nothing is undone automatically. Manual rollback: run this script with the previous package
  (docs/runbooks/t33-deployment-and-rollback.md).

    0. Check: elevated, paths, package manifest (SHA-256), {DataRoot}\config\frontend\config.json (the master
       copy; https API URL with a host name of the same site as the frontend).
    1. Stop the DentalLab.Web site.
    2. Mirror the package's site\ folder into {AppRoot}\web (robocopy /MIR, validated paths).
    3. Copy config.json from the data root and set the API origin in web.config's CSP connect-src to match it.
    4. Start the site.
    5. Check / (the app shell), /config.json (no-store, same API URL), a deep link, and the CSP header.
    6. Record the deployment ({AppRoot}\packages\web\current.json); the package copy is kept.

.EXAMPLE
  .\Deploy-DentalLabWeb.ps1 -PackagePath D:\Releases\DentalLab.Web-1.0.0.zip -AppRoot C:\DentalLab -DataRoot D:\DentalLabData `
      -WebBaseUrl https://dentallab.lan
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $PackagePath,
    [Parameter(Mandatory = $true)] [string] $AppRoot,
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [Parameter(Mandatory = $true)] [string] $WebBaseUrl,
    [string] $SiteName = 'DentalLab.Web',
    [string] $DeepLinkPath = '/orders'
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

Assert-Administrator
$AppRoot = Get-NormalizedPath $AppRoot
$DataRoot = Get-NormalizedPath $DataRoot
$PackagePath = Get-NormalizedPath $PackagePath
Assert-SeparateRoots -AppRoot $AppRoot -DataRoot $DataRoot

$webDirectory = Join-Path $AppRoot 'web'
$packagesDirectory = Join-Path $AppRoot 'packages\web'
$stagingParent = Join-Path $packagesDirectory '_staging'
$configMaster = Join-Path $DataRoot 'config\frontend\config.json'
$logDirectory = Join-Path $DataRoot 'logs\deploy'
New-Item -ItemType Directory -Force -Path $packagesDirectory, $stagingParent, $logDirectory | Out-Null

$log = Join-Path $logDirectory ('web-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.log')
Start-Transcript -LiteralPath $log | Out-Null

$context = @{ Staging = $null; Manifest = $null; ApiOrigin = $null; SavedPackage = $null }
$previous = Read-DeploymentState -PackagesDirectory $packagesDirectory
$webOrigin = Get-HttpsOrigin -Url $WebBaseUrl

$steps = @(
    @{ Name = 'Check the package and config.json'; Action = {
        if (-not (Test-Path -LiteralPath $webDirectory -PathType Container)) { throw "Web directory '$webDirectory' not found (run Install-DentalLab.ps1 first)." }
        Import-Module WebAdministration -ErrorAction Stop
        if (-not (Test-Path ("IIS:\Sites\" + $SiteName))) { throw "Site '$SiteName' not found." }
        $context.Staging = Expand-ReleasePackage -PackagePath $PackagePath -StagingParent $stagingParent
        $context.Manifest = Test-PackageManifest -Root $context.Staging -ExpectedKind 'DentalLab.Web'
        foreach ($required in @('site\index.html', 'site\web.config')) {
            if (-not (Test-Path -LiteralPath (Join-Path $context.Staging $required))) { throw "The package has no $required." }
        }
        if (Test-Path -LiteralPath (Join-Path $context.Staging 'site\config.json')) { throw 'The package must not contain config.json (it comes from the data root).' }
        $context.ApiOrigin = Read-FrontendConfig -Path $configMaster
        $apiHost = ([System.Uri]$context.ApiOrigin).Host
        $webHost = ([System.Uri]$webOrigin).Host
        if (-not (Test-SameSite -HostA $apiHost -HostB $webHost)) { throw "API host '$apiHost' and frontend host '$webHost' are not subdomains of one private domain (ADR 0001)." }
        if ($apiHost -eq $webHost) { throw 'The API and the frontend must have different host names.' }
        Write-Host ("    Package {0} {1} verified ({2} files). API origin from config.json: {3}. Previously deployed: {4}." -f
            $context.Manifest.kind, $context.Manifest.version, @($context.Manifest.files).Count, $context.ApiOrigin, $(if ($previous) { $previous.version } else { 'none' }))
    } },
    @{ Name = 'Stop the frontend site'; Action = {
        if ((Get-WebsiteState -Name $SiteName).Value -ne 'Stopped') { Stop-Website -Name $SiteName }
        Write-Host ('    Site state: ' + (Get-WebsiteState -Name $SiteName).Value)
    } },
    @{ Name = 'Copy the frontend package into the web directory'; Action = {
        Invoke-Mirror -Source (Join-Path $context.Staging 'site') -Destination $webDirectory -ProtectedPaths @($DataRoot, $packagesDirectory)
    } },
    @{ Name = 'Copy config.json and set the CSP API origin'; Action = {
        Copy-Item -LiteralPath $configMaster -Destination (Join-Path $webDirectory 'config.json') -Force
        Set-CspConnectSource -WebConfigPath (Join-Path $webDirectory 'web.config') -ApiOrigin $context.ApiOrigin
        Write-Host ("    config.json copied; CSP connect-src = 'self' {0}" -f $context.ApiOrigin)
    } },
    @{ Name = 'Start the frontend site'; Action = {
        Start-Website -Name $SiteName
        if ((Get-WebsiteState -Name $SiteName).Value -ne 'Started') { throw "Site '$SiteName' did not start." }
    } },
    @{ Name = 'Check /, /config.json, a deep link and the CSP'; Action = {
        $root = Invoke-HttpCheck -Url ($webOrigin + '/') -ExpectedStatus 200
        if ($root.Content -notmatch '<div id="root">') { throw '/ did not return the application shell.' }
        $csp = [string]$root.Headers['Content-Security-Policy']
        if ($csp -notmatch [regex]::Escape("connect-src 'self' " + $context.ApiOrigin + ';')) { throw "The CSP header does not allow the API origin: $csp" }

        $config = Invoke-HttpCheck -Url ($webOrigin + '/config.json') -ExpectedStatus 200
        if ([string]$config.Headers['Cache-Control'] -notmatch 'no-store') { throw '/config.json is not served with Cache-Control: no-store.' }
        if ((Get-HttpsOrigin -Url (($config.Content | ConvertFrom-Json).apiBaseUrl)) -ne $context.ApiOrigin) { throw '/config.json does not match the data-root master copy.' }

        $deep = Invoke-HttpCheck -Url ($webOrigin + $DeepLinkPath) -ExpectedStatus 200
        if ($deep.Content -notmatch '<div id="root">') { throw "The deep link $DeepLinkPath did not return the application shell (URL Rewrite)." }
        Write-Host '    /, /config.json (no-store), the deep link and the CSP header are correct.'
    } },
    @{ Name = 'Record the deployment and keep the package'; Action = {
        $context.SavedPackage = Save-ReleasePackage -PackagePath $PackagePath -PackagesDirectory $packagesDirectory
        Write-DeploymentState -PackagesDirectory $packagesDirectory -Version $context.Manifest.version -Package $context.SavedPackage -Previous $previous
        Remove-Item -LiteralPath $context.Staging -Recurse -Force
    } }
)

$result = Invoke-DeploymentPlan -Steps $steps

Write-Host ''
if ($result.Succeeded) {
    Write-Host ("DEPLOYED: DentalLab.Web {0}." -f $context.Manifest.version) -ForegroundColor Green
    Write-Host ("  Previous version: {0}" -f $(if ($previous) { "$($previous.version) ($($previous.package))" } else { 'none' }))
    Write-Host ("  Log:              {0}" -f $log)
}
else {
    Write-Host 'DEPLOYMENT STOPPED. Nothing was undone automatically.' -ForegroundColor Red
    Write-Host ("  Failed step:      {0}" -f $result.FailedStep)
    Write-Host ("  Error:            {0}" -f $result.Error)
    Write-Host ("  Completed steps:  {0}" -f $(if ($result.Completed.Count) { $result.Completed -join '; ' } else { 'none' }))
    Write-Host ("  Previous version: {0}" -f $(if ($previous) { "$($previous.version) ($($previous.package))" } else { 'none' }))
    Write-Host ("  Site state:       {0}" -f $(try { (Get-WebsiteState -Name $SiteName).Value } catch { 'unknown' }))
    Write-Host ("  Staging folder:   {0}" -f $(if ($context.Staging) { $context.Staging } else { 'none' }))
    Write-Host ("  Log:              {0}" -f $log)
    Write-Host '  Next: decide manually (docs/runbooks/t33-deployment-and-rollback.md, "When a deployment stops").'
}

Stop-Transcript | Out-Null
if (-not $result.Succeeded) { exit 1 }
