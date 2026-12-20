# DentalLab backend

ASP.NET Core 9 REST API for DentalLab. It is independent of the frontend: building, testing and publishing it doesn't need Node.js or the `frontend/` folder, and it never serves frontend files.

## Prerequisites

- .NET 9 SDK. `global.json` accepts any 9.0 SDK from `9.0.100` up (`rollForward: latestFeature`, no prereleases, never .NET 10). Verified with SDK 9.0.321.
- Optional: Visual Studio 2022 **17.14 or later** (open `DentalLab.sln`). 9.0.3xx SDKs require VS 17.14+. Verified with VS 17.14.45.
- For local HTTPS, trust the development certificate once: `dotnet dev-certs https --trust`.

.NET 9 has been out of Microsoft support since 2026-11-10. This is an accepted risk; see `docs/adr/0002-technology-stack-and-module-layout.md`.

## Structure

```
DentalLab.sln
Directory.Build.props      shared settings: net9.0, nullable, analyzers, warnings as errors
Directory.Packages.props   central NuGet package versions (with transitive pinning)
.config/dotnet-tools.json  local tools: dotnet-ef 9.0.x
database/                  database initialization script and guide (database/README.md)
src/
  DentalLab.Domain/          domain model; no EF Core, ASP.NET Core or Npgsql
  DentalLab.Application/     use cases and ports; depends on Domain
  DentalLab.Infrastructure/  persistence, Identity, files, PDF; depends on Application and Domain
  DentalLab.Api/             REST API host; depends on Application and Infrastructure
tests/
  DentalLab.Domain.Tests/        unit tests (domain rules)
  DentalLab.Application.Tests/   unit tests (application services)
  DentalLab.Integration.Tests/   API hosted in memory; real PostgreSQL 17 via Testcontainers (Docker)
  DentalLab.Architecture.Tests/  layer direction and frontend independence
```

Every source project uses the same module folders: Identity, Settings, Audit, Customers, Catalog, Orders, Documents, Quotations, Billing, Inventory, Reporting.

## Commands

Run from this `backend/` folder:

```
dotnet tool restore
dotnet restore DentalLab.sln
dotnet build DentalLab.sln
dotnet test DentalLab.sln          # PostgreSQL tests need Docker: see database/README.md
dotnet run --project src/DentalLab.Api --launch-profile https
dotnet publish src/DentalLab.Api -c Release -p:PublishProfile=IIS-win-x64
```

- `dotnet run` listens on `https://localhost:7230` and `http://localhost:5230`.
  - `GET /health` (liveness) returns `Healthy` without touching PostgreSQL.
  - `GET /health/ready` (readiness) returns `Healthy`, or 503 `Unhealthy` when PostgreSQL can't be reached.
  - The OpenAPI document is at `/openapi/v1.json` (not in Production).
- The publish output (`src/DentalLab.Api/bin/Release/net9.0/win-x64/publish/`) is framework-dependent `win-x64` with an in-process `web.config` for IIS. The server needs the ASP.NET Core .NET 9 Hosting Bundle.

## Configuration

Standard ASP.NET Core configuration (D028). The committed `appsettings*.json` files never contain secrets.

| Source | Use |
|---|---|
| `appsettings.json` | Defaults for every environment |
| `appsettings.Development.json` | Local development; not published |
| `appsettings.Production.json` | Non-secret production settings |
| `dotnet user-secrets` | Secrets during development, for example `dotnet user-secrets set "Key" "value" --project src/DentalLab.Api` |
| `src/DentalLab.Api/appsettings.Local.json` | Optional developer-specific settings, **Development only**. Git-ignored, never copied to the build or publish output. Create it from the tracked `appsettings.Local.example.json` |
| Environment variables | For example `Storage__DataRoot` on the IIS application pool |
| `ConnectionStrings:DentalLab` | **Required.** The application user's connection string, from `appsettings.Local.json` or user-secrets (Development) or the secrets file (production); never in committed files |
| `Cors:AllowedOrigins` | Trusted frontend origins (`scheme://host[:port]`). Wildcards are rejected everywhere; Production requires at least one HTTPS origin, set in the external configuration file. Development allows `https://localhost:5173` |
| `Serilog:MinimumLevel` | Log levels |
| `LogFile:Enabled` | `true` in Production: JSON log files in `{DataRoot}/logs`, a new file daily or at 50 MB, the latest 31 files kept (at most about 1.5 GB) |
| `{DataRoot}/config/appsettings.Secrets.json` | Production secrets file; optional, outside Git and the webroot, NTFS-protected |

**Precedence** (later sources override earlier ones):

- **Development:** `appsettings.json` < `appsettings.Development.json` < user-secrets < `appsettings.Local.json` < environment variables < command line.
- **Every other environment** (Production, Testing, Staging…): `appsettings.json` < `appsettings.{Environment}.json` < environment variables < command line. `appsettings.Local.json` and user-secrets are never read, even if the file exists.
- **In all environments**, `{DataRoot}/config/appsettings.Secrets.json` is added last when it exists (D028, unchanged). The EF Core design-time factory and the migration bundle don't read it. See `database/README.md` for the precedence used by `dotnet ef` and the bundle.
- The environment comes from `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` (the ASP.NET Core environment, not the `DEBUG` build symbol). Without either variable, the API runs as Production; the `http`/`https` launch profiles set Development.
- Local development setup: copy `appsettings.Local.example.json` to `appsettings.Local.json` in `src/DentalLab.Api/` and replace `YOUR_PASSWORD`. A machine-wide `ConnectionStrings__DentalLab` environment variable would override the local file.

**Data root (`Storage:DataRoot`):** the folder for persistent data (secrets file, Data Protection keys, files, logs), kept outside the deployment directory.

- **Development:** it defaults to `backend/.data` (git-ignored), and relative paths are resolved against the API project folder.
- **Outside Development:**
  - It must be set, for example with the `Storage__DataRoot` environment variable.
  - It must be an absolute path that isn't inside the application directory. Otherwise the API refuses to start.
  - No drive letter is assumed.

## Authentication (T06)

- **Identity:** ASP.NET Core Identity over the single `DentalLabDbContext`. User tables are in the `identity` schema; there are no Identity role tables.
- **Session:** cookie authentication, with Data Protection keys in `{DataRoot}/keys`. Details: ADR 0003 and the decision log.
- **Endpoints:** `GET /api/antiforgery/token`, `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/me`, `POST /api/auth/change-password`. State-changing requests need the `X-XSRF-TOKEN` header.
- **First administrator:** created by an explicit one-time command, only while no user exists. It never runs at startup:

  ```
  $env:Bootstrap__AdminUserName = "admin"; $env:Bootstrap__AdminPassword = "<initial password>"
  dotnet run --project src/DentalLab.Api -- bootstrap-admin          # development
  DentalLab.Api.exe bootstrap-admin                                  # deployed (same configuration as the site)
  ```

  The account must change its password at first sign-in. Remove the environment variables afterwards. Since T07 the command also creates (or completes) the `Administrator` role with every permission, in the same transaction.

## Authorization, roles and users (T07)

- **Model:** one role per user; a role grants permissions from the fixed catalog (`Application/Identity/Permissions.cs`, D026). Tables `identity.permissions`, `identity.roles`, `identity.role_permissions`.
- **Endpoints:** declare `[RequirePermission(Permissions.X)]`, `[Authorize]` or `[AllowAnonymous]` on every action; anything else is denied (and fails `AuthorizationPolicyTests`). Never authorize by role name. Put permissions on the action when a controller mixes permissions, because class and action policies are combined.
- **Per request:** account state, role and permissions are read from the database once while the cookie is validated (`IUserAccessReader`, `CurrentUserAccess`). Missing, inactive or login-disabled users and changed security stamps get 401. With `MustChangePassword`, everything except `me`, `change-password`, `logout` and the antiforgery token returns 403 `password_change_required`.

| Endpoint | Permission |
|---|---|
| `GET /api/permissions` | `Roles.Manage` |
| `GET /api/roles` | `Roles.Manage` or `Users.Manage` |
| `GET/PUT/DELETE /api/roles/{id}`, `POST /api/roles` | `Roles.Manage` |
| `GET /api/users` (`page`, `pageSize`, `search`, `isActive`), `GET/PUT /api/users/{id}`, `POST /api/users`, `POST /api/users/{id}/reset-password` | `Users.Manage` |

- **Errors:** 409 `last_administrator`, `role_in_use`, `role_name_taken`, `user_name_taken`, `concurrency_conflict` (stale `version`); 403 `password_change_required`, `permission_delegation_forbidden`.
- **Permission-subset rule (T08 fix):** role and user administration (create, update, delete, assign, password reset) only touches roles whose permissions are all held by the caller. The check runs under the `AdministratorInvariant` advisory lock, in the same transaction (`PermissionDelegation`).

## Customers and dentist contacts (T10)

| Endpoint | Permission |
|---|---|
| `GET /api/customers` (`search`, `isActive`, `currency`, paging), `GET /api/customers/{id}` (with contacts) | `Customers.View` |
| `GET /api/customers/{id}/dentists` (`isActive`), `GET /api/customers/{id}/dentists/{dentistId}` | `Customers.View` |
| `POST /api/customers`, `PUT/DELETE /api/customers/{id}` | `Customers.Manage` |
| `POST /api/customers/{id}/dentists`, `PUT/DELETE /api/customers/{id}/dentists/{dentistId}` | `Customers.Manage` |

- The customer is the billing party (D001); dentist contacts belong to one customer and are reached only through it (another customer's id gives 404).
- `defaultCurrency` is `ALL` or `EUR` (validator and check constraint). The NIPT is unique when present (409 `customer_business_identifier_taken`). `PUT` carries `version` (409 `concurrency_conflict`).
- Retire customers and contacts with `isActive = false`. `DELETE` works only while nothing references them; otherwise 409 `customer_has_history` / `dentist_has_history`.
- Document modules check a customer (and optional dentist) with `CustomerService.CheckUsableForNewDocumentAsync`: 409 `customer_inactive` / `dentist_inactive`.
- Every change is audited (`customer.*`, `dentist.*`); names and contact data are recorded only as "changed".

## Product catalog and standard prices (T12)

| Endpoint | Permission |
|---|---|
| `GET /api/product-categories` | `Products.View` |
| `GET /api/products` (`search` on code/name, `categoryId`, `isActive`, paging), `GET /api/products/{id}` | `Products.View` |
| `POST /api/product-categories`, `PUT/DELETE /api/product-categories/{id}` | `Products.Manage` |
| `POST /api/products`, `PUT/DELETE /api/products/{id}` | `Products.Manage` |
| `PUT /api/products/{id}/prices` (`all`, `eur`, `version`) | `Prices.Manage` |

- Tables in schema `catalog`: `product_categories`, `products`, `product_prices` (one row per product and currency). Migration `20261208152138_AddProductCatalog`.
- Product codes are stored in upper case and unique (409 `product_code_taken`); category names are unique ignoring case (409 `category_name_taken`); a category with products can't be deleted (409 `category_in_use`).
- Standard prices: `ALL` whole numbers, `EUR` two decimals, never negative (validator and check constraints); nothing is converted. A missing price is `null`, never zero; `null` in the prices request removes that currency's price. A price change advances the product `version`.
- Without `Prices.View` the `prices` property is omitted from every product response.
- Retire products with `isActive = false`; `DELETE` only without history (409 `product_has_history`). Document modules check products with `CatalogService.CheckUsableForNewDocumentAsync` (409 `product_inactive`).
- Every change is audited (`product_category.*`, `product.*`, `product.prices_updated` with old → new amounts).

## Customer prices and price resolution (T13)

| Endpoint | Permission |
|---|---|
| `GET /api/customers/{customerId}/prices` (`search` on product code/name, `currency`, paging), `GET .../prices/{id}` | `Customers.View` + `Prices.View` |
| `POST /api/customers/{customerId}/prices` (`productId`, `currency`, `amount`), `PUT .../prices/{id}` (`amount`, `version`), `DELETE .../prices/{id}` | `Customers.View` + `Prices.ManageCustomerPrices` |

- Table `catalog.customer_prices`: one price per customer, product and currency (unique index, 409 `customer_price_exists`), same scale and non-negative checks as standard prices; explicit `0` is valid. Removing it restores the standard price. Migration `20261208173208_AddCustomerPrices`.
- Responses include `prices` (`amount`, `standardAmount`) only with `Prices.View`.
- `PriceResolver` (for the document tasks): customer price → standard price in the **requested** currency → missing (never zero, never the other currency). `PriceResolver.Finalize` builds the line's `PriceSnapshot` (standard, suggested, final, source `Customer`/`Standard`/`Manual`); a manual price needs `Prices.Override` (403 `price_override_forbidden`), a missing price is 409 `price_missing`.
- Audited as `customer_price.created`/`updated`/`deleted`.

## Orders and document numbering (T15)

| Endpoint | Permission |
|---|---|
| `GET /api/orders` (`search` on number/customer/patient reference, `customerId`, `status`, `assigneeId`, `dueDateFrom`/`dueDateTo` since T17, `excludeCancelled=true` since the T30 corrections, paging), `GET /api/orders/{id}` | `Orders.View` |
| `POST /api/orders` (header `Idempotency-Key`: a UUID) | `Orders.Create` + `Prices.View` (+ `Orders.Assign` for `assigneeIds`) |
| `PUT /api/orders/{id}` (dentist, patient reference, dates, notes, `version`) | `Orders.Edit` |
| `PUT /api/orders/{id}/items` (complete line list, `version`) | `Orders.Edit` + `Prices.View` |
| `PUT /api/orders/{id}/assignments` (`assigneeIds`, `version`) | `Orders.Assign` |

- Tables `orders.orders`, `orders.order_items`, `orders.order_assignments`, `documents.document_sequences`. Migration `20261209235246_AddOrdersAndDocumentNumbering`.
- Creation runs in one transaction: eligibility checks with `FOR SHARE` row locks (customer → dentist → products → users), price resolution and snapshots, `Money` totals, `DocumentNumberAllocator` (`ORD-YYYY-NNNNN`, gap-free, row-locked inside the transaction), insert and audit. A retry with the same key returns the original order; the key with another request or user is 409 `idempotency_key_reused`.
- Manual unit prices need `Prices.Override`. Line `prices` and order `total` appear only with `Prices.View`. Customer and currency are fixed after creation. Status transitions are T16.
- Audited as `order.created`/`updated`/`items_updated`/`assignments_updated`; the patient reference is recorded only as "changed".
- Reuse for quotations and invoices: `DocumentNumberAllocator.AllocateAsync(DocumentTypes.Quotation | Invoice)` inside the issuing transaction, and `Money.LineTotal`/`Money.Total`.

## Order lifecycle (T16)

| Endpoint (body) | Permission | Allowed |
|---|---|---|
| `POST /api/orders/{id}/status` (`status`, `version`) | `Orders.UpdateStatus` | `Pending → InProgress`, `InProgress → Ready`, `Ready → InProgress` (rework), `Ready → Delivered` |
| `POST /api/orders/{id}/cancel` (`reason`, `version`) | `Orders.Cancel` | `Pending`/`InProgress`/`Ready → Cancelled` (terminal) |
| `POST /api/orders/{id}/reopen` (`reason`, `version`) | `Orders.Reopen` | `Delivered → Ready` |

- The rules live in `DentalLab.Domain.Orders.OrderLifecycle` (matrix, `AllowsFinancialEdits`, `AllowsEdits`); `OrderService` is the only code that changes a status. No other endpoint has a status property.
- Reasons are required (non-blank, ≤ 500 characters, trimmed). None of the three needs `Prices.View`; amounts are left out of the response without it.
- Edits: lines (`PUT …/items`) only in `Pending`, `InProgress`, `Ready`; details and assignments in every status except `Cancelled`. Otherwise 409 `order_not_editable`; a transition outside the matrix is 409 `order_transition_not_allowed`.
- Every lifecycle operation and edit checks the order `version` (stale → 409 `concurrency_conflict`) and writes the order row with it as the expected `xmin`, so two mutations based on one version never both commit. Status and audit commit together; rejections change and audit nothing.
- Audited as `order.status_changed`, `order.cancelled`, `order.reopened` (`number`, `status` from → to, `reason`); this is the order's status history (no extra table, no migration).

## Order-entry lookups (T17)

Read-only endpoints for the orders UI; no persistence, no numbers, no audit, no migration.

| Endpoint | Permission | Returns |
|---|---|---|
| `GET /api/orders/price-preview?customerId=&currency=&productIds=…` (1–100 ids) | `Orders.Create` or `Orders.Edit`, **and** `Prices.View` (checked in the action) | Per known product: `standardPrice`, `suggestedPrice` (null = missing; 0 is a price) and `source` (`Customer`/`Standard`/null), through `PriceResolver` in the given currency (never converted). Unknown ids are omitted. A preview only: the order is priced again when saved |
| `GET /api/orders/assignable-users?search=&page=&pageSize=` | `Orders.View` or `Orders.Assign` | Active users, including those without application access, as `{id, fullName}` (searched by full name; no user name, role or e-mail) |

- `GET /api/orders` rows now also carry `assignees` (`{id, name}`, sorted by name); a backward-compatible addition.
- `GET /api/orders` also accepts `dueDateFrom` / `dueDateTo` (business dates `yyyy-MM-dd`, inclusive, each optional). They filter on the server before paging; with either bound, orders without a due date are excluded; `dueDateFrom` after `dueDateTo` is 400 `validation_failed` (`dueDateTo`).
- Inactive customers, products or employees aren't rejected by the preview; they stay rejected (409) when an order is saved.

## Order attachments (T18)

| Endpoint | Permission (all also need `Orders.View`) |
|---|---|
| `GET /api/orders/{orderId}/attachments` | `Attachments.View` |
| `POST /api/orders/{orderId}/attachments` (multipart, exactly one file part named `file`) | `Attachments.Manage` |
| `GET /api/orders/{orderId}/attachments/{attachmentId}/download` | `Attachments.View` |
| `DELETE /api/orders/{orderId}/attachments/{attachmentId}` | `Attachments.Manage` |

- **Formats** (strict allowlist): JPG/JPEG, PNG, PDF, STL (binary and ASCII), PLY, OBJ. The extension of the client's file name chooses the format and the content must match it (signatures for JPEG/PNG/PDF; binary STL size = 84 + 50 × triangles, ASCII STL `solid` … `facet`/`endsolid`; PLY header with a known `format` line and `end_header`; OBJ known text statements with at least one vertex). The request `Content-Type` is ignored. Wrong extension → 415 `attachment_type_not_allowed`; content that doesn't match → 400 `attachment_content_invalid`; a non-multipart request → 415 `unsupported_media_type`; no file, a form field or two files → 400 `validation_failed`. These checks are format checks, **not a malware scan**.
- **Size:** `Attachments:MaxFileSizeBytes` (default 104 857 600 = 100 MiB; 1 byte to 2 GiB). The whole request may be that plus 1 MiB of multipart overhead (105 906 176 bytes by default). The limit is enforced while streaming (Content-Length is not trusted; an over-limit Content-Length is refused early) → 413 `payload_too_large`. Memory stays bounded (80 KiB chunks, 64 KiB kept for the content check).
- **IIS:** the project's `web.config` sets `requestFiltering/requestLimits maxAllowedContentLength="106954752"` (102 MiB), just above the application's request limit, so the application answers with a 413 ProblemDetails before IIS refuses with its own page. **If `Attachments:MaxFileSizeBytes` is raised, raise `maxAllowedContentLength` to at least the new limit + 1 MiB** (in the package's `web.config`). The Web SDK merges the `aspNetCore` handler into this file at publish (checked). IIS itself is not changed.
- **Storage:** `{Storage:DataRoot}/files/attachments/{32 hex}.{jpg|png|pdf|stl|ply|obj}`. The file is streamed to a `*.tmp` file (created new, never opened over an existing one) while the SHA-256 is computed, flushed, checked, and then moved to its final name without overwrite, **before** the database row is committed. Client file names are metadata only (cleaned: no folders, control or reserved characters, ≤ 255 characters) and never part of a path; no path is ever returned. Without a data root the endpoints return 503 `service_unavailable`.
- **Consistency (D024):** files are write-once and never deleted by the application. If the commit fails after the move, the file stays as an unreferenced orphan and a warning (event 1801) logs only its stored name; orphans are harmless and left for a future manual cleanup (no background job). A database row never points at a partial file. A row whose file is missing downloads as 404 `attachment_file_missing` (event 1802).
- **Removal** is logical (`DeletedAt`, `DeletedByUserId`); the file stays on disk and in backups. Removed attachments disappear from the list and their download is 404.
- **Lifecycle:** reading works in every status (also `Cancelled`). Upload and removal follow `OrderLifecycle.AllowsAttachmentChanges` (every status except `Cancelled`) → otherwise 409 `order_not_editable`. The check runs in the commit transaction with the order row locked `FOR SHARE`, so a concurrent cancellation either waits for the upload or is seen by it. Attachments don't change the order's `version`.
- **Downloads** always use `Content-Disposition: attachment` (RFC 6266 `filename*`), `X-Content-Type-Options: nosniff`, `Cache-Control: no-store` and `Content-Security-Policy: default-src 'none'; sandbox`. 3D formats are sent as `application/octet-stream`. There is no static route to the files.
- **Audit:** `order_attachment.added` (`orderId`, `number`, `format`, `sizeBytes`, `sha256`) and `order_attachment.removed` (`orderId`, `number`, `format`, `sizeBytes`). No file names, paths, content or patient references; refused uploads aren't audited. File names are not logged.
- Table `orders.order_attachments`; migration `20261214002257_AddOrderAttachments`.

## Document PDFs (T19)

Shared PDF infrastructure for issued quotations and invoices. Quotation issuance (T20) and download (T21) use it; invoice issuance (T23) uses it, the invoice download follows in T24.

- **Library (D020):** `PDFsharp-MigraDoc` 6.2.4 (MIT, Core build, `DentalLab.Infrastructure` only). Upgrades follow the D020 policy: never to a non-MIT version (6.5.0/6.5.1 declare AGPL-3.0-only), never without checking the exact target version's licence and compatibility, and a licensing-model change needs explicit approval. Fonts: Noto Sans Regular/Bold (SIL OFL 1.1) in `src/DentalLab.Infrastructure/Documents/Fonts/`, embedded as resources and served by `PdfFonts` (no system fonts). Licence notices are copied to `licenses\` in the build and publish output. Test-only reader: PdfPig 0.1.16 (Apache-2.0).
- **Flow:** the issuing transaction builds a `DocumentSnapshot` (Application) and calls `DocumentPdfService.Enqueue` (row `documents.document_pdfs`, Pending, commits with the document). After commit, `GenerateAsync` / the recovery service / `OpenAsync` (download, on demand) take the persistent claim, render with `MigraDocPdfRenderer` from the stored snapshot only, publish the file and record SHA-256 and size. Template version `PdfTemplates.Current` (1) is stored per row.
- **Storage:** `{Storage:DataRoot}/files/documents/{pdfId:N}.pdf` (temp `*.pdf.tmp`, move without overwrite, never deleted or replaced). No path is returned.
- **Recovery:** `Documents:PdfRecovery:Enabled` (default `true`) and `Documents:PdfRecovery:IntervalSeconds` (default 120, 5–86 400). Runs at startup (also removes temp files older than 1 h) and then periodically, 20 PDFs per cycle; failures are retried after 1, 2, 4 … minutes (max 1 h). Integration tests disable it by default (`TestApiFactory`).
- **Logs:** events 1901–1905 (service) and 1910–1913 (recovery) contain the PDF id, document type, attempt, a failure code and the exception type only.
- **Immutability:** trigger `documents.protect_document_pdf` rejects DELETE/TRUNCATE, changes to the snapshot, number, type, document id or template version, and any change of the recorded file.
- **Samples:** `PdfRenderingTests.WritesSamplePdfsForManualReview` writes sample PDFs and their text to the git-ignored `.tmp/pdf-samples/` at the repository root.
- Migration `20261214215407_AddDocumentPdfs`.

## Quotations (T20)

| Endpoint (body) | Permission |
|---|---|
| `GET /api/quotations` (`search` on number/customer/patient reference, `customerId`, `status`, `currency`, `issueDateFrom`/`issueDateTo`, paging), `GET /api/quotations/{id}` | `Quotations.View` |
| `POST /api/quotations` (`customerId`, `dentistId?`, `currency`, `patientReference?`, `validUntil?`, `notes?`, `items`) | `Quotations.Manage` + `Prices.View` |
| `POST /api/quotations/from-order` (`orderId`, `validUntil?`, `notes?`) | `Quotations.Manage` + `Prices.View` + `Orders.View` |
| `PUT /api/quotations/{id}` (`dentistId?`, `patientReference?`, `validUntil?`, `notes?`, `version`) | `Quotations.Manage` |
| `PUT /api/quotations/{id}/items` (complete line list, `version`) | `Quotations.Manage` + `Prices.View` |
| `POST /api/quotations/{id}/issue` (header `Idempotency-Key`: a UUID; `version`) | `Quotations.Issue` + `Prices.View` |
| `POST /api/quotations/{id}/cancel` (`reason`, `version`) | `Quotations.Cancel` |
| `POST /api/quotations/{id}/convert-to-order` (header `Idempotency-Key`: a UUID; `version`) — T21 | `Orders.Create` + `Quotations.View` + `Prices.View` |
| `GET /api/quotations/{id}/pdf` — T21 | `Quotations.View` + `Prices.View` |
| `GET /api/quotations/price-preview?customerId=&currency=&productIds=…` — T22 | `Quotations.Manage` **and** `Prices.View` (checked in the action); same query, validation and answer as the order preview, no order permission needed |

- Tables `quotations.quotations` and `quotations.quotation_items`; migration `20261215211807_AddQuotations` (also adds an alternate key on `documents.document_pdfs`).
- `Draft → Issued`, `Draft/Issued → Cancelled`; only drafts are edited (409 `quotation_not_editable`), other transitions 409 `quotation_transition_not_allowed`. No draft deletion. `ValidUntil` is informational.
- Prices: `PriceResolver` on creation and for new lines; kept lines and order copies keep their stored snapshots; manual prices need `Prices.Override`. Without `Prices.View`, line `prices` and `total` are omitted.
- Issue: one transaction (row lock, version, status, eligibility `FOR SHARE`, laboratory settings → 409 `laboratory_settings_incomplete` without a name, `QUO-YYYY-NNNNN`, snapshot, Pending PDF row, audit); the PDF is generated after the commit, and a failure is left to recovery. A retry with the same key returns the issued quotation; the key with another quotation, version or user → 409 `idempotency_key_reused`.
- Integrity: FK `(PdfId, Id, Number)` → `document_pdfs (Id, DocumentId, DocumentNumber)`; all references are `RESTRICT`.
- From an order: not from a `Cancelled` order (409 `quotation_source_order_cancelled`); the order row is locked `FOR SHARE` during the copy.
- Audit: `quotation.created`/`updated`/`items_updated`/`issued`/`cancelled`/`converted`; amounts of created/items/issued are protected by `Prices.View`.
- **Conversion (T21):** only an issued direct quotation, once (unique `orders.orders.SourceQuotationId`, FK `(SourceQuotationId, Currency)` → quotation; migration `20261216082837_AddQuotationConversion`). One transaction creates a `Pending` order with the quotation's snapshots (no repricing, no override needed), the next `ORD` number and both audit entries; the quotation stays `Issued` and unchanged and then shows `convertedOrder`. Replays return the same order (201); errors 409 `quotation_already_converted`, `quotation_created_from_order`, `quotation_transition_not_allowed`. A converted quotation can't be cancelled.
- **PDF (T21):** the original PDF as an attachment (`no-store`, `nosniff`); generated on demand when pending; 409 `quotation_not_issued` for drafts; 503 `document_pdf_unavailable` + `Retry-After: 30` when no file can be served now.
- **Source-quotation reference (T22):** `GET /api/orders/{id}` returns `sourceQuotation {id, number}` for callers with `Quotations.View` (null otherwise and in order mutation responses); no amounts; the order list is unchanged. No migration.
- Details: decision log "Quotations (T20)", "Quotation conversion and PDF download (T21)" and "Quotation UI (T22)".

## Invoices (T23)

| Endpoint | Permissions |
|---|---|
| `GET /api/invoices` (`search` on number/customer, `customerId`, `status`, `currency`, `kind`, `orderId`, `issueDateFrom`/`issueDateTo`, paging), `GET /api/invoices/{id}` | `Invoices.View` |
| `GET /api/invoices/eligible-orders` (`customerId`, `currency`, `search` on order number, paging; advisory) | `Invoices.Create` + `Orders.View` |
| `POST /api/invoices` (direct: `customerId`, `dentistId?`, `currency`, `patientReference?`, `notes?`, `items`) | `Invoices.Create` + `Prices.View` |
| `POST /api/invoices/from-orders` (`orderIds` 1–50, `notes?`) | `Invoices.Create` + `Prices.View` + `Orders.View` |
| `PUT /api/invoices/{id}` (`dentistId?`, `patientReference?` — direct only; `notes?`, `version`) | `Invoices.Create` |
| `PUT /api/invoices/{id}/items` (direct drafts; complete line list, `version`) | `Invoices.Create` + `Prices.View` |
| `PUT /api/invoices/{id}/orders` (order drafts; complete order list, re-copied; `version`) | `Invoices.Create` + `Prices.View` + `Orders.View` |
| `POST /api/invoices/{id}/issue` (header `Idempotency-Key`: a UUID; `version`) | `Invoices.Create` + `Prices.View` |
| `POST /api/invoices/{id}/cancel` (`reason` ≤ 500, `version`) — T24 | `Invoices.Cancel` (amounts in the response only with `Prices.View`) |
| `GET /api/invoices/{id}/pdf` — T24 | `Invoices.View` + `Prices.View` |
| `GET /api/invoices/price-preview?customerId=&currency=&productIds=…` — T25 | `Invoices.Create` **and** `Prices.View` (checked in the action); same query, validation and answer as the order preview, no order or quotation permission needed |

- Tables `billing.invoices`, `billing.invoice_items`, `billing.invoice_orders`; migration `20261218062709_AddInvoices` (also adds the alternate key `(Id, CustomerId, Currency)` on `orders.orders` and, as raw SQL, `AK_invoices_Id_Status` plus the cascading FK that makes order links follow the invoice status).
- At most one active issued invoice per order: partial unique index `IX_invoice_orders_OrderId_active` + order row locks at issue. Drafts reserve nothing.
- Amounts only with `Prices.View` (omitted, never 0); manual prices on direct lines need `Prices.Override`; lines copied from orders are never repriced or edited.
- Issuance revalidates the orders' billing data (409 `invoice_billing_data_changed`; recovery: `PUT /{id}/orders` with the same list, review, issue with a new key). `Ready → Delivered` and non-financial order changes never block it.
- Orders on an active issued invoice: only `Ready → Delivered`; rework, reopen, cancel and line replacement are 409 `order_invoiced`.
- **Cancellation (T24):** Draft or Issued → Cancelled (409 `invoice_transition_not_allowed` when already cancelled). Number, dates, lines, totals, snapshot, PDF and order links are kept; an issued invoice's links become `Cancelled` in the same statement, releasing the orders for a new invoice with a new number. Orders are never changed. **Payment guard (T26):** an invoice with active payment allocations is 409 `invoice_has_active_payments`; reverse the payments first.
- **PDF (T24):** the original PDF as an attachment (`no-store`, `nosniff`), for issued and cancelled-after-issue invoices; 409 `invoice_not_issued` for drafts; generated on demand when pending; 503 `document_pdf_unavailable` + `Retry-After: 30` otherwise.
- **Raw-SQL constraints:** `AK_invoices_Id_Status` and the cascading `FK_invoice_orders_invoices_InvoiceId_InvoiceStatus` are outside the EF model; a migration that changes `invoices.Status` or `invoice_orders.InvoiceStatus` must recreate them (guarded by `TheRawSqlInvoiceConstraintsSurviveTheFullMigrationChain`).
- **Order invoicing state (T25):** every order response (`GET /api/orders/{id}` and order mutation responses; not the list) carries `invoiced` (true while the order is on an active issued invoice; no amounts, no invoice identity). `GET /api/orders/{id}` also returns `activeInvoice {id, number}` for callers with `Invoices.View` (null otherwise and in mutation responses). One indexed query; no migration.
- **Payment state (T26):** `GET /api/invoices/{id}` and `GET /api/invoices` add `payment {status, paidAmount, outstandingAmount}` to issued invoices for callers with `Payments.View` (the amounts also need `Prices.View`). Mutation responses never carry it.
- Details: decision log "Invoices (T23)", "Invoice cancellation and PDF download (T24)" and "Invoice UI (T25)".

## Payments (T26)

| Endpoint | Permissions |
|---|---|
| `GET /api/payments` (`customerId`, `currency`, `status`, `method`, `invoiceId`, `paymentDateFrom`/`paymentDateTo`, paging), `GET /api/payments/{id}` | `Payments.View` (amounts only with `Prices.View`) |
| `GET /api/payments/outstanding-invoices` (`customerId`, `currency`, `search` on number, paging) | `Payments.View` + `Prices.View` |
| `GET /api/payments/balances?customerId=` (invoiced/paid/outstanding per currency) | `Payments.View` + `Prices.View` |
| `POST /api/payments` (header `Idempotency-Key`: a UUID; `customerId`, `currency`, `amount`, `method`, `paymentDate`, `reference?`, `notes?`, `allocations [{invoiceId, amount}]` 1–50) | `Payments.Manage` + `Prices.View` |
| `POST /api/payments/{id}/reverse` (`reason` ≤ 500, `version`) | `Payments.Reverse` (amounts in the response only with `Prices.View`) |

- Tables `billing.payments` and `billing.payment_allocations`; migration `20261219084018_AddPayments`. It adds the alternate key `(Id, CustomerId, Currency)` on `billing.invoices` and, as raw SQL, `AK_payments_Id_Status`, two cascading foreign keys (allocation status copies of the payment and the invoice, the invoice side reusing `AK_invoices_Id_Status`), and three triggers. The T23 raw-SQL invoice constraints are not touched.
- **Rules (D016):** the amount is positive at the currency scale and equals the sum of the allocations; every invoice is issued, of the payment's customer and currency, and owes at least its allocation. No overpayment, prepayment, credit or FX. Methods `Cash`, `BankTransfer`, `Other`. The payment date is a business date: today or earlier (from 2000-01-01).
- **Derived state:** paid = Σ active allocations; outstanding = total − paid; status `Unpaid` / `PartiallyPaid` / `Paid` (a zero-total invoice is `Paid`). Nothing is stored on the invoice.
- **Recording transaction:** replay check → invoice rows `FOR UPDATE` by id → replay check again → status, customer/currency and outstanding checks under the locks → payment + allocations + audit → commit. A replay (same key, user and request) returns the original payment (201); the key with a different request is 409 `idempotency_key_reused`.
- **Reversal:** Active → Reversed with a reason (409 `payment_transition_not_allowed` when already reversed, `concurrency_conflict` for a stale version). The allocations follow in the same statement and stop counting; nothing is deleted.
- **Lock order:** invoice rows by id, then the payment row. Invoice cancellation takes the same invoice lock and checks for active allocations, so a payment and a cancellation can't both win.
- **Database guards:** composite foreign keys keep one customer and currency; the check `ck_payment_allocations_active_invoice_issued` (with the status copies) refuses an active allocation on a non-issued invoice and cancelling an invoice with active allocations; the insert trigger `payment_allocations_within_total` locks the invoice and refuses allocations above its total; `payments_guard` and `payment_allocations_guard` refuse deletes and any change other than a reversal.
- **Error codes:** `payment_invoice_not_payable`, `payment_invoices_mismatch`, `payment_exceeds_outstanding`, `payment_transition_not_allowed`, `idempotency_key_reused`; invoices: `invoice_has_active_payments`.
- **Audit:** `payment.recorded` (amounts protected by `Prices.View`; method, date, invoice numbers visible) and `payment.reversed` (reason, invoice numbers; no amounts). Reference and notes are never audited.
- Details: decision log "Payments (T26)".

## Materials, suppliers and batches (T28)

| Endpoint | Permissions |
|---|---|
| `GET /api/material-categories` | `Materials.View` |
| `GET /api/suppliers` (`search` on name/phone/email, `isActive`, paging), `GET /api/suppliers/{id}` | `Materials.View` |
| `GET /api/materials` (`search` on code/name, `categoryId`, `supplierId`, `isActive`, paging), `GET /api/materials/{id}` | `Materials.View` (cost only with `Materials.ViewCost`) |
| `GET /api/materials/{materialId}/batches` (`isActive`), `GET /api/materials/{materialId}/batches/{id}` | `Materials.View` |
| `POST /api/material-categories`, `PUT/DELETE /api/material-categories/{id}` | `Materials.Manage` |
| `POST /api/suppliers`, `PUT/DELETE /api/suppliers/{id}` | `Materials.Manage` |
| `POST /api/materials`, `PUT/DELETE /api/materials/{id}` | `Materials.Manage` |
| `PUT /api/materials/{id}/cost` (`amount`, `currency`, `version`; both null removes the cost) | `Materials.Manage` + `Materials.ViewCost` |
| `POST /api/materials/{materialId}/batches`, `PUT/DELETE /api/materials/{materialId}/batches/{id}` | `Materials.Manage` |

- Tables in schema `inventory`: `material_categories`, `suppliers`, `materials`, `material_batches`. Migration `20261219214052_AddMaterials` (plain EF model, no raw SQL).
- **Materials:** unique upper-case code (409 `material_code_taken`), name, unit (free text, for example `g`, `ml`, `copë`), `quantityDecimals` 0–3 (how many decimals the unit allows), optional `minimumQuantity` (`numeric(18,3)`, not negative, at most `quantityDecimals` decimals; `null` = no minimum), optional category and supplier, `tracksBatches`, `isActive`. Quantity rules live in `Domain/Inventory/MaterialQuantities` for the T29 ledger. There is no stock column: stock comes from the T29 ledger.
- **Cost (D017):** optional and informational (no valuation): `amount` + `currency` (`ALL` whole, `EUR` 2 decimals, not negative; both or neither, also as check constraints). Without `Materials.ViewCost` the `cost` property is omitted from every material response; a missing cost is `null` values, never zero. Only the cost endpoint changes it, and a cost change advances the material `version`.
- **Batches:** only for a material with `tracksBatches` (409 `material_not_batch_tracked`); lot number unique per material ignoring case (409 `batch_lot_taken`), optional expiry date (business date), `isActive`. Batch tracking can't be turned off while the material has batches (409 `material_has_batches`); the material row is locked `FOR UPDATE` by the update and `FOR SHARE` by batch creation, so the two can't race.
- **Suppliers:** name unique ignoring case (409 `supplier_name_taken`), optional phone, email, address, `isActive`. An inactive supplier can't be newly assigned to a material (409 `supplier_inactive`); a material keeps a supplier deactivated later.
- **History:** restricting foreign keys only. Retire with `isActive = false`; `DELETE` only without history: 409 `material_has_history` (batches or movements), `batch_has_history` (movements), `supplier_has_history` (materials), `material_category_in_use`. The T29 ledger references `materials` and `material_batches` with restricting foreign keys.
- **Audit:** `material_category.*`, `supplier.*` (contact data only as `phoneChanged`/`emailChanged`/`addressChanged`), `material.created/updated/deleted` (never a cost), `material.cost_updated` (old → new amount and currency, protected by `Materials.ViewCost`), `material_batch.*`.
- Out of scope here: stock and movements (the T29 ledger below), UI (T30), BOM, automatic consumption, valuation, purchase orders. Details: decision log "Materials and suppliers (T28)".

## Inventory movements and stock (T29)

`/api/inventory` (D017): an immutable ledger of `StockIn`, `StockOut` and `Adjustment` movements; stock is derived from it and never stored. Reading needs `Inventory.View`, recording `Inventory.Manage`. Migration `20261219221030_AddInventoryMovements`.

| Endpoint | Purpose |
|---|---|
| `GET /api/inventory/movements` | Newest first; filters `materialId`, `batchId`, `type`, `orderId`, `dateFrom`, `dateTo`; paged |
| `GET /api/inventory/movements/{id}` | One movement |
| `POST /api/inventory/movements` | Record a movement; `Idempotency-Key` (UUID) header required; 201 with `Location` |
| `GET /api/inventory/stock` | Materials with their stock and `belowMinimum`; filters `search`, `categoryId`, `isActive`, `belowMinimum`; paged |
| `GET /api/inventory/stock/{materialId}` | One material's stock and each batch's stock |

- **Request:** `{ type, materialId, batchId?, quantity, movementDate?, orderId?, reason? }`. `quantity` is positive for `StockIn`/`StockOut` and signed, non-zero for `Adjustment` (reason required). Responses show the signed ledger quantity (`StockOut` negative) at the unit's decimals.
- **Rules:** quantity within the material's `quantityDecimals` (never rounded; 400 `quantity`); a batch exactly for batch-tracked materials, belonging to the material (400 `batchId`); `orderId` only on `StockOut`, existing (400) and not cancelled (409 `movement_order_cancelled`); `movementDate` defaults to today's business date, never in the future; inactive material or batch accepts only reducing movements (409 `material_inactive` / `batch_inactive`).
- **Never negative:** 409 `insufficient_stock` (material) or `insufficient_batch_stock` (batch). The material row is locked `FOR UPDATE` for every movement and material update, so concurrent movements and configuration changes serialize.
- **Idempotency:** same user and same normalized request with the same key → the original movement; otherwise 409 `idempotency_key_reused`. A failed attempt leaves nothing and doesn't consume the key.
- **Material history:** once a material has movements, `tracksBatches` and `unit` can't change (409 `material_has_movements`) and `quantityDecimals` can only be lowered to a precision all recorded quantities already have (409 `material_quantity_decimals_incompatible`). Materials and batches with movements aren't deleted (409 `material_has_history` / `batch_has_history`).
- **Database guards (raw-SQL triggers, outside the EF model):** movements can't be updated, deleted or truncated; each insert locks its material and rechecks batch tracking, precision and non-negative material and batch stock; `materials` updates that contradict the movements are refused. A migration that touches these tables must keep the triggers.
- **Audit:** `inventory_movement.recorded` (type, material, batch/lot, signed quantity, date, order number, reason). Movements and stock never carry a cost.
- Out of scope: UI (T30), automatic consumption, BOM, valuation, purchase orders. Details: decision log "Inventory movements (T29)".

## Dashboard (T31)

`GET /api/dashboard` (`Dashboard.View`), read-only, computed on every request by `Reporting/DashboardService` with database aggregates (no stored, cached or background-computed figures, no migration).

- **`today`:** the Europe/Tirane business date (`BusinessCalendar.Today` with the injected `TimeProvider`) every figure uses.
- **`orders`** (only with `Orders.View`; no amounts or patient data): `active` (Pending/InProgress/Ready), `dueToday`, `overdue` (open, due before today), `ready`, `deadlineCount` and `deadlines` (open orders due within 7 days including overdue ones, earliest first, at most 10: id, number, customer name, due date, status). Cancelled and delivered orders are never counted.
- **`finance`** (`periodStart` = first day of the business month, `periodEnd` = today): `invoiced` (issued invoices with an issue date in the period; `Invoices.View` + `Prices.View`), `collected` (active payments dated in the period) and `outstanding` (all issued invoices' totals minus active allocations, now), both with `Payments.View` + `Prices.View`. Each list has ALL then EUR at the currency scale; never converted or added together. Missing permissions omit the list (and the section) instead of returning zeros.
- Details: decision log "Dashboard (T31)".

## Security hardening (T32)

- **Response headers** (`Configuration/SecurityHeaders.cs`): every response, ProblemDetails included, has `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; sandbox` and `Cache-Control: no-store` (unless the endpoint set its own). HSTS `max-age=2592000` on HTTPS outside Development.
- **`web.config`:** `removeServerHeader="true"` and no `X-Powered-By` (IIS 10+); the request limit for attachments is unchanged.
- **Dependencies:** `System.Security.Cryptography.Pkcs` is pinned to 8.0.2 (patched; PDFsharp 6.2.4 references 8.0.1). Check with `dotnet list DentalLab.sln package --vulnerable --include-transitive`.
- **Database guards:** `DatabaseGuardTests` asserts that every raw-SQL trigger and status constraint, and the numbering, idempotency and active-invoice unique indexes, exist after migrating an empty database. A new raw-SQL guard is added to that list.
- Patient references: `docs/runbooks/patient-reference-minimization.md`. Findings and residual risks: decision log "Security hardening (T32)".

## IIS deployment (T33)

- Release package: `deploy\windows\New-ApiPackage.ps1 -Version <x.y.z>` → `artifacts\DentalLab.Api-<x.y.z>.zip` (publish output, migration bundle, deployment scripts, `init-database.sql`, SHA-256 manifest).
- Server: `Deploy-DentalLabApi.ps1` (stop pool, `pg_dump`, bundle, copy, start, `/health/ready`; stops on error, no automatic rollback); first administrator with `New-DentalLabAdministrator.ps1`.
- The `dentallab` password is 32–128 characters of `A-Z a-z 0-9 - _ . ~ ! @ # * +` (bundle command-line argument under Windows PowerShell 5.1); generated by the installer and set with `Set-DentalLabDatabasePassword.ps1`. Production `AllowedHosts` (secrets file) is the API host name.
- Procedures: `deploy/windows/README.md`, `docs/runbooks/t33-installation.md`, `docs/runbooks/t33-deployment-and-rollback.md`.

## Backup and operations status (T34)

- Backups, maintenance and restore are server scripts (`deploy/windows/`, `docs/runbooks/t34-backup-and-restore.md`); the API only reads their status.
- `GET /api/settings/operations-status` (`Settings.Manage`): reads `backup.json`, `repository.json` and `maintenance.json` from `<DataRoot>\status` and returns per task `ok`/`warning`/`failed`/`overdue`/`missing`/`unreadable` plus an overall `ok`/`warning`/`error`. Files over 64 KB or with invalid content are reported as unreadable, never echoed.
- Configuration: `Operations:Status:Enabled` (default false; true in `appsettings.Production.json`; when false the response is `monitored: false`), `Operations:Status:BackupMaxAgeHours` (26), `RepositoryMaxAgeHours` (192), `MaintenanceMaxAgeHours` (26); 1–2160, invalid values stop startup.

## Audit value protection

`GET /api/audit` hides price amounts (`product.prices_updated`, `customer_price.*`, `order.created`, `order.items_updated`, `quotation.created`, `quotation.items_updated`, `quotation.issued`, `invoice.created`, `invoice.items_updated`, `invoice.orders_updated`, `invoice.issued`, `payment.recorded`) from callers without `Prices.View`, and material costs (`material.cost_updated`, T28) from callers without `Materials.ViewCost`: the event stays listed with its identifying fields, and each other field `x` becomes `"xChanged": true`. The database keeps the full entry. Register every new price- or cost-bearing action in `AuditValueProtection`.

## Settings and audit (T09)

| Endpoint | Permission |
|---|---|
| `GET/PUT /api/settings` (laboratory data, ALL/EUR bank accounts, patient-reference print flags; `version` = xmin) | `Settings.Manage` |
| `GET/PUT/DELETE /api/settings/logo` (PNG/JPEG, max 1 MiB, multipart field `file`) | `Settings.Manage` |
| `GET /api/audit` (`from`, `to`, `action`, `entityType`, `entityId`, `actorUserId`, paging) | `Audit.View` |

- **Settings:** a single row `settings.laboratory_settings` (`Id = 1`, enforced by a check constraint). The logo is written once under `{Storage:DataRoot}/files/settings` (temp file + rename, SHA-256, never overwritten or deleted); without a data root the upload returns 503, over the limit 413 `payload_too_large`.
- **Audit:** `AuditLog.Add(...)` adds the entry to the shared DbContext before the change's `SaveChanges`, so entry and change commit together. Covered: login success/failure, logout, own password change, user create/update/password reset, role create/update/delete, settings update and logo change/removal. Field names that look like secrets are refused. `audit.entries` is append-only: database triggers reject UPDATE, DELETE and TRUNCATE. There are no write endpoints.

- **Building inside the Linux dev container:** use `--artifacts-path <container-local folder>` with `dotnet build`/`dotnet test`, so the Windows `bin/` and `obj/` folders on the bind mount are left alone. For `dotnet ef`, also set `UseArtifactsOutput=true` and `ArtifactsPath=<folder>`, and pass `--msbuildprojectextensionspath <folder>/obj/DentalLab.Infrastructure/`.

## Database

PostgreSQL 17 with EF Core 9: one `DentalLabDbContext`, one schema per module, one non-superuser application user `dentallab`, and migrations applied only as an explicit step. Development uses your native PostgreSQL; integration tests use Testcontainers. Initialization, migrations, the bundle and testing are described in [`database/README.md`](database/README.md).
