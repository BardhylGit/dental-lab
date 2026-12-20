<#
.SYNOPSIS
  Automated checks of the T33 deployment scripts that need no IIS, no elevation and no database:
  syntax and ASCII of every script, path validation, robocopy mirroring on temporary folders, package
  manifests and zips, configuration parsing, the CSP rewrite, the step runner (stop at the first failure)
  and the order of the deployment steps. Everything is written under <repo>\.tmp\deploy-tests.

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-Deployment.ps1
#>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$deploy = (Resolve-Path (Join-Path $here '..')).Path
$repo = (Resolve-Path (Join-Path $deploy '..\..')).Path
Import-Module (Join-Path $deploy 'DentalLab.Deployment.psm1') -Force

$root = Join-Path $repo ('.tmp\deploy-tests\' + (Get-Date).ToString('yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $root | Out-Null

$script:passed = 0
$script:failed = New-Object System.Collections.Generic.List[string]

function Test-Case {
    param([string] $Name, [scriptblock] $Body)
    try {
        & $Body
        $script:passed++
        Write-Host ('  PASS  ' + $Name) -ForegroundColor Green
    }
    catch {
        $script:failed.Add($Name + ': ' + $_.Exception.Message)
        Write-Host ('  FAIL  ' + $Name + ': ' + $_.Exception.Message) -ForegroundColor Red
    }
}
function Assert-True { param($Condition, [string] $Message) if (-not $Condition) { throw $Message } }
function Assert-Equal { param($Expected, $Actual, [string] $Message) if ($Expected -ne $Actual) { throw "$Message (expected '$Expected', got '$Actual')" } }
function Assert-Throws {
    param([scriptblock] $Body, [string] $Like)
    $threw = $false
    try { & $Body } catch {
        $threw = $true
        if ($Like -and $_.Exception.Message -notlike $Like) { throw "Threw '$($_.Exception.Message)', expected like '$Like'" }
    }
    if (-not $threw) { throw "Expected an exception like '$Like'." }
}
function New-TestDirectory {
    param([string] $Name)
    $path = Join-Path $root $Name
    New-Item -ItemType Directory -Force -Path $path | Out-Null
    return $path
}

# ---- Static checks of the scripts -----------------------------------------------------------------------

Write-Host 'Scripts'
$scripts = @(Get-ChildItem -LiteralPath $deploy -Recurse -File | Where-Object { $_.Extension -in @('.ps1', '.psm1') })
$productionScripts = @($scripts | Where-Object { $_.FullName -notlike '*\tests\*' })
Test-Case 'all deployment scripts exist' {
    foreach ($name in @('DentalLab.Deployment.psm1', 'Install-DentalLab.ps1', 'Deploy-DentalLabApi.ps1', 'Deploy-DentalLabWeb.ps1', 'New-ApiPackage.ps1', 'New-WebPackage.ps1', 'New-DentalLabAdministrator.ps1', 'release-notes-template.md',
            'Set-DentalLabDatabasePassword.ps1', 'DentalLab.Operations.psm1', 'Register-DentalLabOperations.ps1', 'Backup-DentalLab.ps1',
            'Invoke-DentalLabRepositoryMaintenance.ps1', 'Invoke-DentalLabDailyMaintenance.ps1', 'Restore-DentalLabBackup.ps1',
            'Restore-DentalLabDatabase.ps1', 'Test-DentalLabRestore.ps1')) {
        Assert-True (Test-Path (Join-Path $deploy $name)) "$name is missing"
    }
}
foreach ($file in $scripts) {
    Test-Case ("parses without errors: " + $file.Name) {
        $tokens = $null; $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
        Assert-True ($errors.Count -eq 0) (($errors | ForEach-Object { "line $($_.Extent.StartLineNumber): $($_.Message)" }) -join '; ')
    }
    Test-Case ("ASCII only (Windows PowerShell 5.1 reads BOM-less files as ANSI): " + $file.Name) {
        $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
        $bad = @($bytes | Where-Object { $_ -gt 127 }).Count
        Assert-Equal 0 $bad 'non-ASCII bytes'
    }
}
foreach ($file in $productionScripts) {
    Test-Case ("never prints secrets or evaluates strings: " + $file.Name) {
        $lines = Get-Content -LiteralPath $file.FullName
        $leak = @($lines | Where-Object { $_ -match 'Write-(Host|Output|Verbose|Information|Warning).*\$(context\.ConnectionString|ConnectionString|plain|secure|connection|content)\b' })
        Assert-Equal 0 $leak.Count ('suspicious output: ' + ($leak -join ' | '))
        Assert-Equal 0 @($lines | Where-Object { $_ -match 'Invoke-Expression|\biex\b' }).Count 'Invoke-Expression'
    }
}

Test-Case 'API deployment runs the D030 steps in order' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Deploy-DentalLabApi.ps1') -Raw
    $order = @('Check the package', 'Stop the API app pool', 'Pre-deployment database backup', 'Run the migrations',
        'Copy the backend package', 'Start the API app pool', "Check /health/ready", 'Record the deployment')
    $last = -1
    foreach ($name in $order) {
        $index = $text.IndexOf("Name = '" + $name)
        Assert-True ($index -gt $last) "step '$name' missing or out of order"
        $last = $index
    }
}
Test-Case 'frontend deployment has no database step' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Deploy-DentalLabWeb.ps1') -Raw
    foreach ($word in @('pg_dump', 'efbundle', 'Invoke-MigrationBundle', 'Invoke-PreDeployDump', 'ConnectionString')) {
        Assert-True (-not $text.Contains($word)) "mentions $word"
    }
}
$manualRecovery = 'Restore-DentalLabDatabase.ps1'
Test-Case 'no script restores, reverses migrations or rolls back automatically' {
    foreach ($file in @($productionScripts | Where-Object { $_.Name -ne $manualRecovery })) {
        $text = Get-Content -LiteralPath $file.FullName -Raw
        foreach ($word in @('pg_restore --clean', 'pg_restore -c', 'migrations remove', 'database update', 'dropdb', 'DROP DATABASE', "'--clean'")) {
            Assert-True (-not $text.Contains($word)) "$($file.Name) contains '$word'"
        }
    }
}
Test-Case 'the manual database recovery is never invoked by another script' {
    foreach ($file in @($productionScripts | Where-Object { $_.Name -ne $manualRecovery })) {
        $text = Get-Content -LiteralPath $file.FullName -Raw
        # A call: '& <path>Restore-...ps1', '-File <path>Restore-...ps1' or a Start-Process of it (outside comments and messages).
        $calls = @(($text -split "`r?`n") | Where-Object { $_ -notmatch '^\s*(#|Write-Host)' -and $_ -match '(&\s*|-File\s+|Start-Process\s+)\S*Restore-DentalLab(Database|Backup)\.ps1' })
        Assert-Equal 0 $calls.Count "$($file.Name) invokes a restore script: $($calls -join ' | ')"
    }
}
Test-Case 'manual recovery (ADR 0005 amended): validation, verification and confirmation before DROP; recreate; owner restore; checks' {
    $text = Get-Content -LiteralPath (Join-Path $deploy $manualRecovery) -Raw
    $order = @("Refusing a non-local server", "is a superuser", "Ownership mismatch", "session(s) are connected", 'Test-DumpFile -DumpPath $DumpPath',
        '-cne $DatabaseName', "Write-Step '4. Safety copy", 'DROP DATABASE IF EXISTS', 'CREATE DATABASE "$DatabaseName" OWNER "$OwnerName"', 'REVOKE ALL ON DATABASE',
        "'--exit-on-error', '--single-transaction'", 'Compare-DatabaseInventory')
    $last = -1
    foreach ($needle in $order) {
        $index = $text.IndexOf($needle, $last + 1)
        Assert-True ($index -gt $last) "'$needle' missing or out of order"
        $last = $index
    }
    Assert-True (-not $text.Contains("'--clean'") -and -not $text.Contains("'--no-owner'")) 'no --clean or --no-owner'
}
Test-Case 'backup: database first, files second; success only after the snapshot check' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Backup-DentalLab.ps1') -Raw
    $order = @('Enter-OperationsLock', 'Test-ResticRepository', 'Invoke-ConsistentDatabaseDump', "@('backup', '--json'", 'file_backup_incomplete',
        "'/backups/database/dentallab.dump'", "-Outcome 'succeeded'")
    $last = -1
    foreach ($needle in $order) {
        $index = $text.IndexOf($needle, $last + 1)
        Assert-True ($index -gt $last) "'$needle' missing or out of order"
        $last = $index
    }
    Assert-True ($text.Contains("-Outcome 'failed'") -and $text.Contains('EventId 4101') -and $text.Contains('Exit-OperationsLock')) 'failure status, event and lock release'
    Assert-True (-not ($text -match 'Remove-Item|forget|prune')) 'the backup never deletes data or snapshots'
}
Test-Case 'repository maintenance: check before forget --prune, check again after' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Invoke-DentalLabRepositoryMaintenance.ps1') -Raw
    $order = @("@('check', ('--read-data-subset=", 'repository_check_failed', "@('forget', '--tag', 'dentallab'", "'--prune'", "Arguments @('check')")
    $last = -1
    foreach ($needle in $order) {
        $index = $text.IndexOf($needle, $last + 1)
        Assert-True ($index -gt $last) "'$needle' missing or out of order"
        $last = $index
    }
    Assert-True ($text.IndexOf('Enter-OperationsLock') -lt $text.IndexOf('Invoke-RepositoryPass -Settings $settings')) 'lock before the repository pass'
}
Test-Case 'daily maintenance and cleanup run under the operations lock; only Invoke-OrphanFileCleanup deletes stored files' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Invoke-DentalLabDailyMaintenance.ps1') -Raw
    Assert-True ($text.IndexOf('Enter-OperationsLock') -lt $text.IndexOf('Invoke-OrphanFileCleanup')) 'lock before cleanup'
    foreach ($file in @($productionScripts | Where-Object { $_.Name -ne 'DentalLab.Operations.psm1' })) {
        $t = Get-Content -LiteralPath $file.FullName -Raw
        Assert-True (-not ($t -match 'Remove-Item[^\r\n]*\$(paths\.Files|Files)\b')) "$($file.Name) deletes under files"
    }
}
Test-Case 'Register-DentalLabOperations: least privilege, not elevated tasks, no secret output' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Register-DentalLabOperations.ps1') -Raw
    Assert-True ($text.Contains('-RunLevel Limited')) 'tasks not elevated'
    Assert-True (-not ($text -match 'Add-LocalGroupMember|Administrators\s*-Member')) 'account added to a group'
    Assert-True (-not ($text -match 'Write-Host[^\r\n]*\$(state\.Password|first|second|cs\.Password)')) 'password printed'
    Assert-True ($text.Contains('PreflightOnly')) 'preflight'
}

# ---- Paths ------------------------------------------------------------------------------------------------

Write-Host 'Paths'
Test-Case 'relative paths are rejected' { Assert-Throws { Get-NormalizedPath 'relative\path' } '*must be absolute*' }
Test-Case 'drive roots are recognised' {
    Assert-True (Test-IsDriveRoot 'C:\') 'C:\'
    Assert-True (-not (Test-IsDriveRoot 'C:\DentalLab')) 'C:\DentalLab'
}
Test-Case 'same-or-inside compares whole segments, case-insensitive' {
    Assert-True (Test-IsSameOrInside 'C:\DentalLab\api' 'c:\dentallab') 'inside'
    Assert-True (Test-IsSameOrInside 'C:\DentalLab\' 'C:\DentalLab') 'same'
    Assert-True (-not (Test-IsSameOrInside 'C:\DentalLabData' 'C:\DentalLab')) 'prefix is not inside'
}
Test-Case 'application and data roots must be separate' {
    Assert-SeparateRoots -AppRoot 'C:\DentalLab' -DataRoot 'D:\DentalLabData'
    Assert-SeparateRoots -AppRoot 'C:\DentalLab' -DataRoot 'C:\DentalLabData'
    Assert-Throws { Assert-SeparateRoots -AppRoot 'C:\DentalLab' -DataRoot 'C:\DentalLab\data' } '*separate*'
    Assert-Throws { Assert-SeparateRoots -AppRoot 'D:\Data\app' -DataRoot 'D:\Data' } '*separate*'
    Assert-Throws { Assert-SeparateRoots -AppRoot 'C:\' -DataRoot 'D:\DentalLabData' } '*drive root*'
}
Test-Case 'robocopy exit codes: 0-7 succeed, 8 and above fail' {
    foreach ($code in 0..7) { Assert-True (Test-RobocopySucceeded $code) "code $code" }
    foreach ($code in @(8, 9, 16)) { Assert-True (-not (Test-RobocopySucceeded $code)) "code $code" }
}
Test-Case 'mirror validation refuses unsafe paths' {
    $base = New-TestDirectory 'mirror-validation'
    $src = New-TestDirectory 'mirror-validation\src'
    $dst = New-TestDirectory 'mirror-validation\app\api'
    $data = New-TestDirectory 'mirror-validation\data'
    Assert-Throws { Assert-MirrorPaths -Source (Join-Path $base 'missing') -Destination $dst } '*does not exist*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination (Join-Path $base 'missing') } '*does not exist*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination $src } '*not nested*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination (New-TestDirectory 'mirror-validation\src\inner') } '*not nested*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination $data -ProtectedPaths @($data) } '*persistent data*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination (New-TestDirectory 'mirror-validation\data\keys') -ProtectedPaths @($data) } '*persistent data*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination (Join-Path $base 'app') -ProtectedPaths @($dst) } '*persistent data*'
    Assert-Throws { Assert-MirrorPaths -Source $src -Destination ([System.IO.Path]::GetPathRoot($src)) } '*drive root*'
    Assert-MirrorPaths -Source $src -Destination $dst -ProtectedPaths @($data)
}
Test-Case 'mirror replaces the application folder and leaves the data folder untouched' {
    $src = New-TestDirectory 'mirror\package\app'
    $dst = New-TestDirectory 'mirror\root\api'
    $data = New-TestDirectory 'mirror\data\keys'
    Set-Content -LiteralPath (Join-Path $src 'new.dll') -Value 'new'
    New-Item -ItemType Directory -Force -Path (Join-Path $src 'sub') | Out-Null
    Set-Content -LiteralPath (Join-Path $src 'sub\b.txt') -Value 'b'
    Set-Content -LiteralPath (Join-Path $dst 'old.dll') -Value 'old'
    Set-Content -LiteralPath (Join-Path $data 'key.xml') -Value 'key'
    Invoke-Mirror -Source $src -Destination $dst -ProtectedPaths @((Split-Path $data -Parent)) *> $null
    Assert-True (Test-Path (Join-Path $dst 'new.dll')) 'new.dll copied'
    Assert-True (Test-Path (Join-Path $dst 'sub\b.txt')) 'sub\b.txt copied'
    Assert-True (-not (Test-Path (Join-Path $dst 'old.dll'))) 'old.dll removed by /MIR'
    Assert-Equal 'key' ((Get-Content -LiteralPath (Join-Path $data 'key.xml')) -join '') 'data file untouched'
}

# ---- Packages ---------------------------------------------------------------------------------------------

Write-Host 'Packages'
function New-FakePackage {
    param([string] $Name, [string] $Kind)
    $dir = New-TestDirectory $Name
    New-Item -ItemType Directory -Force -Path (Join-Path $dir 'app\sub') | Out-Null
    Set-Content -LiteralPath (Join-Path $dir 'app\a.dll') -Value 'a'
    Set-Content -LiteralPath (Join-Path $dir 'app\sub\b.json') -Value '{}'
    New-PackageManifest -Root $dir -Kind $Kind -Version '1.2.3' -Extra @{ gitCommit = 'abc' }
    return $dir
}
Test-Case 'a manifest lists every file with its SHA-256' {
    $dir = New-FakePackage 'manifest-ok' 'DentalLab.Api'
    $manifest = Test-PackageManifest -Root $dir -ExpectedKind 'DentalLab.Api'
    Assert-Equal '1.2.3' $manifest.version 'version'
    Assert-Equal 'abc' $manifest.gitCommit 'extra field'
    Assert-Equal 2 @($manifest.files).Count 'file count'
    Assert-True (@($manifest.files | Where-Object { $_.path -eq 'app/sub/b.json' }).Count -eq 1) 'relative path with /'
}
Test-Case 'a manifest detects the wrong kind, changed, missing and extra files' {
    $dir = New-FakePackage 'manifest-kind' 'DentalLab.Web'
    Assert-Throws { Test-PackageManifest -Root $dir -ExpectedKind 'DentalLab.Api' } "*'DentalLab.Web' package*"
    $dir = New-FakePackage 'manifest-changed' 'DentalLab.Api'
    Set-Content -LiteralPath (Join-Path $dir 'app\a.dll') -Value 'tampered'
    Assert-Throws { Test-PackageManifest -Root $dir -ExpectedKind 'DentalLab.Api' } '*SHA-256 mismatch*'
    $dir = New-FakePackage 'manifest-missing' 'DentalLab.Api'
    Remove-Item -LiteralPath (Join-Path $dir 'app\sub\b.json')
    Assert-Throws { Test-PackageManifest -Root $dir -ExpectedKind 'DentalLab.Api' } '*missing*'
    $dir = New-FakePackage 'manifest-extra' 'DentalLab.Api'
    Set-Content -LiteralPath (Join-Path $dir 'app\extra.txt') -Value 'x'
    Assert-Throws { Test-PackageManifest -Root $dir -ExpectedKind 'DentalLab.Api' } '*Unexpected file*'
    $dir = New-TestDirectory 'manifest-none'
    Assert-Throws { Test-PackageManifest -Root $dir -ExpectedKind 'DentalLab.Api' } '*no manifest.json*'
}
Test-Case 'a zipped package expands to a verifiable staging folder' {
    $dir = New-FakePackage 'zip-source' 'DentalLab.Api'
    $zip = Join-Path $root 'DentalLab.Api-1.2.3.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($dir, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $staging = Expand-ReleasePackage -PackagePath $zip -StagingParent (New-TestDirectory 'zip-staging')
    [void](Test-PackageManifest -Root $staging -ExpectedKind 'DentalLab.Api')
    Assert-Throws { Expand-ReleasePackage -PackagePath (Join-Path $root 'missing.zip') -StagingParent $root } '*not found*'
}
Test-Case 'packages are kept and never replaced by a different file with the same name' {
    $packages = New-TestDirectory 'packages'
    $source = New-TestDirectory 'packages-source'
    $zip = Join-Path $source 'DentalLab.Web-1.0.0.zip'
    Set-Content -LiteralPath $zip -Value 'one'
    $saved = Save-ReleasePackage -PackagePath $zip -PackagesDirectory $packages
    Assert-True (Test-Path $saved) 'copied'
    [void](Save-ReleasePackage -PackagePath $zip -PackagesDirectory $packages)
    Set-Content -LiteralPath $zip -Value 'two'
    Assert-Throws { Save-ReleasePackage -PackagePath $zip -PackagesDirectory $packages } '*different package*'
}
Test-Case 'the deployment state records the previous version' {
    $packages = New-TestDirectory 'state'
    Assert-True ($null -eq (Read-DeploymentState -PackagesDirectory $packages)) 'empty at first'
    Write-DeploymentState -PackagesDirectory $packages -Version '1.0.0' -Package 'p1.zip' -Previous $null
    $first = Read-DeploymentState -PackagesDirectory $packages
    Write-DeploymentState -PackagesDirectory $packages -Version '1.1.0' -Package 'p2.zip' -Previous $first
    $second = Read-DeploymentState -PackagesDirectory $packages
    Assert-Equal '1.1.0' $second.version 'version'
    Assert-Equal '1.0.0' $second.previousVersion 'previous version'
    Assert-Equal 'p1.zip' $second.previousPackage 'previous package'
}

# ---- Configuration ----------------------------------------------------------------------------------------

Write-Host 'Configuration'
Test-Case 'connection strings are parsed with the standard rules' {
    $cs = ConvertFrom-ConnectionString 'Host=localhost;Database=dentallab;Username=dentallab;Password="a;b=c"'
    Assert-Equal 'localhost' $cs.Host 'host'
    Assert-Equal '5432' $cs.Port 'default port'
    Assert-Equal 'a;b=c' $cs.Password 'quoted password'
    $cs = ConvertFrom-ConnectionString 'Server=127.0.0.1;Port=5433;Database=x;User ID=u;Password=p'
    Assert-Equal '5433' $cs.Port 'port'
    Assert-Equal 'u' $cs.Username 'synonym'
    Assert-Throws { ConvertFrom-ConnectionString 'Host=localhost;Database=x;Username=u' } '*no Password*'
}
Test-Case 'generated connection strings round-trip and refuse values that need quoting (bundle argument)' {
    $password = 'Pw-x_y.z!#%&(){}[]<>|^~@$*+,/:?\'
    $cs = New-ConnectionString -Server 'localhost' -Port '5432' -Database 'dentallab' -Username 'dentallab' -Password $password
    Assert-Equal $password (ConvertFrom-ConnectionString $cs).Password 'round trip'
    foreach ($bad in @('a"b', 'a;b', "a'b", 'a=b', 'a b', ' lead', 'trail ')) {
        Assert-Throws { New-ConnectionString -Server 'localhost' -Port '5432' -Database 'd' -Username 'u' -Password $bad } '*must not contain*'
    }
    $dir = New-TestDirectory 'bundle-quotes'
    $ok = Join-Path $dir 'ok.cmd'
    Set-Content -LiteralPath $ok -Value '@exit /b 0' -Encoding Ascii
    Assert-Throws { Invoke-MigrationBundle -BundlePath $ok -ConnectionString 'Host=x;Password="a;b"' } '*must not contain*'
}
Test-Case 'the secrets file must hold ConnectionStrings:DentalLab' {
    $data = New-TestDirectory 'secrets'
    Assert-Throws { Read-SecretsConnectionString -DataRoot $data } '*not found*'
    New-Item -ItemType Directory -Force -Path (Join-Path $data 'config') | Out-Null
    $file = Join-Path $data 'config\appsettings.Secrets.json'
    Write-Utf8File -Path $file -Content '{ "Cors": { "AllowedOrigins": [ "https://dentallab.lan" ] } }'
    Assert-Throws { Read-SecretsConnectionString -DataRoot $data } '*no ConnectionStrings:DentalLab*'
    Write-Utf8File -Path $file -Content '{ "ConnectionStrings": { "DentalLab": "Host=localhost;Database=d;Username=u;Password=p" } }'
    Assert-Equal 'p' (ConvertFrom-ConnectionString (Read-SecretsConnectionString -DataRoot $data)).Password 'read'
}
Test-Case 'origins: https, host name, no credentials, query or fragment' {
    Assert-Equal 'https://api.dentallab.lan' (Get-HttpsOrigin 'HTTPS://API.DentalLab.lan/') 'normalised'
    Assert-Equal 'https://api.dentallab.lan:8443' (Get-HttpsOrigin 'https://api.dentallab.lan:8443/x') 'port kept, path dropped'
    Assert-Throws { Get-HttpsOrigin 'http://api.dentallab.lan' } '*https*'
    Assert-Throws { Get-HttpsOrigin 'https://192.168.1.10' } '*host name*'
    Assert-Throws { Get-HttpsOrigin 'https://u:p@api.dentallab.lan' } '*credentials*'
    Assert-Throws { Get-HttpsOrigin 'https://api.dentallab.lan/?a=1' } '*query*'
    Assert-Throws { Get-HttpsOrigin 'api.dentallab.lan' } '*absolute*'
}
Test-Case 'same-site host names' {
    Assert-True (Test-SameSite 'dentallab.lan' 'api.dentallab.lan') 'subdomain'
    Assert-True (Test-SameSite 'web.lab.example' 'api.lab.example') 'siblings'
    Assert-True (-not (Test-SameSite 'dentallab.lan' 'api.other.lan')) 'different domain'
    Assert-True (-not (Test-SameSite 'localhost' 'localhost')) 'single label'
}
Test-Case 'frontend config.json is validated' {
    $dir = New-TestDirectory 'frontend-config'
    $file = Join-Path $dir 'config.json'
    Write-Utf8File -Path $file -Content '{"apiBaseUrl":"https://api.dentallab.lan"}'
    Assert-Equal 'https://api.dentallab.lan' (Read-FrontendConfig $file) 'origin'
    Write-Utf8File -Path $file -Content '{"apiBaseUrl":"http://api.dentallab.lan"}'
    Assert-Throws { Read-FrontendConfig $file } '*https*'
    Write-Utf8File -Path $file -Content '{"other":1}'
    Assert-Throws { Read-FrontendConfig $file } '*apiBaseUrl*'
    Write-Utf8File -Path $file -Content '{ not json'
    Assert-Throws { Read-FrontendConfig $file } '*not valid JSON*'
    Assert-Throws { Read-FrontendConfig (Join-Path $dir 'missing.json') } '*not found*'
}
Test-Case 'the CSP connect-src of the real frontend web.config is set to the config.json origin' {
    $dir = New-TestDirectory 'csp'
    $file = Join-Path $dir 'web.config'
    Copy-Item -LiteralPath (Join-Path $repo 'frontend\public\web.config') -Destination $file
    Set-CspConnectSource -WebConfigPath $file -ApiOrigin 'https://api.lab.example:8443'
    $text = [System.IO.File]::ReadAllText($file)
    Assert-True ($text.Contains("connect-src 'self' https://api.lab.example:8443;")) 'new origin'
    Assert-True (-not $text.Contains('https://api.dentallab.lan')) 'old origin removed'
    [xml]$xml = $text
    $csp = $xml.SelectSingleNode("//customHeaders/add[@name='Content-Security-Policy']").GetAttribute('value')
    Assert-True ($csp.Contains("default-src 'self'") -and $csp.Contains("frame-ancestors 'none'")) 'rest of the policy kept'
    Set-CspConnectSource -WebConfigPath $file -ApiOrigin 'https://api.lab.example:8443'
    Assert-Equal 1 ([regex]::Matches([System.IO.File]::ReadAllText($file), "connect-src 'self' https://")).Count 'idempotent'
    Assert-Throws { Set-CspConnectSource -WebConfigPath $file -ApiOrigin 'http://api.lab.example' } '*Invalid API origin*'
    Write-Utf8File -Path $file -Content '<configuration />'
    Assert-Throws { Set-CspConnectSource -WebConfigPath $file -ApiOrigin 'https://api.lab.example' } '*exactly one*'
}

# ---- Step runner and external tools ---------------------------------------------------------------------

Write-Host 'Step runner and tools'
Test-Case 'the plan stops at the first failing step and runs nothing after it' {
    $state = @{ third = $false }
    $result = Invoke-DeploymentPlan -Steps @(
        @{ Name = 'first'; Action = { } },
        @{ Name = 'second'; Action = { throw 'boom' } },
        @{ Name = 'third'; Action = { $state.third = $true } }
    ) 6>$null
    Assert-True (-not $result.Succeeded) 'not succeeded'
    Assert-Equal '2. second' $result.FailedStep 'failed step'
    Assert-Equal 'boom' $result.Error 'error'
    Assert-Equal 1 @($result.Completed).Count 'completed steps'
    Assert-True (-not $state.third) 'third step not run'
}
Test-Case 'a plan without failures reports every step' {
    $result = Invoke-DeploymentPlan -Steps @(@{ Name = 'a'; Action = { } }, @{ Name = 'b'; Action = { } }) 6>$null
    Assert-True $result.Succeeded 'succeeded'
    Assert-Equal 2 @($result.Completed).Count 'completed'
}
Test-Case 'missing PostgreSQL tools are reported before anything runs' {
    $bin = New-TestDirectory 'pgbin-empty'
    Assert-Throws { Resolve-PostgresTool -PostgresBin $bin -Name 'pg_dump' } '*pg_dump.exe not found*'
    Assert-Throws { Invoke-PreDeployDump -ConnectionString 'Host=localhost;Database=d;Username=u;Password=p' -PostgresBin $bin -OutputDirectory $bin -Label 'x' } '*not found*'
}
Test-Case 'a failing migration bundle stops the step and restores the environment' {
    $dir = New-TestDirectory 'bundle'
    $fail = Join-Path $dir 'fail.cmd'
    Set-Content -LiteralPath $fail -Value '@exit /b 3' -Encoding Ascii
    $ok = Join-Path $dir 'ok.cmd'
    Set-Content -LiteralPath $ok -Value '@if "%ASPNETCORE_ENVIRONMENT%"=="Production" (exit /b 0) else (exit /b 5)' -Encoding Ascii
    $before = $env:ASPNETCORE_ENVIRONMENT
    Assert-Throws { Invoke-MigrationBundle -BundlePath $fail -ConnectionString 'Host=x' } '*exit code 3*'
    Assert-Equal $before $env:ASPNETCORE_ENVIRONMENT 'environment restored after a failure'
    Invoke-MigrationBundle -BundlePath $ok -ConnectionString 'Host=x'
    Assert-Equal $before $env:ASPNETCORE_ENVIRONMENT 'environment restored'
    Assert-Throws { Invoke-MigrationBundle -BundlePath (Join-Path $dir 'none.exe') -ConnectionString 'Host=x' } '*not found*'
}
Test-Case 'an HTTP check that never gets the expected status fails' {
    Assert-Throws { Invoke-HttpCheck -Url 'http://127.0.0.1:9/health/ready' -Attempts 2 -DelaySeconds 0 } '*did not return 200 after 2 attempts*'
}

# ---- T33 amendments: passwords, AllowedHosts, firewall, native processes ------------------------------

Write-Host 'T33 amendments'
Test-Case 'generated database passwords meet the policy and differ' {
    $a = New-DatabasePassword
    $b = New-DatabasePassword
    Assert-Equal 40 $a.Length 'default length'
    Assert-True (Test-DatabasePasswordPolicy $a) 'policy'
    Assert-True ($a -cne $b) 'random'
    Assert-True (Test-DatabasePasswordPolicy (New-DatabasePassword -Length 32)) 'minimum length'
    Assert-Throws { New-DatabasePassword -Length 31 } $null
}
Test-Case 'the password policy: 32-128 characters of the supported alphabet only' {
    Assert-True (-not (Test-DatabasePasswordPolicy ('a' * 31))) 'too short'
    Assert-True (Test-DatabasePasswordPolicy ('a' * 32)) '32 ok'
    Assert-True (-not (Test-DatabasePasswordPolicy ('a' * 129))) 'too long'
    foreach ($bad in @(';', '"', "'", ' ', '\', ':', '=', '%', '$', '&', [string][char]0xEB)) {
        Assert-True (-not (Test-DatabasePasswordPolicy (('a' * 32) + $bad))) "accepted '$bad'"
    }
    Assert-True (Test-DatabasePasswordPolicy ('Aa0-_.~!@#*+' * 3)) 'whole alphabet'
    Assert-True (-not (Test-DatabasePasswordPolicy '')) 'empty'
}
Test-Case 'connection strings with a weak password are refused' {
    Assert-Throws { Assert-ConnectionStringPolicy 'Host=localhost;Database=dentallab;Username=dentallab;Password=short' } '*does not meet the policy*'
    Assert-ConnectionStringPolicy ('Host=localhost;Database=dentallab;Username=dentallab;Password=' + (New-DatabasePassword))
}
Test-Case 'pgpass lines escape backslash and colon' {
    Assert-Equal 'localhost:5432:dentallab:dentallab:a\:b\\c' (ConvertTo-PgPassLine 'localhost' '5432' 'dentallab' 'dentallab' 'a:b\c') 'escaped'
}
Test-Case 'SCRAM-SHA-256 verifier matches the RFC 7677 example and refuses non-ASCII' {
    $salt = [Convert]::FromBase64String('W22ZaJ0SNY7soEsUEjb6gQ==')
    $verifier = Get-ScramSha256Verifier -Password 'pencil' -Salt $salt
    Assert-True ($verifier.StartsWith('SCRAM-SHA-256$4096:W22ZaJ0SNY7soEsUEjb6gQ==$WG5d8oPm3OtcPnkdi4Uo7BkeZkBFzpcXkuLmtbsT4qY=:')) 'StoredKey (RFC 7677)'
    # ServerKey: the RFC 7677 server signature of the example exchange must result from it.
    $auth = 'n=user,r=rOprNGfwEbeRWgbNEkqO,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096,c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0'
    $hmac = New-Object System.Security.Cryptography.HMACSHA256 -ArgumentList (, [Convert]::FromBase64String(($verifier -split ':')[-1]))
    Assert-Equal '6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=' ([Convert]::ToBase64String($hmac.ComputeHash([Text.Encoding]::ASCII.GetBytes($auth)))) 'ServerKey (RFC 7677 server signature)'
    Assert-True ((Get-ScramSha256Verifier -Password 'pencil') -ne $verifier) 'random salt by default'
    Assert-Throws { Get-ScramSha256Verifier -Password ('p' + [string][char]0xEB) } '*ASCII*'
}
Test-Case 'AllowedHosts must be exactly the API host name' {
    Assert-AllowedHosts -AllowedHosts 'api.dentallab.lan' -ApiHostName 'api.dentallab.lan'
    Assert-AllowedHosts -AllowedHosts 'API.dentallab.lan' -ApiHostName 'api.dentallab.lan'
    Assert-Throws { Assert-AllowedHosts -AllowedHosts '*' -ApiHostName 'api.dentallab.lan' } '*must be exactly*'
    Assert-Throws { Assert-AllowedHosts -AllowedHosts 'api.dentallab.lan;dentallab.lan' -ApiHostName 'api.dentallab.lan' } '*must be exactly*'
    Assert-Throws { Assert-AllowedHosts -AllowedHosts '' -ApiHostName 'api.dentallab.lan' } '*no AllowedHosts*'
}
Test-Case 'conflicting firewall rules are detected, never the managed rule or disabled/blocking ones' {
    $rule = { param($name, $enabled, $dir, $action, $proto, $ports, $group) [pscustomobject]@{ Name = $name; DisplayName = $name; Enabled = $enabled; Direction = $dir; Action = $action; Protocol = $proto; LocalPorts = $ports; DisplayGroup = $group } }
    $rules = @(
        (& $rule 'DentalLab-HTTPS' 'True' 'Inbound' 'Allow' 'TCP' @('443') ''),
        (& $rule 'IIS-WebServerRole-HTTP-In-TCP' 'True' 'Inbound' 'Allow' 'TCP' @('80') 'World Wide Web Services (HTTP)'),
        (& $rule 'Custom-443' 'True' 'Inbound' 'Allow' 'TCP' @('443', '8443') ''),
        (& $rule 'Disabled-443' 'False' 'Inbound' 'Allow' 'TCP' @('443') ''),
        (& $rule 'Block-443' 'True' 'Inbound' 'Block' 'TCP' @('443') ''),
        (& $rule 'Out-443' 'True' 'Outbound' 'Allow' 'TCP' @('443') ''),
        (& $rule 'Udp-443' 'True' 'Inbound' 'Allow' 'UDP' @('443') ''),
        (& $rule 'Rdp' 'True' 'Inbound' 'Allow' 'TCP' @('3389') ''))
    $found = @(Select-ConflictingFirewallRules -Rules $rules -ManagedRuleName 'DentalLab-HTTPS' | ForEach-Object { $_.Name })
    Assert-Equal 'Custom-443,IIS-WebServerRole-HTTP-In-TCP' (($found | Sort-Object) -join ',') 'conflicts'
    Assert-Equal 0 (Select-ConflictingFirewallRules -Rules @() -ManagedRuleName 'x').Count 'none'
}
Test-Case 'the installer stops on conflicting firewall rules unless explicitly approved' {
    $text = Get-Content -LiteralPath (Join-Path $deploy 'Install-DentalLab.ps1') -Raw
    Assert-True ($text.Contains('DisableConflictingFirewallRules')) 'switch'
    Assert-True ($text -match 'if\s*\(\s*-not\s+\$DisableConflictingFirewallRules\s*\)\s*\{[^}]*throw') 'throws without the switch'
}
Test-Case 'command-line arguments are quoted for CommandLineToArgvW' {
    Assert-Equal 'abc' (ConvertTo-CommandLineArgument 'abc') 'plain'
    Assert-Equal '""' (ConvertTo-CommandLineArgument '') 'empty'
    Assert-Equal '"a b"' (ConvertTo-CommandLineArgument 'a b') 'space'
    Assert-Equal '"a\"b"' (ConvertTo-CommandLineArgument 'a"b') 'quote'
    Assert-Equal '"C:\x y\\"' (ConvertTo-CommandLineArgument 'C:\x y\') 'trailing backslash'
    Assert-Equal 'C:\x\y' (ConvertTo-CommandLineArgument 'C:\x\y') 'backslashes alone'
}
Test-Case 'native processes get secrets only in their own environment; inherited variables can be removed' {
    $env:DENTALLAB_T34_INHERITED = 'inherited'
    try {
        $r = Invoke-NativeProcess -FilePath "$env:SystemRoot\System32\cmd.exe" -Arguments @('/d', '/c', 'echo [%DENTALLAB_T34_SECRET%][%DENTALLAB_T34_INHERITED%]') -Environment @{ DENTALLAB_T34_SECRET = 'child-only' } -Remove @('DENTALLAB_T34_INHERITED')
        Assert-Equal 0 $r.ExitCode 'exit code'
        Assert-Equal '[child-only][%DENTALLAB_T34_INHERITED%]' $r.StdOut.Trim() 'child environment'
        Assert-True ($null -eq $env:DENTALLAB_T34_SECRET) 'the secret never reaches this session'
        $r = Invoke-NativeProcess -FilePath "$env:SystemRoot\System32\findstr.exe" -Arguments @('x') -StandardInput "axb`r`nyyy`r`n"
        Assert-Equal 'axb' $r.StdOut.Trim() 'standard input'
    }
    finally { Remove-Item Env:\DENTALLAB_T34_INHERITED -ErrorAction SilentlyContinue }
}

# ---- T34 operations module ----------------------------------------------------------------------------

Write-Host 'T34 operations'
Import-Module (Join-Path $deploy 'DentalLab.Operations.psm1') -Force
$opsRoot = New-TestDirectory 'ops'
function New-TestSettings {
    param([string] $DataRoot, [hashtable] $Override = @{})
    $paths = Get-OperationsPaths -DataRoot $DataRoot
    New-Item -ItemType Directory -Force -Path $paths.Ops | Out-Null
    $json = (New-OperationsSettingsContent -DataRoot $DataRoot -ResticPath 'C:\tools\restic.exe' -Repository (Join-Path $opsRoot 'repo') `
        -PasswordFile (Join-Path $paths.Ops 'restic.pwd') -PostgresBin 'C:\pg\bin' -PgPassFile (Join-Path $paths.Ops 'pgpass.conf')) | ConvertFrom-Json
    foreach ($k in $Override.Keys) { $json.$k = $Override[$k] }
    Write-Utf8File -Path $paths.Settings -Content ($json | ConvertTo-Json -Depth 5)
}
Test-Case 'operations settings: defaults validate' {
    $dr = Join-Path $opsRoot 'settings-ok'
    New-TestSettings -DataRoot $dr
    $s = Read-OperationsSettings -DataRoot $dr
    Assert-Equal 7 $s.KeepDaily 'daily'; Assert-Equal 4 $s.KeepWeekly 'weekly'; Assert-Equal 12 $s.KeepMonthly 'monthly'
    Assert-Equal 'Report' $s.OrphanCleanupMode 'orphan mode default'
    Assert-Equal 7 $s.OrphanGracePeriodDays 'grace default'
    Assert-Equal 'localhost' $s.DatabaseHost 'host'
}
Test-Case 'operations settings: missing, non-local database, repository inside the data root, bad values are refused' {
    Assert-Throws { Read-OperationsSettings -DataRoot (Join-Path $opsRoot 'none') } '*not found*'
    $dr = Join-Path $opsRoot 'settings-bad'
    $cases = @(
        @{ database = [pscustomobject]@{ host = '192.168.1.5'; port = 5432; name = 'dentallab'; user = 'dentallab' } },
        @{ repository = (Join-Path $dr 'repo') },
        @{ repository = 'relative\repo' },
        @{ orphanCleanup = [pscustomobject]@{ mode = 'Delete'; gracePeriodDays = 0 } },
        @{ orphanCleanup = [pscustomobject]@{ mode = 'Purge'; gracePeriodDays = 7 } },
        @{ retention = [pscustomobject]@{ daily = 0; weekly = 4; monthly = 12 } },
        @{ logRetentionDays = 5 },
        @{ checkReadDataSubset = 'all' })
    foreach ($case in $cases) {
        New-TestSettings -DataRoot $dr -Override $case
        $code = $null
        try { [void](Read-OperationsSettings -DataRoot $dr) } catch { $code = Get-OperationsErrorCode $_ }
        Assert-Equal 'settings_invalid' $code ('accepted ' + (($case.Keys) -join ','))
    }
    Assert-Throws { Assert-ShellSafePath -Path 'D:\Data%TEMP%' } '*must not contain*'
    Assert-Throws { Assert-ShellSafePath -Path 'D:\Data&x' } '*must not contain*'
    Assert-ShellSafePath -Path 'D:\DentalLab Data\x'
}
Test-Case 'the operations lock is exclusive and released on exit' {
    $lockPath = Join-Path $opsRoot 'lock\operations.lock'
    $lock = Enter-OperationsLock -Path $lockPath
    try {
        $code = $null
        try { $second = Enter-OperationsLock -Path $lockPath -TimeoutSeconds 0; Exit-OperationsLock $second } catch { $code = Get-OperationsErrorCode $_ }
        Assert-Equal 'operations_locked' $code 'second holder refused'
    }
    finally { Exit-OperationsLock $lock }
    $again = Enter-OperationsLock -Path $lockPath
    Exit-OperationsLock $again
}
Test-Case 'status files: atomic, codes only, the last success survives a failure' {
    $dir = Join-Path $opsRoot 'status'
    $start = [DateTime]::UtcNow.AddMinutes(-3)
    Write-OperationsStatus -StatusDirectory $dir -Task 'backup' -Outcome 'succeeded' -StartedAtUtc $start -SnapshotId 'abcdef0123456789'
    $ok = Read-OperationsStatus -StatusDirectory $dir -Task 'backup'
    Assert-Equal 'succeeded' $ok.outcome 'outcome'
    Assert-Equal 'abcdef0123456789' $ok.lastSuccessSnapshotId 'snapshot'
    Write-OperationsStatus -StatusDirectory $dir -Task 'backup' -Outcome 'failed' -StartedAtUtc ([DateTime]::UtcNow) -Code 'database_dump_failed' -Warnings @('disk_space_low', 'disk_space_low')
    $failed = Read-OperationsStatus -StatusDirectory $dir -Task 'backup'
    Assert-Equal 'failed' $failed.outcome 'failed outcome'
    Assert-Equal 'database_dump_failed' $failed.code 'code'
    Assert-Equal $ok.lastSuccessAtUtc $failed.lastSuccessAtUtc 'last success kept'
    Assert-Equal $ok.lastSuccessStartedAtUtc $failed.lastSuccessStartedAtUtc 'last success start kept'
    Assert-Equal 'abcdef0123456789' $failed.lastSuccessSnapshotId 'last snapshot kept'
    Assert-Equal 1 @($failed.warnings).Count 'warnings de-duplicated'
    Assert-Equal 0 @(Get-ChildItem -LiteralPath $dir -Filter '*.tmp').Count 'no temporary files left'
    Assert-Throws { Write-OperationsStatus -StatusDirectory $dir -Task 'backup' -Outcome 'failed' -StartedAtUtc ([DateTime]::UtcNow) -Code 'Failed: C:\secret path' } '*Invalid status code*'
    Assert-Throws { Write-OperationsStatus -StatusDirectory $dir -Task 'backup' -Outcome 'failed' -StartedAtUtc ([DateTime]::UtcNow) -Warnings @('has space') } '*Invalid warning code*'
    Assert-Throws { Write-OperationsStatus -StatusDirectory $dir -Task 'other' -Outcome 'failed' -StartedAtUtc ([DateTime]::UtcNow) } '*Unknown status task*'
}
Test-Case 'backup sources are relative and start with the database dump' {
    $dr = Join-Path $opsRoot 'sources'
    foreach ($d in @('backups\database', 'files', 'config', 'keys', 'backups\predeploy', 'logs')) { New-Item -ItemType Directory -Force -Path (Join-Path $dr $d) | Out-Null }
    Assert-Equal 'backups\database,files,config,keys,backups\predeploy' ((Get-BackupSources -DataRoot $dr) -join ',') 'sources (no logs)'
}
Test-Case 'the restic exclude file holds only anchored temporary-file patterns' {
    $dr = Join-Path $opsRoot 'exclude'
    $file = New-ResticExcludeFile -DataRoot $dr -Path (Join-Path $opsRoot 'exclude.txt')
    $lines = @(Get-Content -LiteralPath $file | Where-Object { $_ })
    Assert-Equal 3 $lines.Count 'three patterns'
    foreach ($line in $lines) { Assert-True ($line.StartsWith($dr + '\files\') -and $line.EndsWith('\*.tmp')) "unanchored pattern $line" }
}
Test-Case 'orphan classification: referenced, unknown, too new, not in snapshot, temporary and eligible' {
    $now = [DateTime]::UtcNow
    $old = $now.AddDays(-10)
    $new = $now.AddDays(-1)
    $hex = { param($n) ('{0:x32}' -f $n) }
    $file = { param($folder, $name, $time, $reparse) [pscustomobject]@{ Folder = $folder; Name = $name; FullName = "X:\$folder\$name"; Length = 1; LastWriteUtc = $time; CreationUtc = $time; IsReparsePoint = [bool]$reparse } }
    $refs = [pscustomobject]@{
        attachments = @([pscustomobject]@{ name = ((& $hex 1) + '.stl'); removed = $true })
        documents   = @([pscustomobject]@{ finalName = ((& $hex 2) + '.pdf'); name = $null })
        logos       = @([pscustomobject]@{ name = ('logo-' + (& $hex 3) + '.png') })
    }
    $sets = Get-ReferencedNameSets -References $refs
    $snapshot = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    [void]$snapshot.Add('/files/attachments/' + (& $hex 5) + '.jpg')
    $files = @(
        (& $file 'attachments' ((& $hex 1) + '.stl') $old $false),       # removed but referenced
        (& $file 'documents' ((& $hex 2) + '.pdf') $old $false),         # pending PDF row adopts it
        (& $file 'settings' ('logo-' + (& $hex 3) + '.png') $old $false),
        (& $file 'attachments' 'notes.txt' $old $false),                 # unknown
        (& $file 'attachments' ((& $hex 4) + '.jpg') $new $false),       # too new
        (& $file 'attachments' ((& $hex 5) + '.jpg') $old $false),       # in snapshot: eligible
        (& $file 'attachments' ((& $hex 6) + '.jpg') $old $false),       # not in snapshot
        (& $file 'documents' ((& $hex 7) + '.pdf.tmp') $old $false),     # old temporary: eligible
        (& $file 'documents' ((& $hex 8) + '.pdf.tmp') $new $false),     # new temporary
        (& $file 'attachments' ((& $hex 9) + '.jpg') $old $true))        # reparse point
    $states = @(Get-OrphanClassification -Files $files -ReferencedSets $sets -NowUtc $now -GracePeriodDays 7 -SnapshotPaths $snapshot | ForEach-Object { $_.State })
    Assert-Equal 'Referenced,Referenced,Referenced,Unknown,TooNew,Eligible,NotInSnapshot,Eligible,TooNew,ReparsePoint' ($states -join ',') 'states'
    $none = @(Get-OrphanClassification -Files @($files[5]) -ReferencedSets $sets -NowUtc $now -GracePeriodDays 7 -SnapshotPaths $null | ForEach-Object { $_.State })
    Assert-Equal 'NotInSnapshot' ($none -join ',') 'no snapshot: nothing final is eligible'
}
Test-Case 'stored files are listed per folder without recursion' {
    $files = Join-Path $opsRoot 'stored\files'
    foreach ($d in @('attachments', 'documents', 'settings', 'attachments\sub')) { New-Item -ItemType Directory -Force -Path (Join-Path $files $d) | Out-Null }
    Set-Content -LiteralPath (Join-Path $files 'attachments\a.jpg') -Value 'x'
    Set-Content -LiteralPath (Join-Path $files 'attachments\sub\b.jpg') -Value 'x'
    Set-Content -LiteralPath (Join-Path $files 'documents\c.pdf') -Value 'x'
    Assert-Equal 'attachments/a.jpg,documents/c.pdf' ((@(Get-StoredFiles -FilesRoot $files) | ForEach-Object { $_.Folder + '/' + $_.Name }) -join ',') 'listing'
}
Test-Case 'log retention removes only old operations logs, never API logs, and refuses less than 30 days' {
    $logs = Join-Path $opsRoot 'logs'
    foreach ($d in @('install', 'deploy', 'maintenance')) { New-Item -ItemType Directory -Force -Path (Join-Path $logs $d) | Out-Null }
    $oldLog = Join-Path $logs 'maintenance\backup-old.log'; Set-Content -LiteralPath $oldLog -Value 'x'
    $newLog = Join-Path $logs 'maintenance\backup-new.log'; Set-Content -LiteralPath $newLog -Value 'x'
    $apiLog = Join-Path $logs 'api-20200101.json'; Set-Content -LiteralPath $apiLog -Value 'x'
    $other = Join-Path $logs 'deploy\keep.zip'; Set-Content -LiteralPath $other -Value 'x'
    foreach ($f in @($oldLog, $apiLog, $other)) { (Get-Item -LiteralPath $f).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-400) }
    Assert-Equal 1 (Remove-OldOperationLogs -LogsRoot $logs -RetentionDays 180) 'removed'
    Assert-True (-not (Test-Path $oldLog) -and (Test-Path $newLog) -and (Test-Path $apiLog) -and (Test-Path $other)) 'kept the others'
    Assert-Throws { Remove-OldOperationLogs -LogsRoot $logs -RetentionDays 7 } '*at least 30 days*'
}
Test-Case 'inventory comparison reports row, schema, ownership and validation differences' {
    $inv = { param($rows, $owned, $notValid, $constraints) [pscustomobject]@{ databaseOwner = 'dentallab'; lastMigration = 'M1'; tables = [pscustomobject]@{ 'a.t' = $rows }; constraints = $constraints; indexes = @('a.i'); triggers = @(); functions = @(); notValidatedConstraints = $notValid; objectsNotOwnedByDatabaseOwner = $owned } }
    $expected = & $inv 5 0 0 @('a.t.pk')
    Assert-Equal 0 @(Compare-DatabaseInventory -Actual (& $inv 5 0 0 @('a.t.pk')) -Expected $expected -ExpectedOwner 'dentallab' | Where-Object { -not $_.Passed }).Count 'identical'
    $failed = @(Compare-DatabaseInventory -Actual (& $inv 4 2 1 @()) -Expected $expected -ExpectedOwner 'other' | Where-Object { -not $_.Passed } | ForEach-Object { $_.Name })
    Assert-Equal 5 $failed.Count ('failures: ' + ($failed -join '; '))
}
Test-Case 'restic JSON lines are parsed, noise ignored' {
    $items = @(ConvertFrom-ResticJsonLines "progress`r`n{""message_type"":""summary"",""snapshot_id"":""abc""}`r`n{bad`r`n")
    Assert-Equal 1 $items.Count 'one object'
    Assert-Equal 'abc' $items[0].snapshot_id 'snapshot id'
}
Test-Case 'operation error codes travel with the exception' {
    $code = $null
    try { New-OperationsError 'repository_unavailable' 'x' } catch { $code = Get-OperationsErrorCode $_ }
    Assert-Equal 'repository_unavailable' $code 'code'
    Assert-Equal 'unexpected_error' (Get-OperationsErrorCode (New-Object System.Exception 'x')) 'default'
}

Write-Host ''
Write-Host ("{0} passed, {1} failed. Temporary files: {2}" -f $script:passed, $script:failed.Count, $root)
if ($script:failed.Count) {
    $script:failed | ForEach-Object { Write-Host ('  - ' + $_) -ForegroundColor Red }
    exit 1
}
exit 0
