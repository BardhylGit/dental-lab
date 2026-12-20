<#
.SYNOPSIS
  Applies the database password from the API secrets file to the PostgreSQL role (T33 amendment, D029).

.DESCRIPTION
  Install-DentalLab.ps1 generates a random 40-character password and writes it only to
  {DataRoot}\config\appsettings.Secrets.json. This script reads it from there, computes the SCRAM-SHA-256
  verifier locally and runs ALTER ROLE ... PASSWORD '<verifier>' as the PostgreSQL superuser, with the SQL
  sent on psql's standard input. The plain password is never shown, logged, put on a command line or sent
  to the server; only the verifier is (what psql's \password does). Then it signs in as the role once to
  confirm the password works.

  The superuser password is prompted by psql (interactive), or taken from -SuperuserCredential.
  Run it once after installation and after any manual change of the secrets file's password.

.EXAMPLE
  .\Set-DentalLabDatabasePassword.ps1 -DataRoot D:\DentalLabData -PostgresBin 'C:\Program Files\PostgreSQL\17\bin'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [Parameter(Mandatory = $true)] [string] $PostgresBin,
    [string] $SuperuserName = 'postgres',
    # Non-interactive use (tests): the superuser's credential. Without it psql prompts.
    [System.Management.Automation.PSCredential] $SuperuserCredential
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

$DataRoot = Get-NormalizedPath $DataRoot
$psql = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'psql'
$connection = Read-SecretsConnectionString -DataRoot $DataRoot
Assert-ConnectionStringPolicy -ConnectionString $connection
$cs = ConvertFrom-ConnectionString -ConnectionString $connection
$connection = $null
if ($cs.Username -notmatch '^[a-z_][a-z0-9_]{0,62}$') { throw "Unexpected role name in the connection string: '$($cs.Username)'." }
if ($SuperuserName -notmatch '^[A-Za-z_][A-Za-z0-9_]{0,62}$') { throw "Invalid superuser name '$SuperuserName'." }

$verifier = Get-ScramSha256Verifier -Password $cs.Password
$sql = "\set ON_ERROR_STOP on`nALTER ROLE `"$($cs.Username)`" WITH PASSWORD '$verifier';`n"
$superEnvironment = @{}
$interactive = $true
if ($SuperuserCredential) {
    $superEnvironment['PGPASSWORD'] = $SuperuserCredential.GetNetworkCredential().Password
    $interactive = $false
}

Write-Host ("Setting the password of role '{0}' on {1}:{2} (as {3}; the value is not shown)." -f $cs.Username, $cs.Host, $cs.Port, $SuperuserName)
$arguments = @('-X', '-q', '-h', $cs.Host, '-p', $cs.Port, '-U', $SuperuserName, '-d', 'postgres', '-f', '-')
if ($interactive) {
    # psql prompts for the superuser password on the console; the SQL arrives on stdin.
    $sql | & $psql @arguments
    $code = $LASTEXITCODE
}
else {
    $result = Invoke-NativeProcess -FilePath $psql -Arguments ($arguments + @('-w')) -Environment $superEnvironment -Remove @('PGPASSWORD') -StandardInput $sql
    $code = $result.ExitCode
    if ($code -ne 0) { Write-Host $result.StdErr.Trim() -ForegroundColor Red }
}
$verifier = $null; $sql = $null; $superEnvironment = $null
if ($code -ne 0) { throw "ALTER ROLE failed (psql exit code $code). Nothing else was changed." }

# Confirm: sign in as the application role with the new password (child process environment only).
$check = Invoke-NativeProcess -FilePath $psql -Arguments @('-X', '-q', '-A', '-t', '-w', '-h', $cs.Host, '-p', $cs.Port, '-U', $cs.Username, '-d', $cs.Database, '-c', 'SELECT current_user') `
    -Environment @{ PGPASSWORD = $cs.Password } -Remove @('PGPASSFILE')
$cs = $null
if ($check.ExitCode -ne 0 -or $check.StdOut.Trim() -notmatch '^[a-z_][a-z0-9_]*$') { throw 'The role password was changed, but signing in with it failed. Check pg_hba.conf (scram-sha-256 on localhost).' }
Write-Host ("Done: role '{0}' signs in with the password from the secrets file." -f $check.StdOut.Trim()) -ForegroundColor Green
