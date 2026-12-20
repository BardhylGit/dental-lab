# CLAUDE.md — DentalLab

## Purpose
DentalLab is a management system for **one dental laboratory**. Several employees use it at the same time from browsers on the lab LAN. It runs on one local Windows/IIS server and works fully **without internet** as long as the server and the LAN are up.

It covers customers and dentists, a product catalog with ALL/EUR and customer prices, orders, quotations, individual, consolidated and direct invoices, payments, materials and inventory, roles and permissions, audit, and backups. Quotation and invoice PDFs are **non-fiscal**.

## Sources of truth (read before every task)
1. `docs/DentalLab_MVP_Backlog.md`: tasks T01–T35, dependencies and acceptance criteria (in Albanian).
2. `docs/decisions/T01-business-rules.md`: decisions D001–D032. **It wins over the backlog if they conflict.**
3. `docs/adr/`:
   - 0001: Windows/IIS LAN deployment
   - 0002: stack and module layout
   - 0003: security
   - 0004: money, numbering and documents
   - 0005: deployment, backup and recovery
4. The existing code.

Never change an approved decision, the backlog or an ADR without explicit approval from the user.

## Architecture
- **Two independent applications in one repository:**
  - `backend/`: the ASP.NET Core REST API.
  - `frontend/`: the React SPA.
  - `docs/` and this file are shared at the root.
  - Each application builds, tests, deploys and rolls back on its own. The backend never needs Node.js or the frontend, and the frontend never needs a backend build.
- **Backend:** a modular monolith in four projects in `backend/DentalLab.sln`: `DentalLab.Domain`, `DentalLab.Application`, `DentalLab.Infrastructure`, `DentalLab.Api` (under `backend/src/`), plus `backend/tests/`.
  - The API exposes **REST only**. It never serves the React app, never holds frontend build output in `wwwroot`, and has no SPA fallback routing.
- **Frontend:** an independent React + TypeScript + Vite app in `frontend/`, with its own `package.json`, dev server and build.
  - It talks to the backend only through the REST API, at a base URL from runtime `config.json`. It has no database access.
- Dependencies run Api → Application/Infrastructure, Infrastructure → Application → Domain. **Domain has no dependency on EF Core or HTTP.** Architecture tests enforce this.
- Every project uses the same module folders and namespaces: Identity, Settings, Audit, Customers, Catalog, Orders, Documents, Quotations, Billing, Inventory, Reporting.
  - Modules talk to each other through application services, never through each other's internals.
  - **One shared DbContext.**
- Application services with explicit mapping.
- **Not allowed:** MediatR, AutoMapper, generic repositories, an event bus, message brokers, microservices, a project per module, distributed infrastructure.

## Stack
- **Backend:** .NET 9 (target `net9.0`), ASP.NET Core 9 Web API (controllers), EF Core 9 + Npgsql EF Core provider 9.x, EF Core tools 9.x, PostgreSQL, ASP.NET Core Identity, Serilog.
- **Dev environment:** Visual Studio 2022 **17.14 or later** (VS 2022 line) + .NET 9 SDK (verified on 2026-11-30: Visual Studio 2022 17.14.45 + .NET SDK 9.0.321). `backend/global.json` accepts any 9.0 SDK from 9.0.100 up (`latestFeature`). The 9.0.3xx SDKs need VS 17.14+. Use the traditional `.sln` format (not `.slnx`). Everything must also build and test with the `dotnet` CLI.
- **Lifecycle risk:** .NET 9 is STS, not LTS, and has been out of Microsoft support since 2026-11-10. This is an accepted risk. Use the last released 9.0.x patch. Upgrading to a supported LTS release is recommended later as a separate, approved change. Avoid version-specific workarounds that would make that upgrade harder.
- **Frontend:** React 19 + TypeScript 6 (strict) + Vite 8, React Router 8, Ant Design 6, TanStack Query 5, Zod 4, react-i18next. React Hook Form for forms (since T08). Node.js is used only for frontend development and builds, never on the production server: verified and recommended **26.14.0** (Node 26 LTS, `frontend/.nvmrc`); minimum supported `^22.22.2 || ^24.15.0 || >=26.0.0` (`engines`, derived from the dependencies). Exact versions are pinned in `frontend/package.json`; install with `npm ci`.
- **PDF library (D020, T19):** PDFsharp + MigraDoc, NuGet `PDFsharp-MigraDoc` **6.2.4** (MIT), in Infrastructure only, behind `IPdfRenderer`. Upgrade policy (approved after T19): never upgrade to a non-MIT version (6.5.0/6.5.1 declare AGPL-3.0-only), never upgrade without verifying the exact target version's licence and compatibility, and any change of licensing model needs explicit approval. Never add QuestPDF, Chromium/HTML-to-PDF or another PDF library. Fonts: embedded Noto Sans (OFL 1.1) through `PdfFonts`; never system fonts.
- Use stable versions compatible with .NET 9 (Microsoft packages on 9.0.x). For every new dependency, state its purpose and licence.

## Conventions
- REST under `/api`: controllers with `[ApiController]` and `[Route("api/...")]`. OpenAPI document at `/openapi/v1.json` outside Production.
- **Errors** are always ProblemDetails (`application/problem+json`) with a stable `code` (`ErrorCodes`) and the request's `correlationId`.
  - Standard 400/401/403/404/409; unknown routes return 404 ProblemDetails.
  - Return MVC results (`NotFound()`, `Conflict()`...); unhandled exceptions become 500 `internal_error`, and `DbUpdateConcurrencyException` becomes 409 `concurrency_conflict`.
  - Never expose stack traces or exception messages.
- **Validation:** FluentValidation validators (in Application, discovered automatically) run on action arguments. Failures return 400 `validation_failed` with `errors` keyed by JSON field name.
- **Pagination:** `[FromQuery] PageRequest paging` (don't name the parameter `page`), returning `PagedResult<T>`; page size 1–100, default 20. Filtering is server-side. Use cancellation tokens.
- **Correlation:** every request has `X-Correlation-ID` (accepted from the caller if it's a safe token, otherwise generated), present in responses, ProblemDetails and every log event.
- **Health:** `/health` is liveness and never touches PostgreSQL; `/health/ready` checks PostgreSQL connectivity only (no create/migrate).
- Timestamps are UTC (`timestamptz`). Business dates use **Europe/Tirane** (`date`) via `BusinessCalendar` and an injected `TimeProvider`; it falls back to the equivalent Windows zone id when .NET runs without ICU. Never use local-time APIs (`DateTime.Now`, `TimeZoneInfo.Local`...); an architecture test enforces this.
- **Language:** code, database identifiers, API contracts, technical docs and ADRs are in English. The UI (through react-i18next) and the PDFs are in Albanian. The backlog stays in Albanian.
- No hard-coded paths or drive letters. Every persistent path comes from configuration.
- **Logging:** Serilog, structured. Never log secrets, passwords, cookies, tokens, request bodies, headers, query strings or patient references; properties with sensitive names are masked automatically (also inside structured values), but don't rely on that. Exceptions are logged with their full message and stack trace, so never put secrets or patient data into exception messages. Use `[LoggerMessage]` source-generated log methods.

## Financial integrity (non-negotiable)
- **Money and currency:**
  - Use `decimal` in code and `numeric(18,2)` in the database. **Never `float`/`double`.**
  - Currency is `ALL` (0 decimals) or `EUR` (2 decimals). Never convert, and never total across currencies.
- **Rounding:** `LineTotal = Round(Qty × UnitPrice, scale, MidpointRounding.AwayFromZero)` and `Total = Σ LineTotal`. **The backend is the authority for every amount**; the UI and PDF only show backend values. Exception (clarified after T27): the UI may compute exact, clearly labelled aggregations of the user's own input and previews before saving (integer minor units, never `float` arithmetic or rounding), such as an unsaved order/invoice preview total or a payment amount derived from typed allocations. The backend validates every such value again, and stored and issued amounts are always shown as the backend returns them.
- **Quantities:** product quantities are positive integers. Material quantities are `numeric(18,3)`.
- **Price snapshots:** lines store standard/suggested/final price and its source. Catalog changes never alter existing snapshots or issued documents.
- **Issued documents:**
  - They are immutable and **never deleted**.
  - Cancelling needs a permission plus a reason, and is audited.
  - An invoice with active payments can't be cancelled.
- **Numbering:** `ORD-` / `QUO-` / `INV-YYYY-NNNNN`, allocated by a row-locked sequence inside the transaction, with a unique index. Drafts consume no numbers.
- **Duplicate invoicing:**
  - An order may be on at most one active issued invoice. Enforce it with a partial unique index plus a lock at issue.
  - At issue, re-validate eligibility and billing-relevant data. Return 409 only when billing data changed.
- **Actively invoiced orders:** the only allowed status transition is `Ready → Delivered`. Rework, reopening, cancellation and financial edits are blocked until the invoice is cancelled.
- **Transactions and concurrency:** critical operations run in transactions with database constraints. Use optimistic concurrency (`xmin`), and explicit locks only where needed.
- **Targeted idempotency** applies only to order creation, quotation issue, quotation→order conversion, invoice issue, payment recording and inventory movements.
- **PDFs:**
  - Generate them after commit, from the stored snapshot and template version.
  - Coordinate through a persistent claim/lease, and never hold locks while rendering.
  - Write files atomically and store their checksum.
  - A PDF failure never invalidates or changes a financial document.
- **Files:** write-once, written fully before the database reference is committed. Never overwrite one, and never delete one during a backup.

## Authorization
- Exactly one role per user. Permissions come from the application's catalog. **Deny by default**, enforced in the API on every endpoint. **Never authorize by role name.**
- Resolve the user's active status, login status, role and permissions **from the database on each request**. No permission cache.
- Protect the last administrator.
- Hide prices, costs and balances from users without permission. Patient references follow the permissions of the order or document that contains them.
- The UI only mirrors permissions. It is never the security boundary.
- **Cross-origin authentication:**
  - The frontend and API are separate origins on one private domain (same-site).
  - Authentication uses the ASP.NET Core Identity cookie: `HttpOnly`, `Secure`, `SameSite=Strict`, host-only on the API. **No JWT and no tokens in browser storage.**
  - CORS uses an explicit configurable origin allow-list with credentials, **never a wildcard**. CORS is not authorization.
  - Every API request uses `credentials: 'include'`. State-changing requests send the antiforgery token (fetched from the API) in `X-XSRF-TOKEN`.
- **Implemented in T06:**
  - Every POST/PUT/PATCH/DELETE controller action is antiforgery-validated automatically. Use `[IgnoreAntiforgeryToken]` only in test-only code.
  - Authentication failures are 401/403 ProblemDetails, never redirects. Login failures are always the generic `invalid_credentials`.
  - Identity types (`ApplicationUser`, `UserManager`, `SignInManager`) stay in Infrastructure and Api, never in Domain or Application.
  - Keep `SignIn.RequireConfirmedAccount = true`: it's what makes Identity call `ActiveUserConfirmation`, so inactive and login-disabled users can't sign in (`SignInGateTests` guards it).
  - The two-site IIS smoke test is a T33 acceptance criterion (moved from T06).
- **Implemented in T07:**
  - Every action declares `[RequirePermission(Permissions.X)]`, `[Authorize]` or `[AllowAnonymous]`. Undeclared actions are denied, and `AuthorizationPolicyTests` fails on them. When one controller mixes permissions, put them on the actions (class and action policies combine).
  - `IsActive`, `CanLogin`, the security stamp, the role and its permissions are read from the database on every request (`IUserAccessReader` → `CurrentUserAccess`). Use `CurrentUserAccess.Get(HttpContext)` instead of claims.
  - `MustChangePassword` returns 403 `password_change_required` except on endpoints marked `[AllowWhilePasswordChangeRequired]`.
  - Changes that could remove the last eligible administrator go through `AdministratorInvariant` (advisory lock + count, in the same transaction).
- **Permission-subset rule (T08 fix):** role and user administration only touches roles whose permissions are all held by the caller (`PermissionDelegation`, checked under the `AdministratorInvariant` lock); otherwise 403 `permission_delegation_forbidden`. Pass the actor id (`CurrentUserAccess.RequiredUserId`) to such services.
- **Audit (T09):** record critical changes with `AuditLog.Add(...)` before the change's own `SaveChanges`, so entry and change share one transaction. Keep values minimal; never passwords, hashes, stamps, tokens or secrets (the writer refuses such field names). `audit.entries` is append-only (triggers reject UPDATE/DELETE/TRUNCATE).
- **Customers (T10):** new documents check their customer and optional dentist with `CustomerService.CheckUsableForNewDocumentAsync` (inactive → 409, dentist of another customer → 400). Reference customers and dentists with restricting foreign keys; customers with history are deactivated, never deleted.
- **Catalog (T12):** standard prices live in `catalog.product_prices` (one row per product and currency, scale checked with `Currencies.IsValidAmount`); a missing price is `null`, never zero. Omit prices from responses without `Prices.View`; set them only with `Prices.Manage`. New document lines check products with `CatalogService.CheckUsableForNewDocumentAsync` and reference them with restricting foreign keys.
- **Pricing (T13):** price document lines only through `PriceResolver` (customer price → standard price in the document's currency → `price_missing`; never zero, never another currency) and store `PriceResolver.Finalize`'s `PriceSnapshot`; manual prices need `Prices.Override`. Customer prices (`catalog.customer_prices`) are changed with `Prices.ManageCustomerPrices`.
- **Documents (T15):** number documents only with `DocumentNumberAllocator.AllocateAsync` inside the document's transaction, after every check that can fail; compute amounts with `Money.LineTotal`/`Money.Total`. Eligibility checks (`CheckUsableForNewDocumentAsync`, `LockActiveStatesForAssignmentAsync`) lock rows `FOR SHARE` inside that transaction, in the order customer → dentist → products → users. Idempotent operations store the client's `Idempotency-Key` and a request fingerprint with the result behind a unique index; a replay returns the original, a different request is 409 `idempotency_key_reused`.
- **Order lifecycle (T16):** order status changes only through `OrderService` (`ChangeStatusAsync`/`CancelAsync`/`ReopenAsync`), with the rules in `OrderLifecycle`; never set `Order.Status` elsewhere. Every order mutation checks the `version` and the status (`CheckEditable`) and writes the order row with that version. T23 adds its invoice restrictions to these two guards.
- **Attachments (T18):** uploads stream through `AttachmentStore.StageAsync` (size counted while streaming, SHA-256, content check against the extension; never trust `Content-Type` or Content-Length) and are published (move, no overwrite) before the row commits; never delete attachment files (removal is logical). Mutations check `OrderLifecycle.AllowsAttachmentChanges` with the order row `FOR SHARE` in the commit transaction. Multipart actions need `[DisableFormValueModelBinding]`. Keep IIS `maxAllowedContentLength` (API `web.config`) above `Attachments:MaxFileSizeBytes` + 1 MiB. Never log or audit client file names.
- **Document PDFs (T19):** an issuing transaction builds a `DocumentSnapshot` (laboratory part from `DocumentPdfService.CaptureLaboratoryAsync`, the document's own stored lines and totals) and calls `DocumentPdfService.Enqueue` after numbering and before `SaveChanges`; generation runs after commit (`GenerateAsync`, recovery service, `OpenAsync` for downloads) and never inside a transaction. Never update or delete `documents.document_pdfs` rows or files outside `DocumentPdfService` (a trigger enforces immutability), never render from live data, and never log snapshot content or exception messages of rendering. A layout change adds a new `PdfTemplates` version.
- **Quotations (T20):** change quotations only through `QuotationService` with the rules in `QuotationLifecycle` (only drafts are edited; issue and cancel lock the row and check the `version`). Issued documents reference their PDF row with the composite FK `(PdfId, Id, Number)` → `document_pdfs (Id, DocumentId, DocumentNumber)`; invoices (T23) follow the same pattern. Conversion (T21) goes only through `QuotationService.ConvertToOrderAsync` (quotation row locked first, order built by `OrderService.AddConvertedFromQuotationAsync` from the stored snapshots, never repriced); the unique `orders.SourceQuotationId` keeps it one-time, and a converted quotation is never cancelled.
- **Invoices (T23):** change invoices only through `InvoiceService` with the rules in `InvoiceLifecycle` (drafts only; issue locks the invoice row, then its orders by id `FOR UPDATE`, and revalidates billing data with `MatchesOrder`). Order links (`billing.invoice_orders`) follow the invoice status through the cascading `(InvoiceId, InvoiceStatus)` FK; the partial unique index `IX_invoice_orders_OrderId_active` is the "one active issued invoice per order" guarantee, so cancellation (`InvoiceService.CancelAsync`, T24) only sets `Status = 'Cancelled'` (invoice row, then its orders by id, locked); never delete link rows. `AK_invoices_Id_Status` and that FK are raw SQL outside the EF model: a migration touching those status columns must recreate them. `CancelAsync` refuses an invoice with active payment allocations (409 `invoice_has_active_payments`, T26) under the invoice row lock. Order mutations other than `Ready → Delivered` and non-financial edits check `InvoiceOrderLinks.IsActivelyInvoicedAsync` before the change and again after the order row write (409 `order_invoiced`).
- **Payments (T26):** record and reverse payments only through `PaymentService` with the rules in `PaymentRules` (D016). Lock order: invoice rows by id (`FOR UPDATE`), then the payment row; check status, customer/currency and outstanding amounts only under those locks. Never store a balance or a paid status: paid, outstanding and `Unpaid`/`PartiallyPaid`/`Paid` are derived from active allocations (`PaymentService.PaidAmountsAsync`/`State`). Payments and allocations are never updated or deleted except by a reversal (triggers enforce it). `AK_payments_Id_Status` and the two cascading status FKs on `billing.payment_allocations` are raw SQL outside the EF model (like the T23 invoice constraints): a migration touching those status columns must recreate them.
- **Materials (T28):** change materials, categories, suppliers, costs and batches only through `MaterialService`/`SupplierService`. Material quantities are `numeric(18,3)` validated with `MaterialQuantities` against the material's `QuantityDecimals` (0–3), never rounded. The optional cost (amount + currency, both or neither) is changed only by `PUT /api/materials/{id}/cost` (`Materials.Manage` + `Materials.ViewCost`), omitted from responses without `Materials.ViewCost`, and audited only as `material.cost_updated`; other material audit entries never carry a cost. Batches exist only for `TracksBatches` materials; tracking can't be turned off while batches exist (material row `FOR UPDATE` vs `FOR SHARE` on batch creation). Reference materials and batches with restricting foreign keys; with history they are deactivated, never deleted. No stock column: stock is the T29 ledger.
- **Inventory ledger (T29):** record movements only through `InventoryMovementService.RecordAsync` with the rules in `StockRules` (D017): idempotent (`Idempotency-Key`), material row `FOR UPDATE`, then batch and order rows `FOR SHARE`; balances read under the material lock; never negative per material or per batch. `inventory.inventory_movements` is append-only and stock is never stored (sum of signed quantities; `StockOut` stored negative). Corrections are new movements. Material configuration changes go through `MaterialService.UpdateAsync`, which calls `CheckConfigurationChangeAsync` (tracking and unit fixed once movements exist; decimals only down to what recorded quantities need). The triggers `inventory_movements_guard`/`_reject_truncate`/`_check` and `materials_movement_guard` are raw SQL outside the EF model: a migration touching those tables' relevant columns must keep them.
- **Security hardening (T32):** `SecurityHeadersMiddleware` sets nosniff, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, a deny-all CSP and default `Cache-Control: no-store` on every API response; HSTS outside Development. Don't remove them; a download that needs other headers sets them itself. Both `web.config` files remove `Server`/`X-Powered-By`; the frontend's carries the CSP (its `connect-src` API origin is set at deployment to match `config.json`) and allows only GET/HEAD. `System.Security.Cryptography.Pkcs` is pinned to a patched version for PDFsharp; keep `dotnet list package --vulnerable --include-transitive` and `npm audit` clean. `DatabaseGuardTests` lists every raw-SQL trigger and constraint: a new one gets added there. Patient-reference anonymization is the manual runbook `docs/runbooks/patient-reference-minimization.md`.
- **Deployment scripts (T33):** `deploy/windows/` (Windows PowerShell 5.1, ASCII only; `tests/Test-Deployment.ps1` checks syntax, ASCII and the rules). Steps run through `Invoke-DeploymentPlan` (stop at the first failure, never undo); `robocopy /MIR` only through `Invoke-Mirror`; never print connection strings or passwords; never overwrite the secrets file or the `config.json` master copy; the frontend script has no database step. Runtime tests use only a disposable container (`Test-DatabaseAndRuntime.ps1`, never port 5432). Runbooks: `docs/runbooks/t33-*.md`.
- **Backup and operations (T34):** operations scripts share `DentalLab.Operations.psm1`. Backups are always database first (dump + manifest in one exported snapshot), files second (restic); a backup succeeds only when the snapshot contains the dump. Backup, maintenance and orphan cleanup take the exclusive `<DataRoot>\ops\operations.lock`; only `Invoke-OrphanFileCleanup` deletes stored files (never referenced ones, never files missing from the last successful snapshot); Delete mode is **not approved**, keep Report. No WAL archiving, PITR or other backup infrastructure (ADR 0005 "Backup policy (final)"). Status files hold codes only, never messages or secrets. Database recovery only through `Restore-DentalLabDatabase.ps1` (recreate + restore, confirmation, owner preserved), never `pg_restore --clean`, and no script calls it. The admin alert reads `<DataRoot>\status` through `GET /api/settings/operations-status` (`Settings.Manage`). Automated recovery tests (`tests/Test-BackupAndRestore.ps1`) use disposable containers only. Runbooks: `docs/runbooks/t34-*.md`.
- **Release (T35):** release gates, manual acceptance and the release sequence are in `docs/runbooks/t35-*.md`; draft release notes and the user manual in `docs/release/`. Packages are built from a clean tag (`gitDirty: false`); the built zip (SHA-256 + manifest) is the artifact of record and a version is never rebuilt (the API assembly and migration bundle are not bit-for-bit reproducible). Never mark the project production-ready or publish a release without the owner's approval of every gate.
- **Feature freeze (since 2026-12-20):** the MVP implementation phase is closed. Only fix defects found during acceptance testing (T33/T34/T35 manual checks, UAT, accountant review), each as a separate change with its verification. No new features, dependencies or infrastructure; CI and Playwright are deferred until after the MVP release; dependency upgrades only for security fixes. T33, T34 and T35 stay awaiting manual acceptance until the owner records the results. Handover: `docs/release/handover.md`.
- **Audit value protection (T12 fix):** `Audit.View` never bypasses a data permission. Audit actions whose values are prices or costs are listed in `AuditValueProtection` with the permission that unlocks them (`Prices.View`; `Materials.ViewCost` for `material.cost_updated` since T28); `GET /api/audit` hides those values otherwise. Register every new price- or cost-bearing audit action there.

## Production constraints (Windows/IIS)
- **Two independent IIS sites on one server.** Hostnames are configurable, for example `https://dentallab.lan` and `https://api.dentallab.lan`. They must be subdomains of one private domain; IP-address access isn't supported.
  - **Backend site:** in-process ASP.NET Core with the .NET 9 Hosting Bundle, app pool `DentalLabApi` (ApplicationPoolIdentity, one worker). REST under `/api`.
  - **Frontend site:** static files, app pool `DentalLabWeb`, SPA fallback through IIS URL Rewrite in the frontend's `web.config`.
  - No reverse proxy, API gateway or BFF.
  - Persistent data stays outside both deployment directories.
- PostgreSQL 17 runs as a Windows Service, listening on localhost only. One non-superuser application user `dentallab` owns the database `dentallab` and is used for the API, the explicit migrations and backups (D029). There is one connection string: `ConnectionStrings:DentalLab`.
- HTTPS on both sites (host headers + SNI) with one private-CA certificate covering both hostnames. Windows Firewall allows 443 from the LAN only.
- **Configuration:** committed `appsettings*.json` files hold no secrets. Development secrets use `dotnet user-secrets` or the optional, git-ignored `src/DentalLab.Api/appsettings.Local.json` (copy `appsettings.Local.example.json`).
  - The local file is read only when the ASP.NET Core environment is Development, never in Production or Testing, and is never copied to the build or publish output.
  - Development precedence: `appsettings.json` < `appsettings.Development.json` < user-secrets < `appsettings.Local.json` < environment variables < command line.
  - Production secrets sit in an external NTFS-protected file outside Git and the webroot, added last in every environment.
- **Data Protection:** keys persist outside the app directory, and the application name is `DentalLab`. Use standard behavior otherwise (no DPAPI, no custom encryption or rotation).
- **Separate deployments:**
  - The backend deployment includes the pre-deploy database backup and the explicit migrations.
  - The frontend deployment has no database steps.
  - Each keeps its previous package and has its own manual rollback.
  - Backward-compatible changes may be deployed independently.
  - Breaking API changes need a coordinated deployment of both applications in a maintenance window: backend first, then frontend. Roll back manually in reverse order.
  - There is no mandatory API versioning or compatibility infrastructure.
- **Migrations run only in the explicit backend deployment step, never at startup.** Deployments stop on error. **There is no automatic rollback**; rollback and recovery are manual runbooks.
- **No production dependency on Docker, Linux or Nginx.** Docker and Testcontainers are fine in dev and tests.
- **Offline:** no CDN, remote fonts or assets, and no online licence checks at runtime.

## Testing
- Unit tests for domain rules. Integration tests against **real PostgreSQL 17 via Testcontainers only** (Docker required; never the developer's own PostgreSQL). **Never EF Core InMemory or SQLite** for constraints or transactions.
- Every API task needs negative authorization tests (403) and tests that prices and costs are hidden from unauthorized users. Financial tasks also need concurrency and retry tests.
- Frontend: Vitest + Testing Library, with the API mocked so tests don't need the backend. E2E: Playwright for the critical flows, against both deployed sites.
- **Never claim tests passed unless they were actually run.** Report the real commands and output.
- Never run destructive migrations against a real database.

## Build and test commands
**Backend** (verified in T02 with SDK 9.0.321; run from `backend/`):

```
dotnet tool restore                 # dotnet-ef 9.0.x (local tool)
dotnet restore DentalLab.sln
dotnet build DentalLab.sln          # warnings are errors (Directory.Build.props)
dotnet test DentalLab.sln           # PostgreSQL tests need Docker (Testcontainers only), see backend/database/README.md
dotnet run --project src/DentalLab.Api --launch-profile https   # https://localhost:7230, GET /health
dotnet publish src/DentalLab.Api -c Release -p:PublishProfile=IIS-win-x64
```

- NuGet versions live only in `backend/Directory.Packages.props` (central package management).
- **Migrations:** `dotnet ef migrations add <Name> --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --output-dir Persistence/Migrations`.
  - The design-time factory (`DentalLab.Api/Configuration/DentalLabDbContextFactory`) reads `ConnectionStrings:DentalLab` with the API's Development precedence. `dotnet ef` defaults to Development, and `-- --environment <Name>` or `ASPNETCORE_ENVIRONMENT` change it.
  - `--connection` (supported only by `database update`, `migrations list` and the bundle executable) overrides the configured value. Production migrations (the bundle) always pass it explicitly.
  - The factory never reads the external secrets file, which the runtime adds last. Precedence for runtime, design-time and bundle: `backend/database/README.md`.
  - Model-only commands (`migrations add`, `list --no-connect`, `script`, `bundle`, `has-pending-model-changes`) need no database or connection string.
  - `backend/scripts/update-db.ps1` applies migrations to the developer's own database (Development, configured connection string).
  - Claude never runs `database update` or a bundle against a real database.
  - Never call `Migrate()`/`EnsureCreated()` in application code (an architecture test enforces this).
- **Persistence conventions:**
  - Tables go in their module schema (`DbSchemas`), with configurations in the module folder of Infrastructure.
  - Concurrency: a `uint Version` property with `IsRowVersion()`, which maps to `xmin`.
  - UTC `DateTime` maps to `timestamptz`.
  - Money: `decimal` mapped to `numeric(18,2)`.
- New source files go in the module folder of their project.

**Frontend** (verified in T05 with Node 26.14.0; run from `frontend/`):

```
npm ci
npm run lint
npm run typecheck
npm test                            # Vitest; the API is mocked (MSW), no backend needed
npm run build                       # type check + production build into dist/
npm run verify:dist                 # web.config present, no config.json, hashed assets, nothing external
npm run dev                         # https://localhost:5173 (needs the exported dev certificate, see frontend/README.md)
```

- API calls only through `useApiClient()` inside TanStack Query hooks; paths are relative (`/api/...`). Never call `fetch` directly against the API. The client never follows redirects.
- Tests: the global MSW server (`src/test/server.ts`) rejects every request without a handler; add handlers with `server.use(...)`.
- Every user-facing string goes in `src/i18n/sq.json` or a module file registered by its feature (T27, see below) (typed keys). Errors are shown with `ErrorState`, chosen by the error `code`.
- The menu lists only implemented areas; add a module's entry with its UI and its permission (`anyOf`).
- Protected feature pages are route-level `React.lazy` chunks wrapped as `guarded(permission, <Page />)` in `routes.tsx` (permission check before the chunk loads).
- Persistent files (logo, later documents and attachments) go under `{DataRoot}/files/<area>`, write-once (temp file + rename, never overwritten or deleted), with a server-generated name and SHA-256.
- Session and permissions (T08): read them with `useAuth()` / `useCan()` (from `GET /api/auth/me`, memory only). Protect pages with `RequirePermission`, using exact catalog identifiers; never role names. Never store session data, tokens or permissions in browser storage.
- Forms use React Hook Form + `FormField`; show API validation errors with `applyServerErrors` and Albanian messages, never the server's text.
- Prices in the UI (T14): format backend amounts with `features/catalog/money.ts`, never compute or convert them (only the exact input aggregations and previews allowed under "Rounding", with `orders/previewMoney.ts`); an omitted `prices` property (hidden) and `null` (missing) are never shown as 0. Price-bearing queries put the `Prices.View` state in their key and use `gcTime: 0`.
- Keyed document actions (T22): issue/convert-style endpoints with an `Idempotency-Key` use `useKeyedAttempt` (key and version kept after an uncertain outcome, explicit retry only); non-idempotent draft creation uses `useNonIdempotentCreate` (no automatic retry, "may already exist" warning). Document PDFs are downloaded through `api.send` as a Blob; 503 `document_pdf_unavailable` honours `ApiError.retryAfterSeconds` without polling.
- Invoice UI (T25): download document PDFs with the shared `DocumentPdfButton`. Order screens mirror the non-financial `order.invoiced` flag (only `Ready → Delivered`, no line edits) and show `activeInvoice` only with `Invoices.View`. After `invoice_billing_data_changed`, never refresh a draft or issue again automatically: the operator refreshes the orders explicitly, reviews them and issues with a new key.
- Payments UI (T27): record payments only through `useIdempotentSubmission` (one key per attempt, explicit same-key retry or abandon, no automatic retry). The payment amount sent is the exact minor-unit sum of the typed allocations; "pay in full" copies the loaded outstanding amount into one allocation; never allocate, redistribute or resend automatically after a rejection. Payment mutations invalidate all `payments` and `invoices` queries. Show balances per currency, never added together.
- Inventory UI (T30): record movements only through `useIdempotentSubmission`; read material quantities with `features/inventory/quantities.ts` (exact text against the material's `quantityDecimals`, never rounded) and never compute stock in the UI. Movement attempts invalidate all `inventory` queries; never resend after a rejection. Below-minimum and expired lots are indicators only (no alerts, no blocking); history is read-only. Each inventory section checks its own permission; the cost is requested and shown only with `Materials.ViewCost`. Long lists (suppliers, orders) are picked with server-side search and filters (`SupplierPicker`, `excludeCancelled`), never by filtering or capping a loaded page in the browser. New audit actions get their labels in `src/i18n/sq.audit.json` (`audit.*`, lazy with the audit page since the T30 corrections).
- Dashboard (T31): `GET /api/dashboard` (`Dashboard.View`) is computed on each request by `DashboardService` with database aggregates only (no stored, cached or background-computed figures). A section is omitted and never computed without the permissions that show the same data elsewhere (`Orders.View`; `Invoices.View` + `Prices.View`; `Payments.View` + `Prices.View`). Amounts are per currency (ALL, EUR), never added together; dates come from `BusinessCalendar.Today` with the injected `TimeProvider`. The UI (lazy `DashboardPage` on `/`, strings in `sq.dashboard.json`) only formats the returned values; no charts.
- Module translations: a lazily loaded feature may keep its strings in its own file (`src/i18n/sq.<module>.json`, typed in `i18next.d.ts`) registered by the feature's `translations.ts` (`registerTranslations`); every module using those keys imports it. Shared strings stay in `sq.json`. The main chunk must stay below the 1,200 kB warning limit.
- Don't add dependencies without approval (state purpose and licence).

## Task workflow
1. Read this file, the task in the backlog, the decision log, the relevant ADRs and the existing code.
2. Give a short plan: files involved, open questions, assumptions. If a change touches financial rules or contracts, or an approved decision, **ask first**.
3. Implement **only the current task's scope**. Don't do future tasks early, and don't refactor outside the scope.
4. Write the tests as part of the task.
5. Finish with a report: summary, files, migrations, the commands run with their real results, limitations, deviations, blockers, and the acceptance-criteria checklist.
6. **Don't continue to the next task, and don't commit or push, without explicit approval.**

## Definition of Done (per task)
- The acceptance criteria are met, or each unmet item is reported explicitly.
- Build and tests of the affected modules were run, with the real results reported.
- Documentation and contracts are updated. No out-of-scope changes. No secrets in the repo.

## Explicitly out of MVP
- Fiscalization, VAT calculation
- Dentist portal, multi-tenancy, cloud sync, native apps, microservices
- Customer percentage price adjustments (phase 2)
- Partial invoicing, FX and cross-currency payments, prepayments, overpayments and credit, credit notes, due dates, discounts
- BOM, automatic consumption, stock valuation, purchase orders
- Production workflow, time tracking, advanced reports, CAD/3D viewer
- Additional UI languages
- Automatic deployment rollback

## Deferred decisions (don't invent answers)
| Decision | Resolved in |
|---|---|
| Windows edition and server hardware | Resolved 2026-12-20 (Windows Server 2022/2025 Standard; target hardware in the decision log) |
| Backup destination and off-site availability | Resolved 2026-12-20 (same disk, separate disk or NAS allowed; off-site optional) |
| Docker Desktop licence (Docker is required for PostgreSQL integration tests) | Before adopting Docker Desktop |
| Accounting and non-fiscal document compliance | Before production use |

## Shell execution rules

- Execute commands within the project working directory.
- Store all temporary logs and intermediate files in
  the project's `.tmp/` directory.
- Do not explicitly use external TEMP, TMP or scratchpad paths.
- Prefer simple shell commands over complex chained commands.
- Avoid combining directory changes, variable assignments,
  builds, tests and output processing into a single command.
- Never execute git push.
- **Backend commands:** run restore, build and test as separate Bash tool calls with the absolute solution path. Never use `cd`, `&&`, pipes, output redirection, `grep`, `tail` or `head` with them:

  ```
  dotnet restore "D:/wamp/www/my-projects/dental-lab/backend/DentalLab.sln"
  dotnet build "D:/wamp/www/my-projects/dental-lab/backend/DentalLab.sln" --no-restore -nologo
  dotnet test "D:/wamp/www/my-projects/dental-lab/backend/DentalLab.sln" --no-build
  ```
- Run build and test commands directly, using project or solution paths relative to the repository root.

Avoid cd, output redirection, grep, sort and head pipelines when executing dotnet or npm commands.

Preserve the original command exit code.

For example, use:

`dotnet build backend/DentalLab.sln -v q -nologo`

instead of changing directories and filtering build output through shell pipelines.