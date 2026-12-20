# T33 verification checklist

Status: **Awaiting Manual Verification** (implementation approved 2026-12-20). Release gates across T33–T35:
`t35-release-acceptance-checklist.md`.

Two kinds of verification:

- **Automated (done on the development machine, no IIS, no change to the machine):** listed in section A with the
  real results. They don't replace the manual checks.
- **Manual (on the real server or a Windows test VM, by the administrator):** section B. Every item starts as
  **Not run**. An item is marked **Passed** only with the evidence written next to it (output, screenshot, note).
  T33's acceptance criteria stay open until the items they depend on have passed.

Example names: `dentallab.lan` (frontend), `api.dentallab.lan` (API), `<AppRoot>`, `<DataRoot>`.

## A. Automated verification (2026-12-20, development machine)

| Script | What it covers | Result |
|---|---|---|
| `deploy/windows/tests/Test-Deployment.ps1` | Syntax and ASCII of every script; no secret printed; D030 step order; no database step in the frontend script; no restore, reverse migration or automatic rollback; path validation; robocopy exit codes and a real `/MIR` on temporary folders (data folder untouched); manifests (tampered, missing, extra files, wrong kind); zip round trip; package store never replaced; deployment state; connection-string parsing and the bundle-argument rule; secrets file; origin and same-site validation; `config.json`; CSP `connect-src` rewrite on the real frontend `web.config`; the step runner stops at the first failure; missing tools; failing bundle | See the T33 report (decision log) |
| `deploy/windows/tests/Test-ReleasePackages.ps1` | Built zips: checksum, manifest, required files, no Development/Local/secrets settings, no frontend files in the API package and no backend files in the frontend package, in-process ANCM web.config without stdout log, Server/X-Powered-By removal, upload limit, CSP and `config.json` no-store in the frontend web.config, scripts identical to the repository | See the T33 report |
| `deploy/windows/tests/Test-DatabaseAndRuntime.ps1` | On a **disposable** PostgreSQL 17 container (never the native service): `init-database.sql`, migration bundle with only `--connection` (twice, second a no-op), pre-deployment dump with the native client tools, the manual recovery procedure, evidence that `--clean --if-exists` leaves new objects; the published API in Production under Kestrel: health, security headers, 401/404 ProblemDetails, no OpenAPI, CORS allow-list, keys and logs under the data root, no password in logs, first administrator via `New-DentalLabAdministrator.ps1`, login with antiforgery and `__Host-` cookie attributes, session and keys kept across a restart | See the T33 report |
| `deploy/windows/tests/Test-BackupAndRestore.ps1` (T34) | The T33 amendments end to end: `Set-DentalLabDatabasePassword.ps1` (SCRAM verifier), `AllowedHosts` (other host names 400), and `Restore-DentalLabDatabase.ps1` (validation, checksum, confirmation, ownership) | See `docs/runbooks/t34-verification-checklist.md` |

Approved on 2026-12-20 (T33 status: awaiting manual verification): `Test-Deployment.ps1` 55/55, `Test-ReleasePackages.ps1` 11/11, `Test-DatabaseAndRuntime.ps1` 17/17 on packages `1.0.0-t33.2`. The T34 runs on later packages are recorded in the T34 checklist.

What the automated checks **cannot** show: IIS behaviour (ANCM, URL Rewrite, bindings, app pools, preload, NTFS with
pool identities), the certificate on real devices, TLS settings, the firewall, other LAN devices, reboot, and operation
without internet. Those are section B.

## B. Manual checks (all Not run)

### B1. Installation (backlog AC "Instalim nga zero")

| # | Check | How | Expected | Status / evidence |
|---|---|---|---|---|
| I1 | Preflight on a clean machine or VM | `Install-DentalLab.ps1 ... -PreflightOnly` | Report printed, nothing changed | Not run |
| I2 | Installation from zero | `docs/runbooks/t33-installation.md` sections 2–6 | Every step OK; log in `<DataRoot>\logs\install` | Not run |
| I3 | Repeatability | Run `Install-DentalLab.ps1` a second time | Every step OK, no change reported | Not run |
| I4 | Windows edition and hardware recorded | Preflight output | Recorded in the decision log | Not run |

### B2. Server configuration and hardening (T32 checks deferred to T33)

| # | Check | How | Expected | Status / evidence |
|---|---|---|---|---|
| H1 | App pools | `Get-ItemProperty IIS:\AppPools\DentalLabApi | Select *` and `appcmd list apppool /config` | API: no managed code, ApplicationPoolIdentity, maxProcesses 1, AlwaysRunning, idleTimeout 0, periodicRestart 0, `ASPNETCORE_ENVIRONMENT=Production`, `Storage__DataRoot`; Web: no managed code | Not run |
| H2 | Bindings | `Get-WebBinding`; `netsh http show sslcert` | Each site exactly one `https *:443:<host>` with SNI (sslFlags 1) and the server certificate; no http binding | Not run |
| H3 | TLS | From a client: `curl.exe -v --tls-max 1.1 https://api.dentallab.lan/health` and with `--tlsv1.2` | TLS 1.0/1.1 refused (only if `-DisableLegacyTls` is approved and applied), TLS 1.2+ accepted | Not run |
| H4 | API response headers over HTTPS | `curl.exe -sI https://api.dentallab.lan/health` | `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Content-Security-Policy: default-src 'none'...`, `Cache-Control: no-store`, `Strict-Transport-Security: max-age=2592000`; **no** `Server`, **no** `X-Powered-By` | Not run |
| H5 | Frontend response headers | `curl.exe -sI https://dentallab.lan/` and `/config.json` | CSP with `connect-src 'self' https://api.dentallab.lan;` (same origin as `config.json`), nosniff, DENY, no-referrer, HSTS; no `Server`/`X-Powered-By`; `config.json` `no-store` | Not run |
| H6 | Frontend verbs | `curl.exe -s -o NUL -w "%{http_code}" -X POST https://dentallab.lan/` | 404 or 405 (verb refused) | Not run |
| H7 | Production environment | `https://api.dentallab.lan/openapi/v1.json` | 404 | Not run |
| H8 | NTFS | `icacls <AppRoot>`, `icacls <AppRoot>\api`, `\web`, `<DataRoot>`, `\config`, `\config\appsettings.Secrets.json`, `\keys`, `\files`, `\logs`, `\backups` | As ADR 0001: no Users/Everyone; `DentalLabWeb` only on `web`; `DentalLabApi` RX on `api`/`config`, M on `keys`/`files`/`logs`; packages and backups Administrators/SYSTEM only | Not run |
| H9 | Firewall | `Get-NetFirewallRule -Name DentalLab-HTTPS-LAN | Get-NetFirewallAddressFilter`; `Get-NetFirewallRule -DisplayGroup 'World Wide Web Services*'` | 443 from LocalSubnet on Private/Domain only; no rule for 5432; conflicting inbound 80/443 rules were listed by the installer and disabled or restricted with the administrator's explicit approval (`-DisableConflictingFirewallRules` or by hand), none changed silently | Not run |
| H12 | Host filtering (`AllowedHosts`) | `curl.exe -s -o NUL -w "%{http_code}" -H "Host: other.lan" https://api.dentallab.lan/health` (from the server, `-k` if needed) and the same with the real host | 400 for another host name, 200 for the API host; the secrets file's `AllowedHosts` is exactly the API host name | Not run |
| H13 | Database password | `Set-DentalLabDatabasePassword.ps1` after installation; `Install-DentalLab.ps1 -PreflightOnly` | "Done: role 'dentallab' signs in"; the secrets file's password meets the policy (32–128 characters of the supported alphabet) | Not run |
| H10 | PostgreSQL exposure | On the server: `netstat -ano | findstr 5432`; from another LAN device: `Test-NetConnection <server IP> -Port 5432` | Listening on 127.0.0.1/::1 only; not reachable from the LAN | Not run |
| H11 | Secrets | `Get-Content <DataRoot>\config\appsettings.Secrets.json` only as administrator; check that no copy exists under `<AppRoot>` | Present only under the data root; ACL as H8 | Not run |

### B3. Two-site IIS smoke test moved from T06 (mandatory)

Run checks **1–21** of `docs/runbooks/t06-windows-verification.md`, section **B5** (browser and console), on this
installation, with the scripts' installation and deployment instead of steps B2–B4 and B6 there. Record each result:

| # | Check | Status / evidence |
|---|---|---|
| 1 | Frontend starts with runtime config, no certificate warning | Not run |
| 2 | Deep link returns the app (in-layout 404 page) | Not run |
| 3 | Missing asset stays 404 | Not run |
| 4 | Cache headers: `config.json` no-store, `index.html` no-cache, `/assets` immutable | Not run |
| 5 | `/health/ready` Healthy | Not run |
| 6 | `me` before login: 401 ProblemDetails, no redirect | Not run |
| 7 | Login without antiforgery token: 400 | Not run |
| 8 | Wrong password: 401 `invalid_credentials` | Not run |
| 9 | Login: 200 | Not run |
| 10 | `me` after login: 200 | Not run |
| 11 | Anonymous token after login: 400 | Not run |
| 12 | `__Host-DentalLab.Auth` attributes | Not run |
| 13 | `__Host-DentalLab.Antiforgery` attributes | Not run |
| 14 | No DentalLab cookie on the frontend origin | Not run |
| 15 | Session valid after `Restart-WebAppPool DentalLabApi` | Not run |
| 16 | Session valid after a backend redeploy (`Deploy-DentalLabApi.ps1` with the same or the next package) | Not run |
| 17 | Change password: 204 | Not run |
| 18 | Logout: 204 | Not run |
| 19 | `me` after logout: 401 | Not run |
| 20 | Foreign origin blocked by CORS | Not run |
| 21 | Login and `me` with the internet disconnected | Not run |

### B4. Operation (backlog ACs)

| # | Check | How | Expected | Status / evidence |
|---|---|---|---|---|
| O1 | Reboot | Restart the server; do not sign in to Windows; open both sites from a client | PostgreSQL and both sites start automatically (API preloaded, `/health/ready` without a prior request); data and files intact; session cookie still valid | Not run |
| O2 | LAN devices | Each device type the lab uses (Windows PCs, tablets/phones if any) with the root CA installed | Both host names open without certificate warnings; login works | Not run |
| O3 | Without internet | Disconnect the router's WAN; use the application (orders, a PDF download, an attachment) | Everything works; no request leaves the LAN (browser DevTools: only the two host names) | Not run |
| O4 | Uploads through IIS | Upload an attachment just below and above `Attachments:MaxFileSizeBytes` | Below: accepted; above: the application's 413 ProblemDetails (not an IIS error page) | Not run |

### B5. Deployments, rollback and recovery (backlog ACs, once on a test VM)

| # | Check | How | Expected | Status / evidence |
|---|---|---|---|---|
| D1 | Independent backend deployment | `Deploy-DentalLabApi.ps1` with a new package | Steps 1–8 OK; the frontend site keeps running (only the API is briefly down) | Not run |
| D2 | Independent frontend deployment | `Deploy-DentalLabWeb.ps1` with a new package | Steps 1–7 OK; no database step; the API keeps running | Not run |
| D3 | A deliberately failing step stops the deployment | E.g. run the backend deployment with `-PostgresBin` pointing to an empty folder (fails in step 1), then with a stopped PostgreSQL service (fails in step 3) | Report with the failed step, completed steps, dump, previous version; nothing else changed; the pool stays as reported | Not run |
| D4 | Frontend rollback | Deploy the previous frontend package | Previous version served; `config.json` and CSP correct | Not run |
| D5 | Backend app-only rollback | Deploy the previous backend package (allowed by the release notes) | Bundle changes nothing; health OK | Not run |
| D6 | Manual database recovery | `t33-deployment-and-rollback.md`, "Manual database recovery" (`Restore-DentalLabDatabase.ps1`), with a pre-deployment dump | Confirmation asked; safety copy taken; database recreated and restored, owned by `dentallab`; previous package running; spot checks match | Not run |
| D7 | CSP follows `config.json` | Change the API host in a test (or inspect the deployed `web.config`) | `connect-src` equals the `apiBaseUrl` origin after each frontend deployment | Not run |
