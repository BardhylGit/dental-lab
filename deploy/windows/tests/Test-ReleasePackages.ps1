<#
.SYNOPSIS
  Verifies built release packages without installing them: zip checksum, manifest (every file's SHA-256),
  required and forbidden content, in-process web.config, CSP and the separation of backend and frontend.
  Extracts into <repo>\.tmp\package-tests.

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-ReleasePackages.ps1 `
      -ApiPackage artifacts\DentalLab.Api-1.0.0.zip -WebPackage artifacts\DentalLab.Web-1.0.0.zip
#>
param(
    [Parameter(Mandatory = $true)] [string] $ApiPackage,
    [Parameter(Mandatory = $true)] [string] $WebPackage
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$deploy = (Resolve-Path (Join-Path $here '..')).Path
$repo = (Resolve-Path (Join-Path $deploy '..\..')).Path
Import-Module (Join-Path $deploy 'DentalLab.Deployment.psm1') -Force

$root = Join-Path $repo ('.tmp\package-tests\' + (Get-Date).ToString('yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $root | Out-Null
$script:passed = 0
$script:failed = New-Object System.Collections.Generic.List[string]
function Test-Case {
    param([string] $Name, [scriptblock] $Body)
    try { & $Body; $script:passed++; Write-Host ('  PASS  ' + $Name) -ForegroundColor Green }
    catch { $script:failed.Add($Name + ': ' + $_.Exception.Message); Write-Host ('  FAIL  ' + $Name + ': ' + $_.Exception.Message) -ForegroundColor Red }
}
function Assert-True { param($Condition, [string] $Message) if (-not $Condition) { throw $Message } }

function Test-ZipChecksum {
    param([string] $Zip)
    $expected = ((Get-Content -LiteralPath ($Zip + '.sha256') -Raw).Trim() -split '\s+')[0]
    $actual = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Assert-True ($expected -eq $actual) "SHA-256 file doesn't match ($expected vs $actual)"
}

$ApiPackage = Get-NormalizedPath ((Resolve-Path $ApiPackage).Path)
$WebPackage = Get-NormalizedPath ((Resolve-Path $WebPackage).Path)
$api = Expand-ReleasePackage -PackagePath $ApiPackage -StagingParent $root
$web = Expand-ReleasePackage -PackagePath $WebPackage -StagingParent $root

Write-Host ('Backend package ' + (Split-Path $ApiPackage -Leaf))
Test-Case 'zip matches its .sha256 file' { Test-ZipChecksum $ApiPackage }
Test-Case 'manifest verifies every file (kind DentalLab.Api)' {
    $m = Test-PackageManifest -Root $api -ExpectedKind 'DentalLab.Api'
    Assert-True ($m.gitCommit -match '^[0-9a-f]{40}$') 'git commit recorded'
    Assert-True (@($m.migrations).Count -gt 0 -and $m.lastMigration -eq @($m.migrations)[-1]) 'migrations recorded'
    Write-Host ("        version {0}, commit {1}, dirty {2}, {3} files, {4} migrations, last {5}" -f $m.version, $m.gitCommit.Substring(0, 7), $m.gitDirty, @($m.files).Count, @($m.migrations).Count, $m.lastMigration)
}
$apiScripts = @('Deploy-DentalLabApi.ps1', 'Install-DentalLab.ps1', 'New-DentalLabAdministrator.ps1', 'Set-DentalLabDatabasePassword.ps1',
    'DentalLab.Deployment.psm1', 'DentalLab.Operations.psm1', 'Register-DentalLabOperations.ps1', 'Backup-DentalLab.ps1',
    'Invoke-DentalLabRepositoryMaintenance.ps1', 'Invoke-DentalLabDailyMaintenance.ps1', 'Restore-DentalLabBackup.ps1',
    'Restore-DentalLabDatabase.ps1', 'Test-DentalLabRestore.ps1')
Test-Case 'contains the app, the migration bundle, the deployment and the operations (T34) scripts' {
    foreach ($f in @('app\DentalLab.Api.dll', 'app\DentalLab.Api.exe', 'app\web.config', 'app\appsettings.json', 'app\appsettings.Production.json',
            'migrations\efbundle.exe', 'deploy\init-database.sql') + @($apiScripts | ForEach-Object { 'deploy\' + $_ })) {
        Assert-True (Test-Path -LiteralPath (Join-Path $api $f)) "missing $f"
    }
}
Test-Case 'no Development, Local or secrets settings, no frontend files, no design-time EF' {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $api 'app') -Recurse -File)
    $bad = @($files | Where-Object {
            ($_.Name -like 'appsettings*.json' -and $_.Name -notin @('appsettings.json', 'appsettings.Production.json')) -or
            $_.Name -in @('index.html', 'config.json', 'Microsoft.EntityFrameworkCore.Design.dll') -or $_.Extension -in @('.js', '.css', '.map')
        })
    Assert-True ($bad.Count -eq 0) ('unexpected: ' + (($bad | ForEach-Object Name) -join ', '))
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $api 'app\wwwroot'))) 'wwwroot present'
    $settings = Get-Content -LiteralPath (Join-Path $api 'app\appsettings.json') -Raw | ConvertFrom-Json
    $cs = $settings.PSObject.Properties['ConnectionStrings']
    Assert-True ($null -eq $cs -or [string]::IsNullOrEmpty([string]$cs.Value.DentalLab)) 'appsettings.json carries a connection string'
}
Test-Case 'web.config: in-process ANCM V2, no stdout log, no Server/X-Powered-By, upload limit' {
    [xml]$x = Get-Content -LiteralPath (Join-Path $api 'app\web.config') -Raw
    $a = $x.SelectSingleNode('//aspNetCore')
    Assert-True ($a.GetAttribute('hostingModel') -eq 'inprocess') 'hostingModel'
    Assert-True ($a.GetAttribute('stdoutLogEnabled') -ne 'true') 'stdout log'
    Assert-True ($null -ne $x.SelectSingleNode("//handlers/add[@modules='AspNetCoreModuleV2']")) 'AspNetCoreModuleV2 handler'
    Assert-True ($x.SelectSingleNode('//requestFiltering').GetAttribute('removeServerHeader') -eq 'true') 'removeServerHeader'
    Assert-True ($null -ne $x.SelectSingleNode("//customHeaders/remove[@name='X-Powered-By']")) 'X-Powered-By'
    Assert-True ([long]$x.SelectSingleNode('//requestLimits').GetAttribute('maxAllowedContentLength') -ge 105906176) 'maxAllowedContentLength'
}
Test-Case 'appsettings.Production.json enables the file log under the data root' {
    $p = Get-Content -LiteralPath (Join-Path $api 'app\appsettings.Production.json') -Raw | ConvertFrom-Json
    Assert-True ($p.LogFile.Enabled -eq $true) 'LogFile:Enabled'
}

Write-Host ('Frontend package ' + (Split-Path $WebPackage -Leaf))
Test-Case 'zip matches its .sha256 file' { Test-ZipChecksum $WebPackage }
Test-Case 'manifest verifies every file (kind DentalLab.Web)' {
    $m = Test-PackageManifest -Root $web -ExpectedKind 'DentalLab.Web'
    Write-Host ("        version {0}, commit {1}, dirty {2}, {3} files" -f $m.version, $m.gitCommit.Substring(0, 7), $m.gitDirty, @($m.files).Count)
}
Test-Case 'contains the site and the deployment scripts, no config.json, no source maps, no backend files' {
    foreach ($f in @('site\index.html', 'site\web.config', 'deploy\Deploy-DentalLabWeb.ps1', 'deploy\Install-DentalLab.ps1', 'deploy\DentalLab.Deployment.psm1')) {
        Assert-True (Test-Path -LiteralPath (Join-Path $web $f)) "missing $f"
    }
    $files = @(Get-ChildItem -LiteralPath $web -Recurse -File)
    $bad = @($files | Where-Object { $_.Name -eq 'config.json' -or $_.Extension -in @('.map', '.dll', '.exe') -or $_.Name -like 'appsettings*' })
    Assert-True ($bad.Count -eq 0) ('unexpected: ' + (($bad | ForEach-Object Name) -join ', '))
}
Test-Case 'web.config: one CSP connect-src that the deployment can set, GET/HEAD only, config.json no-store' {
    $text = [System.IO.File]::ReadAllText((Join-Path $web 'site\web.config'))
    Assert-True ([regex]::Matches($text, "connect-src 'self' https://[a-z0-9.-]+(:\d+)?;").Count -eq 1) 'connect-src'
    [xml]$x = $text
    Assert-True ($x.SelectSingleNode('//verbs').GetAttribute('allowUnlisted') -eq 'false') 'verbs'
    Assert-True ($null -ne $x.SelectSingleNode("//location[@path='config.json']//customHeaders/add[@name='Cache-Control' and @value='no-store']")) 'config.json no-store'
    $copy = Join-Path $root 'web.config.csp-test'
    Copy-Item -LiteralPath (Join-Path $web 'site\web.config') -Destination $copy
    Set-CspConnectSource -WebConfigPath $copy -ApiOrigin 'https://api.example.lan'
    Assert-True ([System.IO.File]::ReadAllText($copy).Contains("connect-src 'self' https://api.example.lan;")) 'rewrite'
}
Test-Case 'the deployment scripts in both packages are the same as in the repository' {
    $pairs = @(@($web, 'Deploy-DentalLabWeb.ps1'), @($web, 'Install-DentalLab.ps1'), @($web, 'DentalLab.Deployment.psm1')) + @($apiScripts | ForEach-Object { , @($api, $_) })
    foreach ($pair in $pairs) {
        $a = (Get-FileHash -LiteralPath (Join-Path $pair[0] ('deploy\' + $pair[1]))).Hash
        $b = (Get-FileHash -LiteralPath (Join-Path $deploy $pair[1])).Hash
        Assert-True ($a -eq $b) "$($pair[1]) differs"
    }
}

Write-Host ''
Write-Host ("{0} passed, {1} failed. Extracted to {2}" -f $script:passed, $script:failed.Count, $root)
if ($script:failed.Count) { $script:failed | ForEach-Object { Write-Host ('  - ' + $_) -ForegroundColor Red }; exit 1 }
exit 0
