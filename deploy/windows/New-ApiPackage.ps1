<#
.SYNOPSIS
  Builds the backend release package artifacts\DentalLab.Api-<version>.zip (T33, D030). Runs on the
  development machine (needs the .NET 9 SDK); nothing on the server is touched.

.DESCRIPTION
  Package layout:
    app\         dotnet publish output (IIS-win-x64 profile: framework-dependent win-x64, in-process web.config)
    migrations\  efbundle.exe (EF Core migration bundle, applied explicitly by Deploy-DentalLabApi.ps1)
    deploy\      Deploy-DentalLabApi.ps1, Install-DentalLab.ps1, New-DentalLabAdministrator.ps1,
                 Set-DentalLabDatabasePassword.ps1, DentalLab.Deployment.psm1, init-database.sql and the T34
                 operations scripts (DentalLab.Operations.psm1, Register-DentalLabOperations.ps1, Backup-DentalLab.ps1,
                 Invoke-DentalLabRepositoryMaintenance.ps1, Invoke-DentalLabDailyMaintenance.ps1,
                 Restore-DentalLabBackup.ps1, Restore-DentalLabDatabase.ps1, Test-DentalLabRestore.ps1)
    manifest.json  kind, version, git commit, migrations, SHA-256 of every file
  Next to the zip: <name>.zip.sha256 and <name>.release-notes.md (to be completed before release).
  The backend package never contains frontend files, Development/Local settings or secrets.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $Version,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Version '$Version' must look like 1.0.0 or 1.0.0-rc.1." }
$repo = Get-NormalizedPath (Join-Path $PSScriptRoot '..\..')
$backend = Join-Path $repo 'backend'
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts' }
$OutputDirectory = Get-NormalizedPath $OutputDirectory
$name = 'DentalLab.Api-' + $Version
$zip = Join-Path $OutputDirectory ($name + '.zip')
if (Test-Path -LiteralPath $zip) { throw "$zip already exists; a released package is never replaced (use a new version)." }

$staging = Join-Path $repo ('.tmp\packaging\' + $name)
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $staging 'app'), (Join-Path $staging 'migrations'), (Join-Path $staging 'deploy'), $OutputDirectory | Out-Null

$commit = (& git -C $repo rev-parse HEAD).Trim()
$dirty = [bool](& git -C $repo status --porcelain -- backend deploy)
if ($dirty) { Write-Warning 'The backend or deploy folder has uncommitted changes: the package is marked "dirty" and must not be released.' }

Write-Host '==> dotnet publish (IIS-win-x64)'
& dotnet publish (Join-Path $backend 'src\DentalLab.Api\DentalLab.Api.csproj') -c Release -p:PublishProfile=IIS-win-x64 `
    -p:Version=$Version -o (Join-Path $staging 'app') -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

Write-Host '==> dotnet ef migrations bundle'
Push-Location $backend
try {
    & dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed ($LASTEXITCODE)." }
    & dotnet ef migrations bundle --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api `
        --context DentalLabDbContext --configuration Release --target-runtime win-x64 `
        --output (Join-Path $staging 'migrations\efbundle.exe') --force
    if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations bundle failed ($LASTEXITCODE)." }
}
finally { Pop-Location }

Write-Host '==> Checks'
$app = Join-Path $staging 'app'
$forbidden = @(Get-ChildItem -LiteralPath $app -File | Where-Object {
        ($_.Name -like 'appsettings*.json' -and $_.Name -notin @('appsettings.json', 'appsettings.Production.json')) -or
        ($_.Name -in @('config.json', 'index.html', 'appsettings.Secrets.json'))
    })
if ($forbidden.Count) { throw ('Unexpected files in the published app: ' + (($forbidden | ForEach-Object Name) -join ', ')) }
foreach ($required in @('DentalLab.Api.dll', 'appsettings.json', 'appsettings.Production.json', 'web.config')) {
    if (-not (Test-Path -LiteralPath (Join-Path $app $required))) { throw "The published app has no $required." }
}
if (Test-Path -LiteralPath (Join-Path $app 'wwwroot')) { throw 'The published app has a wwwroot folder (the API never serves frontend files).' }
[xml]$webConfig = Get-Content -LiteralPath (Join-Path $app 'web.config') -Raw
$aspNetCore = $webConfig.SelectSingleNode('//aspNetCore')
if ($null -eq $aspNetCore -or $aspNetCore.GetAttribute('hostingModel') -ne 'inprocess') { throw 'web.config has no in-process <aspNetCore> element.' }
if ($aspNetCore.GetAttribute('stdoutLogEnabled') -eq 'true') { throw 'web.config enables the ANCM stdout log.' }
if (Get-ChildItem -LiteralPath $app -Recurse -File -Filter 'Microsoft.EntityFrameworkCore.Design.dll') { throw 'The design-time EF package must not be published.' }

$deployFiles = @('Deploy-DentalLabApi.ps1', 'Install-DentalLab.ps1', 'New-DentalLabAdministrator.ps1', 'Set-DentalLabDatabasePassword.ps1',
    'DentalLab.Deployment.psm1', 'DentalLab.Operations.psm1', 'Register-DentalLabOperations.ps1', 'Backup-DentalLab.ps1',
    'Invoke-DentalLabRepositoryMaintenance.ps1', 'Invoke-DentalLabDailyMaintenance.ps1', 'Restore-DentalLabBackup.ps1',
    'Restore-DentalLabDatabase.ps1', 'Test-DentalLabRestore.ps1')
Copy-Item -LiteralPath (@($deployFiles | ForEach-Object { Join-Path $PSScriptRoot $_ }) + @(Join-Path $backend 'database\init-database.sql')) -Destination (Join-Path $staging 'deploy')

$migrations = @(Get-ChildItem -LiteralPath (Join-Path $backend 'src\DentalLab.Infrastructure\Persistence\Migrations') -File -Filter '*.cs' |
    Where-Object { $_.Name -match '^\d{14}_.+\.cs$' -and $_.Name -notlike '*.Designer.cs' } | Sort-Object Name | ForEach-Object { $_.BaseName })

New-PackageManifest -Root $staging -Kind 'DentalLab.Api' -Version $Version -Extra ([ordered]@{
        gitCommit     = $commit
        gitDirty      = $dirty
        dotnet        = 'net9.0, framework-dependent win-x64 (ASP.NET Core .NET 9 Hosting Bundle)'
        lastMigration = $(if ($migrations.Count) { $migrations[-1] } else { $null })
        migrations    = $migrations
    })

Write-Host '==> Zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($staging, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Utf8File -Path ($zip + '.sha256') -Content ("$hash  $name.zip`r`n")

$notes = Join-Path $OutputDirectory ($name + '.release-notes.md')
if (-not (Test-Path -LiteralPath $notes)) {
    $template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release-notes-template.md') -Raw
    $template = $template.Replace('{{APPLICATION}}', 'DentalLab.Api (backend)').Replace('{{VERSION}}', $Version).Replace('{{COMMIT}}', $commit + $(if ($dirty) { ' (DIRTY: not releasable)' } else { '' }))
    $template = $template.Replace('{{PACKAGE}}', $name + '.zip').Replace('{{SHA256}}', $hash).Replace('{{MIGRATIONS}}', $(if ($migrations.Count) { $migrations[-1] + ' (' + $migrations.Count + ' in total)' } else { 'none' }))
    Write-Utf8File -Path $notes -Content $template
}
Remove-Item -LiteralPath $staging -Recurse -Force

Write-Host ''
Write-Host "Package:       $zip" -ForegroundColor Green
Write-Host "SHA-256:       $hash"
Write-Host "Release notes: $notes (complete the compatibility and rollback fields before release)"
