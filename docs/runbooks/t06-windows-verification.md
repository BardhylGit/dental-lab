# T06 — Verification on the Windows host

Claude Code's container has no Docker Engine and no IIS, so two parts of T06 are verified on the Windows host:

- **Part A:** the PostgreSQL integration tests (Testcontainers, needs Docker Desktop). **Done on 2026-12-04:** 194/194 passed, twice.
- **Part B:** the two-site IIS smoke test (real browser, real IIS, real HTTPS). **Moved to T33** by an approved planning decision (2026-12-04). It is a mandatory T33 acceptance criterion and hasn't been run yet. Run it on T33's real installation.

Run the commands in **PowerShell** on the Windows host, from the repository root. Steps marked **⚠ approval** change the machine; do them only if you approve them. Steps without a mark only read the current state or work inside the repository and the dedicated test folders.

---

## Part A — Full backend test suite (Testcontainers)

Prerequisite: Docker Desktop is running (its licence check is still a deferred decision, D032).

```powershell
cd backend
dotnet tool restore
dotnet build DentalLab.sln
dotnet test DentalLab.sln --logger "console;verbosity=normal"
```

Expected: every test passes, including the PostgreSQL classes `MigrationTests`, `ReadinessTests`, `TransactionAndConstraintTests` and the new `LoginTests` (Identity tables, login, generic failures, lockout, logout, restart, bootstrap, password change).

Afterwards, confirm cleanup (no output expected after ~10 seconds):

```powershell
docker ps -a --filter label=org.testcontainers
```

**Send back:** the four `Passed!/Failed!` summary lines, and the details of any failure.

---

## Part B — IIS smoke test with two sites (T33 acceptance criterion)

The smoke test uses the approved production layout (ADR 0001): a static frontend site and a separate API site, separate app pools, HTTPS with hostnames on one private domain, and native PostgreSQL. Originally an early T06 check, it was moved to T33 (approved planning decision, 2026-12-04). There, steps B2–B4 are replaced by T33's real installation and deployment scripts, and checks 1–21 must all pass with their results reported.

> **T33 (prepared 2026-12-20):** on the T33 installation, do **not** run B2, B3, B4 or B6. Install with `docs/runbooks/t33-installation.md` (database, certificate, `Install-DentalLab.ps1`, both deployment scripts, `New-DentalLabAdministrator.ps1`), then run B1 (or the installer's `-PreflightOnly`) and the browser checks of **B5**, and record each result in `docs/runbooks/t33-verification-checklist.md`, section B3. For check 16, redeploy with `Deploy-DentalLabApi.ps1` instead of `dotnet publish`. The keys folder is `<DataRoot>\keys`.

### B1. Read-only prerequisite check

```powershell
# Run in an elevated PowerShell (reads only)
Get-WindowsOptionalFeature -Online -FeatureName IIS-WebServerRole, IIS-ApplicationInit, IIS-StaticContent | Select-Object FeatureName, State
Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll"              # .NET Hosting Bundle (ANCM V2)
Test-Path "$env:SystemRoot\System32\inetsrv\rewrite.dll"                                 # IIS URL Rewrite Module
dotnet --list-runtimes | Select-String 'Microsoft.AspNetCore.App 9.0'
Get-Service postgresql* | Select-Object Name, Status
Get-Content "$env:SystemRoot\System32\drivers\etc\hosts" | Select-String 'dentallab'
Get-ChildItem Cert:\LocalMachine\My | Where-Object Subject -like '*dentallab*' | Select-Object Subject, NotAfter
Import-Module WebAdministration; Get-Website | Select-Object Name, State, PhysicalPath
```

**Send back** the output. Anything missing is a prerequisite: IIS role, Application Initialization, the ASP.NET Core 9 Hosting Bundle, URL Rewrite 2.1, PostgreSQL 17 service. I won't assume any of them.

### B2. ⚠ approval — test database on the native PostgreSQL

The API needs a migrated database. This creates the non-superuser `dentallab` user and the `dentallab` database (D029) on **your native PostgreSQL**. Skip this step if you prefer a separate test machine or VM.

```powershell
cd backend\database
psql -U postgres -d postgres -f init-database.sql
psql -U postgres -d postgres -c "\password dentallab"
cd ..
dotnet ef database update --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=<the password you set>"
```

### B3. ⚠ approval — hostnames and certificate

Hostnames used below (examples, configurable): `dentallab.lan` (frontend) and `api.dentallab.lan` (API). Both are subdomains of one private domain, which keeps them same-site (ADR 0001).

```powershell
# Elevated. 1) Hosts entries for this machine only
Add-Content "$env:SystemRoot\System32\drivers\etc\hosts" "`n127.0.0.1 dentallab.lan`n127.0.0.1 api.dentallab.lan"

# 2) Private test CA and one leaf certificate covering both hostnames (D023 approach)
$root = New-SelfSignedCertificate -Subject "CN=DentalLab Test Root CA" -KeyUsage CertSign, CRLSign -KeyExportPolicy Exportable `
        -TextExtension @("2.5.29.19={critical}{text}ca=true") -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddYears(2)
$leaf = New-SelfSignedCertificate -DnsName "dentallab.lan", "api.dentallab.lan" -Signer $root -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddYears(1)
Export-Certificate -Cert $root -FilePath "$env:TEMP\dentallab-test-root.cer" | Out-Null
Import-Certificate -FilePath "$env:TEMP\dentallab-test-root.cer" -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
$leaf.Thumbprint
```

### B4. ⚠ approval — publish and create the two IIS sites

```powershell
# Paths are examples; nothing assumes a drive letter in the application.
$app  = "C:\DentalLabTest\app"; $data = "C:\DentalLabTest\data"
New-Item -ItemType Directory -Force "$app\api", "$app\web", "$data\config", "$data\config\frontend" | Out-Null

# Backend
dotnet publish backend\src\DentalLab.Api -c Release -p:PublishProfile=IIS-win-x64 -o "$app\api"
@'
{
  "ConnectionStrings": { "DentalLab": "Host=localhost;Database=dentallab;Username=dentallab;Password=<the password you set>" },
  "Cors": { "AllowedOrigins": [ "https://dentallab.lan" ] }
}
'@ | Set-Content -Encoding utf8 "$data\config\appsettings.Secrets.json"

# Frontend
cd frontend; npm ci; npm run build; cd ..
Copy-Item -Recurse -Force frontend\dist\* "$app\web"
'{ "apiBaseUrl": "https://api.dentallab.lan" }' | Set-Content -Encoding utf8 "$data\config\frontend\config.json"
Copy-Item "$data\config\frontend\config.json" "$app\web\config.json"

# IIS: two app pools, two sites, HTTPS bindings with SNI
Import-Module WebAdministration
New-WebAppPool DentalLabApi; Set-ItemProperty IIS:\AppPools\DentalLabApi -Name managedRuntimeVersion -Value ""
Set-ItemProperty IIS:\AppPools\DentalLabApi -Name environmentVariables -Value @(
  @{ name = "ASPNETCORE_ENVIRONMENT"; value = "Production" },
  @{ name = "Storage__DataRoot";      value = $data })
New-WebAppPool DentalLabWeb; Set-ItemProperty IIS:\AppPools\DentalLabWeb -Name managedRuntimeVersion -Value ""

New-Website -Name DentalLab.Api -PhysicalPath "$app\api" -ApplicationPool DentalLabApi -HostHeader api.dentallab.lan -Port 443 -Ssl -SslFlags 1
New-Website -Name DentalLab.Web -PhysicalPath "$app\web" -ApplicationPool DentalLabWeb -HostHeader dentallab.lan -Port 443 -Ssl -SslFlags 1
(Get-WebBinding -Name DentalLab.Api -Protocol https).AddSslCertificate("<leaf thumbprint from B3>", "My")
(Get-WebBinding -Name DentalLab.Web -Protocol https).AddSslCertificate("<leaf thumbprint from B3>", "My")

# NTFS: the API pool needs Modify on the data root (keys, logs); nothing else is required for the smoke test.
icacls $data /grant "IIS AppPool\DentalLabApi:(OI)(CI)M"
icacls "$app\web" /grant "IIS AppPool\DentalLabWeb:(OI)(CI)RX"

# First administrator: the explicit one-time command (never at startup)
$env:ASPNETCORE_ENVIRONMENT = "Production"; $env:Storage__DataRoot = $data
$env:Bootstrap__AdminUserName = "admin"; $env:Bootstrap__AdminPassword = "<an initial password, 6+ characters>"
& "$app\api\DentalLab.Api.exe" bootstrap-admin
Remove-Item Env:Bootstrap__AdminPassword, Env:Bootstrap__AdminUserName
```

### B5. Browser checks (no machine changes)

Use Edge or Chrome. For each check, note the result.

| # | Check | How | Expected |
|---|---|---|---|
| 1 | Frontend starts with runtime config | Open `https://dentallab.lan` | Home page in Albanian, no certificate warning |
| 2 | Deep link | Open `https://dentallab.lan/orders/ORD-2026-00001` | The app's in-layout 404 page (not an IIS error) |
| 3 | Missing file stays 404 | Open `https://dentallab.lan/assets/missing-abc12345.js` | HTTP 404, not the app |
| 4 | Config caching | DevTools → Network, reload, select `config.json` | `Cache-Control: no-store`; `index.html`: `no-cache`; `/assets/*`: `max-age=31536000, immutable` |
| 5 | API health | Open `https://api.dentallab.lan/health/ready` | `Healthy` |

Then, on the `https://dentallab.lan` tab, open DevTools → **Console** and paste:

```js
const api = 'https://api.dentallab.lan';
const token = async () => (await (await fetch(`${api}/api/antiforgery/token`, { credentials: 'include' })).json()).token;
const post = async (path, body, t) => fetch(`${api}${path}`, { method: 'POST', credentials: 'include', redirect: 'manual',
  headers: { 'Content-Type': 'application/json', ...(t ? { 'X-XSRF-TOKEN': t } : {}) }, body: JSON.stringify(body ?? {}) });
const show = async (label, r) => console.log(label, r.status, r.headers.get('X-Correlation-ID'), r.type, await r.text());

await show('6 me before login (expect 401 ProblemDetails, no redirect):', await fetch(`${api}/api/auth/me`, { credentials: 'include', redirect: 'manual' }));
await show('7 login without token (expect 400 antiforgery_validation_failed):', await post('/api/auth/login', { userName: 'admin', password: 'x' }));
await show('8 wrong password (expect 401 invalid_credentials):', await post('/api/auth/login', { userName: 'admin', password: 'wrong-password' }, await token()));
const anonymousToken = await token();
await show('9 login (expect 200, mustChangePassword true):', await post('/api/auth/login', { userName: 'admin', password: '<initial password>' }, anonymousToken));
await show('10 me after login (expect 200):', await fetch(`${api}/api/auth/me`, { credentials: 'include' }));
await show('11 the anonymous token after login (expect 400 antiforgery_validation_failed):', await post('/api/auth/logout', {}, anonymousToken));
```

Then check the cookies under DevTools → **Application → Cookies → `https://api.dentallab.lan`**:

| # | Expected |
|---|---|
| 12 | `__Host-DentalLab.Auth`: HttpOnly ✓, Secure ✓, SameSite Strict, no Domain (host-only), Expires "Session" |
| 13 | `__Host-DentalLab.Antiforgery`: HttpOnly ✓, Secure ✓, SameSite Strict, no Domain |
| 14 | Under `https://dentallab.lan` there are **no** DentalLab cookies (host-only on the API) |

**Data Protection persistence**, in an elevated PowerShell while the browser stays signed in:

```powershell
Restart-WebAppPool DentalLabApi                                                        # 15: recycle
dotnet publish backend\src\DentalLab.Api -c Release -p:PublishProfile=IIS-win-x64 -o "C:\DentalLabTest\app\api"   # 16: redeploy
Get-ChildItem C:\DentalLabTest\data\keys                                               # key-*.xml present, outside the app folder
```

After each of 15 and 16, run in the console again:

```js
await show('me after recycle/redeploy (expect 200):', await fetch(`${api}/api/auth/me`, { credentials: 'include' }));
```

Finally:

```js
await show('17 change password (expect 204):', await post('/api/auth/change-password', { currentPassword: '<initial password>', newPassword: '<a new password>' }, await token()));
await show('18 logout (expect 204):', await post('/api/auth/logout', {}, await token()));
await show('19 me after logout (expect 401):', await fetch(`${api}/api/auth/me`, { credentials: 'include' }));
```

**Foreign origin (20):** open a new tab with `about:blank` (an opaque origin), open DevTools → Console and run:

```js
fetch('https://api.dentallab.lan/api/auth/me', { credentials: 'include' }).then(r => console.log('NOT blocked', r.status), e => console.log('blocked:', e.message));
```

Expected: `blocked` and a CORS error in the console.

**Login without internet (21):** disconnect the network adapter that leads to the internet (keep the local hosts entries) and repeat checks 9–10.

**Send back:** the console output, screenshots or notes for checks 1–21, and the result of B1.

### B6. ⚠ approval — cleanup after the smoke test

```powershell
Import-Module WebAdministration
Remove-Website DentalLab.Api; Remove-Website DentalLab.Web
Remove-WebAppPool DentalLabApi; Remove-WebAppPool DentalLabWeb
Remove-Item -Recurse -Force C:\DentalLabTest
# Optional: remove the hosts lines, the test certificates (LocalMachine\My and \Root) and the test database.
```
