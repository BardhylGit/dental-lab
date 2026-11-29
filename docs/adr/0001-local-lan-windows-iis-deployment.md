# ADR 0001 — Local LAN deployment on Windows and IIS

- **Status:** Accepted (2026-11-29, T01). Amended 2026-11-29: the .NET 9 Hosting Bundle (backlog v1.2). The exact Windows edition and the hardware are deferred to T33.
- **Decisions:** D022, D023, D027, D028 (paths), D031 (firewall/maintenance context)

## Context
A single dental laboratory runs the system on one on-premise machine. Several employees use it at the same time from browsers on the lab LAN. It must work fully without internet as long as the server and the LAN are up. The production platform is confirmed as **Windows + Microsoft IIS**, with PostgreSQL installed natively. Production must not depend on Docker, Docker Compose, Linux or Nginx.

## Decision

### Topology
```mermaid
flowchart LR
    subgraph LAN["Lab LAN (Private network profile)"]
        C[Browsers on PCs / tablets<br/>trust private root CA]
    end
    subgraph Server["Windows server"]
        IIS["IIS website DentalLab<br/>HTTPS binding :443"] --> ANCM["ASP.NET Core Module V2<br/>in-process, app pool DentalLab"]
        ANCM --> APP["ASP.NET Core app<br/>/api + React SPA static files<br/>+ PDF recovery background service"]
        APP -->|localhost:5432| PG[("PostgreSQL<br/>Windows Service")]
        APP --> DATA["Data root (configurable)<br/>files, keys, config, logs"]
    end
    C -->|"HTTPS https://hostname"| IIS
```

### One website, same origin
- A single IIS site hosts the ASP.NET Core application. The compiled React SPA is published into the app's `wwwroot` and served by ASP.NET Core static files.
- API endpoints live under `/api`. Client-side routes fall back to `index.html` for **non-`/api` paths only**; an unknown `/api/*` returns a 404 ProblemDetails.
- Hashed assets are served with long-lived immutable caching, and `index.html` with `no-cache`.
- The frontend and backend share one origin. Authentication uses cookies with antiforgery protection (ADR 0003). No CORS configuration is needed in production.

### Prerequisites (installed from offline media)
1. The IIS role with Static Content, Default Document, Request Filtering and **Application Initialization**, plus the management tools and the `WebAdministration` PowerShell module. Unneeded features stay disabled (WebDAV, ASP.NET 4.x, CGI, directory browsing).
2. The **ASP.NET Core .NET 9 Hosting Bundle** (the last released 9.0.x patch), installed *after* IIS. If IIS features are added later, repair the bundle. The app targets `net9.0` and is published framework-dependent for `win-x64`. .NET 9 is out of Microsoft support since 2026-11-10, an accepted risk; see ADR 0002.
3. PostgreSQL through the native Windows installer, running as a Windows Service with automatic start and listening on `localhost` only (ADR 0003, D029).

### Application pool (D027)
| Setting | Value |
|---|---|
| Hosting model | In-process (`AspNetCoreModuleV2`) |
| .NET CLR version | No Managed Code |
| Identity | ApplicationPoolIdentity (`IIS AppPool\DentalLab`) |
| Worker processes | 1 (no web garden) |
| Start mode / preload | `AlwaysRunning`, `preloadEnabled=true` where supported |
| Idle timeout | 0 |
| Periodic recycling | Disabled (no regular time interval) |

The application still has to tolerate recycles and restarts. All background work is restart-safe (ADR 0004, PDF recovery).

### Filesystem layout
The application directory and persistent data are kept apart. **Every path is configurable, and no drive letter is assumed.** The examples use `<AppRoot>` and `<DataRoot>`.

| Path | Contents | App pool identity | Notes |
|---|---|---|---|
| `<AppRoot>\app\` | Published app + `wwwroot` (the IIS physical path, fixed) | Read & Execute | Contains no persistent data, secrets or keys |
| `<AppRoot>\packages\` | Release packages (current + previous) | none | Administrators only |
| `<DataRoot>\config\` | External production secrets file | Read | Never in Git, outside the webroot |
| `<DataRoot>\keys\` | Data Protection keys | Modify | Outside the deployment directory |
| `<DataRoot>\files\` | Documents, attachments, settings (logo) | Modify | Outside the webroot, write-once files |
| `<DataRoot>\logs\` | Application and deployment logs | Modify | |
| `<DataRoot>\backups\predeploy\` | Pre-deployment dumps | none | Included in the backup |

Inheritance from `Users` is removed on `<DataRoot>`. Administrators keep Full Control. A dedicated maintenance account gets only the access listed in ADR 0005.

### Network and HTTPS (D023)
- **Private CA:** a private root CA created with built-in PowerShell (`New-SelfSignedCertificate`). A leaf certificate with SANs for the LAN hostname and the server IP sits in `LocalMachine\My` and is bound to the site on 443.
- **Client trust:** the root certificate is installed in the Trusted Root store on each client device (by GPO if a domain exists, otherwise manually). The root private key is kept **offline**, not on the server.
- **Renewal:** the leaf renewal procedure is documented, and a scheduled task checks expiry (D031). Compatibility is verified on the lab's actual client devices (desktop browsers, and tablets or phones if used).
- **TLS and headers:** TLS 1.2+ only. HSTS with a modest max-age once the client certificates are verified. The `Server` and `X-Powered-By` headers are removed.
- **Hostname:** resolved by the router's DNS or hosts entries. The server uses a static IP.
- **Windows Firewall:** inbound TCP 443 is allowed only from the local subnet, on the Private/Domain profiles. **No** inbound rule exists for PostgreSQL. Remote administration, if any, is restricted to admin hosts.

### Offline operation
- No CDN, remote fonts, remote assets or online licence checks at runtime.
- Installers (Hosting Bundle, PostgreSQL, restic) are kept on offline media.

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| Linux + Docker Compose + Nginx (the original baseline) | Production platform confirmed as Windows/IIS |
| Windows + Docker Desktop | Unsuitable for an unattended server; extra licensing; a container runtime isn't needed |
| Out-of-process hosting (IIS → Kestrel proxy) | An extra hop and more configuration with no requirement for it |
| Separate sites for the SPA and the API | Needs CORS and cross-origin cookies; more configuration |
| Self-signed certificate per server | Browser warnings, and a poor fit with Secure cookies |
| Public domain + Let's Encrypt | Renewal needs internet |
| Active Directory Certificate Services | Requires a domain and a CA server; excessive for one lab |

## Consequences
- **Positive:** a familiar platform for the lab; one site to configure; same-origin security without CORS; no container runtime in production.
- **Negative:**
  - Installation is a manual, scripted procedure (T33) rather than an image.
  - Each client device must trust the private root CA once.
  - The single server is a single point of failure, mitigated by backups, a UPS and a documented restore (ADR 0005).
- **Constraints for code:**
  - No hard-coded paths.
  - Use the `Europe/Tirane` IANA time zone through .NET (ICU on Windows), independent of the server's time zone setting.
  - Request-size limits must be set in both IIS (`maxAllowedContentLength`) and the application for upload endpoints (T18).

## Related tasks
T02 (publish profile, `web.config`), T04 (SPA/API routing), T05 (SPA served by ASP.NET Core), T06 (HTTPS cookies, early IIS smoke test), T18 (upload limits), T32 (hardening), T33 (installation), T35 (end-to-end on IIS).
