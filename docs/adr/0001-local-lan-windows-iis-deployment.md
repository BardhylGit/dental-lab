# ADR 0001 — Local LAN deployment on Windows and IIS

- **Status:** Accepted (2026-11-29, T01).
  - Amended 2026-11-29: the .NET 9 Hosting Bundle (backlog v1.2).
  - **Amended 2026-11-30: independent frontend and backend IIS sites** (backlog v1.3), replacing the single combined site.
  - The exact Windows edition and the hardware are deferred to T33.
- **Decisions:** D022, D023, D027, D028 (paths), D030, D031 (firewall/maintenance context)

## Context
A single dental laboratory runs the system on one on-premise machine. Several employees use it at the same time from browsers on the lab LAN. It must work fully without internet as long as the server and the LAN are up.

The production platform is **Windows + Microsoft IIS**, with PostgreSQL installed natively. Production must not depend on Docker, Docker Compose, Linux or Nginx.

The backend (ASP.NET Core Web API) and the frontend (React SPA) are **independent applications**. Each is built, deployed and rolled back separately, and they are hosted as **two IIS sites on the same server**.

## Decision

### Topology
```mermaid
flowchart LR
    subgraph LAN["Lab LAN (Private network profile)"]
        C["Browsers on PCs / tablets<br/>trust private root CA"]
    end
    subgraph Server["Windows server"]
        WEB["IIS site DentalLab.Web<br/>https://dentallab.lan<br/>static files + URL Rewrite SPA fallback<br/>app pool DentalLabWeb"]
        API["IIS site DentalLab.Api<br/>https://api.dentallab.lan<br/>ASP.NET Core Module V2, in-process<br/>app pool DentalLabApi"]
        API -->|localhost:5432| PG[("PostgreSQL<br/>Windows Service")]
        API --> DATA["Data root (configurable)<br/>files, keys, config, logs"]
    end
    C -->|"HTTPS: load SPA"| WEB
    C -->|"HTTPS + cookies + CORS: /api/*"| API
```

The hostnames are examples. Both are configurable.

### Two applications, two sites
- **Backend site (`DentalLab.Api`):**
  - Hosts only the ASP.NET Core Web API. Endpoints stay under `/api` (plus health endpoints).
  - It **doesn't serve the React application**, doesn't hold frontend build artifacts in `wwwroot`, and has no SPA fallback routing. An unknown route returns a 404 ProblemDetails.
- **Frontend site (`DentalLab.Web`):**
  - IIS serves the compiled SPA as **static files**. Nothing runs server-side.
  - Client-side routes fall back to `index.html` through an **IIS URL Rewrite** rule shipped as `web.config` in the frontend build: any request that isn't an existing file or directory is rewritten to `/index.html`.
  - Hashed assets get long-lived immutable caching. `index.html` and `config.json` get `no-cache`.
- **Runtime frontend configuration:**
  - The API base URL (for example `https://api.dentallab.lan`) is read at startup from `config.json` served by the frontend site. One build therefore works for any hostname.
  - The master copy lives in `<DataRoot>\config\frontend\config.json`, and the frontend deployment copies it into the site (ADR 0005).
- **Cross-origin rules:**
  - The two origins differ, so the API uses an explicit CORS allow-list with credentials (ADR 0003).
  - **Both hostnames must be subdomains of one private domain** (for example `dentallab.lan` and `api.dentallab.lan`). That keeps them *same-site*, which `SameSite` cookies require.
  - Access by bare IP address, or mixing an IP with a hostname, is **not supported**: it would make the two origins cross-site and break authentication.
- **Independence:**
  - Building, publishing or deploying the backend never requires Node.js or the frontend.
  - Building the frontend never requires building the backend.
  - The two applications communicate only through the REST API. The frontend has no database access.

### Prerequisites (installed from offline media)
1. **The IIS role:** Static Content, Default Document, HTTP Errors, Request Filtering and **Application Initialization**, plus the management tools and the `WebAdministration` PowerShell module. Unneeded features stay disabled (WebDAV, ASP.NET 4.x, CGI, directory browsing).
2. **The IIS URL Rewrite Module 2.1**, a free Microsoft module, for SPA routing on the frontend site.
3. **The ASP.NET Core .NET 9 Hosting Bundle** (the last released 9.0.x patch), installed *after* IIS. If IIS features are added later, repair the bundle.
   - The API targets `net9.0` and is published framework-dependent for `win-x64`.
   - .NET 9 has been out of Microsoft support since 2026-11-10. This is an accepted risk; see ADR 0002.
4. **PostgreSQL** through the native Windows installer, running as a Windows Service with automatic start and listening on `localhost` only (ADR 0003, D029).

Node.js isn't installed on the server. The frontend is deployed as prebuilt static files.

### Application pools (D027)
| Setting | `DentalLabApi` (backend) | `DentalLabWeb` (frontend) |
|---|---|---|
| Hosting | In-process (`AspNetCoreModuleV2`) | Static files only |
| .NET CLR version | No Managed Code | No Managed Code |
| Identity | ApplicationPoolIdentity (`IIS AppPool\DentalLabApi`) | ApplicationPoolIdentity (`IIS AppPool\DentalLabWeb`) |
| Worker processes | 1 (no web garden) | Default |
| Start mode / preload | `AlwaysRunning`, `preloadEnabled=true` where supported | Default (on demand) |
| Idle timeout | 0 | Default |
| Periodic recycling | Disabled (no regular time interval) | Default |

The backend still has to tolerate recycles and restarts. All background work is restart-safe (ADR 0004, PDF recovery).

### Filesystem layout
The application directories and persistent data are kept apart. **Every path is configurable, and no drive letter is assumed.** The examples use `<AppRoot>` and `<DataRoot>`.

| Path | Contents | Access | Notes |
|---|---|---|---|
| `<AppRoot>\api\` | Published API (backend IIS physical path, fixed) | `DentalLabApi`: Read & Execute | No persistent data, secrets, keys or frontend files |
| `<AppRoot>\web\` | Built SPA + `web.config` + deployed `config.json` (frontend IIS physical path, fixed) | `DentalLabWeb`: Read | No secrets. Fully replaced on each frontend deployment |
| `<AppRoot>\packages\api\` | Backend release packages (current + previous) | Administrators only | |
| `<AppRoot>\packages\web\` | Frontend release packages (current + previous) | Administrators only | |
| `<DataRoot>\config\` | External API secrets file; `frontend\config.json` (master copy, no secrets) | `DentalLabApi`: Read (secrets file) | Never in Git, outside both webroots |
| `<DataRoot>\keys\` | Data Protection keys | `DentalLabApi`: Modify | Outside the deployment directories |
| `<DataRoot>\files\` | Documents, attachments, settings (logo) | `DentalLabApi`: Modify | Write-once files |
| `<DataRoot>\logs\` | API and deployment logs | `DentalLabApi`: Modify | |
| `<DataRoot>\backups\predeploy\` | Pre-deployment dumps (backend only) | Administrators only | Included in the backup |

Inheritance from `Users` is removed on `<DataRoot>`. Administrators keep Full Control. The frontend app pool has **no** access to `<DataRoot>`. A dedicated maintenance account gets only the access listed in ADR 0005.

### Network and HTTPS (D023)
- **Private CA:**
  - A private root CA is created with built-in PowerShell (`New-SelfSignedCertificate`).
  - One leaf certificate has SANs for **both hostnames** (frontend and API) and sits in `LocalMachine\My`.
  - Both sites bind it on 443 using **host headers and SNI**.
- **Client trust:** the root certificate is installed in the Trusted Root store on each client device (by GPO if a domain exists, otherwise manually). The root private key is kept **offline**, not on the server.
- **Renewal:** the leaf renewal procedure is documented, and a scheduled task checks expiry (D031). Compatibility is verified on the lab's actual client devices (desktop browsers, and tablets or phones if used).
- **TLS and headers:**
  - TLS 1.2+ only.
  - HSTS with a modest max-age on both sites, once the client certificates are verified.
  - The `Server` and `X-Powered-By` headers are removed.
- **Hostnames:** both resolve to the server's static IP through the router's DNS or hosts entries.
- **Windows Firewall:**
  - Inbound TCP 443 is allowed only from the local subnet, on the Private/Domain profiles. One rule serves both sites.
  - **No** inbound rule exists for PostgreSQL.
  - Remote administration, if any, is restricted to admin hosts.

### Offline operation
- No CDN, remote fonts, remote assets or online licence checks at runtime, in either application.
- Installers (Hosting Bundle, URL Rewrite, PostgreSQL, restic) are kept on offline media.

### Implementation (T33, prepared 2026-12-20)
- Scripts in `deploy/windows/` (`Install-DentalLab.ps1`, `Deploy-DentalLabApi.ps1`, `Deploy-DentalLabWeb.ps1`, `New-DentalLabAdministrator.ps1`, packaging scripts); each release package carries its own copy.
- Procedures: `docs/runbooks/t33-installation.md` (including the private CA commands), `t33-deployment-and-rollback.md`, `t33-verification-checklist.md`.
- The installer applies this ADR's pools, sites, SNI bindings, layout and NTFS table (the frontend pool gets Read on `web`), adds one 443 LAN rule and disables IIS's built-in "World Wide Web Services" rules; TLS 1.0/1.1 are disabled only on request (`-DisableLegacyTls`). Pending decisions: decision log "IIS deployment (T33)".

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| Linux + Docker Compose + Nginx (the original baseline) | Production platform confirmed as Windows/IIS |
| Windows + Docker Desktop | Unsuitable for an unattended server; extra licensing; a container runtime isn't needed |
| Out-of-process hosting (IIS → Kestrel proxy) | An extra hop and more configuration with no requirement for it |
| **One combined site, SPA served by ASP.NET Core (the original T01 decision)** | Superseded on 2026-11-30: the frontend and backend must be built, deployed and rolled back independently |
| Reverse proxy, API gateway or BFF to keep a single origin | Extra infrastructure only to connect the apps; excluded |
| A path-based split on one site (`/` static, `/api` app) | Couples the two deployments and IIS configuration; doesn't meet the independence requirement |
| Self-signed certificate per site | Browser warnings, and a poor fit with Secure cookies |
| Public domain + Let's Encrypt | Renewal needs internet |
| Active Directory Certificate Services | Requires a domain and a CA server; excessive for one lab |

## Consequences
- **Positive:**
  - Each application is deployed and rolled back independently, so a frontend fix needs no database backup or migration.
  - The backend toolchain doesn't need Node.js.
  - No container runtime or proxy runs in production.
- **Negative:**
  - Two sites, two app pools, two deployment procedures, and an IIS add-on (URL Rewrite).
  - CORS and cross-origin cookie configuration must be correct (ADR 0003).
  - Two hostnames need DNS or hosts entries, and the certificate must cover both.
  - Independent versions require attention to API compatibility (ADR 0005).
  - Each client device must trust the private root CA once.
  - The single server is a single point of failure, mitigated by backups, a UPS and a documented restore (ADR 0005).
- **Constraints for code:**
  - No hard-coded paths, hostnames or origins.
  - Use the `Europe/Tirane` IANA time zone through .NET (ICU on Windows), independent of the server's time zone setting.
  - Request-size limits must be set in both IIS (`maxAllowedContentLength`) and the application for upload endpoints (T18).

## Related tasks
T02 (backend solution, publish profile, `web.config`), T04 (API-only routing, CORS), T05 (independent frontend, runtime config, IIS `web.config` for SPA fallback), T06 (cross-origin cookies and antiforgery), T18 (upload limits), T32 (hardening of both sites), T33 (installation and two deployments, plus the two-site IIS authentication smoke test moved from T06), T35 (end-to-end across both sites).
