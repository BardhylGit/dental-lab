<#
.SYNOPSIS
  Exercises the database and runtime parts of a backend release package against a DISPOSABLE PostgreSQL 17
  container (never the native PostgreSQL service): init-database.sql, the migration bundle (twice), the
  pre-deployment dump, the manual full-recovery commands of the runbook, and the published API in
  Production (health, security headers, ProblemDetails, CORS, Data Protection keys and logs under the
  data root, keys kept across a restart). Needs Docker and the PostgreSQL 17 client tools; no IIS.

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-DatabaseAndRuntime.ps1 `
      -ApiPackage artifacts\DentalLab.Api-1.0.0.zip
#>
param(
    [Parameter(Mandatory = $true)] [string] $ApiPackage,
    [string] $PostgresBin = 'C:\Program Files\PostgreSQL\17\bin',
    [int] $Port = 55433,
    [string] $Image = 'postgres:17-alpine',
    [int] $HttpPort = 5098,
    [int] $HttpsPort = 5099
)
$ErrorActionPreference = 'Stop'
if ($Port -eq 5432) { throw 'Port 5432 is reserved for the native PostgreSQL service; use a disposable port.' }
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$deploy = (Resolve-Path (Join-Path $here '..')).Path
$repo = (Resolve-Path (Join-Path $deploy '..\..')).Path
Import-Module (Join-Path $deploy 'DentalLab.Deployment.psm1') -Force
Add-Type -AssemblyName System.Net.Http

$container = 'dentallab-t33-verify'
$root = Join-Path $repo ('.tmp\runtime-tests\' + (Get-Date).ToString('yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $root | Out-Null
$script:passed = 0
$script:failed = New-Object System.Collections.Generic.List[string]
function Test-Case {
    param([string] $Name, [scriptblock] $Body)
    try { & $Body; $script:passed++; Write-Host ('  PASS  ' + $Name) -ForegroundColor Green }
    catch { $script:failed.Add($Name + ': ' + $_.Exception.Message); Write-Host ('  FAIL  ' + $Name + ': ' + $_.Exception.Message) -ForegroundColor Red }
}
function Assert-True { param($Condition, [string] $Message) if (-not $Condition) { throw $Message } }
function Invoke-ContainerSql {
    # psql inside the container as the superuser (local socket, test container only); returns trimmed output.
    param([string] $Sql, [string] $Database = 'postgres')
    # Windows PowerShell 5.1 drops unescaped double quotes inside native arguments.
    $out = & docker exec $container psql -U postgres -d $Database -v ON_ERROR_STOP=1 -At -c $Sql.Replace('"', '\"')
    if ($LASTEXITCODE -ne 0) { throw "psql failed: $Sql" }
    return (($out | Out-String).Trim())
}
$client = New-Object System.Net.Http.HttpClient((New-Object System.Net.Http.HttpClientHandler -Property @{ AllowAutoRedirect = $false; UseCookies = $false }))
function Send-Request {
    param([string] $Method, [string] $Url, [hashtable] $Headers = @{})
    $request = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($Method)), $Url)
    foreach ($key in $Headers.Keys) { [void]$request.Headers.TryAddWithoutValidation($key, [string]$Headers[$key]) }
    $response = $client.SendAsync($request).GetAwaiter().GetResult()
    $h = @{}
    foreach ($pair in $response.Headers) { $h[$pair.Key] = ($pair.Value -join ', ') }
    foreach ($pair in $response.Content.Headers) { $h[$pair.Key] = ($pair.Value -join ', ') }
    return [pscustomobject]@{ Status = [int]$response.StatusCode; Headers = $h; Content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() }
}

$existing = & docker ps -a --filter ("name=^" + $container + "$") --format '{{.Names}}'
if ($existing) { throw "A container named $container already exists; remove it first (it is not removed automatically)." }

$apiProcess = $null
$superPassword = [guid]::NewGuid().ToString('N')
$appPassword = [guid]::NewGuid().ToString('N')
try {
    Write-Host "Starting the disposable container $container ($Image, 127.0.0.1:$Port)"
    & docker run -d --rm --name $container -e ("POSTGRES_PASSWORD=" + $superPassword) -p ("127.0.0.1:" + $Port + ":5432") $Image | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'docker run failed.' }
    $ready = $false
    for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
        & docker exec $container pg_isready -U postgres -h 127.0.0.1 | Out-Null
        if ($LASTEXITCODE -eq 0) { $ready = $true } else { Start-Sleep -Seconds 1 }
    }
    if (-not $ready) { throw 'The container did not become ready.' }
    Write-Host ('  server: ' + (Invoke-ContainerSql 'SHOW server_version'))

    $package = Expand-ReleasePackage -PackagePath ((Resolve-Path $ApiPackage).Path) -StagingParent $root
    $manifest = Test-PackageManifest -Root $package -ExpectedKind 'DentalLab.Api'
    $expectedMigrations = @($manifest.migrations).Count
    $cs = New-ConnectionString -Server '127.0.0.1' -Port ([string]$Port) -Database 'dentallab' -Username 'dentallab' -Password $appPassword
    $historyCount = { [int](Invoke-ContainerSql 'SELECT count(*) FROM migrations."__EFMigrationsHistory"' 'dentallab') }

    Write-Host 'Database (D029, D030)'
    Test-Case 'init-database.sql creates the non-superuser owner and its database' {
        & docker cp (Join-Path $package 'deploy\init-database.sql') ($container + ':/tmp/init-database.sql') | Out-Null
        & docker exec $container psql -U postgres -d postgres -v ON_ERROR_STOP=1 -q -f /tmp/init-database.sql | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'init-database.sql failed' }
        [void](Invoke-ContainerSql ("ALTER ROLE dentallab PASSWORD '" + $appPassword + "'"))
        Assert-True ((Invoke-ContainerSql "SELECT rolsuper OR rolcreatedb OR rolcreaterole FROM pg_roles WHERE rolname = 'dentallab'") -eq 'f') 'role privileges'
        Assert-True ((Invoke-ContainerSql "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = 'dentallab'") -eq 'dentallab') 'database owner'
    }
    Test-Case 'the migration bundle applies every migration with only --connection (no settings files next to it)' {
        $empty = Join-Path $root 'bundle-cwd'
        New-Item -ItemType Directory -Force -Path $empty | Out-Null
        Push-Location $empty
        try { Invoke-MigrationBundle -BundlePath (Join-Path $package 'migrations\efbundle.exe') -ConnectionString $cs *> (Join-Path $root 'bundle-1.log') }
        finally { Pop-Location }
        Assert-True ((& $historyCount) -eq $expectedMigrations) ("history rows: " + (& $historyCount) + ", expected $expectedMigrations")
        $foreign = Invoke-ContainerSql "SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') AND tableowner <> 'dentallab'" 'dentallab'
        Assert-True ($foreign -eq '0') "tables not owned by dentallab: $foreign"
        Assert-True (-not ((Get-Content -LiteralPath (Join-Path $root 'bundle-1.log') -Raw) -match [regex]::Escape($appPassword))) 'password in bundle output'
    }
    Test-Case 'running the same bundle again changes nothing (app-only rollback/redeploy safety)' {
        Invoke-MigrationBundle -BundlePath (Join-Path $package 'migrations\efbundle.exe') -ConnectionString $cs *> (Join-Path $root 'bundle-2.log')
        Assert-True ((& $historyCount) -eq $expectedMigrations) 'history changed'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'bundle-2.log') -Raw) -match 'No migrations were applied|already up to date') 'no-op message'
    }
    $dump = $null
    Test-Case 'pre-deployment dump with the native client tools, checked with pg_restore --list' {
        $script:dump = Invoke-PreDeployDump -ConnectionString $cs -PostgresBin $PostgresBin -OutputDirectory (Join-Path $root 'data\backups\predeploy') -Label 'api-test' 6>$null
        Assert-True ((Get-Item -LiteralPath $script:dump).Length -gt 0) 'empty dump'
        Assert-True ($null -eq $env:PGPASSWORD) 'PGPASSWORD left in the environment'
    }
    Test-Case 'manual full recovery (runbook): recreate the database and restore the pre-deployment dump' {
        [void](Invoke-ContainerSql 'CREATE TABLE public.t33_after_deploy (id int)' 'dentallab')
        [void](Invoke-ContainerSql 'ALTER TABLE public.t33_after_deploy OWNER TO dentallab' 'dentallab')
        [void](Invoke-ContainerSql 'DROP DATABASE dentallab WITH (FORCE)')
        [void](Invoke-ContainerSql "CREATE DATABASE dentallab OWNER dentallab ENCODING 'UTF8' TEMPLATE template0")
        [void](Invoke-ContainerSql 'REVOKE ALL ON DATABASE dentallab FROM PUBLIC')
        $env:PGPASSWORD = $appPassword
        try {
            & (Join-Path $PostgresBin 'pg_restore.exe') --host 127.0.0.1 --port $Port --username dentallab --dbname dentallab --no-password --exit-on-error $script:dump
            if ($LASTEXITCODE -ne 0) { throw "pg_restore failed ($LASTEXITCODE)" }
        }
        finally { Remove-Item Env:\PGPASSWORD }
        Assert-True ((& $historyCount) -eq $expectedMigrations) 'history after restore'
        Assert-True ((Invoke-ContainerSql "SELECT to_regclass('public.t33_after_deploy') IS NULL" 'dentallab') -eq 't') 'post-deployment change still present'
        $triggers = Invoke-ContainerSql "SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal" 'dentallab'
        Assert-True ([int]$triggers -ge 11) "raw-SQL triggers after restore: $triggers"
    }
    Test-Case 'evidence: pg_restore --clean --if-exists (ADR 0005 wording) keeps objects created after the dump' {
        # Simulates a migration that created a new schema and table after the pre-deployment dump.
        [void](Invoke-ContainerSql 'SET ROLE dentallab; CREATE SCHEMA t33_new; CREATE TABLE t33_new.added_by_migration (id int)' 'dentallab')
        $env:PGPASSWORD = $appPassword
        try {
            & (Join-Path $PostgresBin 'pg_restore.exe') --host 127.0.0.1 --port $Port --username dentallab --dbname dentallab --no-password --clean --if-exists --exit-on-error $script:dump
            if ($LASTEXITCODE -ne 0) { throw "pg_restore --clean failed ($LASTEXITCODE)" }
        }
        finally { Remove-Item Env:\PGPASSWORD }
        Assert-True ((& $historyCount) -eq $expectedMigrations) 'history restored'
        Assert-True ((Invoke-ContainerSql "SELECT to_regclass('t33_new.added_by_migration') IS NOT NULL" 'dentallab') -eq 't') 'expected the leftover table to remain'
        Write-Host '        confirmed: the restored history no longer lists the migration, but its table remains (a redeploy would fail)'
        [void](Invoke-ContainerSql 'DROP SCHEMA t33_new CASCADE' 'dentallab')
    }

    Write-Host 'Published API in Production (Kestrel, no IIS)'
    $app = Join-Path $package 'app'
    $dataRoot = Join-Path $root 'data'
    New-Item -ItemType Directory -Force -Path (Join-Path $dataRoot 'config') | Out-Null
    Write-Utf8File -Path (Join-Path $dataRoot 'config\appsettings.Secrets.json') -Content (([ordered]@{
                ConnectionStrings = [ordered]@{ DentalLab = $cs }
                Cors              = [ordered]@{ AllowedOrigins = @('https://dentallab.lan') }
            }) | ConvertTo-Json -Depth 4)
    $base = "http://127.0.0.1:$HttpPort"
    $startApi = {
        param([string] $Suffix)
        $saved = @{ E = $env:ASPNETCORE_ENVIRONMENT; D = $env:Storage__DataRoot; U = $env:ASPNETCORE_URLS }
        try {
            $env:ASPNETCORE_ENVIRONMENT = 'Production'
            $env:Storage__DataRoot = $dataRoot
            $env:ASPNETCORE_URLS = "http://127.0.0.1:$HttpPort;https://127.0.0.1:$HttpsPort"
            $p = Start-Process -FilePath (Join-Path $app 'DentalLab.Api.exe') -WorkingDirectory $app -PassThru -NoNewWindow `
                -RedirectStandardOutput (Join-Path $root "api-$Suffix.out.log") -RedirectStandardError (Join-Path $root "api-$Suffix.err.log")
        }
        finally { $env:ASPNETCORE_ENVIRONMENT = $saved.E; $env:Storage__DataRoot = $saved.D; $env:ASPNETCORE_URLS = $saved.U }
        for ($i = 0; $i -lt 60; $i++) {
            try { if ((Send-Request GET "$base/health").Status -eq 200) { return $p } } catch { }
            if ($p.HasExited) { throw "The API exited with code $($p.ExitCode) (see api-$Suffix.*.log)." }
            Start-Sleep -Seconds 1
        }
        throw 'The API did not answer /health within 60 seconds.'
    }
    $apiProcess = & $startApi 'first'

    Test-Case '/health and /health/ready return 200' {
        Assert-True ((Send-Request GET "$base/health").Status -eq 200) '/health'
        Assert-True ((Send-Request GET "$base/health/ready").Status -eq 200) '/health/ready'
    }
    Test-Case 'security headers on API responses (T32)' {
        $r = Send-Request GET "$base/health"
        Assert-True ($r.Headers['X-Content-Type-Options'] -eq 'nosniff') 'nosniff'
        Assert-True ($r.Headers['X-Frame-Options'] -eq 'DENY') 'X-Frame-Options'
        Assert-True ($r.Headers['Referrer-Policy'] -eq 'no-referrer') 'Referrer-Policy'
        Assert-True ($r.Headers['Content-Security-Policy'] -like "default-src 'none'*") 'CSP'
        Assert-True ($r.Headers['Cache-Control'] -like '*no-store*') 'no-store'
        Assert-True ([bool]$r.Headers['X-Correlation-ID']) 'X-Correlation-ID'
    }
    Test-Case 'unauthenticated API call: 401 ProblemDetails with a correlation id' {
        $r = Send-Request GET "$base/api/auth/me"
        Assert-True ($r.Status -eq 401) "status $($r.Status)"
        Assert-True ($r.Headers['Content-Type'] -like 'application/problem+json*') 'content type'
        Assert-True ($r.Content -match '"correlationId"') 'correlationId'
    }
    Test-Case 'unknown route: 404 ProblemDetails; no OpenAPI document in Production' {
        $r = Send-Request GET "$base/api/t33-does-not-exist"
        Assert-True ($r.Status -eq 404 -and $r.Headers['Content-Type'] -like 'application/problem+json*') "unknown route $($r.Status)"
        Assert-True ((Send-Request GET "$base/openapi/v1.json").Status -eq 404) 'OpenAPI exposed'
    }
    Test-Case 'CORS: only the configured frontend origin, with credentials' {
        $ok = Send-Request OPTIONS "$base/api/auth/login" @{ Origin = 'https://dentallab.lan'; 'Access-Control-Request-Method' = 'POST'; 'Access-Control-Request-Headers' = 'content-type,x-xsrf-token' }
        Assert-True ($ok.Headers['Access-Control-Allow-Origin'] -eq 'https://dentallab.lan') 'allowed origin'
        Assert-True ($ok.Headers['Access-Control-Allow-Credentials'] -eq 'true') 'credentials'
        $bad = Send-Request OPTIONS "$base/api/auth/login" @{ Origin = 'https://evil.lan'; 'Access-Control-Request-Method' = 'POST' }
        Assert-True (-not $bad.Headers.ContainsKey('Access-Control-Allow-Origin')) 'foreign origin allowed'
    }
    $keyCount = 0
    Test-Case 'Data Protection keys and logs are written under the data root, not the application folder' {
        $code = & curl.exe -k -s -o NUL -w '%{http_code}' "https://127.0.0.1:$HttpsPort/api/antiforgery/token"
        Assert-True ($code -eq '200') "antiforgery token over https: $code"
        $keys = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'keys') -Filter 'key-*.xml' -ErrorAction SilentlyContinue)
        Assert-True ($keys.Count -ge 1) 'no key in {DataRoot}\keys'
        $script:keyCount = $keys.Count
        Assert-True (@(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'logs') -File -ErrorAction SilentlyContinue).Count -ge 1) 'no log in {DataRoot}\logs'
        Assert-True (@(Get-ChildItem -LiteralPath $app -Recurse -File | Where-Object { $_.Name -like 'key-*.xml' -or $_.Extension -eq '.log' }).Count -eq 0) 'keys or logs in the app folder'
    }
    Test-Case 'logs never contain the database password' {
        $texts = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'logs') -File | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw })
        $texts += @(Get-ChildItem -LiteralPath $root -Filter 'api-*.log' | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw })
        Assert-True (-not (($texts -join "`n") -match [regex]::Escape($appPassword))) 'password found in a log'
    }

    $https = "https://127.0.0.1:$HttpsPort"
    $jar = Join-Path $root 'cookies.txt'
    $adminPassword = 'T33-' + [guid]::NewGuid().ToString('N') + 'Aa1!'
    $curl = {
        # curl.exe over the local https endpoint (-k: Kestrel's development certificate); returns the status code.
        param([string[]] $Arguments)
        $code = & curl.exe -k -s -b $jar -c $jar -o (Join-Path $root 'curl-body.txt') -w '%{http_code}' @Arguments
        return [string]$code
    }
    Test-Case 'New-DentalLabAdministrator.ps1 creates the first administrator once (Production configuration)' {
        $secure = ConvertTo-SecureString $adminPassword -AsPlainText -Force
        & (Join-Path $deploy 'New-DentalLabAdministrator.ps1') -AppRoot (Join-Path $root 'approot') -DataRoot $dataRoot -ApiDirectory $app -UserName 'admin' -Password $secure *> (Join-Path $root 'bootstrap-1.log')
        $second = $false
        try { & (Join-Path $deploy 'New-DentalLabAdministrator.ps1') -AppRoot (Join-Path $root 'approot') -DataRoot $dataRoot -ApiDirectory $app -UserName 'admin2' -Password $secure *> (Join-Path $root 'bootstrap-2.log') }
        catch { $second = $true }
        Assert-True $second 'a second bootstrap succeeded'
        Assert-True ($null -eq $env:Bootstrap__AdminPassword) 'password left in the environment'
        $logs = (Get-ChildItem -LiteralPath $root -Filter 'bootstrap-*.log' | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n"
        Assert-True (-not $logs.Contains($adminPassword)) 'password printed'
    }
    Test-Case 'cross-origin login over https: antiforgery, __Host- cookies, me' {
        Assert-True ((& $curl @("$https/api/antiforgery/token")) -eq '200') 'antiforgery token'
        $token = (Get-Content -LiteralPath (Join-Path $root 'curl-body.txt') -Raw | ConvertFrom-Json).token
        $body = Join-Path $root 'login-body.json'
        Write-Utf8File -Path $body -Content (([ordered]@{ userName = 'admin'; password = $adminPassword }) | ConvertTo-Json)
        try {
            Assert-True ((& $curl @('-H', 'Content-Type: application/json', '--data-binary', "@$body", "$https/api/auth/login")) -eq '400') 'login without the antiforgery header must be 400'
            $headers = Join-Path $root 'login-headers.txt'
            $status = & $curl @('-D', $headers, '-H', 'Content-Type: application/json', '-H', "X-XSRF-TOKEN: $token", '--data-binary', "@$body", "$https/api/auth/login")
            Assert-True ($status -eq '200') "login status $status"
        }
        finally { Remove-Item -LiteralPath $body -Force }
        $setCookie = @(Get-Content -LiteralPath $headers | Where-Object { $_ -match '^set-cookie:\s*__Host-DentalLab\.Auth=' })
        Assert-True ($setCookie.Count -eq 1) 'auth cookie'
        $c = $setCookie[0].ToLowerInvariant()
        Assert-True ($c.Contains('; secure') -and $c.Contains('; httponly') -and $c.Contains('samesite=strict') -and $c.Contains('path=/') -and -not $c.Contains('domain=')) "cookie attributes: $c"
        Assert-True (-not ($c -match 'expires=|max-age=')) 'not a session cookie'
        Assert-True ((& $curl @("$https/api/auth/me")) -eq '200') 'me after login'
    }

    Stop-Process -Id $apiProcess.Id -Force
    $apiProcess.WaitForExit()
    $apiProcess = & $startApi 'second'
    Test-Case 'after a restart the session cookie is still valid (keys persisted in the data root)' {
        Assert-True ((& $curl @("$https/api/auth/me")) -eq '200') 'me after restart'
    }
    Test-Case 'after a restart the same Data Protection keys are used (no new key)' {
        $code = & curl.exe -k -s -o NUL -w '%{http_code}' "https://127.0.0.1:$HttpsPort/api/antiforgery/token"
        Assert-True ($code -eq '200') "antiforgery token: $code"
        $count = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'keys') -Filter 'key-*.xml').Count
        Assert-True ($count -eq $script:keyCount) "key count $($script:keyCount) -> $count"
    }
}
finally {
    if ($apiProcess -and -not $apiProcess.HasExited) { Stop-Process -Id $apiProcess.Id -Force }
    & docker stop $container 2>$null | Out-Null
    $env:PGPASSWORD = $null
}

Write-Host ''
Write-Host ("{0} passed, {1} failed. Files: {2} (the disposable container was stopped and removed)" -f $script:passed, $script:failed.Count, $root)
if ($script:failed.Count) { $script:failed | ForEach-Object { Write-Host ('  - ' + $_) -ForegroundColor Red }; exit 1 }
exit 0
