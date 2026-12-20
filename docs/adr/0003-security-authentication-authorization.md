# ADR 0003 — Security, authentication and authorization

- **Status:** Accepted (2026-11-29, T01). **Amended 2026-11-30:** cross-origin (same-site) cookie authentication, CORS and antiforgery for independent frontend and backend sites (backlog v1.3). **Amended 2026-11-30 (T03):** a single database application user replaces the three database roles (backlog v1.4). **Amended 2026-12-06:** an optional, Development-only `appsettings.Local.json`, and a design-time DbContext factory that reads configuration (D028).
- **Decisions:** D002, D003, D023, D026, D028, D029

## Context
Several employees share one local system that holds financial data and patient references. The UI must never be the security boundary. Permission changes have to take effect immediately. The frontend and the API are separate applications on separate origins (two IIS sites with subdomains of one private domain; ADR 0001), and the system must stay simple.

## Decision

### Authentication
- ASP.NET Core Identity handles password hashing, lockout after failed attempts, and password change.
- The session is an ASP.NET Core Identity **cookie**: `HttpOnly`, `Secure`, `SameSite=Strict`, **host-scoped to the API host** (no `Domain` attribute), with sliding expiration and an absolute lifetime.
  - The cookie is never readable by the frontend. No tokens are kept in `localStorage` or `sessionStorage`.
  - JWT is not used.
- Every state-changing request needs an **antiforgery** token, sent by the SPA in a header (see below).

### Cross-origin, same-site communication
```mermaid
sequenceDiagram
    participant B as Browser (SPA from https://dentallab.lan)
    participant A as API (https://api.dentallab.lan)
    B->>A: GET /api/antiforgery/token (credentials: include)
    A-->>B: token in JSON body + antiforgery cookie (HttpOnly, host-only)
    B->>A: POST /api/auth/login + X-XSRF-TOKEN (preflight checked by CORS)
    A-->>B: auth cookie (HttpOnly, Secure, SameSite=Strict, host-only)
    B->>A: GET /api/antiforgery/token (new token bound to the user)
    B->>A: POST/PUT/DELETE + X-XSRF-TOKEN, cookies sent automatically
```
- **Same-site requirement:**
  - The frontend and API hostnames must be subdomains of one private domain (for example `dentallab.lan` and `api.dentallab.lan`), and both must use HTTPS.
  - The requests are then *cross-origin but same-site*, so browsers send `SameSite=Strict` cookies on the SPA's `fetch` calls.
  - Access by IP address is unsupported, because it makes the two origins cross-site.
- **CORS (API only):**
  - A single named policy with an **explicit allow-list of origins** from configuration (`Cors:AllowedOrigins`: exact scheme + host + port), plus `AllowCredentials`.
  - Only the needed methods and request headers are allowed: `Content-Type`, `X-XSRF-TOKEN`, `Idempotency-Key`, `X-Correlation-ID`.
  - Exposed headers are only what the SPA reads, for example `X-Correlation-ID` and `Content-Disposition`.
  - A wildcard origin (`*`) is **never** used, and origins are never reflected dynamically.
  - Startup fails in Production if the allow-list is empty or contains `*`.
  - CORS is a browser-side relaxation, **not** an authorization mechanism. Every endpoint still enforces authentication, permissions and antiforgery.
- **Frontend requests:**
  - Every API call uses `credentials: 'include'`.
  - The SPA fetches an antiforgery request token from a dedicated API endpoint, which returns it in the JSON body, because the SPA can't read the API host's cookies.
  - The SPA sends that token in the `X-XSRF-TOKEN` header on POST, PUT, PATCH and DELETE.
  - It refreshes the token after login and logout, because antiforgery tokens are bound to the user identity.
- **Antiforgery cookie:** `HttpOnly`, `Secure`, `SameSite=Strict`, and host-scoped to the API.
- **Logout:** the auth cookie is removed and the antiforgery token is re-fetched.
- **Verification:** login, logout, session persistence, rejection of a missing or invalid antiforgery token, and rejection of an origin that isn't allowed.
  - **T06 (done):** covered by integration tests over HTTPS in memory, passing on Windows with Testcontainers.
  - **T33 (pending):** the same checks across the two real HTTPS origins on IIS, moved from T06 by an approved planning decision on 2026-12-04 (`docs/runbooks/t06-windows-verification.md`, Part B).
- The bootstrap administrator is created from a configured secret and must change the password on first use.
- **Implementation (T06):**
  - Endpoints: `GET /api/antiforgery/token` → `{ token }`; `POST /api/auth/login` → the current user; `POST /api/auth/logout` → 204; `GET /api/auth/me`; `POST /api/auth/change-password` → 204.
  - Cookies are named `__Host-DentalLab.Auth` and `__Host-DentalLab.Antiforgery`. The `__Host-` prefix makes browsers enforce host-only, Secure and Path=/.
  - Session parameters, password policy, lockout, generic login failures and the `bootstrap-admin` command are listed in the decision log ("Identity and session parameters").
  - REST semantics: no login or access-denied redirects. Unauthenticated requests get 401 ProblemDetails, forbidden ones 403.
  - The absolute lifetime is enforced by a sign-in timestamp kept in the authentication properties, which survives sliding renewal. After that, Identity's standard security-stamp validator runs.
- A user can be **inactive** (can't log in, can't be assigned new work) or **login-disabled** (`CanLogin = false`). A login-disabled user can't authenticate but can still be assigned to orders (D003).

### Authorization
```mermaid
erDiagram
    USER }o--|| ROLE : "has exactly one"
    ROLE ||--o{ ROLE_PERMISSION : grants
    PERMISSION ||--o{ ROLE_PERMISSION : "defined by application"
```
- Each user has exactly one `RoleId`. Roles are configurable sets of permissions from an application-defined catalog. Final catalog: backlog §5 plus `Orders.Reopen`, `Attachments.View`, `Attachments.Manage`, `Materials.ViewCost`, `Inventory.View`, `Quotations.Issue`, `Quotations.Cancel` and `Payments.Reverse`.
- Every endpoint declares a permission policy. **Deny by default**: an endpoint without a policy fails an architecture or integration test.
- Role names are never used for authorization.
- **Per-request resolution:** on each authenticated request, the authorization handler loads the user's `IsActive`, `CanLogin`, `RoleId` and the role's permissions **from the database**. Changes to permissions, roles or the user's active status apply on the next request.
  - There is **no permission cache** in the MVP; one is added only if measurements show it's needed.
  - Periodic SecurityStamp validation is not relied on alone. The SecurityStamp is still updated on password and role changes.
- The last active user holding `Roles.Manage` + `Users.Manage` can't be deactivated, demoted or have those permissions removed.
- **Implemented in T07** (parameters: decision log, "Roles, permissions and user management parameters (T07)"):
  - Policies: `[RequirePermission(...)]` (any one of the listed permissions), resolved against the role's permissions read once per request in the cookie's `OnValidatePrincipal`. That check also rejects missing, inactive and login-disabled users and a changed security stamp, with 401 and a cleared cookie.
  - Deny by default through an MVC convention (a deny-all policy on undeclared actions) and an architecture test. No fallback policy, so unknown routes remain 404.
  - `MustChangePassword` blocks every protected endpoint with 403 `password_change_required`, except `me` and `change-password`; `logout` and the antiforgery token endpoint are anonymous.
  - The last-administrator rule ("active" includes `CanLogin`) is enforced in the changing transaction under one PostgreSQL advisory lock, followed by a count of eligible administrators; violations roll back with 409 `last_administrator`.
- **Permission-subset rule (T08 security fix, 2026-12-08):** nobody can delegate a permission they don't hold or act on a more privileged role or account.
  - Every permission of the role involved must be among the caller's own current permissions: the role being created, changed or deleted (before and after), and a user's current and requested role for create, update (including activation, deactivation and `CanLogin`) and admin password reset. This applies to the caller's own role and account too.
  - Violations return 403 `permission_delegation_forbidden`. The check runs under the same advisory lock as the last-administrator rule, so there is no time-of-check/time-of-use gap. A caller with the whole catalog passes every check. Parameters: decision log, "Permission-subset rule".
- **Data shaping:** prices, costs, totals and balances are omitted from responses when the caller lacks `Prices.View`, `Materials.ViewCost` or the relevant financial permission. Creating or issuing a financial document also requires `Prices.View`.
- **IDOR protection:** every resource access checks the permission and that the resource exists. There is a single laboratory, so no tenant checks are needed.

### Patient references (D002)
- Visible only through the permissions of the order or document that contains them.
- Never written to logs or error responses.
- Printed on PDFs only according to the separate quotation and invoice settings.
- Retention and manual minimization are documented in T32: `docs/runbooks/patient-reference-minimization.md` (order and draft references can be cleared; issued documents and their PDFs stay immutable).

### Configuration and secrets (D028)
- `appsettings.json` and `appsettings.Production.json` hold non-secret settings only.
- Development secrets use `dotnet user-secrets` or the optional developer-specific `appsettings.Local.json` (amended 2026-12-06):
  - The local file is read **only when the ASP.NET Core environment is Development** (not the `DEBUG` symbol). It is never read in Production, Testing or any other environment.
  - It is git-ignored and never copied to the build or publish output. The tracked `appsettings.Local.example.json` holds only a placeholder password.
  - Development precedence: `appsettings.json` < `appsettings.Development.json` < user-secrets < `appsettings.Local.json` < environment variables < command line. The external secrets file below is still added last in every environment.
  - The EF Core design-time factory (in the API project) reads `ConnectionStrings:DentalLab` with the same Development precedence. `--connection` overrides it where supported (`dotnet ef database update`, `dotnet ef migrations list`, the bundle executable).
  - The factory never reads the external secrets file that the runtime adds last. Production migrations always pass `--connection` to the bundle (D030). Without any connection string, a design-time command fails with an explicit error and never connects.
- Production secrets (connection strings, the bootstrap admin secret) live in an external JSON file under the configurable `<DataRoot>\config\`. It is loaded with the standard JSON configuration provider, is outside Git and the webroot, and grants NTFS Read only to the app pool identity plus Administrators.
- No secrets are ever committed, logged or returned in responses.

### Data Protection (D028)
- Keys persist to `<DataRoot>\keys\` (configurable, outside the deployment directory) with NTFS Modify for the app pool identity plus Administrators. The application name is fixed as `DentalLab`.
- Lifetime and rotation stay at the defaults. There is no DPAPI requirement, custom key encryption, custom rotation or external secret manager.
- **Result:** cookies and antiforgery tokens survive app pool recycles and deployments.
- **Accepted limitations:**
  - Keys are unencrypted at rest. ASP.NET Core logs a warning at startup; it is expected and documented.
  - Local administrators, and anyone holding a backup, can read the keys and the secrets file. Backups are therefore encrypted (ADR 0005).
  - After a restore onto another machine, users may need to log in again.

### Database (D029)
- PostgreSQL listens on `localhost` only, with `scram-sha-256` authentication and no firewall rule.
- **One application user `dentallab`** (not a superuser) owns the database `dentallab`. It's used for the API, the explicit migrations and the backups. There is one connection string, `ConnectionStrings:DentalLab`.
- The password is set interactively (`\password`) and stored only in the protected secrets file (production) or user-secrets (development).
- The superuser is used only once, for `backend/database/init-database.sql`.
- **Accepted trade-off:** the API's database user can change the schema and any data in its own database.
  - Mitigations: localhost-only access, a non-superuser user with no rights outside its database, secrets protected by NTFS, encrypted backups.
  - Audit rows are protected at application level (no edit or delete endpoints) and, since T09, by triggers that reject `UPDATE`, `DELETE` and `TRUNCATE` on `audit.entries`. The owner could still drop the triggers; this guards against application bugs and accidental statements, not against the database owner.

### Audit
- Critical changes are recorded with actor, UTC time, entity, action and only the necessary values: roles and permissions, prices, document issue and cancellation, order reopening, payments and reversals, stock movements, and settings.
- Passwords, secrets and tokens are never recorded.
- The application exposes no edit or delete for audit.
- **Implemented in T09** (parameters: decision log, "Laboratory settings and audit parameters (T09)"):
  - One append-only table `audit.entries` (actor id and user name, UTC time, action, entity type and id, correlation id, minimal `changes` as jsonb). Entries are written through the shared DbContext in the same transaction as the change, so they commit or roll back together. No event bus or event sourcing.
  - Covered so far: sign-in success and failure, sign-out, own password change, user create/update (role, activation, `CanLogin`), admin password reset, role create/update/delete (permission changes), settings and logo changes. Later tasks add prices, documents, payments and stock (T32 completes the list).
  - Database protection: triggers reject `UPDATE`, `DELETE` and `TRUNCATE`. Not tamper-proof against the database owner (D029).
  - Read with `Audit.View` through `GET /api/audit` (filtered, paged).
- **Protected values (T12 correction, 2026-12-08):** `Audit.View` never bypasses a data permission. Entries keep their complete values in the database, and the API response hides values the caller may not see, using the caller's current permissions (`AuditValueProtection`). The event itself stays visible: identifying fields keep their values and every other field `x` becomes `"xChanged": true`. Prices (`product.prices_updated`, `customer_price.*`) need `Prices.View`; inventory costs will need `Materials.ViewCost` in the same way.

### Response headers (implemented in T32)
- **API:** every response (also ProblemDetails) carries `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, a deny-all `Content-Security-Policy` with `sandbox`, and `Cache-Control: no-store` unless an endpoint sets its own. HSTS (30 days, no subdomains, no preload) on HTTPS outside Development. IIS `Server` and `X-Powered-By` headers are removed in `web.config`.
- **Frontend site** (`web.config`): only `GET`/`HEAD`; `Content-Security-Policy` with scripts only from `'self'`, `connect-src` limited to `'self'` and the API origin (set at deployment to match `config.json`), `style-src 'unsafe-inline'` for Ant Design's runtime styles, no framing; the same nosniff, referrer and HSTS headers; no `Server`/`X-Powered-By`.
- Findings, residual risks and the T33 checks: decision log, "Security hardening (T32)".

### Logging
- Serilog logs structured events with a correlation ID. Redaction covers passwords, cookies, antiforgery tokens, connection strings and patient references.
- Stack traces never appear in API responses.

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| JWT in browser storage | Exposed to XSS; separate applications don't require it, because same-site cookies plus CORS work |
| Wildcard or reflected CORS origins with credentials | Unsafe; any site could make credentialed calls |
| A shared parent-domain cookie (`Domain=dentallab.lan`) | Not needed; a host-only API cookie is narrower |
| A reverse proxy or BFF to keep one origin | Additional infrastructure only to connect the apps; excluded |
| Permissions in claims, refreshed by SecurityStamp interval | Changes wouldn't apply immediately |
| An in-memory permission cache | Unneeded at this scale; adds invalidation complexity |
| Multiple roles per user | Contradicts the confirmed requirement |
| DPAPI / certificate-encrypted Data Protection keys, external secret manager | Extra complexity and harder restores; not justified for one lab |
| Three database roles: migrator, runtime and backup (the original T01 decision) | Superseded 2026-11-30: the extra setup, credentials and privilege scripts weren't worth it for one lab on one localhost-only server |

## Consequences
- Each authenticated request makes one small extra database query. That's acceptable for a handful of concurrent users.
- Correct CORS and hostname configuration is a deployment prerequisite. A wrong origin or an IP-based URL shows up as login or 403 failures, and the runbook (T33) has to explain this.
- Non-simple requests (JSON bodies, custom headers) cause CORS preflight requests. That's acceptable on a LAN, and a modest preflight max-age reduces them.
- Security relies on NTFS permissions on the server and on encrypted backups. Administrator accounts must be protected.
- Every API task must include negative authorization tests (403) and tests that prices or costs are hidden.

## Related tasks
T04 (ProblemDetails, no stack traces, CORS policy), T05 (credentials and antiforgery header in the API client), T06 (Identity, cross-origin cookies, CSRF, Data Protection), T07 (roles, permissions, per-request resolution including `IsActive`/`CanLogin`, mandatory password change, atomic bootstrap), T08 (UI reflects permissions), T09 (audit), T12–T31 (per-endpoint permissions), T32 (hardening review including CORS and CSP), T33 (NTFS, firewall, database user, hostnames and certificate, the two-site IIS authentication smoke test moved from T06).
