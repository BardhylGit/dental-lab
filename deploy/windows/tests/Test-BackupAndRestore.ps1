<#
.SYNOPSIS
  End-to-end test of T34 backup and recovery in an ISOLATED environment: two disposable PostgreSQL 17
  containers (source and restore target; never the native service, never port 5432), temporary data roots
  and temporary restic repositories under <repo>\.tmp, and the published API from a backend package
  (Kestrel, Production configuration, no IIS). Nothing on the machine is configured: no Task Scheduler,
  no event source, no service, no firewall.

  Covers: Set-DentalLabDatabasePassword, AllowedHosts host filtering, real data seeded through the API
  (logo, customer, product, issued quotation with its PDF, converted order, attachments, a logically removed
  attachment), Backup-DentalLab (database first, files second; manifest; secondary copy), failure evidence
  (lock held, wrong database password, missing repository, unreadable file; the last success is kept), the
  operations status endpoint, daily maintenance with orphan cleanup in Report and Delete mode, restore into
  a new folder, database recreation and restore on the second server (validation, checksum, confirmation,
  ownership), Test-DentalLabRestore, the API started on the restored data (original PDF, attachment and logo
  bytes, session kept with the restored keys), repository maintenance (check, retention, prune), RPO/RTO
  timings, and that no password reaches any output.

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-BackupAndRestore.ps1 `
      -ApiPackage artifacts\DentalLab.Api-1.0.0-t34.1.zip -ResticPath .tmp\tools\restic-0.20.0\restic_0.20.0_windows_amd64.exe
#>
param(
    [Parameter(Mandatory = $true)] [string] $ApiPackage,
    [Parameter(Mandatory = $true)] [string] $ResticPath,
    [string] $PostgresBin = 'C:\Program Files\PostgreSQL\17\bin',
    [int] $SourcePort = 55436,
    [int] $TargetPort = 55437,
    [string] $Image = 'postgres:17-alpine',
    [int] $SourceHttpPort = 5110,
    [int] $SourceHttpsPort = 5111,
    [int] $TargetHttpPort = 5112,
    [int] $TargetHttpsPort = 5113
)
$ErrorActionPreference = 'Stop'
foreach ($p in @($SourcePort, $TargetPort)) { if ($p -eq 5432) { throw 'Port 5432 is reserved for the native PostgreSQL service; use disposable ports.' } }
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$deploy = (Resolve-Path (Join-Path $here '..')).Path
$repo = (Resolve-Path (Join-Path $deploy '..\..')).Path
Import-Module (Join-Path $deploy 'DentalLab.Deployment.psm1') -Force
Import-Module (Join-Path $deploy 'DentalLab.Operations.psm1') -Force
$ResticPath = (Resolve-Path $ResticPath).Path

$sourceContainer = 'dentallab-t34-source'
$targetContainer = 'dentallab-t34-target'
$root = Join-Path $repo ('.tmp\t34-e2e\' + (Get-Date).ToString('yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $root | Out-Null
$opsScripts = Join-Path $root 'ops-scripts'
$dataRoot = Join-Path $root 'data'
$restoreRoot = Join-Path $root 'restored'
$repository = Join-Path $root 'repository'
$secondary = Join-Path $root 'repository-offsite'
$apiHost = 'api.dentallab.test'
$frontendOrigin = 'https://dentallab.test'
$timings = [ordered]@{}

$script:passed = 0
$script:failed = New-Object System.Collections.Generic.List[string]
function Test-Case {
    param([string] $Name, [scriptblock] $Body)
    try { & $Body; $script:passed++; Write-Host ('  PASS  ' + $Name) -ForegroundColor Green }
    catch { $script:failed.Add($Name + ': ' + $_.Exception.Message); Write-Host ('  FAIL  ' + $Name + ': ' + $_.Exception.Message) -ForegroundColor Red }
}
function Assert-True { param($Condition, [string] $Message) if (-not $Condition) { throw $Message } }
function Assert-Equal { param($Expected, $Actual, [string] $Message) if ($Expected -ne $Actual) { throw "$Message (expected '$Expected', got '$Actual')" } }

function Invoke-ContainerSql {
    # psql inside a test container as its superuser (local socket); returns trimmed output.
    param([string] $Container, [string] $Sql, [string] $Database = 'postgres')
    $out = & docker exec $Container psql -U postgres -d $Database -v ON_ERROR_STOP=1 -At -c $Sql.Replace('"', '\"')
    if ($LASTEXITCODE -ne 0) { throw "psql failed in ${Container}: $Sql" }
    return (($out | Out-String).Trim())
}
function Start-TestContainer {
    param([string] $Name, [int] $Port, [string] $SuperPassword)
    $existing = & docker ps -a --filter ("name=^" + $Name + "$") --format '{{.Names}}'
    if ($existing) { throw "A container named $Name already exists; remove it first (it is not removed automatically)." }
    & docker run -d --rm --name $Name -e ("POSTGRES_PASSWORD=" + $SuperPassword) -p ("127.0.0.1:" + $Port + ":5432") $Image | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "docker run $Name failed." }
    for ($i = 0; $i -lt 60; $i++) {
        & docker exec $Name pg_isready -U postgres -h 127.0.0.1 | Out-Null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw "$Name did not become ready."
}
function Invoke-Script {
    # Runs an operations script in a child Windows PowerShell 5.1 (like Task Scheduler); returns the exit code.
    param([string] $Name, [string[]] $Arguments, [string] $LogName)
    $log = Join-Path $root ($LogName + '.log')
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $opsScripts $Name) @Arguments *> $log
    return $LASTEXITCODE
}

# ---- HTTP through curl.exe (https with the development certificate, Host = the API host name) ----------
$jar = Join-Path $root 'cookies.txt'
$script:xsrf = $null
function Invoke-Api {
    param([int] $Port, [string] $Method = 'GET', [string] $Path, $Body, [string] $UploadFile, [string] $UploadName,
        [hashtable] $Headers = @{}, [string] $OutFile, [string] $HostName = $apiHost)
    $out = $(if ($OutFile) { $OutFile } else { Join-Path $root 'curl-response.bin' })
    if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Force }
    $arguments = @('-k', '-s', '-o', $out, '-w', '%{http_code}', '-b', $jar, '-c', $jar, '-X', $Method)
    if ($HostName -ne '127.0.0.1') { $arguments += @('--resolve', ($HostName + ':' + $Port + ':127.0.0.1')) }
    if ($script:xsrf -and $Method -ne 'GET') { $arguments += @('-H', ('X-XSRF-TOKEN: ' + $script:xsrf)) }
    foreach ($key in $Headers.Keys) { $arguments += @('-H', ($key + ': ' + $Headers[$key])) }
    if ($null -ne $Body) {
        $bodyFile = Join-Path $root 'curl-request.json'
        Write-Utf8File -Path $bodyFile -Content ($Body | ConvertTo-Json -Depth 8)
        $arguments += @('-H', 'Content-Type: application/json', '--data-binary', ('@' + $bodyFile))
    }
    if ($UploadFile) { $arguments += @('-F', ('file=@' + $UploadFile + ';filename=' + $UploadName)) }
    $arguments += ('https://' + $HostName + ':' + $Port + $Path)
    $status = & curl.exe @arguments
    $text = $(if (Test-Path -LiteralPath $out) { [System.IO.File]::ReadAllText($out) } else { '' })
    $json = $null
    if ($text.StartsWith('{') -or $text.StartsWith('[')) { try { $json = $text | ConvertFrom-Json } catch { } }
    return [pscustomobject]@{ Status = [int]$status; Text = $text; Json = $json; File = $out }
}
function Update-Xsrf {
    param([int] $Port)
    $r = Invoke-Api -Port $Port -Path '/api/antiforgery/token'
    Assert-Equal 200 $r.Status 'antiforgery token'
    $script:xsrf = $r.Json.token
}
function Start-Api {
    param([string] $AppDirectory, [string] $DataRootPath, [int] $HttpPort, [int] $HttpsPort, [string] $Suffix)
    $saved = @{ E = $env:ASPNETCORE_ENVIRONMENT; D = $env:Storage__DataRoot; U = $env:ASPNETCORE_URLS }
    try {
        $env:ASPNETCORE_ENVIRONMENT = 'Production'
        $env:Storage__DataRoot = $DataRootPath
        $env:ASPNETCORE_URLS = "http://127.0.0.1:$HttpPort;https://127.0.0.1:$HttpsPort"
        $p = Start-Process -FilePath (Join-Path $AppDirectory 'DentalLab.Api.exe') -WorkingDirectory $AppDirectory -PassThru -NoNewWindow `
            -RedirectStandardOutput (Join-Path $root "api-$Suffix.out.log") -RedirectStandardError (Join-Path $root "api-$Suffix.err.log")
    }
    finally { $env:ASPNETCORE_ENVIRONMENT = $saved.E; $env:Storage__DataRoot = $saved.D; $env:ASPNETCORE_URLS = $saved.U }
    for ($i = 0; $i -lt 60; $i++) {
        if ((Invoke-Api -Port $HttpsPort -Path '/health').Status -eq 200) { return $p }
        if ($p.HasExited) { throw "The API exited with code $($p.ExitCode) (see api-$Suffix.*.log)." }
        Start-Sleep -Seconds 1
    }
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    throw 'The API did not answer /health within 60 seconds.'
}
function Get-Sha256 { param([string] $Path) (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Get-Status { param([string] $Task) Read-OperationsStatus -StatusDirectory (Join-Path $dataRoot 'status') -Task $Task }
function Set-Settings {
    param([hashtable] $Change)
    $path = Join-Path $dataRoot 'ops\operations.settings.json'
    $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    foreach ($key in $Change.Keys) { $json.$key = $Change[$key] }
    Write-Utf8File -Path $path -Content ($json | ConvertTo-Json -Depth 5)
}

$sourceSuper = [guid]::NewGuid().ToString('N')
$targetSuper = [guid]::NewGuid().ToString('N')
$appPassword = New-DatabasePassword
$resticPassword = New-DatabasePassword -Length 48
$adminPassword = 'T34-' + [guid]::NewGuid().ToString('N') + 'Aa1!'
$adminPassword2 = 'T34b-' + [guid]::NewGuid().ToString('N') + 'Bb2!'
$secrets = @($sourceSuper, $targetSuper, $appPassword, $resticPassword, $adminPassword, $adminPassword2)
$api1 = $null
$api2 = $null
$heldLock = $null
$heldFile = $null

try {
    Write-Host "Disposable containers $sourceContainer (127.0.0.1:$SourcePort) and $targetContainer (127.0.0.1:$TargetPort), $Image"
    Start-TestContainer -Name $sourceContainer -Port $SourcePort -SuperPassword $sourceSuper
    Start-TestContainer -Name $targetContainer -Port $TargetPort -SuperPassword $targetSuper
    $package = Expand-ReleasePackage -PackagePath ((Resolve-Path $ApiPackage).Path) -StagingParent $root
    [void](Test-PackageManifest -Root $package -ExpectedKind 'DentalLab.Api')
    $app = Join-Path $package 'app'
    # The operations scripts under test (working tree), installed like Register-DentalLabOperations.ps1 does;
    # Test-ReleasePackages.ps1 checks that the package carries the same files.
    New-Item -ItemType Directory -Force -Path $opsScripts | Out-Null
    Copy-Item -Path (Join-Path $deploy '*.ps1'), (Join-Path $deploy '*.psm1') -Destination $opsScripts
    Copy-Item -LiteralPath (Join-Path $package 'deploy\init-database.sql') -Destination $opsScripts
    foreach ($container in @($sourceContainer, $targetContainer)) {
        & docker cp (Join-Path $package 'deploy\init-database.sql') ($container + ':/tmp/init-database.sql') | Out-Null
        & docker exec $container psql -U postgres -d postgres -v ON_ERROR_STOP=1 -q -f /tmp/init-database.sql | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "init-database.sql failed in $container" }
    }
    $superSource = New-Object System.Management.Automation.PSCredential('postgres', (ConvertTo-SecureString $sourceSuper -AsPlainText -Force))
    $superTarget = New-Object System.Management.Automation.PSCredential('postgres', (ConvertTo-SecureString $targetSuper -AsPlainText -Force))

    foreach ($d in @('config', 'files', 'keys', 'logs', 'backups\predeploy', 'status')) { New-Item -ItemType Directory -Force -Path (Join-Path $dataRoot $d) | Out-Null }
    $cs = New-ConnectionString -Server '127.0.0.1' -Port ([string]$SourcePort) -Database 'dentallab' -Username 'dentallab' -Password $appPassword
    Write-Utf8File -Path (Join-Path $dataRoot 'config\appsettings.Secrets.json') -Content (([ordered]@{
                ConnectionStrings = [ordered]@{ DentalLab = $cs }
                Cors              = [ordered]@{ AllowedOrigins = @($frontendOrigin) }
                AllowedHosts      = $apiHost
            }) | ConvertTo-Json -Depth 4)

    Write-Host 'Installation pieces (T33 amendments)'
    Test-Case 'Set-DentalLabDatabasePassword sets the generated password as a SCRAM verifier; the role signs in' {
        & (Join-Path $opsScripts 'Set-DentalLabDatabasePassword.ps1') -DataRoot $dataRoot -PostgresBin $PostgresBin -SuperuserCredential $superSource *> (Join-Path $root 'set-password-source.log')
        $stored = Invoke-ContainerSql $sourceContainer "SELECT rolpassword LIKE 'SCRAM-SHA-256`$4096:%' FROM pg_authid WHERE rolname = 'dentallab'"
        Assert-Equal 't' $stored 'SCRAM verifier stored'
        Assert-True (Test-DatabasePasswordPolicy $appPassword) 'generated password policy'
    }
    Test-Case 'the migration bundle applies every migration' {
        Invoke-MigrationBundle -BundlePath (Join-Path $package 'migrations\efbundle.exe') -ConnectionString $cs *> (Join-Path $root 'bundle.log')
        Assert-True ([int](Invoke-ContainerSql $sourceContainer 'SELECT count(*) FROM migrations."__EFMigrationsHistory"' 'dentallab') -gt 0) 'no migration history'
    }
    $api1 = Start-Api -AppDirectory $app -DataRootPath $dataRoot -HttpPort $SourceHttpPort -HttpsPort $SourceHttpsPort -Suffix 'source'
    Test-Case 'AllowedHosts: the API host name is served, other host names get 400' {
        Assert-Equal 200 (Invoke-Api -Port $SourceHttpsPort -Path '/health/ready').Status 'API host'
        Assert-Equal 400 (Invoke-Api -Port $SourceHttpsPort -Path '/health' -HostName '127.0.0.1').Status 'IP address'
        Assert-Equal 400 (Invoke-Api -Port $SourceHttpsPort -Path '/health' -HostName 'evil.dentallab.test').Status 'other host'
    }
    Test-Case 'first administrator, login and password change through the API' {
        $secure = ConvertTo-SecureString $adminPassword -AsPlainText -Force
        & (Join-Path $opsScripts 'New-DentalLabAdministrator.ps1') -AppRoot (Join-Path $root 'approot') -DataRoot $dataRoot -ApiDirectory $app -UserName 'admin' -Password $secure *> (Join-Path $root 'bootstrap.log')
        Update-Xsrf $SourceHttpsPort
        Assert-Equal 200 (Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/auth/login' -Body @{ userName = 'admin'; password = $adminPassword }).Status 'login'
        Update-Xsrf $SourceHttpsPort
        $change = Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/auth/change-password' -Body @{ currentPassword = $adminPassword; newPassword = $adminPassword2 }
        Assert-True ($change.Status -in @(200, 204)) "change password $($change.Status)"
        Update-Xsrf $SourceHttpsPort
        $me = Invoke-Api -Port $SourceHttpsPort -Path '/api/auth/me'
        if ($me.Status -ne 200) {
            Assert-Equal 200 (Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/auth/login' -Body @{ userName = 'admin'; password = $adminPassword2 }).Status 'login again'
            Update-Xsrf $SourceHttpsPort
            $me = Invoke-Api -Port $SourceHttpsPort -Path '/api/auth/me'
        }
        Assert-Equal 200 $me.Status 'me'
        Assert-True (-not $me.Json.mustChangePassword) 'password change still required'
    }

    Write-Host 'Real data through the API'
    $png1 = Join-Path $root 'logo-1.png'
    [System.IO.File]::WriteAllBytes($png1, [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=='))
    $png2 = Join-Path $root 'logo-2.png'
    [System.IO.File]::WriteAllBytes($png2, [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=='))
    $stl = Join-Path $root 'scan.stl'
    Write-Utf8File -Path $stl -Content ("solid t34`n facet normal 0 0 1`n  outer loop`n   vertex 0 0 0`n   vertex 1 0 0`n   vertex 0 1 0`n  endloop`n endfacet`nendsolid t34`n")
    $seed = @{}
    Test-Case 'settings, logo, customer, product and price' {
        $settings = (Invoke-Api -Port $SourceHttpsPort -Path '/api/settings').Json
        $put = Invoke-Api -Port $SourceHttpsPort -Method PUT -Path '/api/settings' -Body ([ordered]@{
                name = 'Laboratori T34'; address = 'Rruga e Testit 1'; phone = $null; email = $null; website = $null; businessIdentifier = $null
                allBankAccount = @{ bankName = $null; iban = $null; swift = $null }; eurBankAccount = @{ bankName = $null; iban = $null; swift = $null }
                printPatientReferenceOnQuotations = $true; printPatientReferenceOnInvoices = $false; version = $settings.version })
        Assert-Equal 200 $put.Status "settings $($put.Text)"
        Assert-Equal 200 (Invoke-Api -Port $SourceHttpsPort -Method PUT -Path '/api/settings/logo' -UploadFile $png1 -UploadName 'logo.png').Status 'logo'
        $customer = Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/customers' -Body ([ordered]@{ name = 'Klinika T34'; businessIdentifier = $null; phone = $null; email = $null; address = $null; defaultCurrency = 'ALL' })
        Assert-Equal 201 $customer.Status "customer $($customer.Text)"
        $seed.customerId = $customer.Json.id
        $product = Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/products' -Body ([ordered]@{ code = 'T34-CR'; name = 'Kurore T34'; unit = 'cope'; categoryId = $null })
        Assert-Equal 201 $product.Status "product $($product.Text)"
        $seed.productId = $product.Json.id
        $prices = Invoke-Api -Port $SourceHttpsPort -Method PUT -Path ('/api/products/' + $product.Json.id + '/prices') -Body ([ordered]@{ all = 5000; eur = $null; version = $product.Json.version })
        Assert-Equal 200 $prices.Status "prices $($prices.Text)"
    }
    Test-Case 'issued quotation with its original PDF, converted into an order' {
        $quotation = Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/quotations' -Body ([ordered]@{
                customerId = $seed.customerId; dentistId = $null; currency = 'ALL'; patientReference = 'T34-PAT-01'; validUntil = $null; notes = $null
                items = @([ordered]@{ id = $null; productId = $seed.productId; quantity = 2; teeth = $null; arch = $null; shade = $null; unitPrice = $null }) })
        Assert-Equal 201 $quotation.Status "quotation $($quotation.Text)"
        $seed.quotationId = $quotation.Json.id
        $issued = Invoke-Api -Port $SourceHttpsPort -Method POST -Path ('/api/quotations/' + $seed.quotationId + '/issue') -Headers @{ 'Idempotency-Key' = [guid]::NewGuid().ToString() } -Body @{ version = $quotation.Json.version }
        Assert-Equal 200 $issued.Status "issue $($issued.Text)"
        $seed.pdf = Join-Path $root 'quotation-original.pdf'
        $status = 0
        for ($i = 0; $i -lt 20 -and $status -ne 200; $i++) {
            $status = (Invoke-Api -Port $SourceHttpsPort -Path ('/api/quotations/' + $seed.quotationId + '/pdf') -OutFile $seed.pdf).Status
            if ($status -ne 200) { Start-Sleep -Seconds 1 }
        }
        Assert-Equal 200 $status 'PDF'
        Assert-True ([System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($seed.pdf), 0, 5) -eq '%PDF-') 'not a PDF'
        $order = Invoke-Api -Port $SourceHttpsPort -Method POST -Path ('/api/quotations/' + $seed.quotationId + '/convert-to-order') -Headers @{ 'Idempotency-Key' = [guid]::NewGuid().ToString() } -Body @{ version = $issued.Json.version }
        Assert-Equal 201 $order.Status "convert $($order.Text)"
        $seed.orderId = $order.Json.id
    }
    Test-Case 'order attachments: one kept, one logically removed; then a new logo (the old one stays referenced by the PDF snapshot)' {
        $a = Invoke-Api -Port $SourceHttpsPort -Method POST -Path ('/api/orders/' + $seed.orderId + '/attachments') -UploadFile $stl -UploadName 'scan.stl'
        Assert-Equal 201 $a.Status "attachment $($a.Text)"
        $seed.attachmentId = $a.Json.id
        $b = Invoke-Api -Port $SourceHttpsPort -Method POST -Path ('/api/orders/' + $seed.orderId + '/attachments') -UploadFile $png2 -UploadName 'photo.png'
        Assert-Equal 201 $b.Status "attachment 2 $($b.Text)"
        Assert-Equal 204 (Invoke-Api -Port $SourceHttpsPort -Method DELETE -Path ('/api/orders/' + $seed.orderId + '/attachments/' + $b.Json.id)).Status 'logical removal'
        Assert-Equal 200 (Invoke-Api -Port $SourceHttpsPort -Method PUT -Path '/api/settings/logo' -UploadFile $png2 -UploadName 'logo2.png').Status 'second logo'
        Assert-Equal 2 @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'files\attachments') -File).Count 'two attachment files (removal is logical)'
        Assert-Equal 2 @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'files\settings') -File).Count 'two logo files'
    }

    Write-Host 'Operations set-up (as Register-DentalLabOperations.ps1 does, without Windows changes)'
    $paths = Get-OperationsPaths -DataRoot $dataRoot
    New-Item -ItemType Directory -Force -Path $paths.Ops | Out-Null
    $passwordFile = Join-Path $paths.Ops 'restic-password.txt'
    [System.IO.File]::WriteAllText($passwordFile, $resticPassword, (New-Object System.Text.UTF8Encoding($false)))
    $pgpass = Join-Path $paths.Ops 'pgpass.conf'
    [System.IO.File]::WriteAllText($pgpass, (ConvertTo-PgPassLine '127.0.0.1' ([string]$SourcePort) 'dentallab' 'dentallab' $appPassword) + "`n", [System.Text.Encoding]::ASCII)
    Write-Utf8File -Path $paths.Settings -Content (New-OperationsSettingsContent -DataRoot $dataRoot -ResticPath $ResticPath -Repository $repository -SecondaryRepository $secondary `
            -PasswordFile $passwordFile -PostgresBin $PostgresBin -PgPassFile $pgpass -DatabaseHost '127.0.0.1' -DatabasePort $SourcePort -EventLogSource 'DentalLabT34Test')
    $opsSettings = Read-OperationsSettings -DataRoot $dataRoot
    Test-Case 'encrypted restic repositories (primary and off-site copy) are created' {
        foreach ($secondaryFlag in @($false, $true)) {
            $init = Invoke-Restic -Settings $opsSettings -Secondary:$secondaryFlag -Arguments @('init')
            Assert-Equal 0 $init.ExitCode "restic init: $($init.StdErr)"
            Assert-Equal 'ok' (Test-ResticRepository -Settings $opsSettings -Secondary:$secondaryFlag) 'repository'
        }
        $wrong = New-ResticAccess -ResticPath $ResticPath -Repository $repository
        Assert-True ((Test-ResticRepository -Settings $wrong -ExtraEnvironment @{ RESTIC_PASSWORD = 'not-the-password' }) -ne 'ok') 'opened with a wrong password'
        Assert-True (@(Get-ChildItem -LiteralPath $repository -Recurse -File | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw -ErrorAction SilentlyContinue) -match 'Klinika T34|dentallab' }).Count -eq 0) 'plain text in the repository'
    }

    # Orphans: an old unreferenced attachment (will be in the snapshot), an old temporary file, an unknown name.
    $old = (Get-Date).ToUniversalTime().AddDays(-10)
    $orphan = Join-Path $dataRoot ('files\attachments\' + ('{0:x32}' -f 0xABCDEF) + '.stl')
    $oldTmp = Join-Path $dataRoot ('files\documents\' + ('{0:x32}' -f 0x123456) + '.pdf.tmp')
    $unknown = Join-Path $dataRoot 'files\attachments\notes.txt'
    foreach ($f in @($orphan, $oldTmp, $unknown)) {
        Set-Content -LiteralPath $f -Value 'orphan' -Encoding Ascii
        $item = Get-Item -LiteralPath $f; $item.CreationTimeUtc = $old; $item.LastWriteTimeUtc = $old
    }

    Write-Host 'Backup (D024: database first, files second)'
    Test-Case 'backup 1 succeeds: dump + manifest in one snapshot with files, config, keys; *.tmp excluded; off-site copy' {
        $code = Invoke-Script 'Backup-DentalLab.ps1' @('-DataRoot', $dataRoot) 'backup-1'
        Assert-Equal 0 $code 'exit code'
        $status = Get-Status 'backup'
        Assert-Equal 'succeeded' $status.outcome 'outcome'
        Assert-True ($status.lastSuccessSnapshotId -match '^[0-9a-f]{64}$') 'snapshot id'
        Assert-True (@($status.warnings) -contains 'repository_on_data_volume') 'warning: repository on the data volume'
        $manifest = Get-Content -LiteralPath (Join-Path $dataRoot 'backups\database\manifest.json') -Raw | ConvertFrom-Json
        Assert-Equal (Get-Sha256 (Join-Path $dataRoot 'backups\database\dentallab.dump')) $manifest.dump.sha256 'dump checksum'
        Assert-Equal '1' ([string]$manifest.inventory.tables.'customers.customers') 'customers in the manifest'
        Assert-True ([int]$manifest.inventory.triggers.Count -ge 11) 'raw-SQL triggers in the manifest'
        $files = Get-SnapshotFilePaths -Settings $opsSettings -SnapshotId $status.lastSuccessSnapshotId -Path '/'
        foreach ($required in @('/backups/database/dentallab.dump', '/backups/database/manifest.json', '/config/appsettings.Secrets.json', ('/files/attachments/' + (Split-Path -Leaf $orphan)))) {
            Assert-True ($files.Contains($required)) "snapshot misses $required"
        }
        Assert-True (@($files | Where-Object { $_ -like '/keys/key-*.xml' }).Count -ge 1) 'keys in the snapshot'
        Assert-True (-not $files.Contains('/files/documents/' + (Split-Path -Leaf $oldTmp))) 'temporary file backed up'
        Assert-True (@($files | Where-Object { $_ -like '/ops/*' -or $_ -like '/logs/*' -or $_ -like '/status/*' }).Count -eq 0) 'ops, logs or status backed up'
        $copies = Invoke-Restic -Settings $opsSettings -Secondary -Arguments @('snapshots', '--json')
        Assert-Equal 1 @($copies.StdOut | ConvertFrom-Json).Count 'off-site copy'
        $script:backup1 = $status
    }

    Write-Host 'Failure evidence (the last success is kept)'
    $assertFailed = {
        param([string] $LogName, [string] $ExpectedCode)
        $code = Invoke-Script 'Backup-DentalLab.ps1' @('-DataRoot', $dataRoot) $LogName
        Assert-Equal 1 $code 'exit code'
        $status = Get-Status 'backup'
        Assert-Equal 'failed' $status.outcome 'outcome'
        Assert-Equal $ExpectedCode $status.code 'code'
        Assert-Equal $script:backup1.lastSuccessAtUtc $status.lastSuccessAtUtc 'last success kept'
        Assert-Equal $script:backup1.lastSuccessSnapshotId $status.lastSuccessSnapshotId 'last snapshot kept'
    }
    Test-Case 'a backup while another operation holds the lock fails (operations_locked)' {
        $heldLock = Enter-OperationsLock -Path $paths.Lock
        try { & $assertFailed 'backup-locked' 'operations_locked' } finally { Exit-OperationsLock $heldLock; $heldLock = $null }
    }
    Test-Case 'a wrong database password fails the backup before any file is copied (database_dump_failed)' {
        $good = [System.IO.File]::ReadAllText($pgpass)
        [System.IO.File]::WriteAllText($pgpass, (ConvertTo-PgPassLine '127.0.0.1' ([string]$SourcePort) 'dentallab' 'dentallab' (New-DatabasePassword)) + "`n", [System.Text.Encoding]::ASCII)
        try { & $assertFailed 'backup-wrong-password' 'database_dump_failed' } finally { [System.IO.File]::WriteAllText($pgpass, $good, [System.Text.Encoding]::ASCII) }
        Assert-Equal 1 @((Invoke-Restic -Settings $opsSettings -Arguments @('snapshots', '--json')).StdOut | ConvertFrom-Json).Count 'no new snapshot'
    }
    Test-Case 'a missing repository fails the backup (repository_unavailable)' {
        Set-Settings @{ repository = (Join-Path $root 'no-such-repository') }
        try { & $assertFailed 'backup-no-repository' 'repository_unavailable' } finally { Set-Settings @{ repository = $repository } }
    }
    Test-Case 'a file restic cannot read fails the backup (file_backup_incomplete)' {
        $locked = Join-Path $dataRoot ('files\attachments\' + ('{0:x32}' -f 0xFEED) + '.stl')
        Set-Content -LiteralPath $locked -Value 'busy' -Encoding Ascii
        $heldFile = [System.IO.File]::Open($locked, 'Open', 'ReadWrite', 'None')
        try { & $assertFailed 'backup-unreadable' 'file_backup_incomplete' } finally { $heldFile.Dispose(); $heldFile = $null; Remove-Item -LiteralPath $locked -Force }
    }
    Test-Case 'the administrators alert shows the failed backup with its code (GET /api/settings/operations-status)' {
        $r = Invoke-Api -Port $SourceHttpsPort -Path '/api/settings/operations-status'
        Assert-Equal 200 $r.Status 'status'
        Assert-True $r.Json.monitored 'monitored'
        Assert-Equal 'error' $r.Json.overall 'overall'
        $backup = @($r.Json.tasks | Where-Object { $_.task -eq 'backup' })[0]
        Assert-Equal 'failed' $backup.state 'backup state'
        Assert-Equal 'file_backup_incomplete' $backup.code 'backup code'
        Assert-Equal 'missing' (@($r.Json.tasks | Where-Object { $_.task -eq 'repository' })[0]).state 'repository never ran'
        Assert-True (-not ($r.Text -match [regex]::Escape($dataRoot.Replace('\', '\\')))) 'path in the response'
    }

    Write-Host 'RPO evidence'
    Test-Case 'backup 2 includes data entered after backup 1; data entered after backup 2 is the RPO loss' {
        Assert-Equal 201 (Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/customers' -Body ([ordered]@{ name = 'Klinika para backup 2'; businessIdentifier = $null; phone = $null; email = $null; address = $null; defaultCurrency = 'EUR' })).Status 'customer X'
        $started = Get-Date
        $code = Invoke-Script 'Backup-DentalLab.ps1' @('-DataRoot', $dataRoot) 'backup-2'
        $timings['backupSeconds'] = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
        Assert-Equal 0 $code 'exit code'
        $script:backup2 = Get-Status 'backup'
        Assert-Equal 'succeeded' $script:backup2.outcome 'outcome'
        Assert-True ($script:backup2.lastSuccessSnapshotId -ne $script:backup1.lastSuccessSnapshotId) 'new snapshot'
        Assert-Equal 201 (Invoke-Api -Port $SourceHttpsPort -Method POST -Path '/api/customers' -Body ([ordered]@{ name = 'Klinika pas backup 2'; businessIdentifier = $null; phone = $null; email = $null; address = $null; defaultCurrency = 'ALL' })).Status 'customer Y'
        $script:afterBackup = Get-Date
    }

    Write-Host 'Daily maintenance and orphan cleanup'
    $newOrphan = Join-Path $dataRoot ('files\attachments\' + ('{0:x32}' -f 0xBEEF) + '.stl')
    Set-Content -LiteralPath $newOrphan -Value 'new orphan' -Encoding Ascii
    $referenced = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'files') -Recurse -File | Where-Object { $_.FullName -notin @($orphan, $oldTmp, $unknown, $newOrphan) } | ForEach-Object { $_.FullName })
    Test-Case 'Report mode (default): lists orphans and unknown names, deletes nothing' {
        $code = Invoke-Script 'Invoke-DentalLabDailyMaintenance.ps1' @('-DataRoot', $dataRoot) 'daily-report'
        Assert-Equal 0 $code 'exit code'
        $status = Get-Status 'maintenance'
        Assert-Equal 'succeeded' $status.outcome 'outcome'
        Assert-True ((@($status.warnings) -contains 'orphan_files_found') -and (@($status.warnings) -contains 'unknown_files_found')) ('warnings ' + (@($status.warnings) -join ','))
        foreach ($f in @($orphan, $oldTmp, $unknown, $newOrphan) + $referenced) { Assert-True (Test-Path -LiteralPath $f) "deleted in Report mode: $f" }
        $csv = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'logs\maintenance') -Filter 'orphans-*.csv' | Sort-Object LastWriteTime | Select-Object -Last 1)[0]
        $text = Get-Content -LiteralPath $csv.FullName -Raw
        Assert-True ($text -match (Split-Path -Leaf $orphan)) 'orphan in the report'
        Assert-True (-not ($text -match 'T34-PAT|scan\.stl|photo\.png|Klinika')) 'patient or client data in the report'
    }
    Test-Case 'cleanup never runs while another operation holds the lock' {
        Set-Settings @{ orphanCleanup = [pscustomobject]@{ mode = 'Delete'; gracePeriodDays = 7 } }
        $heldLock = Enter-OperationsLock -Path $paths.Lock
        try { $code = Invoke-Script 'Invoke-DentalLabDailyMaintenance.ps1' @('-DataRoot', $dataRoot, '-LockTimeoutSeconds', '0') 'daily-locked' }
        finally { Exit-OperationsLock $heldLock; $heldLock = $null }
        Assert-Equal 1 $code 'exit code'
        Assert-Equal 'operations_locked' (Get-Status 'maintenance').code 'code'
        Assert-True ((Test-Path -LiteralPath $orphan) -and (Test-Path -LiteralPath $oldTmp)) 'deleted while locked'
    }
    Test-Case 'Delete mode: removes only old unreferenced files present in the last snapshot and old temporary files' {
        $code = Invoke-Script 'Invoke-DentalLabDailyMaintenance.ps1' @('-DataRoot', $dataRoot) 'daily-delete'
        Assert-Equal 0 $code 'exit code'
        Assert-True (-not (Test-Path -LiteralPath $orphan)) 'old orphan kept'
        Assert-True (-not (Test-Path -LiteralPath $oldTmp)) 'old temporary file kept'
        Assert-True (Test-Path -LiteralPath $unknown) 'unknown name deleted'
        Assert-True (Test-Path -LiteralPath $newOrphan) 'orphan within the grace period deleted'
        foreach ($f in $referenced) { Assert-True (Test-Path -LiteralPath $f) "referenced file deleted: $f" }
        Assert-Equal 2 @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'files\settings') -File).Count 'logo files (current and the one in the PDF snapshot) kept'
        Set-Settings @{ orphanCleanup = [pscustomobject]@{ mode = 'Report'; gracePeriodDays = 7 } }
    }

    Write-Host 'Restore into a new folder (restic)'
    Test-Case 'the restore refuses a non-empty target and a target overlapping the live data root' {
        $busy = Join-Path $root 'busy-target'
        New-Item -ItemType Directory -Force -Path $busy | Out-Null
        Set-Content -LiteralPath (Join-Path $busy 'x.txt') -Value 'x'
        $threw = $false
        try { & (Join-Path $opsScripts 'Restore-DentalLabBackup.ps1') -ResticPath $ResticPath -Repository $repository -PasswordFile $passwordFile -Target $busy *> (Join-Path $root 'restore-busy.log') } catch { $threw = $_.Exception.Message -like '*not empty*' }
        Assert-True $threw 'non-empty target accepted'
        $threw = $false
        try { & (Join-Path $opsScripts 'Restore-DentalLabBackup.ps1') -ResticPath $ResticPath -Repository $repository -PasswordFile $passwordFile -Target (Join-Path $dataRoot 'restore') -DataRoot $dataRoot *> (Join-Path $root 'restore-overlap.log') } catch { $threw = $_.Exception.Message -like '*overlaps*' }
        Assert-True $threw 'overlapping target accepted'
    }
    Test-Case 'restic restore --verify of the latest snapshot; the dump matches its manifest' {
        $started = Get-Date
        & (Join-Path $opsScripts 'Restore-DentalLabBackup.ps1') -ResticPath $ResticPath -Repository $repository -PasswordFile $passwordFile -Target $restoreRoot -DataRoot $dataRoot -PostgresBin $PostgresBin *> (Join-Path $root 'restore-files.log')
        $timings['fileRestoreSeconds'] = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'restore-files.log') -Raw) -match 'SNAPSHOT RESTORED AND VERIFIED') 'not verified'
        Assert-Equal (Get-Sha256 (Join-Path $dataRoot 'backups\database\dentallab.dump')) (Get-Sha256 (Join-Path $restoreRoot 'backups\database\dentallab.dump')) 'dump bytes'
        foreach ($rel in @('config\appsettings.Secrets.json')) { Assert-True (Test-Path -LiteralPath (Join-Path $restoreRoot $rel)) "$rel missing" }
        Assert-True (Test-Path -LiteralPath (Join-Path $restoreRoot ('files\attachments\' + (Split-Path -Leaf $orphan)))) 'the snapshot keeps the file deleted later by the cleanup'
    }

    Write-Host 'Database recreation and restore on the second server (ADR 0005 amended)'
    # The restored secrets file points to the old server; on the new server the administrator adjusts the port (tests only).
    $restoredSecrets = Join-Path $restoreRoot 'config\appsettings.Secrets.json'
    $secretsJson = Get-Content -LiteralPath $restoredSecrets -Raw | ConvertFrom-Json
    $secretsJson.ConnectionStrings.DentalLab = New-ConnectionString -Server '127.0.0.1' -Port ([string]$TargetPort) -Database 'dentallab' -Username 'dentallab' -Password $appPassword
    Write-Utf8File -Path $restoredSecrets -Content ($secretsJson | ConvertTo-Json -Depth 4)
    $dump = Join-Path $restoreRoot 'backups\database\dentallab.dump'
    $manifestPath = Join-Path $restoreRoot 'backups\database\manifest.json'
    $restoreArgs = @{ DumpPath = $dump; ManifestPath = $manifestPath; PostgresBin = $PostgresBin; Server = '127.0.0.1'; Port = $TargetPort; DataRoot = $restoreRoot; SuperuserCredential = $superTarget }
    Test-Case 'the role password on the new server comes from the restored secrets file' {
        & (Join-Path $opsScripts 'Set-DentalLabDatabasePassword.ps1') -DataRoot $restoreRoot -PostgresBin $PostgresBin -SuperuserCredential $superTarget *> (Join-Path $root 'set-password-target.log')
    }
    Test-Case 'refused before any change: corrupted dump, wrong confirmation, owner mismatch' {
        $bad = Join-Path $root 'corrupt.dump'
        Copy-Item -LiteralPath $dump -Destination $bad
        $bytes = [System.IO.File]::ReadAllBytes($bad); $bytes[$bytes.Length - 10] = $bytes[$bytes.Length - 10] -bxor 0xFF; [System.IO.File]::WriteAllBytes($bad, $bytes)
        $a = $restoreArgs.Clone(); $a.DumpPath = $bad; $a.ConfirmDatabaseName = 'dentallab'
        $threw = $false
        try { & (Join-Path $opsScripts 'Restore-DentalLabDatabase.ps1') @a *> (Join-Path $root 'restore-db-corrupt.log') } catch { $threw = $_.Exception.Message -like '*SHA-256*' }
        Assert-True $threw 'corrupted dump accepted'
        $a = $restoreArgs.Clone(); $a.ConfirmDatabaseName = 'DentalLab'
        $threw = $false
        try { & (Join-Path $opsScripts 'Restore-DentalLabDatabase.ps1') @a *> (Join-Path $root 'restore-db-unconfirmed.log') } catch { $threw = $_.Exception.Message -like '*Not confirmed*' }
        Assert-True $threw 'restore without the exact confirmation'
        [void](Invoke-ContainerSql $targetContainer 'CREATE DATABASE t34_foreign')
        $a = $restoreArgs.Clone(); $a.DatabaseName = 't34_foreign'; $a.ConfirmDatabaseName = 't34_foreign'
        $threw = $false
        try { & (Join-Path $opsScripts 'Restore-DentalLabDatabase.ps1') @a *> (Join-Path $root 'restore-db-owner.log') } catch { $threw = $_.Exception.Message -like '*Ownership mismatch*' }
        Assert-True $threw 'owner mismatch accepted'
        Assert-Equal 't' (Invoke-ContainerSql $targetContainer "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'dentallab')") 'database dropped by a refused run'
        Assert-Equal 0 @(Get-ChildItem -LiteralPath (Join-Path $restoreRoot 'backups') -Directory | Where-Object Name -eq 'prerestore' | Get-ChildItem -File -ErrorAction SilentlyContinue).Count 'safety dump taken by a refused run'
    }
    Test-Case 'recreate and restore: safety copy, owner preserved, constraints valid, counts equal the manifest' {
        $a = $restoreArgs.Clone(); $a.ConfirmDatabaseName = 'dentallab'
        $started = Get-Date
        & (Join-Path $opsScripts 'Restore-DentalLabDatabase.ps1') @a *> (Join-Path $root 'restore-db.log')
        $timings['databaseRestoreSeconds'] = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'restore-db.log') -Raw) -match 'DATABASE RESTORED AND VERIFIED') 'not verified'
        Assert-Equal 1 @(Get-ChildItem -LiteralPath (Join-Path $restoreRoot 'backups\prerestore') -Filter 'prerestore-dentallab-*.dump').Count 'safety copy'
        Assert-Equal 'dentallab' (Invoke-ContainerSql $targetContainer "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = 'dentallab'") 'owner'
        Assert-Equal 'f' (Invoke-ContainerSql $targetContainer "SELECT has_database_privilege('public', 'dentallab', 'CONNECT')") 'PUBLIC connect'
        Assert-Equal '0' (Invoke-ContainerSql $targetContainer 'SELECT count(*) FROM pg_constraint WHERE NOT convalidated' 'dentallab') 'NOT VALID constraints'
        Assert-Equal '1' (Invoke-ContainerSql $targetContainer "SELECT count(*) FROM customers.customers WHERE ""Name"" = 'Klinika para backup 2'" 'dentallab') 'data of backup 2'
        Assert-Equal '0' (Invoke-ContainerSql $targetContainer "SELECT count(*) FROM customers.customers WHERE ""Name"" = 'Klinika pas backup 2'" 'dentallab') 'data entered after the last backup (RPO loss) present'
        $u = Invoke-ContainerSql $targetContainer "SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal" 'dentallab'
        Assert-True ([int]$u -ge 11) "triggers: $u"
    }
    Test-Case 'database guards still work after the restore (append-only audit, immutable PDF rows)' {
        $docker = (Get-Command docker).Source
        $r = Invoke-NativeProcess -FilePath $docker -Arguments @('exec', $targetContainer, 'psql', '-U', 'dentallab', '-d', 'dentallab', '-At', '-c', 'DELETE FROM audit.entries')
        Assert-True ($r.ExitCode -ne 0 -and $r.StdErr -match 'append-only') "audit delete: $($r.ExitCode)"
        $r = Invoke-NativeProcess -FilePath $docker -Arguments @('exec', $targetContainer, 'psql', '-U', 'dentallab', '-d', 'dentallab', '-At', '-c', 'UPDATE documents.document_pdfs SET "Sha256" = NULL')
        Assert-True ($r.ExitCode -ne 0) "PDF row update: $($r.ExitCode)"
    }
    Test-Case 'Test-DentalLabRestore: inventory, ownership, constraints and every referenced file checksum' {
        $report = Join-Path $root 'restore-verification.json'
        $started = Get-Date
        & (Join-Path $opsScripts 'Test-DentalLabRestore.ps1') -FilesRoot (Join-Path $restoreRoot 'files') -ManifestPath $manifestPath -PostgresBin $PostgresBin -Server '127.0.0.1' -Port $TargetPort -DataRoot $restoreRoot -ReportPath $report *> (Join-Path $root 'restore-verify.log')
        $timings['verificationSeconds'] = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
        Assert-Equal 0 $LASTEXITCODE 'exit code'
        $checks = @((Get-Content -LiteralPath $report -Raw | ConvertFrom-Json).checks)
        Assert-True ($checks.Count -ge 10) "checks: $($checks.Count)"
        Assert-Equal 0 @($checks | Where-Object { -not $_.passed }).Count 'failed checks'
    }

    Write-Host 'API on the restored data'
    Test-Case 'the API starts on the restored data root; original PDF, attachment and logo bytes; session kept (restored keys)' {
        $started = Get-Date
        $script:api2 = Start-Api -AppDirectory $app -DataRootPath $restoreRoot -HttpPort $TargetHttpPort -HttpsPort $TargetHttpsPort -Suffix 'restored'
        Assert-Equal 200 (Invoke-Api -Port $TargetHttpsPort -Path '/health/ready').Status 'ready'
        $timings['apiStartSeconds'] = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
        $me = Invoke-Api -Port $TargetHttpsPort -Path '/api/auth/me'
        Assert-Equal 200 $me.Status 'the session cookie of the old server is valid (keys and security stamp restored)'
        $pdf = Join-Path $root 'quotation-restored.pdf'
        Assert-Equal 200 (Invoke-Api -Port $TargetHttpsPort -Path ('/api/quotations/' + $seed.quotationId + '/pdf') -OutFile $pdf).Status 'PDF'
        Assert-Equal (Get-Sha256 $seed.pdf) (Get-Sha256 $pdf) 'PDF bytes (original, never regenerated)'
        $attachment = Join-Path $root 'attachment-restored.stl'
        Assert-Equal 200 (Invoke-Api -Port $TargetHttpsPort -Path ('/api/orders/' + $seed.orderId + '/attachments/' + $seed.attachmentId + '/download') -OutFile $attachment).Status 'attachment'
        Assert-Equal (Get-Sha256 $stl) (Get-Sha256 $attachment) 'attachment bytes'
        $logo = Join-Path $root 'logo-restored.png'
        Assert-Equal 200 (Invoke-Api -Port $TargetHttpsPort -Path '/api/settings/logo' -OutFile $logo).Status 'logo'
        Assert-Equal (Get-Sha256 $png2) (Get-Sha256 $logo) 'logo bytes'
        $list = Invoke-Api -Port $TargetHttpsPort -Path ('/api/orders/' + $seed.orderId + '/attachments')
        Assert-Equal 1 @($list.Json).Count 'the logically removed attachment stays removed'
        Assert-Equal 0 @(Get-ChildItem -LiteralPath (Join-Path $restoreRoot 'files\documents') -Filter '*.tmp').Count 'temporary files restored'
    }

    Write-Host 'Repository maintenance (check, retention, prune)'
    Test-Case 'check --read-data-subset, forget --prune with 7/4/12, check again; the newest snapshot is kept' {
        $code = Invoke-Script 'Invoke-DentalLabRepositoryMaintenance.ps1' @('-DataRoot', $dataRoot) 'repository-maintenance'
        Assert-Equal 0 $code 'exit code'
        Assert-Equal 'succeeded' (Get-Status 'repository').outcome 'outcome'
        $snapshots = @((Invoke-Restic -Settings $opsSettings -Arguments @('snapshots', '--json')).StdOut | ConvertFrom-Json)
        Assert-True ($snapshots.Count -ge 1) 'no snapshot left'
        Assert-True (@($snapshots | Where-Object { $_.id -eq $script:backup2.lastSuccessSnapshotId }).Count -eq 1) 'the newest snapshot was removed'
        Assert-Equal 0 (Invoke-Restic -Settings $opsSettings -Arguments @('check')).ExitCode 'repository check'
        $log = Get-Content -LiteralPath (Join-Path $root 'repository-maintenance.log') -Raw
        Assert-True ($log -match 'read-data-subset 10%') 'data subset check'
    }
    Test-Case 'the administrators alert after the last runs' {
        $r = Invoke-Api -Port $SourceHttpsPort -Path '/api/settings/operations-status'
        $states = @($r.Json.tasks | ForEach-Object { $_.task + '=' + $_.state }) -join ','
        Assert-Equal 'backup=warning,repository=warning,maintenance=warning' $states 'states (warnings: repository on the data volume, event source not registered, orphans)'
    }

    Write-Host 'Secrets'
    Test-Case 'no password, connection string or restic password appears in any log, report or output' {
        $texts = @(Get-ChildItem -LiteralPath $root -Recurse -File -Include '*.log', '*.csv', '*.json', '*.txt' |
                Where-Object { $_.FullName -notlike '*\config\*' -and $_.FullName -notlike '*\ops\*' -and $_.FullName -notlike '*\repository*' -and $_.Name -ne 'curl-request.json' } |
                ForEach-Object {
                    $stream = New-Object System.IO.FileStream($_.FullName, 'Open', 'Read', 'ReadWrite, Delete')
                    try { (New-Object System.IO.StreamReader($stream)).ReadToEnd() } finally { $stream.Dispose() }
                })
        $all = $texts -join "`n"
        foreach ($secret in $secrets) { Assert-True (-not $all.Contains($secret)) 'a secret was found in an output file' }
    }
}
finally {
    if ($heldLock) { Exit-OperationsLock $heldLock }
    if ($heldFile) { $heldFile.Dispose() }
    foreach ($p in @($api1, $script:api2)) { if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force } }
    & docker stop $sourceContainer 2>$null | Out-Null
    & docker stop $targetContainer 2>$null | Out-Null
    $restoreArgs = $null; $superSource = $null; $superTarget = $null
}

$timings['rtoSeconds'] = [math]::Round((@('fileRestoreSeconds', 'databaseRestoreSeconds', 'verificationSeconds', 'apiStartSeconds') | ForEach-Object { if ($timings.Contains($_)) { [double]$timings[$_] } else { 0 } } | Measure-Object -Sum).Sum, 1)
$sizes = [ordered]@{
    dumpBytes       = $(if (Test-Path -LiteralPath (Join-Path $dataRoot 'backups\database\dentallab.dump')) { (Get-Item -LiteralPath (Join-Path $dataRoot 'backups\database\dentallab.dump')).Length } else { $null })
    filesBytes      = (@(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'files') -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum)
    repositoryBytes = (@(Get-ChildItem -LiteralPath $repository -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum)
}
Write-Utf8File -Path (Join-Path $root 'timings.json') -Content (([ordered]@{ timings = $timings; sizes = $sizes }) | ConvertTo-Json -Depth 3)
Write-Host ''
Write-Host ('Timings (s): ' + (($timings.Keys | ForEach-Object { "$_=$($timings[$_])" }) -join ', '))
Write-Host ('Sizes (bytes): ' + (($sizes.Keys | ForEach-Object { "$_=$($sizes[$_])" }) -join ', '))
Write-Host ("{0} passed, {1} failed. Files: {2} (the disposable containers were stopped and removed)" -f $script:passed, $script:failed.Count, $root)
if ($script:failed.Count) { $script:failed | ForEach-Object { Write-Host ('  - ' + $_) -ForegroundColor Red }; exit 1 }
exit 0
