<#
.SYNOPSIS
  Prepares a Windows server for DentalLab: IIS, two sites and app pools, HTTPS bindings, folders and NTFS
  permissions, firewall, frontend config.json and the API secrets file (T33; D022, D023, D027-D030).

.DESCRIPTION
  Repeatable: every step checks the current state first and only creates or corrects what differs. Run it
  again after a certificate renewal (new -CertificateThumbprint) or to verify a server. It stops at the first
  failure and never undoes anything.

  -PreflightOnly only reads the machine and reports (no change at all).

  Not installed by this script (offline installers, see docs/runbooks/t33-installation.md):
  the ASP.NET Core .NET 9 Hosting Bundle, the IIS URL Rewrite Module 2.1, PostgreSQL 17, the private CA
  and the certificate, the database user (init-database.sql), the first administrator (bootstrap-admin).

  The secrets file is created once with a generated random database password (40 characters, never shown)
  and AllowedHosts set to the API host name; Set-DentalLabDatabasePassword.ps1 then applies the password to
  the PostgreSQL role. Other enabled firewall rules opening TCP 80/443 are reported and changed only with
  -DisableConflictingFirewallRules (explicit approval).
  It never installs releases: use Deploy-DentalLabApi.ps1 and Deploy-DentalLabWeb.ps1.

.EXAMPLE
  .\Install-DentalLab.ps1 -AppRoot C:\DentalLab -DataRoot D:\DentalLabData -WebHostName dentallab.lan `
      -ApiHostName api.dentallab.lan -CertificateThumbprint 0123...ABCD -PreflightOnly
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $AppRoot,
    [Parameter(Mandatory = $true)] [string] $DataRoot,
    [Parameter(Mandatory = $true)] [string] $WebHostName,
    [Parameter(Mandatory = $true)] [string] $ApiHostName,
    [Parameter(Mandatory = $true)] [string] $CertificateThumbprint,
    # Remote addresses allowed to reach 443 (Windows Firewall syntax): LocalSubnet or an explicit range.
    [string] $FirewallRemoteAddress = 'LocalSubnet',
    # Optional: add hosts-file entries for both names on this server (when the router's DNS doesn't resolve them).
    [string] $HostsFileAddress,
    # Optional, needs a reboot: disable TLS 1.0/1.1 server protocols in Schannel (D023: TLS 1.2+ only).
    [switch] $DisableLegacyTls,
    # Explicit approval to disable the other enabled inbound rules that open TCP 80/443 (listed by the
    # preflight and the firewall step). Without it the firewall step stops when such rules exist.
    [switch] $DisableConflictingFirewallRules,
    [switch] $PreflightOnly
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1') -Force

$ApiPool = 'DentalLabApi'
$WebPool = 'DentalLabWeb'
$ApiSite = 'DentalLab.Api'
$WebSite = 'DentalLab.Web'
$FirewallRuleName = 'DentalLab-HTTPS-LAN'
$IisFeatures = @(
    'IIS-WebServerRole', 'IIS-WebServer', 'IIS-CommonHttpFeatures', 'IIS-StaticContent', 'IIS-DefaultDocument',
    'IIS-HttpErrors', 'IIS-RequestFiltering', 'IIS-ApplicationInit', 'IIS-HttpLogging',
    'IIS-ManagementConsole', 'IIS-ManagementScriptingTools'
)
$UnwantedFeatures = @('IIS-WebDAV', 'IIS-ASPNET45', 'IIS-ASPNET', 'IIS-CGI', 'IIS-DirectoryBrowsing')
$AdministratorsSid = '*S-1-5-32-544'
$SystemSid = '*S-1-5-18'

Assert-Administrator

# ---- Inputs ---------------------------------------------------------------------------------------------

$AppRoot = Get-NormalizedPath $AppRoot
$DataRoot = Get-NormalizedPath $DataRoot
Assert-SeparateRoots -AppRoot $AppRoot -DataRoot $DataRoot
$WebHostName = $WebHostName.Trim().ToLowerInvariant()
$ApiHostName = $ApiHostName.Trim().ToLowerInvariant()
$webOrigin = Get-HttpsOrigin -Url ('https://' + $WebHostName)
$apiOrigin = Get-HttpsOrigin -Url ('https://' + $ApiHostName)
if ($WebHostName -eq $ApiHostName) { throw 'The frontend and API host names must differ.' }
if (-not (Test-SameSite -HostA $WebHostName -HostB $ApiHostName)) {
    throw "'$WebHostName' and '$ApiHostName' must be subdomains of one private domain (same-site, ADR 0001)."
}
$CertificateThumbprint = ($CertificateThumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()

$paths = [ordered]@{
    Api        = Join-Path $AppRoot 'api'
    Web        = Join-Path $AppRoot 'web'
    Packages   = Join-Path $AppRoot 'packages'
    PackApi    = Join-Path $AppRoot 'packages\api'
    PackWeb    = Join-Path $AppRoot 'packages\web'
    Config     = Join-Path $DataRoot 'config'
    ConfigWeb  = Join-Path $DataRoot 'config\frontend'
    Keys       = Join-Path $DataRoot 'keys'
    Files      = Join-Path $DataRoot 'files'
    Logs       = Join-Path $DataRoot 'logs'
    Predeploy  = Join-Path $DataRoot 'backups\predeploy'
    # Backup and maintenance status files (T34), read by the API for the administrators' alert.
    Status     = Join-Path $DataRoot 'status'
}
$secretsFile = Join-Path $paths.Config 'appsettings.Secrets.json'
$frontendConfig = Join-Path $paths.ConfigWeb 'config.json'

# ---- Preflight (read-only) ------------------------------------------------------------------------------

function Get-Preflight {
    $rows = New-Object System.Collections.Generic.List[object]
    $add = { param($check, $ok, $detail) $rows.Add([pscustomobject]@{ Check = $check; Result = $(if ($ok -eq $true) { 'OK' } elseif ($ok -eq $false) { 'MISSING' } else { 'INFO' }); Detail = $detail }) }

    $os = Get-CimInstance Win32_OperatingSystem
    $cpu = @(Get-CimInstance Win32_Processor)
    & $add 'Windows edition' $null ("{0} build {1}" -f $os.Caption, $os.BuildNumber)
    & $add 'Hardware' $null ("{0} logical CPUs, {1:N1} GB RAM" -f (($cpu | Measure-Object NumberOfLogicalProcessors -Sum).Sum), ($os.TotalVisibleMemorySize / 1MB))
    foreach ($root in @($AppRoot, $DataRoot)) {
        $drive = [System.IO.Path]::GetPathRoot($root)
        $disk = Get-CimInstance Win32_LogicalDisk -Filter ("DeviceID = '" + $drive.TrimEnd('\') + "'") -ErrorAction SilentlyContinue
        if ($disk) { & $add ("Free space on " + $drive) $null ("{0:N1} GB free of {1:N1} GB" -f ($disk.FreeSpace / 1GB), ($disk.Size / 1GB)) }
    }

    foreach ($feature in $IisFeatures) {
        $state = (Get-WindowsOptionalFeature -Online -FeatureName $feature -ErrorAction SilentlyContinue).State
        & $add ("IIS feature " + $feature) ($state -eq 'Enabled') ([string]$state)
    }
    foreach ($feature in $UnwantedFeatures) {
        $state = (Get-WindowsOptionalFeature -Online -FeatureName $feature -ErrorAction SilentlyContinue).State
        if ($state -eq 'Enabled') { & $add ("Unneeded IIS feature " + $feature) $null 'Enabled (not used by DentalLab; consider disabling it manually)' }
    }

    $ancm = Join-Path $env:ProgramFiles 'IIS\Asp.Net Core Module\V2\aspnetcorev2.dll'
    & $add 'ASP.NET Core Module V2 (Hosting Bundle)' (Test-Path $ancm) $ancm
    $runtimes = @()
    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path $dotnet) { $runtimes = @(& $dotnet --list-runtimes | Where-Object { $_ -like 'Microsoft.AspNetCore.App 9.0.*' }) }
    & $add 'ASP.NET Core 9.0 runtime' ($runtimes.Count -gt 0) $(if ($runtimes.Count) { ($runtimes | ForEach-Object { ($_ -split ' ')[1] }) -join ', ' } else { 'not found' })
    $rewrite = Join-Path $env:SystemRoot 'System32\inetsrv\rewrite.dll'
    & $add 'IIS URL Rewrite Module' (Test-Path $rewrite) $rewrite

    $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + $CertificateThumbprint) -ErrorAction SilentlyContinue
    if ($null -eq $cert) {
        & $add 'Certificate in LocalMachine\My' $false $CertificateThumbprint
    }
    else {
        $names = @($cert.DnsNameList | ForEach-Object { $_.Unicode.ToLowerInvariant() })
        & $add 'Certificate private key' $cert.HasPrivateKey $cert.Subject
        & $add 'Certificate SAN covers both host names' (($names -contains $WebHostName) -and ($names -contains $ApiHostName)) ($names -join ', ')
        & $add 'Certificate valid > 30 days' ($cert.NotAfter -gt (Get-Date).AddDays(30)) ('expires ' + $cert.NotAfter.ToString('yyyy-MM-dd'))
        & $add 'Certificate chain trusted on this server' $cert.Verify() 'root CA in LocalMachine\Root'
    }

    $pg = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'postgresql%'")
    & $add 'PostgreSQL service' ($pg.Count -gt 0) $(if ($pg.Count) { ($pg | ForEach-Object { "$($_.Name) $($_.State) $($_.StartMode)" }) -join '; ' } else { 'not found' })
    foreach ($service in $pg) {
        & $add ("PostgreSQL " + $service.Name + " starts automatically") ($service.StartMode -eq 'Auto') $service.StartMode
        $dataDir = $null
        if ($service.PathName -match '-D\s+"([^"]+)"') { $dataDir = $Matches[1] } elseif ($service.PathName -match '-D\s+(\S+)') { $dataDir = $Matches[1] }
        if ($dataDir -and (Test-Path (Join-Path $dataDir 'postgresql.conf'))) {
            $listen = Get-Content (Join-Path $dataDir 'postgresql.conf') | Where-Object { $_ -match '^\s*listen_addresses\s*=' } | Select-Object -Last 1
            $value = $(if ($listen) { ($listen -replace '#.*$', '').Split('=')[1].Trim().Trim("'") } else { 'localhost (default)' })
            & $add 'PostgreSQL listens on localhost only' ($value -in @('localhost', '127.0.0.1', '::1', 'localhost (default)', '127.0.0.1,::1', 'localhost,127.0.0.1')) $value
            $hba = Get-Content (Join-Path $dataDir 'pg_hba.conf') | Where-Object { $_ -match '^\s*host' }
            $risky = @($hba | Where-Object { $_ -match '\strust\s*$|\smd5\s*$|\spassword\s*$' -or ($_ -notmatch '127\.0\.0\.1/32|::1/128') })
            & $add 'pg_hba.conf: localhost with scram-sha-256 only' ($risky.Count -eq 0) $(if ($risky.Count) { ($risky -join ' | ') } else { 'ok' })
        }
        else {
            & $add 'PostgreSQL configuration readable' $null 'postgresql.conf not found from the service command line; check listen_addresses manually'
        }
    }

    $inbound5432 = @(Get-NetFirewallPortFilter -Protocol TCP -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -eq '5432' } |
        Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -eq 'True' -and $_.Direction -eq 'Inbound' -and $_.Action -eq 'Allow' })
    & $add 'No inbound firewall rule for 5432' ($inbound5432.Count -eq 0) $(if ($inbound5432.Count) { ($inbound5432 | ForEach-Object DisplayName) -join ', ' } else { 'none' })
    $webConflicts = Select-ConflictingFirewallRules -Rules @(Get-FirewallRuleInventory) -ManagedRuleName $FirewallRuleName
    & $add 'No other inbound rule opens TCP 80/443' ($webConflicts.Count -eq 0) $(if ($webConflicts.Count) { (($webConflicts | ForEach-Object DisplayName) -join ', ') + ' (needs -DisableConflictingFirewallRules or a manual change)' } else { 'none' })

    foreach ($protocol in @('TLS 1.0', 'TLS 1.1')) {
        $key = "HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\$protocol\Server"
        $enabled = (Get-ItemProperty -Path $key -Name Enabled -ErrorAction SilentlyContinue).Enabled
        & $add ("Schannel server " + $protocol + " disabled") ($enabled -eq 0) $(if ($null -eq $enabled) { 'not configured (OS default)' } else { "Enabled=$enabled" })
    }

    foreach ($name in @($WebHostName, $ApiHostName)) {
        $resolved = @(Resolve-DnsName -Name $name -Type A -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress } | ForEach-Object IPAddress)
        & $add ("Name resolves: " + $name) ($resolved.Count -gt 0) $(if ($resolved.Count) { $resolved -join ', ' } else { 'not resolved (router DNS or hosts entries)' })
    }

    & $add 'Secrets file' $(Test-Path -LiteralPath $secretsFile) $secretsFile
    & $add 'Frontend config.json master copy' $(Test-Path -LiteralPath $frontendConfig) $frontendConfig
    return $rows
}

$preflight = Get-Preflight
$preflight | Format-Table -AutoSize -Wrap | Out-Host
if ($PreflightOnly) {
    Write-Host 'Preflight only: nothing was changed.' -ForegroundColor Yellow
    return
}

# ---- Installation steps (each idempotent) ---------------------------------------------------------------

New-Item -ItemType Directory -Force -Path $paths.Logs | Out-Null
$installLogs = Join-Path $paths.Logs 'install'
New-Item -ItemType Directory -Force -Path $installLogs | Out-Null
$log = Join-Path $installLogs ('install-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '.log')
Start-Transcript -LiteralPath $log | Out-Null

function Set-PropertyIfDifferent {
    param([string] $Path, [string] $Name, $Value)
    $current = (Get-ItemProperty -Path $Path -Name $Name).$Name
    if ($current -is [Microsoft.IIs.PowerShell.Framework.ConfigurationAttribute]) { $current = $current.Value }
    if ([string]$current -ne [string]$Value) {
        Set-ItemProperty -Path $Path -Name $Name -Value $Value
        Write-Host ("    {0} {1}: '{2}' -> '{3}'" -f $Path, $Name, $current, $Value)
    }
}

function Set-AppPoolEnvironment {
    param([string] $Pool, [hashtable] $Variables)
    $filter = "system.applicationHost/applicationPools/add[@name='$Pool']/environmentVariables"
    foreach ($name in $Variables.Keys) {
        $existing = Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $filter -Name '.' |
            ForEach-Object { $_.Collection } | Where-Object { $_.name -eq $name }
        if ($existing -and $existing.value -eq $Variables[$name]) { continue }
        if ($existing) { Remove-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $filter -Name '.' -AtElement @{ name = $name } }
        Add-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $filter -Name '.' -Value @{ name = $name; value = $Variables[$name] }
        Write-Host ("    {0}: environment variable {1} set" -f $Pool, $name)
    }
}

function Set-SiteBinding {
    param([string] $Site, [string] $HostName, [string] $PhysicalPath, [string] $Pool)
    if (-not (Test-Path ("IIS:\Sites\" + $Site))) {
        $id = ((@(Get-ChildItem IIS:\Sites | ForEach-Object { [int]$_.id }) + 0) | Measure-Object -Maximum).Maximum + 1
        New-Website -Name $Site -Id $id -PhysicalPath $PhysicalPath -ApplicationPool $Pool -HostHeader $HostName -Port 443 -Ssl -SslFlags 1 | Out-Null
        Write-Host "    Site $Site created (https, host $HostName, SNI)."
    }
    Set-PropertyIfDifferent -Path ("IIS:\Sites\" + $Site) -Name physicalPath -Value $PhysicalPath
    Set-PropertyIfDifferent -Path ("IIS:\Sites\" + $Site) -Name applicationPool -Value $Pool

    # Exactly one binding: https on 443 for the host name with SNI; anything else (http, other hosts) is removed.
    foreach ($binding in @(Get-WebBinding -Name $Site)) {
        $info = $binding.bindingInformation
        if (-not ($binding.protocol -eq 'https' -and $info -eq ('*:443:' + $HostName))) {
            Remove-WebBinding -Name $Site -BindingInformation $info -Protocol $binding.protocol
            Write-Host "    $Site binding removed: $($binding.protocol) $info"
        }
    }
    if (-not (Get-WebBinding -Name $Site -Protocol https -HostHeader $HostName -Port 443)) {
        New-WebBinding -Name $Site -Protocol https -Port 443 -HostHeader $HostName -SslFlags 1
    }
    $binding = Get-WebBinding -Name $Site -Protocol https -HostHeader $HostName -Port 443
    if ([int]$binding.sslFlags -ne 1) { Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter "system.applicationHost/sites/site[@name='$Site']/bindings/binding[@protocol='https' and @bindingInformation='*:443:$HostName']" -Name sslFlags -Value 1 }

    $sslPath = 'IIS:\SslBindings\!443!' + $HostName
    $current = Get-Item -LiteralPath $sslPath -ErrorAction SilentlyContinue
    if ($current -and $current.Thumbprint -ne $CertificateThumbprint) {
        Remove-Item -LiteralPath $sslPath
        $current = $null
        Write-Host "    $HostName certificate binding replaced."
    }
    if (-not $current) {
        $binding.AddSslCertificate($CertificateThumbprint, 'My')
        Write-Host "    $HostName bound to certificate $CertificateThumbprint (SNI)."
    }

    # Anonymous requests run as the app pool identity, so only that identity needs file access (not IUSR).
    Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $Site -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name userName -Value ''
    Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $Site -Filter 'system.webServer/directoryBrowse' -Name enabled -Value $false
}

function Invoke-Icacls {
    param([string[]] $Arguments)
    & icacls.exe @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls $($Arguments -join ' ') failed with exit code $LASTEXITCODE." }
}

function Set-ProtectedAcl {
    # No inheritance from the drive, Administrators and SYSTEM full control, and no broad groups
    # (Users, Authenticated Users, Everyone) even if they were granted explicitly before.
    param([string] $Path)
    Invoke-Icacls @($Path, '/inheritance:r', '/grant:r', "$AdministratorsSid`:(OI)(CI)F", "$SystemSid`:(OI)(CI)F")
    Invoke-Icacls @($Path, '/remove:g', '*S-1-5-32-545', '*S-1-5-11', '*S-1-1-0')
}

function Write-FrontendConfig {
    if (Test-Path -LiteralPath $frontendConfig) {
        $origin = Read-FrontendConfig -Path $frontendConfig
        if ($origin -ne $apiOrigin) { throw "Existing $frontendConfig points to $origin, not $apiOrigin. Correct it manually (never overwritten)." }
        Write-Host "    $frontendConfig exists and points to $apiOrigin."
        return
    }
    Write-Utf8File -Path $frontendConfig -Content (([ordered]@{ apiBaseUrl = $apiOrigin }) | ConvertTo-Json)
    Write-Host "    $frontendConfig created (apiBaseUrl $apiOrigin)."
}

function Write-SecretsFile {
    if (Test-Path -LiteralPath $secretsFile) {
        $existing = Read-SecretsConnectionString -DataRoot $DataRoot
        Assert-ConnectionStringPolicy -ConnectionString $existing
        $existing = $null
        $settings = Read-SecretsSettings -DataRoot $DataRoot
        if ($settings.CorsOrigins -notcontains $webOrigin) { throw "Existing secrets file: Cors:AllowedOrigins doesn't list $webOrigin. Correct it manually (never overwritten)." }
        Assert-AllowedHosts -AllowedHosts $settings.AllowedHosts -ApiHostName $ApiHostName
        Write-Host '    Secrets file exists: connection string present and within the password policy (not shown), CORS origin and AllowedHosts correct.'
        return
    }
    # A random password from the supported alphabet (T33 amendment); never shown or logged. The role gets it
    # afterwards with Set-DentalLabDatabasePassword.ps1, which reads it from this file.
    $plain = New-DatabasePassword -Length 40
    try {
        $connection = New-ConnectionString -Server 'localhost' -Port '5432' -Database 'dentallab' -Username 'dentallab' -Password $plain
        Assert-ConnectionStringPolicy -ConnectionString $connection
        $content = [ordered]@{
            ConnectionStrings = [ordered]@{ DentalLab = $connection }
            Cors              = [ordered]@{ AllowedOrigins = @($webOrigin) }
            AllowedHosts      = $ApiHostName
        } | ConvertTo-Json -Depth 4
        Write-Utf8File -Path $secretsFile -Content $content
    }
    finally {
        $plain = $null; $connection = $null; $content = $null
    }
    Write-Host "    $secretsFile created with a generated 40-character database password (not shown), CORS origin $webOrigin and AllowedHosts $ApiHostName."
    Write-Host '    Next: apply the password to the PostgreSQL role with Set-DentalLabDatabasePassword.ps1 (docs/runbooks/t33-installation.md).' -ForegroundColor Yellow
}

function Get-FirewallRuleInventory {
    # Enabled inbound allow rules with their TCP/UDP local ports, for Select-ConflictingFirewallRules.
    $rules = @(Get-NetFirewallRule -Enabled True -Direction Inbound -Action Allow -ErrorAction SilentlyContinue)
    $filters = @{}
    foreach ($filter in @(Get-NetFirewallPortFilter -ErrorAction SilentlyContinue)) { $filters[$filter.InstanceID] = $filter }
    foreach ($rule in $rules) {
        $filter = $filters[$rule.Name]
        [pscustomobject]@{
            Name         = $rule.Name
            DisplayName  = $rule.DisplayName
            Enabled      = [string]$rule.Enabled
            Direction    = [string]$rule.Direction
            Action       = [string]$rule.Action
            Protocol     = $(if ($filter) { [string]$filter.Protocol } else { 'Any' })
            LocalPorts   = $(if ($filter) { @($filter.LocalPort) } else { @() })
            DisplayGroup = [string]$rule.DisplayGroup
        }
    }
}

$steps = @(
    @{ Name = 'Enable the IIS features'; Action = {
        $missing = @($IisFeatures | Where-Object { (Get-WindowsOptionalFeature -Online -FeatureName $_).State -ne 'Enabled' })
        if ($missing.Count -eq 0) { Write-Host '    All required IIS features are enabled.'; return }
        $result = Enable-WindowsOptionalFeature -Online -FeatureName $missing -All -NoRestart
        Write-Host ('    Enabled: ' + ($missing -join ', '))
        if ($result.RestartNeeded) { throw 'Windows needs a restart to finish enabling IIS. Restart, then run this script again.' }
    } },
    @{ Name = 'Check the prerequisites this script does not install'; Action = {
        $problems = @()
        if (-not (Test-Path (Join-Path $env:ProgramFiles 'IIS\Asp.Net Core Module\V2\aspnetcorev2.dll'))) { $problems += 'ASP.NET Core .NET 9 Hosting Bundle (install or repair it after IIS)' }
        if (-not (Test-Path (Join-Path $env:SystemRoot 'System32\inetsrv\rewrite.dll'))) { $problems += 'IIS URL Rewrite Module 2.1' }
        $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + $CertificateThumbprint) -ErrorAction SilentlyContinue
        if ($null -eq $cert -or -not $cert.HasPrivateKey) { $problems += "certificate $CertificateThumbprint with its private key in LocalMachine\My" }
        elseif (-not $cert.Verify()) { $problems += 'a trusted chain for the certificate (root CA in LocalMachine\Root)' }
        if (@(Get-CimInstance Win32_Service -Filter "Name LIKE 'postgresql%'").Count -eq 0) { $problems += 'PostgreSQL 17 Windows service' }
        if ($problems.Count) { throw ('Missing: ' + ($problems -join '; ') + '. See docs/runbooks/t33-installation.md.') }
        Import-Module WebAdministration -ErrorAction Stop
    } },
    @{ Name = 'Create the application and data folders'; Action = {
        foreach ($path in $paths.Values) {
            if (-not (Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Force -Path $path | Out-Null; Write-Host "    created $path" }
        }
    } },
    @{ Name = 'Create or update the app pools'; Action = {
        foreach ($pool in @($ApiPool, $WebPool)) {
            if (-not (Test-Path ("IIS:\AppPools\" + $pool))) { New-WebAppPool -Name $pool | Out-Null; Write-Host "    app pool $pool created" }
            $p = "IIS:\AppPools\" + $pool
            Set-PropertyIfDifferent $p managedRuntimeVersion ''
            Set-PropertyIfDifferent $p processModel.identityType 'ApplicationPoolIdentity'
            Set-PropertyIfDifferent $p enable32BitAppOnWin64 'False'
        }
        $api = "IIS:\AppPools\" + $ApiPool
        Set-PropertyIfDifferent $api processModel.maxProcesses 1
        Set-PropertyIfDifferent $api startMode 'AlwaysRunning'
        Set-PropertyIfDifferent $api processModel.idleTimeout '00:00:00'
        Set-PropertyIfDifferent $api recycling.periodicRestart.time '00:00:00'
        Set-AppPoolEnvironment -Pool $ApiPool -Variables @{ ASPNETCORE_ENVIRONMENT = 'Production'; Storage__DataRoot = $DataRoot }
    } },
    @{ Name = 'Create or update the sites, HTTPS bindings and certificate'; Action = {
        Set-SiteBinding -Site $ApiSite -HostName $ApiHostName -PhysicalPath $paths.Api -Pool $ApiPool
        Set-SiteBinding -Site $WebSite -HostName $WebHostName -PhysicalPath $paths.Web -Pool $WebPool
        Set-PropertyIfDifferent ("IIS:\Sites\" + $ApiSite) applicationDefaults.preloadEnabled 'True'
    } },
    @{ Name = 'Set NTFS permissions (least privilege)'; Action = {
        Set-ProtectedAcl $AppRoot
        Invoke-Icacls @($paths.Api, '/grant:r', "IIS AppPool\$ApiPool`:(OI)(CI)RX")
        Invoke-Icacls @($paths.Web, '/grant:r', "IIS AppPool\$WebPool`:(OI)(CI)R")
        Set-ProtectedAcl $DataRoot
        Invoke-Icacls @($DataRoot, '/grant:r', "IIS AppPool\$ApiPool`:(RX)")
        Invoke-Icacls @($paths.Config, '/grant:r', "IIS AppPool\$ApiPool`:(OI)(CI)RX")
        Invoke-Icacls @($paths.Status, '/grant:r', "IIS AppPool\$ApiPool`:(OI)(CI)RX")
        foreach ($folder in @($paths.Keys, $paths.Files, $paths.Logs)) { Invoke-Icacls @($folder, '/grant:r', "IIS AppPool\$ApiPool`:(OI)(CI)M") }
        Write-Host '    AppRoot and DataRoot: Administrators and SYSTEM only, plus: api RX (DentalLabApi), web R (DentalLabWeb),'
        Write-Host '    config and status RX, keys/files/logs Modify (DentalLabApi). DentalLabWeb has no access to the data root; packages and backups are Administrators only.'
        Write-Host '    The backup account (T34) gets its rights from Register-DentalLabOperations.ps1.'
    } },
    @{ Name = 'Frontend config.json master copy'; Action = { Write-FrontendConfig } },
    @{ Name = 'API secrets file (connection string, CORS origin, AllowedHosts)'; Action = { Write-SecretsFile } },
    @{ Name = 'Firewall: 443 from the LAN only'; Action = {
        $rule = Get-NetFirewallRule -Name $FirewallRuleName -ErrorAction SilentlyContinue
        if (-not $rule) {
            New-NetFirewallRule -Name $FirewallRuleName -DisplayName 'DentalLab HTTPS (LAN only)' -Direction Inbound -Protocol TCP -LocalPort 443 `
                -RemoteAddress $FirewallRemoteAddress -Profile Private, Domain -Action Allow | Out-Null
            Write-Host "    Rule $FirewallRuleName created (443, $FirewallRemoteAddress, Private/Domain)."
        }
        else {
            Set-NetFirewallRule -Name $FirewallRuleName -Enabled True -Direction Inbound -Action Allow -Profile Private, Domain -RemoteAddress $FirewallRemoteAddress
            $rule | Get-NetFirewallPortFilter | Set-NetFirewallPortFilter -Protocol TCP -LocalPort 443
            Write-Host "    Rule $FirewallRuleName checked."
        }
        # Other enabled rules opening 80/443 (for example IIS's "World Wide Web Services" rules, any address) can
        # widen access beyond the LAN. They are never changed silently (T33 amendment): reported, and disabled
        # only when the administrator passes -DisableConflictingFirewallRules after reviewing the list.
        $conflicts = Select-ConflictingFirewallRules -Rules @(Get-FirewallRuleInventory) -ManagedRuleName $FirewallRuleName
        if ($conflicts.Count -eq 0) { Write-Host '    No other enabled inbound rule opens TCP 80/443.'; return }
        foreach ($r in $conflicts) { Write-Host ("    Conflicting rule: {0} ({1}; ports {2})" -f $r.DisplayName, $r.Name, (@($r.LocalPorts) -join ',')) -ForegroundColor Yellow }
        if (-not $DisableConflictingFirewallRules) {
            throw ('{0} enabled inbound rule(s) open TCP 80/443 besides {1} (listed above). Review them, then either disable or restrict them manually, or run this script again with -DisableConflictingFirewallRules to disable exactly these rules.' -f $conflicts.Count, $FirewallRuleName)
        }
        foreach ($r in $conflicts) { Disable-NetFirewallRule -Name $r.Name; Write-Host "    Disabled (approved with -DisableConflictingFirewallRules): $($r.DisplayName)" }
    } },
    @{ Name = 'Optional: hosts entries on this server'; Action = {
        if (-not $HostsFileAddress) { Write-Host '    Skipped (no -HostsFileAddress).'; return }
        $hosts = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
        $content = Get-Content -LiteralPath $hosts
        foreach ($name in @($WebHostName, $ApiHostName)) {
            if (-not ($content | Where-Object { $_ -match ('^\s*\S+\s+' + [regex]::Escape($name) + '(\s|$)') })) {
                Add-Content -LiteralPath $hosts -Value ("{0} {1}" -f $HostsFileAddress, $name)
                Write-Host "    hosts: $HostsFileAddress $name"
            }
            else { Write-Host "    hosts already has an entry for $name (not changed)." }
        }
    } },
    @{ Name = 'Optional: disable TLS 1.0/1.1 (Schannel server)'; Action = {
        if (-not $DisableLegacyTls) { Write-Host '    Skipped (no -DisableLegacyTls); see the preflight report.'; return }
        foreach ($protocol in @('TLS 1.0', 'TLS 1.1')) {
            $key = "HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\$protocol\Server"
            New-Item -Path $key -Force | Out-Null
            New-ItemProperty -Path $key -Name Enabled -Value 0 -PropertyType DWord -Force | Out-Null
            New-ItemProperty -Path $key -Name DisabledByDefault -Value 1 -PropertyType DWord -Force | Out-Null
        }
        Write-Host '    TLS 1.0 and 1.1 disabled for the server side. A restart is needed.' -ForegroundColor Yellow
    } }
)

$result = Invoke-DeploymentPlan -Steps $steps
Write-Host ''
if ($result.Succeeded) {
    Write-Host 'INSTALLATION STEPS COMPLETE.' -ForegroundColor Green
    Write-Host '  Next (docs/runbooks/t33-installation.md): Set-DentalLabDatabasePassword.ps1, Deploy-DentalLabApi.ps1,'
    Write-Host '  bootstrap-admin, Deploy-DentalLabWeb.ps1, client root certificates, backups (Register-DentalLabOperations.ps1, T34),'
    Write-Host '  then the verification checklists.'
}
else {
    Write-Host 'INSTALLATION STOPPED. Nothing was undone automatically.' -ForegroundColor Red
    Write-Host ("  Failed step: {0}" -f $result.FailedStep)
    Write-Host ("  Error:       {0}" -f $result.Error)
    Write-Host ("  Completed:   {0}" -f $(if ($result.Completed.Count) { $result.Completed -join '; ' } else { 'none' }))
}
Write-Host ("  Log: {0}" -f $log)
Stop-Transcript | Out-Null
if (-not $result.Succeeded) { exit 1 }
