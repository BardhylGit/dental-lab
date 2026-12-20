# DentalLab deployment helpers (T33, D030). Windows PowerShell 5.1 compatible, ASCII only.
#
# Shared by Install-DentalLab.ps1, Deploy-DentalLabApi.ps1 and Deploy-DentalLabWeb.ps1. Each release
# package carries its own copy, so the backend and frontend packages stay independent.
#
# Rules implemented here:
# - Stop at the first failing step and report it; nothing is undone automatically (no rollback).
# - robocopy /MIR only into the application directory, after validating both paths; exit code >= 8 fails.
# - Secrets (passwords, connection strings) are never written to the console or a log.

Set-StrictMode -Version 2.0

# ---- Step runner ----------------------------------------------------------------------------------

function Invoke-DeploymentPlan {
    <#
      Runs the steps in order. Each step is @{ Name = '...'; Action = { ... } }. The first step that throws
      stops the plan: later steps never run and nothing is undone. Returns a result object with the
      completed steps, the failed step (if any) and its error message.
    #>
    param(
        [Parameter(Mandatory = $true)] [object[]] $Steps
    )

    $completed = New-Object System.Collections.Generic.List[string]
    $number = 0
    foreach ($step in $Steps) {
        $number++
        $label = '{0}. {1}' -f $number, $step.Name
        Write-Host ''
        Write-Host ('==> ' + $label) -ForegroundColor Cyan
        try {
            & $step.Action
            $completed.Add($label)
            Write-Host ('    OK: ' + $step.Name) -ForegroundColor Green
        }
        catch {
            Write-Host ('    FAILED: ' + $step.Name) -ForegroundColor Red
            Write-Host ('    ' + $_.Exception.Message) -ForegroundColor Red
            return [pscustomobject]@{
                Succeeded  = $false
                Completed  = $completed.ToArray()
                FailedStep = $label
                Error      = $_.Exception.Message
            }
        }
    }

    return [pscustomobject]@{
        Succeeded  = $true
        Completed  = $completed.ToArray()
        FailedStep = $null
        Error      = $null
    }
}

function Assert-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script in an elevated PowerShell (Run as administrator).'
    }
}

# ---- Paths ------------------------------------------------------------------------------------------

function Get-NormalizedPath {
    param([Parameter(Mandatory = $true)] [string] $Path)
    if (-not [System.IO.Path]::IsPathRooted($Path)) {
        throw "Path '$Path' must be absolute."
    }
    $full = [System.IO.Path]::GetFullPath($Path)
    $root = [System.IO.Path]::GetPathRoot($full)
    # A drive root keeps its separator: "D:" alone would mean the current directory of drive D.
    if ($full.TrimEnd('\', '/') -eq $root.TrimEnd('\', '/')) { return $root }
    return $full.TrimEnd('\', '/')
}

function Join-DirectorySeparator {
    param([string] $Path)
    if ($Path.EndsWith('\')) { return $Path }
    return $Path + '\'
}

function Test-IsDriveRoot {
    param([Parameter(Mandatory = $true)] [string] $Path)
    $full = [System.IO.Path]::GetFullPath($Path)
    $root = [System.IO.Path]::GetPathRoot($full)
    return ($full.TrimEnd('\', '/') -eq $root.TrimEnd('\', '/'))
}

function Test-IsSameOrInside {
    # True when $Path is $Directory or lies inside it (case-insensitive, whole path segments).
    param(
        [Parameter(Mandatory = $true)] [string] $Path,
        [Parameter(Mandatory = $true)] [string] $Directory
    )
    $p = Join-DirectorySeparator (Get-NormalizedPath $Path)
    $d = Join-DirectorySeparator (Get-NormalizedPath $Directory)
    return $p.StartsWith($d, [System.StringComparison]::OrdinalIgnoreCase)
}

function Assert-SeparateRoots {
    # The application root and the data root must be absolute, not drive roots, and neither may contain the other.
    param(
        [Parameter(Mandatory = $true)] [string] $AppRoot,
        [Parameter(Mandatory = $true)] [string] $DataRoot
    )
    foreach ($path in @($AppRoot, $DataRoot)) {
        if (Test-IsDriveRoot $path) { throw "'$path' must not be a drive root." }
    }
    if ((Test-IsSameOrInside $AppRoot $DataRoot) -or (Test-IsSameOrInside $DataRoot $AppRoot)) {
        throw "The application root '$AppRoot' and the data root '$DataRoot' must be separate (neither inside the other)."
    }
}

function Assert-MirrorPaths {
    <#
      Validates a robocopy /MIR before it runs (D030): both directories exist, they differ, neither is inside
      the other, the destination isn't a drive root, and the destination neither is, contains nor lies inside
      any protected (persistent data) directory.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $Source,
        [Parameter(Mandatory = $true)] [string] $Destination,
        [string[]] $ProtectedPaths = @()
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) { throw "Mirror source '$Source' does not exist." }
    if (-not (Test-Path -LiteralPath $Destination -PathType Container)) { throw "Mirror destination '$Destination' does not exist." }

    $src = Get-NormalizedPath $Source
    $dst = Get-NormalizedPath $Destination
    if (Test-IsDriveRoot $dst) { throw "Mirror destination '$dst' is a drive root." }
    if ((Test-IsSameOrInside $src $dst) -or (Test-IsSameOrInside $dst $src)) {
        throw "Mirror source '$src' and destination '$dst' must be different and not nested."
    }
    foreach ($protected in $ProtectedPaths) {
        if ([string]::IsNullOrWhiteSpace($protected)) { continue }
        if ((Test-IsSameOrInside $dst $protected) -or (Test-IsSameOrInside $protected $dst)) {
            throw "Mirror destination '$dst' overlaps the persistent data directory '$protected'."
        }
    }
}

function Test-RobocopySucceeded {
    # robocopy exit codes 0-7 report success (with or without copies/extra files); 8 and above are failures.
    param([Parameter(Mandatory = $true)] [int] $ExitCode)
    return ($ExitCode -ge 0 -and $ExitCode -lt 8)
}

function Invoke-Mirror {
    param(
        [Parameter(Mandatory = $true)] [string] $Source,
        [Parameter(Mandatory = $true)] [string] $Destination,
        [string[]] $ProtectedPaths = @()
    )
    Assert-MirrorPaths -Source $Source -Destination $Destination -ProtectedPaths $ProtectedPaths
    $src = Get-NormalizedPath $Source
    $dst = Get-NormalizedPath $Destination

    # /XJ: never follow junctions; /R and /W: short retries for files briefly locked by IIS.
    & robocopy.exe $src $dst /MIR /XJ /R:3 /W:2 /NP /NFL /NDL /NJH | Out-Host
    $code = $LASTEXITCODE
    if (-not (Test-RobocopySucceeded $code)) {
        throw "robocopy failed with exit code $code (8 or higher)."
    }
    Write-Host "    robocopy exit code $code (success)."
}

# ---- Packages ---------------------------------------------------------------------------------------

function Get-RelativePath {
    param([string] $Root, [string] $Path)
    $rootFull = Join-DirectorySeparator (Get-NormalizedPath $Root)
    $full = [System.IO.Path]::GetFullPath($Path)
    return $full.Substring($rootFull.Length).Replace('\', '/')
}

function Get-PackageFileHashes {
    param([Parameter(Mandatory = $true)] [string] $Root)
    $result = @{}
    Get-ChildItem -LiteralPath $Root -Recurse -File | ForEach-Object {
        $relative = Get-RelativePath -Root $Root -Path $_.FullName
        if ($relative -ne 'manifest.json') {
            $result[$relative] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    return $result
}

function New-PackageManifest {
    param(
        [Parameter(Mandatory = $true)] [string] $Root,
        [Parameter(Mandatory = $true)] [string] $Kind,
        [Parameter(Mandatory = $true)] [string] $Version,
        [hashtable] $Extra = @{}
    )
    $hashes = Get-PackageFileHashes -Root $Root
    $files = @()
    foreach ($key in ($hashes.Keys | Sort-Object)) {
        $files += [ordered]@{ path = $key; sha256 = $hashes[$key] }
    }
    $manifest = [ordered]@{
        kind       = $Kind
        version    = $Version
        createdUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    foreach ($key in $Extra.Keys) { $manifest[$key] = $Extra[$key] }
    $manifest['files'] = $files
    Write-Utf8File -Path (Join-Path $Root 'manifest.json') -Content ($manifest | ConvertTo-Json -Depth 6)
}

function Read-PackageManifest {
    param([Parameter(Mandatory = $true)] [string] $Root)
    $path = Join-Path $Root 'manifest.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "The package has no manifest.json." }
    return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json)
}

function Test-PackageManifest {
    <#
      Verifies an extracted package against its manifest: the expected kind, every listed file present with
      its SHA-256, and no unlisted file. Throws on the first difference.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $Root,
        [Parameter(Mandatory = $true)] [string] $ExpectedKind
    )
    $manifest = Read-PackageManifest -Root $Root
    if ($manifest.kind -ne $ExpectedKind) {
        throw "The package is a '$($manifest.kind)' package, expected '$ExpectedKind'."
    }
    $actual = Get-PackageFileHashes -Root $Root
    $listed = @{}
    foreach ($file in $manifest.files) {
        $listed[$file.path] = $true
        if (-not $actual.ContainsKey($file.path)) { throw "Package file missing: $($file.path)" }
        if ($actual[$file.path] -ne $file.sha256) { throw "Package file changed (SHA-256 mismatch): $($file.path)" }
    }
    foreach ($path in $actual.Keys) {
        if (-not $listed.ContainsKey($path)) { throw "Unexpected file in the package: $path" }
    }
    return $manifest
}

function Expand-ReleasePackage {
    # Extracts a package .zip into a new staging directory and returns its path.
    param(
        [Parameter(Mandatory = $true)] [string] $PackagePath,
        [Parameter(Mandatory = $true)] [string] $StagingParent
    )
    if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) { throw "Package '$PackagePath' not found." }
    if ([System.IO.Path]::GetExtension($PackagePath) -ne '.zip') { throw "Package '$PackagePath' must be a .zip file." }
    $name = [System.IO.Path]::GetFileNameWithoutExtension($PackagePath) + '-' + (Get-Date).ToString('yyyyMMdd-HHmmss')
    $staging = Join-Path $StagingParent $name
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    Expand-Archive -LiteralPath $PackagePath -DestinationPath $staging
    return $staging
}

function Save-ReleasePackage {
    # Keeps a copy of the package in the packages directory (current and previous ones are retained, never deleted here).
    param(
        [Parameter(Mandatory = $true)] [string] $PackagePath,
        [Parameter(Mandatory = $true)] [string] $PackagesDirectory
    )
    $target = Join-Path $PackagesDirectory ([System.IO.Path]::GetFileName($PackagePath))
    if ((Get-NormalizedPath $PackagePath) -ne (Get-NormalizedPath $target)) {
        if (Test-Path -LiteralPath $target) {
            $same = (Get-FileHash -LiteralPath $target).Hash -eq (Get-FileHash -LiteralPath $PackagePath).Hash
            if (-not $same) { throw "A different package with the same name already exists: $target" }
        }
        else {
            Copy-Item -LiteralPath $PackagePath -Destination $target
        }
    }
    return $target
}

function Read-DeploymentState {
    param([Parameter(Mandatory = $true)] [string] $PackagesDirectory)
    $path = Join-Path $PackagesDirectory 'current.json'
    if (Test-Path -LiteralPath $path) { return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json) }
    return $null
}

function Write-DeploymentState {
    param(
        [Parameter(Mandatory = $true)] [string] $PackagesDirectory,
        [Parameter(Mandatory = $true)] [string] $Version,
        [Parameter(Mandatory = $true)] [string] $Package,
        $Previous
    )
    $state = [ordered]@{
        version         = $Version
        package         = $Package
        deployedUtc     = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        previousVersion = $(if ($Previous) { $Previous.version } else { $null })
        previousPackage = $(if ($Previous) { $Previous.package } else { $null })
    }
    Write-Utf8File -Path (Join-Path $PackagesDirectory 'current.json') -Content ($state | ConvertTo-Json)
}

function Write-Utf8File {
    # UTF-8 without BOM on Windows PowerShell 5.1.
    param([Parameter(Mandatory = $true)] [string] $Path, [Parameter(Mandatory = $true)] [string] $Content)
    [System.IO.File]::WriteAllText($Path, $Content, (New-Object System.Text.UTF8Encoding($false)))
}

# ---- Configuration ----------------------------------------------------------------------------------

function ConvertFrom-ConnectionString {
    # Parses an Npgsql connection string with the standard .NET rules (quoted values allowed).
    param([Parameter(Mandatory = $true)] [string] $ConnectionString)
    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    # Explicit accessor: PowerShell treats "$builder.ConnectionString = ..." on a dictionary as a key named ConnectionString.
    $builder.set_ConnectionString($ConnectionString)
    $get = {
        param([string[]] $names)
        foreach ($n in $names) { if ($builder.ContainsKey($n)) { return [string]$builder[$n] } }
        return $null
    }
    $result = [pscustomobject]@{
        Host     = & $get @('Host', 'Server')
        Port     = & $get @('Port')
        Database = & $get @('Database', 'Initial Catalog')
        Username = & $get @('Username', 'User ID', 'User Id', 'UserId', 'User Name', 'User')
        Password = & $get @('Password', 'Pwd')
    }
    if (-not $result.Port) { $result.Port = '5432' }
    foreach ($required in @('Host', 'Database', 'Username', 'Password')) {
        if ([string]::IsNullOrWhiteSpace($result.$required)) { throw "The connection string has no $required." }
    }
    return $result
}

function New-ConnectionString {
    param(
        [Parameter(Mandatory = $true)] [string] $Server,
        [Parameter(Mandatory = $true)] [string] $Port,
        [Parameter(Mandatory = $true)] [string] $Database,
        [Parameter(Mandatory = $true)] [string] $Username,
        [Parameter(Mandatory = $true)] [string] $Password
    )
    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder['Host'] = $Server
    $builder['Port'] = $Port
    $builder['Database'] = $Database
    $builder['Username'] = $Username
    $builder['Password'] = $Password
    $result = $builder.get_ConnectionString()
    Assert-NativeArgumentSafe -ConnectionString $result
    return $result
}

function Assert-NativeArgumentSafe {
    <#
      Windows PowerShell 5.1 can't pass a double quote inside an argument to a native program (the migration
      bundle's --connection). The .NET connection-string builder quotes a value that contains a space or one of
      = ; ' ", so such passwords are refused here (before anything runs) instead of failing in the bundle.
    #>
    param([Parameter(Mandatory = $true)] [string] $ConnectionString)
    if ($ConnectionString.Contains('"')) {
        throw 'The connection string contains quoted values: the database password must not contain spaces or the characters = ; '' ".'
    }
}

# ---- Database password policy (T33 amendment, approved 2026-12-20) ----------------------------------
#
# Windows PowerShell 5.1 can't pass quotes inside a native argument, so the dentallab password must never
# need quoting in a connection string (no space, = ; ' "). For the MVP the password is generated at random
# from a supported alphabet and is at least 32 characters long. ':' and '\' are excluded too, so the value
# can be written to pgpass.conf without escaping.

$script:PasswordAlphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.~!@#*+'
$script:PasswordPattern = '^[A-Za-z0-9_.~!@#*+-]{32,128}$'

function New-DatabasePassword {
    # Cryptographically random password from the supported alphabet (rejection sampling: no modulo bias).
    param([ValidateRange(32, 128)] [int] $Length = 40)
    $alphabet = $script:PasswordAlphabet
    $limit = 256 - (256 % $alphabet.Length)
    $rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
    try {
        $builder = New-Object System.Text.StringBuilder
        $buffer = New-Object byte[] 64
        while ($builder.Length -lt $Length) {
            $rng.GetBytes($buffer)
            foreach ($b in $buffer) {
                if ($b -lt $limit -and $builder.Length -lt $Length) { [void]$builder.Append($alphabet[$b % $alphabet.Length]) }
            }
        }
        return $builder.ToString()
    }
    finally { $rng.Dispose() }
}

function Test-DatabasePasswordPolicy {
    # True when the password has 32-128 characters, all from the supported alphabet. Never prints the value.
    param([AllowEmptyString()] [string] $Password)
    if ($null -eq $Password) { return $false }
    return [regex]::IsMatch($Password, $script:PasswordPattern)
}

function Assert-ConnectionStringPolicy {
    # Parses the connection string and enforces the password policy and the native-argument rule.
    param([Parameter(Mandatory = $true)] [string] $ConnectionString)
    $parsed = ConvertFrom-ConnectionString -ConnectionString $ConnectionString
    Assert-NativeArgumentSafe -ConnectionString $ConnectionString
    if (-not (Test-DatabasePasswordPolicy -Password $parsed.Password)) {
        throw 'The database password does not meet the policy: at least 32 characters from A-Z a-z 0-9 - _ . ~ ! @ # * + (generate one with New-DatabasePassword; see docs/runbooks/t33-installation.md).'
    }
}

function ConvertTo-PgPassLine {
    # One pgpass.conf line (host:port:database:username:password); ':' and '\' are escaped as libpq requires.
    param(
        [Parameter(Mandatory = $true)] [string] $Server,
        [Parameter(Mandatory = $true)] [string] $Port,
        [Parameter(Mandatory = $true)] [string] $Database,
        [Parameter(Mandatory = $true)] [string] $Username,
        [Parameter(Mandatory = $true)] [string] $Password
    )
    $escape = { param([string] $v) $v.Replace('\', '\\').Replace(':', '\:') }
    return ((& $escape $Server), (& $escape $Port), (& $escape $Database), (& $escape $Username), (& $escape $Password)) -join ':'
}

function Get-ScramSha256Verifier {
    <#
      The SCRAM-SHA-256 verifier PostgreSQL stores for a password (RFC 7677; what psql's \password sends):
      SCRAM-SHA-256$<iterations>:<salt>$<StoredKey>:<ServerKey>. Setting the role password with the verifier
      means the plain password never reaches the server, its logs or a command line. ASCII passwords only
      (the policy guarantees it), so SASLprep is the identity.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $Password,
        [int] $Iterations = 4096,
        [byte[]] $Salt
    )
    if ([string]::IsNullOrEmpty($Password) -or $Password -match '[^\x21-\x7E]') { throw 'Only non-empty printable ASCII passwords are supported.' }
    if (-not $Salt) {
        $Salt = New-Object byte[] 16
        $rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
        try { $rng.GetBytes($Salt) } finally { $rng.Dispose() }
    }
    $passwordBytes = [System.Text.Encoding]::UTF8.GetBytes($Password)
    $kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($passwordBytes, $Salt, $Iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    try { $salted = $kdf.GetBytes(32) } finally { $kdf.Dispose() }
    $hmac = New-Object System.Security.Cryptography.HMACSHA256 -ArgumentList (, $salted)
    try {
        $clientKey = $hmac.ComputeHash([System.Text.Encoding]::ASCII.GetBytes('Client Key'))
        $serverKey = $hmac.ComputeHash([System.Text.Encoding]::ASCII.GetBytes('Server Key'))
    }
    finally { $hmac.Dispose() }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $storedKey = $sha.ComputeHash($clientKey) } finally { $sha.Dispose() }
    return ('SCRAM-SHA-256${0}:{1}${2}:{3}' -f $Iterations, [Convert]::ToBase64String($Salt), [Convert]::ToBase64String($storedKey), [Convert]::ToBase64String($serverKey))
}

function Read-SecretsSettings {
    # The non-secret settings of the external secrets file that the scripts validate (values of secrets aren't returned).
    param([Parameter(Mandatory = $true)] [string] $DataRoot)
    $path = Join-Path $DataRoot 'config\appsettings.Secrets.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Secrets file not found: $path" }
    $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $allowedHosts = $null
    if ($json.PSObject.Properties['AllowedHosts']) { $allowedHosts = [string]$json.AllowedHosts }
    $origins = @()
    if ($json.PSObject.Properties['Cors'] -and $json.Cors.PSObject.Properties['AllowedOrigins']) { $origins = @($json.Cors.AllowedOrigins) }
    return [pscustomobject]@{ AllowedHosts = $allowedHosts; CorsOrigins = $origins }
}

function Assert-AllowedHosts {
    # Production host filtering (T33 amendment): AllowedHosts must be exactly the API host name, never '*'.
    param([AllowEmptyString()] [string] $AllowedHosts, [Parameter(Mandatory = $true)] [string] $ApiHostName)
    if ([string]::IsNullOrWhiteSpace($AllowedHosts)) { throw "The secrets file has no AllowedHosts; it must be '$ApiHostName'." }
    if ($AllowedHosts.Trim().ToLowerInvariant() -ne $ApiHostName.Trim().ToLowerInvariant()) {
        throw "AllowedHosts in the secrets file is '$AllowedHosts'; it must be exactly the API host name '$ApiHostName'."
    }
}

# ---- Firewall (T33 amendment: conflicting rules need explicit approval) -----------------------------

function Select-ConflictingFirewallRules {
    <#
      From rule descriptions (Name, DisplayName, Enabled, Direction, Action, Protocol, LocalPorts, DisplayGroup),
      returns the enabled inbound allow rules other than DentalLab's own that open TCP 80 or 443 (or belong to
      IIS's "World Wide Web Services" group). They can widen access beyond the LAN-only rule, so the installer
      reports them and changes them only with the administrator's explicit approval.
    #>
    param([object[]] $Rules = @(), [Parameter(Mandatory = $true)] [string] $ManagedRuleName)
    $result = @()
    foreach ($rule in $Rules) {
        if ($rule.Name -eq $ManagedRuleName) { continue }
        if ([string]$rule.Enabled -ne 'True' -or [string]$rule.Direction -ne 'Inbound' -or [string]$rule.Action -ne 'Allow') { continue }
        $ports = @($rule.LocalPorts | ForEach-Object { [string]$_ })
        $tcp = ([string]$rule.Protocol -in @('TCP', '6', 'Any'))
        $web = $tcp -and (($ports -contains '443') -or ($ports -contains '80'))
        $group = ([string]$rule.DisplayGroup) -like 'World Wide Web Services*'
        if ($web -or $group) { $result += $rule }
    }
    return , $result
}

function Read-SecretsConnectionString {
    # The API's connection string from {DataRoot}\config\appsettings.Secrets.json (D028). Never printed.
    param([Parameter(Mandatory = $true)] [string] $DataRoot)
    $path = Join-Path $DataRoot 'config\appsettings.Secrets.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Secrets file not found: $path" }
    $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $connectionStrings = $json.PSObject.Properties['ConnectionStrings']
    if ($null -eq $connectionStrings -or $null -eq $connectionStrings.Value.PSObject.Properties['DentalLab'] -or
        [string]::IsNullOrWhiteSpace($connectionStrings.Value.DentalLab)) {
        throw "The secrets file has no ConnectionStrings:DentalLab."
    }
    return [string]$connectionStrings.Value.DentalLab
}

function Get-HttpsOrigin {
    <#
      Validates an HTTPS URL like the frontend does (runtimeConfig.ts): absolute https, no credentials, no
      query or fragment, a host name rather than an IP address. Returns scheme://host[:port] in lower case.
    #>
    param([Parameter(Mandatory = $true)] [string] $Url)
    $text = $Url.Trim()
    $uri = $null
    if (-not [System.Uri]::TryCreate($text, [System.UriKind]::Absolute, [ref]$uri)) { throw "'$Url' is not an absolute URL." }
    if ($uri.Scheme -ne 'https') { throw "'$Url' must use https." }
    if ($uri.UserInfo) { throw "'$Url' must not contain credentials." }
    if ($text.Contains('?') -or $text.Contains('#')) { throw "'$Url' must not contain a query string or fragment." }
    if ($uri.HostNameType -ne [System.UriHostNameType]::Dns) { throw "'$Url' must use a host name, not an IP address (same-site cookies, ADR 0001)." }
    $origin = 'https://' + $uri.Host.ToLowerInvariant()
    if (-not $uri.IsDefaultPort) { $origin += ':' + $uri.Port }
    return $origin
}

function Test-SameSite {
    # Both host names must be subdomains of one private domain (same registrable suffix of the last two labels).
    param([Parameter(Mandatory = $true)] [string] $HostA, [Parameter(Mandatory = $true)] [string] $HostB)
    $site = {
        param([string] $h)
        $labels = $h.ToLowerInvariant().Split('.')
        if ($labels.Count -lt 2) { return $null }
        return ($labels[($labels.Count - 2)..($labels.Count - 1)] -join '.')
    }
    $a = & $site $HostA
    $b = & $site $HostB
    return ($null -ne $a -and $a -eq $b)
}

function Read-FrontendConfig {
    # Reads and validates the frontend runtime configuration; returns the API origin.
    param([Parameter(Mandatory = $true)] [string] $Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Frontend config.json not found: $Path" }
    try { $json = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
    catch { throw "Frontend config.json is not valid JSON: $Path" }
    $property = $json.PSObject.Properties['apiBaseUrl']
    if ($null -eq $property -or [string]::IsNullOrWhiteSpace([string]$property.Value)) {
        throw 'Frontend config.json must contain a non-empty "apiBaseUrl".'
    }
    return (Get-HttpsOrigin -Url ([string]$property.Value))
}

function Set-CspConnectSource {
    <#
      Sets the API origin in the frontend web.config Content-Security-Policy (connect-src 'self' <origin>;),
      so the policy always matches config.json. Exactly one such directive must exist.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $WebConfigPath,
        [Parameter(Mandatory = $true)] [string] $ApiOrigin
    )
    if ($ApiOrigin -notmatch '^https://[a-z0-9.-]+(:\d+)?$') { throw "Invalid API origin '$ApiOrigin'." }
    $content = [System.IO.File]::ReadAllText($WebConfigPath)
    $pattern = "connect-src 'self' https://[a-z0-9.-]+(:\d+)?;"
    $found = [regex]::Matches($content, $pattern)
    if ($found.Count -ne 1) {
        throw ('web.config must contain exactly one "connect-src ''self'' https://...;" directive (found {0}).' -f $found.Count)
    }
    $updated = [regex]::Replace($content, $pattern, ("connect-src 'self' " + $ApiOrigin + ';'))
    Write-Utf8File -Path $WebConfigPath -Content $updated
}

# ---- Database ---------------------------------------------------------------------------------------

function Resolve-PostgresTool {
    param([Parameter(Mandatory = $true)] [string] $PostgresBin, [Parameter(Mandatory = $true)] [string] $Name)
    $path = Join-Path $PostgresBin ($Name + '.exe')
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "$Name.exe not found in '$PostgresBin' (set -PostgresBin to the PostgreSQL bin directory)." }
    return $path
}

function ConvertTo-CommandLineArgument {
    # Quotes one argument for CommandLineToArgvW / the MSVC runtime (backslashes before quotes doubled).
    param([AllowEmptyString()] [string] $Value)
    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') { return $Value }
    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append('"')
    $backslashes = 0
    foreach ($c in $Value.ToCharArray()) {
        if ($c -eq '\') { $backslashes++; continue }
        if ($c -eq '"') { [void]$builder.Append('\' * ($backslashes * 2 + 1)); [void]$builder.Append('"'); $backslashes = 0; continue }
        if ($backslashes) { [void]$builder.Append('\' * $backslashes); $backslashes = 0 }
        [void]$builder.Append($c)
    }
    [void]$builder.Append('\' * ($backslashes * 2))
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Invoke-NativeProcess {
    <#
      Runs a program without a shell and returns @{ ExitCode; StdOut; StdErr }. Arguments are quoted correctly
      (no Windows PowerShell 5.1 quote loss). -Environment adds variables to the child process only (secrets
      such as PGPASSWORD never touch this session's environment); -Remove deletes inherited ones.
      -StandardInput is written to the child's stdin. Nothing is printed here.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $FilePath,
        [string[]] $Arguments = @(),
        [string] $WorkingDirectory,
        [hashtable] $Environment = @{},
        [string[]] $Remove = @(),
        [string] $StandardInput
    )
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $FilePath
    $info.Arguments = (($Arguments | ForEach-Object { ConvertTo-CommandLineArgument $_ }) -join ' ')
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardInput = ($null -ne $StandardInput -and $StandardInput.Length -gt 0)
    $info.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $info.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    if ($WorkingDirectory) { $info.WorkingDirectory = $WorkingDirectory }
    foreach ($name in $Remove) { if ($info.EnvironmentVariables.ContainsKey($name)) { $info.EnvironmentVariables.Remove($name) } }
    foreach ($name in $Environment.Keys) { $info.EnvironmentVariables[$name] = [string]$Environment[$name] }
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if ($info.RedirectStandardInput) {
            $process.StandardInput.Write($StandardInput)
            $process.StandardInput.Close()
        }
        $process.WaitForExit()
        return [pscustomobject]@{ ExitCode = $process.ExitCode; StdOut = $stdout.Result; StdErr = $stderr.Result }
    }
    finally { $process.Dispose() }
}

function Invoke-PreDeployDump {
    <#
      pg_dump (custom format) of the application database as the application user, then the preliminary
      check pg_restore --list (D030). Returns the dump path. The password goes to pg_dump through PGPASSWORD
      for this process only and is removed afterwards; it is never printed.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $ConnectionString,
        [Parameter(Mandatory = $true)] [string] $PostgresBin,
        [Parameter(Mandatory = $true)] [string] $OutputDirectory,
        [Parameter(Mandatory = $true)] [string] $Label
    )
    $pgDump = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_dump'
    $pgRestore = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_restore'
    $cs = ConvertFrom-ConnectionString -ConnectionString $ConnectionString
    if (-not (Test-Path -LiteralPath $OutputDirectory)) { New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null }
    $safeLabel = ($Label -replace '[^A-Za-z0-9._-]', '_')
    $file = Join-Path $OutputDirectory ('dentallab-' + (Get-Date).ToString('yyyyMMdd-HHmmss') + '-before-' + $safeLabel + '.dump')
    if (Test-Path -LiteralPath $file) { throw "Dump file already exists: $file" }

    $previous = $env:PGPASSWORD
    try {
        $env:PGPASSWORD = $cs.Password
        & $pgDump --host $cs.Host --port $cs.Port --username $cs.Username --dbname $cs.Database --no-password --format=custom --file $file
        if ($LASTEXITCODE -ne 0) { throw "pg_dump failed with exit code $LASTEXITCODE." }
    }
    finally {
        $env:PGPASSWORD = $previous
    }

    if (-not (Test-Path -LiteralPath $file) -or (Get-Item -LiteralPath $file).Length -eq 0) { throw "pg_dump produced no data: $file" }
    $list = & $pgRestore --list $file
    if ($LASTEXITCODE -ne 0) { throw "pg_restore --list failed with exit code $LASTEXITCODE for $file." }
    $entries = @($list | Where-Object { $_ -and -not $_.StartsWith(';') }).Count
    if ($entries -eq 0) { throw "pg_restore --list shows no entries in $file." }
    Write-Host ("    Pre-deployment dump: {0} ({1:N0} bytes, {2} entries; preliminary check only, restore tests are T34)." -f $file, (Get-Item -LiteralPath $file).Length, $entries)
    return $file
}

function Invoke-MigrationBundle {
    # Runs the EF Core migration bundle with an explicit connection (D030). The connection string is never printed.
    param(
        [Parameter(Mandatory = $true)] [string] $BundlePath,
        [Parameter(Mandatory = $true)] [string] $ConnectionString
    )
    if (-not (Test-Path -LiteralPath $BundlePath -PathType Leaf)) { throw "Migration bundle not found: $BundlePath" }
    Assert-NativeArgumentSafe -ConnectionString $ConnectionString
    $previous = $env:ASPNETCORE_ENVIRONMENT
    try {
        # Production: the bundle's design-time factory then never reads a user-secrets store of the running account.
        $env:ASPNETCORE_ENVIRONMENT = 'Production'
        & $BundlePath --connection $ConnectionString
        if ($LASTEXITCODE -ne 0) { throw "The migration bundle failed with exit code $LASTEXITCODE." }
    }
    finally {
        $env:ASPNETCORE_ENVIRONMENT = $previous
    }
}

# ---- HTTP checks ------------------------------------------------------------------------------------

function Invoke-HttpCheck {
    # GET with retries; returns the response of the first attempt with the expected status, or throws.
    param(
        [Parameter(Mandatory = $true)] [string] $Url,
        [int] $ExpectedStatus = 200,
        [int] $Attempts = 10,
        [int] $DelaySeconds = 3
    )
    $last = $null
    for ($i = 1; $i -le $Attempts; $i++) {
        try {
            $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -MaximumRedirection 0 -TimeoutSec 30
            if ([int]$response.StatusCode -eq $ExpectedStatus) { return $response }
            $last = "status $($response.StatusCode)"
        }
        catch {
            $status = $null
            if ($_.Exception.PSObject.Properties['Response'] -and $_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
            if ($status -eq $ExpectedStatus) { return $_.Exception.Response }
            $last = $(if ($status) { "status $status" } else { $_.Exception.Message })
        }
        if ($i -lt $Attempts) { Start-Sleep -Seconds $DelaySeconds }
    }
    throw "GET $Url did not return $ExpectedStatus after $Attempts attempts (last: $last)."
}

# ---- IIS (WebAdministration) ------------------------------------------------------------------------

function Stop-AppPoolAndWait {
    param([Parameter(Mandatory = $true)] [string] $Name, [int] $TimeoutSeconds = 60)
    Import-Module WebAdministration -ErrorAction Stop
    if ((Get-WebAppPoolState -Name $Name).Value -ne 'Stopped') { Stop-WebAppPool -Name $Name }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $state = (Get-WebAppPoolState -Name $Name).Value
        $workers = @(Get-WorkerProcesses -AppPool $Name)
        if ($state -eq 'Stopped' -and $workers.Count -eq 0) {
            Write-Host "    App pool '$Name' stopped; no worker process left (no more writes)."
            return
        }
        Start-Sleep -Seconds 1
    }
    throw "App pool '$Name' did not stop within $TimeoutSeconds seconds (a worker process may still be running)."
}

function Start-AppPoolAndWait {
    param([Parameter(Mandatory = $true)] [string] $Name, [int] $TimeoutSeconds = 30)
    Import-Module WebAdministration -ErrorAction Stop
    if ((Get-WebAppPoolState -Name $Name).Value -ne 'Started') { Start-WebAppPool -Name $Name }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ((Get-WebAppPoolState -Name $Name).Value -eq 'Started') { return }
        Start-Sleep -Seconds 1
    }
    throw "App pool '$Name' did not start within $TimeoutSeconds seconds."
}

function Get-WorkerProcesses {
    # w3wp.exe processes serving the given app pool (identified by "-ap <name>" on the command line).
    param([Parameter(Mandatory = $true)] [string] $AppPool)
    $needle = '-ap "' + $AppPool + '"'
    return @(Get-CimInstance Win32_Process -Filter "Name = 'w3wp.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($needle) })
}

Export-ModuleMember -Function *
