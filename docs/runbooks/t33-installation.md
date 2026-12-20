# Runbook: server installation (T33)

Installs DentalLab on one Windows server from offline media: prerequisites, PostgreSQL, the private CA
certificate, IIS (two sites), folders and permissions, firewall, both applications and the first
administrator. Decisions: D022, D023, D027–D030; ADR 0001, 0003, 0005.

The scripts live in `deploy/windows/` and are shipped inside both release packages (`deploy\` folder).
Run every script in an **elevated Windows PowerShell 5.1** (`Run as administrator`), as
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File <script> ...` (the bypass applies to that process only).

Example values used below (all configurable; no drive letter is assumed by the application):

| Value | Example |
|---|---|
| `<AppRoot>` | `C:\DentalLab` |
| `<DataRoot>` | `D:\DentalLabData` (another volume when available) |
| Frontend host | `dentallab.lan` |
| API host | `api.dentallab.lan` |
| PostgreSQL bin | `C:\Program Files\PostgreSQL\17\bin` |

## 0. Decisions needed before installation

| Decision | Status | Proposal |
|---|---|---|
| Windows edition (D022) | **Open, needs approval** | Windows Server 2022 or 2025 Standard. Windows 10/11 Pro also runs IIS 10, but limits IIS to 10 simultaneous requests and has client-oriented update and sleep behaviour |
| Server hardware (D022) | **Open, needs approval** | 64-bit, 4+ cores, 16 GB RAM, SSD; a second volume for `<DataRoot>`; UPS; static IP on the lab LAN |
| Host names | Examples above | Two subdomains of one private domain; both resolve to the server's static IP (router DNS, or hosts entries on every client) |

## 1. Offline media (prepare on a machine with internet)

- The ASP.NET Core **.NET 9 Hosting Bundle**, latest 9.0.x patch (`dotnet-hosting-9.0.x-win.exe`). .NET 9 is out of support (accepted risk).
- **IIS URL Rewrite Module 2.1** x64 (`rewrite_amd64_en-US.msi`).
- **PostgreSQL 17** Windows x64 installer (latest 17.x).
- The release packages `DentalLab.Api-<v>.zip` and `DentalLab.Web-<v>.zip`, each with its `.sha256` file and completed release notes.
- The private CA root certificate `DentalLab-Root-CA.cer` (public part) and the server certificate `.pfx` (section 4).
- Keep a copy of this media; ADR 0005's disaster recovery reuses it.

Check every package before use: `(Get-FileHash <zip> -Algorithm SHA256).Hash` must equal the value in `<zip>.sha256` and in the release notes.

## 2. Windows

1. Static IP on the lab LAN; the network profile of that adapter is **Private** (`Get-NetConnectionProfile`).
2. Windows Update: restart outside working hours; no sleep or hibernation on the server.
3. Time is synchronised (business dates use Europe/Tirane through .NET, independent of the Windows time zone).

## 3. PostgreSQL 17 (D029)

1. Install PostgreSQL 17 from the offline installer: service with automatic start, port 5432, superuser `postgres` with a strong password (keep it in the lab's password store; it's needed for installation and database recovery only).
2. In the data directory:
   - `postgresql.conf`: `listen_addresses = 'localhost'`, `password_encryption = scram-sha-256`.
   - `pg_hba.conf`: only local entries, all `scram-sha-256`:
     ```
     host    all    all    127.0.0.1/32    scram-sha-256
     host    all    all    ::1/128         scram-sha-256
     ```
     Remove every other `host` line (no `trust`, no LAN ranges).
   - Restart the service (`Restart-Service postgresql-x64-17`).
3. Create the application user and database (from the API package's `deploy\` folder):
   ```
   & "C:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -d postgres -f .\deploy\init-database.sql
   ```
   The role's password is set **after** `Install-DentalLab.ps1` has written the secrets file (section 5, step 5): `Set-DentalLabDatabasePassword.ps1` applies it.

   **Password rule (approved 2026-12-20 for the MVP):** the `dentallab` password is generated at random by the installer: 40 characters from `A-Z a-z 0-9 - _ . ~ ! @ # * +` (policy: 32–128 such characters). The migration bundle receives the connection string as one command-line argument, which Windows PowerShell 5.1 can't pass with quotes, so other characters are refused before anything runs. Never reuse the value exposed in the Git history (decision log, "Credential rotation").
4. Do **not** create a firewall rule for 5432.

## 4. Private CA and the server certificate (D023)

Do this on an administrator workstation (or on the server, then remove the root key as in step 5). One leaf certificate covers both host names.

```powershell
# 1. Root CA (10 years), in the current user's store
$root = New-SelfSignedCertificate -Type Custom -Subject 'CN=DentalLab Private Root CA' `
    -KeyUsage CertSign, CRLSign, DigitalSignature -KeyUsageProperty Sign -KeySpec Signature `
    -KeyAlgorithm RSA -KeyLength 4096 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -NotAfter (Get-Date).AddYears(10) -CertStoreLocation Cert:\CurrentUser\My `
    -TextExtension @('2.5.29.19={critical}{text}ca=true&pathlength=0')

# 2. Server certificate (2 years = 730 days; Apple devices accept at most 825), both host names, server authentication only
$leaf = New-SelfSignedCertificate -Type Custom -Subject 'CN=dentallab.lan' -DnsName 'dentallab.lan', 'api.dentallab.lan' `
    -Signer $root -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -NotAfter (Get-Date).AddDays(730) -CertStoreLocation Cert:\CurrentUser\My `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.1')

# 3. Exports (you are prompted for the .pfx passwords)
Export-Certificate -Cert $root -FilePath E:\DentalLab-Root-CA.cer
Export-PfxCertificate -Cert $root -FilePath E:\offline\DentalLab-Root-CA.pfx -Password (Read-Host -AsSecureString 'Root pfx password')
Export-PfxCertificate -Cert $leaf -FilePath E:\DentalLab-Server.pfx -Password (Read-Host -AsSecureString 'Server pfx password')

# 4. Remove both from this machine's store (the root private key lives only on offline media)
Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $root.Thumbprint), ("Cert:\CurrentUser\My\" + $leaf.Thumbprint)
```

5. On the **server**: import the root's public certificate into `LocalMachine\Root` and the server certificate with its key into `LocalMachine\My`:
   ```powershell
   Import-Certificate -FilePath E:\DentalLab-Root-CA.cer -CertStoreLocation Cert:\LocalMachine\Root
   Import-PfxCertificate -FilePath E:\DentalLab-Server.pfx -CertStoreLocation Cert:\LocalMachine\My -Password (Read-Host -AsSecureString)
   ```
   Note the thumbprint (`Get-ChildItem Cert:\LocalMachine\My`). Store `DentalLab-Root-CA.pfx` and its password offline (two copies), never on the server.
6. On **every client device**: install `DentalLab-Root-CA.cer` as a trusted root (Windows: `Import-Certificate ... -CertStoreLocation Cert:\LocalMachine\Root` or certmgr; Firefox uses the Windows store by default (`security.enterprise_roots.enabled`); Android: Settings → Security → Install certificate → CA certificate; iOS/iPadOS: install the profile, then enable it under Settings → General → About → Certificate Trust Settings).
7. **Renewal** (before expiry; the preflight report shows the date; the expiry alert is T34/D031): repeat step 2 with the root imported temporarily from the offline `.pfx`, import the new server certificate, run `Install-DentalLab.ps1` again with the new `-CertificateThumbprint` (it replaces both SNI bindings), then remove the root key again. Clients need nothing while the root stays the same.

## 5. IIS and the server layout (`Install-DentalLab.ps1`)

1. Name resolution: router DNS entries for both host names to the server's static IP (preferred), or hosts entries on each client; on the server itself the script can add them (`-HostsFileAddress <server IP>`).
2. **Preflight (read-only, changes nothing):**
   ```
   .\deploy\Install-DentalLab.ps1 -AppRoot C:\DentalLab -DataRoot D:\DentalLabData -WebHostName dentallab.lan `
       -ApiHostName api.dentallab.lan -CertificateThumbprint <thumbprint> -PreflightOnly
   ```
   It reports Windows edition, CPU/RAM/disk, IIS features, ANCM V2, the ASP.NET Core 9 runtime, URL Rewrite, the certificate (key, both SANs, expiry, chain), the PostgreSQL service, `listen_addresses`, `pg_hba.conf`, inbound rules for 5432, Schannel TLS 1.0/1.1, name resolution, the secrets file and `config.json`.
3. **First run without `-PreflightOnly`:** enables the IIS features (Web Server, Static Content, Default Document, HTTP Errors, Request Filtering, Application Initialization, HTTP Logging, management console and scripting tools). If Windows asks for a restart, restart and run again. The run then **stops** at "Check the prerequisites" until the next step is done.
4. Install, in this order, from the offline media: **URL Rewrite 2.1**, then the **.NET 9 Hosting Bundle** (after IIS; if IIS features are added later, repair the bundle). Then `net stop was /y` and `net start w3svc` (or restart).
5. **Run the script again.** Each step reports what it created or changed; a repeated run changes nothing that is already correct:
   - app pools `DentalLabApi` (No Managed Code, ApplicationPoolIdentity, 1 worker, AlwaysRunning, idle timeout 0, no periodic recycle, `ASPNETCORE_ENVIRONMENT=Production`, `Storage__DataRoot=<DataRoot>`) and `DentalLabWeb` (No Managed Code, ApplicationPoolIdentity);
   - sites `DentalLab.Api` → `<AppRoot>\api` and `DentalLab.Web` → `<AppRoot>\web`, each with exactly one binding `https *:443:<host>` with SNI and the certificate; any other binding (http, other names) on these two sites is removed; preload on the API site; anonymous authentication runs as the app pool identity; no directory browsing;
   - folders and NTFS permissions as in ADR 0001: `<AppRoot>` and `<DataRoot>` without inheritance, Administrators and SYSTEM full control, no Users/Authenticated Users/Everyone; `DentalLabApi`: read & execute on `api` and `config`, modify on `keys`, `files`, `logs`; `DentalLabWeb`: read on `web` only; `packages` and `backups` Administrators only;
   - `<DataRoot>\config\frontend\config.json` with `{"apiBaseUrl": "https://<API host>"}` if missing (never overwritten; an existing file must point to the API host);
   - `<DataRoot>\config\appsettings.Secrets.json` if missing: generates a random 40-character `dentallab` password (not shown, not logged) and writes `ConnectionStrings:DentalLab` (localhost), `Cors:AllowedOrigins` (`https://<frontend host>`) and `AllowedHosts` (exactly the API host name: other `Host` headers get 400); an existing file is only validated (password policy, CORS origin, `AllowedHosts`; never overwritten, values never printed);
   - firewall rule `DentalLab-HTTPS-LAN`: inbound TCP 443 from `LocalSubnet` (or `-FirewallRemoteAddress`) on the Private/Domain profiles. **Existing rules are not changed automatically:** other enabled inbound allow rules for TCP 80/443 (for example IIS's built-in "World Wide Web Services (HTTP/HTTPS Traffic-In)", which allow any address) are listed and the step **stops**. Review them, then disable or restrict them yourself, or run the script again with `-DisableConflictingFirewallRules` to have exactly the listed rules disabled (explicit approval);
   - optional: hosts entries (`-HostsFileAddress`), TLS 1.0/1.1 disabled in Schannel (`-DisableLegacyTls`, needs a restart; see the decisions in the decision log).
   The log is `<DataRoot>\logs\install\install-<timestamp>.log`. If a step fails the script stops and reports; nothing is undone.
   After the first successful run, apply the generated password to the role (prompts for the `postgres` password; only the SCRAM verifier is sent, then it signs in once as `dentallab` to confirm):
   ```
   .\deploy\Set-DentalLabDatabasePassword.ps1 -DataRoot D:\DentalLabData -PostgresBin 'C:\Program Files\PostgreSQL\17\bin'
   ```
6. The **Default Web Site** is not changed by the script. If it binds port 80 or 443 without a host name, stop it or remove its bindings manually (it isn't needed).

## 6. First deployment and the first administrator

1. Backend: `docs/runbooks/t33-deployment-and-rollback.md`, "Deploy the backend". On an empty database the migration bundle creates the whole schema.
2. First administrator (once; fails if any user exists):
   ```
   .\deploy\New-DentalLabAdministrator.ps1 -AppRoot C:\DentalLab -DataRoot D:\DentalLabData -UserName admin
   ```
   The initial password is prompted and must be changed at first sign-in.
3. Frontend: "Deploy the frontend" in the deployment runbook.
4. Run the manual verification checklist: `docs/runbooks/t33-verification-checklist.md`.

## 7. After installation

- Keep the release packages (the scripts keep the current and previous ones in `<AppRoot>\packages\api|web`).
- Set up backups, scheduled maintenance and the administrators' alert: `docs/runbooks/t34-backup-and-restore.md` (T34). Until then the pre-deployment dumps are the only database copies.
