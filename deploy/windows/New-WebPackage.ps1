<#
.SYNOPSIS
  Builds the frontend release package artifacts\DentalLab.Web-<version>.zip (T33, D030). Runs on the
  development machine (needs Node.js); Node.js is never needed on the server.

.DESCRIPTION
  Package layout:
    site\        the Vite build (dist\) with web.config; never config.json (it comes from the data root)
    deploy\      Deploy-DentalLabWeb.ps1, Install-DentalLab.ps1, DentalLab.Deployment.psm1
    manifest.json  kind, version, git commit, SHA-256 of every file
  Next to the zip: <name>.zip.sha256 and <name>.release-notes.md (to be completed before release).
  The frontend package contains no backend files and no database step.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $Version,
    [string] $OutputDirectory,
    # Skip "npm ci" when node_modules is already installed from the lock file.
    [switch] $SkipInstall
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "Version '$Version' must look like 1.0.0 or 1.0.0-rc.1." }
$repo = Get-NormalizedPath (Join-Path $PSScriptRoot '..\..')
$frontend = Join-Path $repo 'frontend'
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts' }
$OutputDirectory = Get-NormalizedPath $OutputDirectory
$name = 'DentalLab.Web-' + $Version
$zip = Join-Path $OutputDirectory ($name + '.zip')
if (Test-Path -LiteralPath $zip) { throw "$zip already exists; a released package is never replaced (use a new version)." }

$staging = Join-Path $repo ('.tmp\packaging\' + $name)
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $staging 'site'), (Join-Path $staging 'deploy'), $OutputDirectory | Out-Null

$commit = (& git -C $repo rev-parse HEAD).Trim()
$dirty = [bool](& git -C $repo status --porcelain -- frontend deploy)
if ($dirty) { Write-Warning 'The frontend or deploy folder has uncommitted changes: the package is marked "dirty" and must not be released.' }

if (-not $SkipInstall) {
    Write-Host '==> npm ci'
    & npm --prefix $frontend ci
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed ($LASTEXITCODE)." }
}
Write-Host '==> npm run build'
& npm --prefix $frontend run build
if ($LASTEXITCODE -ne 0) { throw "npm run build failed ($LASTEXITCODE)." }
Write-Host '==> npm run verify:dist'
& npm --prefix $frontend run verify:dist
if ($LASTEXITCODE -ne 0) { throw "npm run verify:dist failed ($LASTEXITCODE)." }

$dist = Join-Path $frontend 'dist'
Copy-Item -Path (Join-Path $dist '*') -Destination (Join-Path $staging 'site') -Recurse
foreach ($required in @('index.html', 'web.config')) {
    if (-not (Test-Path -LiteralPath (Join-Path $staging ('site\' + $required)))) { throw "The build has no $required." }
}
if (Test-Path -LiteralPath (Join-Path $staging 'site\config.json')) { throw 'The build contains config.json; it must come from the data root at deployment.' }

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Deploy-DentalLabWeb.ps1'), (Join-Path $PSScriptRoot 'Install-DentalLab.ps1'),
    (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Destination (Join-Path $staging 'deploy')

New-PackageManifest -Root $staging -Kind 'DentalLab.Web' -Version $Version -Extra ([ordered]@{
        gitCommit = $commit
        gitDirty  = $dirty
    })

Write-Host '==> Zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($staging, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Utf8File -Path ($zip + '.sha256') -Content ("$hash  $name.zip`r`n")

$notes = Join-Path $OutputDirectory ($name + '.release-notes.md')
if (-not (Test-Path -LiteralPath $notes)) {
    $template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release-notes-template.md') -Raw
    $template = $template.Replace('{{APPLICATION}}', 'DentalLab.Web (frontend)').Replace('{{VERSION}}', $Version).Replace('{{COMMIT}}', $commit + $(if ($dirty) { ' (DIRTY: not releasable)' } else { '' }))
    $template = $template.Replace('{{PACKAGE}}', $name + '.zip').Replace('{{SHA256}}', $hash).Replace('{{MIGRATIONS}}', 'not applicable (the frontend has no database step)')
    Write-Utf8File -Path $notes -Content $template
}
Remove-Item -LiteralPath $staging -Recurse -Force

Write-Host ''
Write-Host "Package:       $zip" -ForegroundColor Green
Write-Host "SHA-256:       $hash"
Write-Host "Release notes: $notes (complete the compatibility and rollback fields before release)"
