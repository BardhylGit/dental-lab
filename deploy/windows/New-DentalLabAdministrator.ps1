<#
.SYNOPSIS
  Creates the first DentalLab administrator on the server with the deployed API's one-time command
  "DentalLab.Api.exe bootstrap-admin" (ADR 0003). It succeeds only while no user exists; the account must
  change its password at first sign-in. Run after the first Deploy-DentalLabApi.ps1 (T33).

.DESCRIPTION
  The command runs with the API's Production configuration (connection string from the secrets file under
  the data root). The password is read as a SecureString, passed to the process through an environment
  variable of this PowerShell process only, and removed afterwards; it is never printed or logged.

.EXAMPLE
  .\New-DentalLabAdministrator.ps1 -AppRoot C:\DentalLab -DataRoot D:\DentalLabData -UserName admin
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $AppRoot,
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [Parameter(Mandatory = $true)] [string] $UserName,
    # Optional (tests); prompted when omitted.
    [System.Security.SecureString] $Password,
    # The API directory; defaults to {AppRoot}\api.
    [string] $ApiDirectory
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

$AppRoot = Get-NormalizedPath $AppRoot
$DataRoot = Get-NormalizedPath $DataRoot
Assert-SeparateRoots -AppRoot $AppRoot -DataRoot $DataRoot
if (-not $ApiDirectory) { $ApiDirectory = Join-Path $AppRoot 'api' }
$exe = Join-Path $ApiDirectory 'DentalLab.Api.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "$exe not found (deploy the API first)." }
[void](Read-SecretsConnectionString -DataRoot $DataRoot)

if (-not $Password) { $Password = Read-Host -AsSecureString -Prompt "Initial password for '$UserName' (must be changed at first sign-in)" }
$saved = @{
    Environment = $env:ASPNETCORE_ENVIRONMENT; DataRoot = $env:Storage__DataRoot
    User = $env:Bootstrap__AdminUserName; Password = $env:Bootstrap__AdminPassword
}
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
try {
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:Storage__DataRoot = $DataRoot
    $env:Bootstrap__AdminUserName = $UserName
    $env:Bootstrap__AdminPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    Push-Location $ApiDirectory
    try { & $exe bootstrap-admin } finally { Pop-Location }
    $code = $LASTEXITCODE
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    $env:ASPNETCORE_ENVIRONMENT = $saved.Environment
    $env:Storage__DataRoot = $saved.DataRoot
    $env:Bootstrap__AdminUserName = $saved.User
    $env:Bootstrap__AdminPassword = $saved.Password
}
if ($code -ne 0) { throw "bootstrap-admin failed with exit code $code (see the messages above)." }
Write-Host "Administrator '$UserName' created. Sign in at the frontend and change the password." -ForegroundColor Green
