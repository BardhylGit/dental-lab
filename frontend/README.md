# DentalLab frontend

React + TypeScript + Vite single-page application for DentalLab. It is independent of the backend: it builds and tests without the API or the .NET SDK, and talks to the API only over REST, at the address given in the runtime `config.json`.

## Prerequisites

- **Node.js:** needed only to develop and build; the server never runs it.
  - **Recommended and verified:** 26.14.0 (Node 26 LTS), pinned in `.nvmrc`.
  - **Minimum supported:** `^22.22.2 || ^24.15.0 || >=26.0.0` (`engines`, enforced by `engine-strict`). This is the strictest requirement among the installed packages (jsdom, React Router). Node 22 and 24 satisfy it from those patch levels on, but only 26.14.0 has been verified.
- For the HTTPS dev server, the trusted ASP.NET Core development certificate, exported once (see below).

## Commands

Run from this `frontend/` folder:

```
npm ci                 # exact install from package-lock.json
npm run lint           # ESLint (type-aware)
npm run typecheck      # TypeScript strict, app and tooling configs
npm test               # Vitest + Testing Library; the API is mocked with MSW
npm run build          # type check, then production build into dist/
npm run verify:dist    # checks dist/: web.config, no config.json, hashed assets, nothing external
npm run dev            # HTTPS dev server on https://localhost:5173
```

## Development

The dev server runs on **HTTPS** with the ASP.NET Core development certificate, so it is same-site with the local API (`https://localhost:7230`) exactly like production. There is no dev proxy. Export the certificate once (the `.cert/` folder is git-ignored):

```
dotnet dev-certs https --trust
dotnet dev-certs https --export-path .cert/localhost.pem --format Pem --no-password
```

Other locations can be given with `DENTALLAB_DEV_CERT` and `DENTALLAB_DEV_CERT_KEY`.

In development, `/config.json` is served from `dev/config.json` (`https://localhost:7230`). The API allows `https://localhost:5173` in its development CORS settings.

## Runtime configuration

The app loads `/config.json` from its own site before rendering:

```json
{ "apiBaseUrl": "https://api.dentallab.lan" }
```

- `apiBaseUrl` must be an absolute URL without credentials, query string or fragment. Production builds require `https`. It is normalized (lower-case host, default port and trailing slash removed).
- The file holds no secrets. It is **not** part of the build: the frontend deployment copies it from `{DataRoot}/config/frontend/config.json` (ADR 0001, ADR 0005).
- If it is missing or invalid, the app shows an Albanian error screen instead of starting.

## Structure

```
src/
  main.tsx                  entry: i18n, then startApp
  app/                      bootstrap, providers, theme, routes, layout, TanStack Query client
  config/runtimeConfig.ts   loads and validates config.json
  shared/api/               fetch-based API client, ApiError, antiforgery token store
  shared/ui/                loading, empty, error and not-found states; route error boundary
  i18n/                     react-i18next with the Albanian resources (sq.json)
  features/auth/            session (AuthProvider, useCan), route guards, login, password change
  features/identity/        user and role administration (T08)
  features/customers/       customers and dentist contacts (T11), customer prices (T14)
  features/catalog/         products, categories, standard prices, money formatting (T14)
  features/<module>/        one folder per backend module
  shared/forms/             React Hook Form field with Ant Design layout, API validation errors on fields
  test/                     test setup and helpers
public/web.config           IIS: SPA fallback (URL Rewrite), cache and security headers (CSP)
dev/config.json             development runtime config, never in dist/
scripts/verify-dist.mjs     production output checks
```

## Conventions

- **API calls** go through `useApiClient()` inside TanStack Query hooks.
  - Paths are relative to the API (`/api/...`); any other target is refused, so cookies and the antiforgery token are never sent elsewhere.
  - Requests send credentials and never follow redirects (a redirect is an `unexpected_redirect` error). POST, PUT, PATCH and DELETE carry `X-XSRF-TOKEN`, fetched lazily from `GET /api/antiforgery/token` (implemented in T06) and kept in memory only.
  - Call `resetAntiforgeryToken()` after login and logout.
  - Errors are `ApiError` objects with `status`, `code`, `correlationId` and `errors` (by JSON field name). Show them with `ErrorState`, which chooses an Albanian message by `code`.
- **Retries:** queries retry once, only for network errors and 502/503/504. Never for 4xx or cancellations. Mutations never retry.
- **Tests never touch the network:** one MSW server runs for every test file (`src/test/server.ts`, started in `setup.ts`) and rejects any request without a handler. Add handlers with `server.use(...)`.
- **Text:** every user-facing string lives in `src/i18n/sq.json`. Keys are typed, so a missing key is a compile error.
- **Design:** Ant Design with the theme tokens in `src/app/theme.ts` and the system font stack (no font files, nothing remote).
- **Menu:** only implemented areas appear, filtered by permission. Modules add their entry (with `anyOf`) when their UI exists.
- **Forms:** React Hook Form with `FormField` (Ant Design layout, label linked to the input). Show API validation errors with `applyServerErrors` and the form's own Albanian messages; never display server text or log form values.

## Authentication and permissions (T08)

- **Session:** the HttpOnly cookie is the only credential. `AuthProvider` reads the user, role and permissions from `GET /api/auth/me` (TanStack Query, memory only). Nothing is stored in localStorage or sessionStorage.
- **Routes:** `/login` is public; everything else is inside `RequireAuth`, which waits for `me`, sends signed-out users to the login page (remembering the in-app path) and users with `mustChangePassword` to `/change-password`. A network failure shows an error with retry, never the login page.
- **Session end:** a 401 `unauthorized` from any request, or `me` returning 401, ends the local session once: in-flight requests are cancelled, all user data is removed from the cache, the antiforgery token is dropped, and the login page explains why. Concurrent 401s are handled once; failed mutations are never replayed.
- **403:** `forbidden` and `password_change_required` refresh `me`, so the menu, routes and password-change redirect follow the backend.
- **Permissions in the UI:** `useCan()('Users.Manage')` and `<RequirePermission anyOf="Roles.Manage">` with the exact catalog identifiers (`features/auth/permissions.ts`). Never check role names. The UI only mirrors permissions; the API authorizes every request.
- **Antiforgery:** the token is reset before and after login, after logout and the own password change, and after `antiforgery_validation_failed`.
- **Administration:** `/users` (Users.Manage) and `/roles`, `/roles/new`, `/roles/:roleId` (Roles.Manage). The permission editor groups the catalog by module with Albanian labels from `sq.json` (`permissions.*`, `permissionGroups.*`).
- No `console` output in application code (ESLint enforces this), and never log tokens or personal data.
- **Lazy routes:** protected feature pages are `React.lazy` chunks registered with `guarded(permission, <Page />)` in `app/routes.tsx`; the permission is checked before the chunk loads.
- **Delegation:** the role editor disables permissions the current user doesn't hold and blocks saving roles beyond the user's own permissions (the API enforces it with 403 `permission_delegation_forbidden`).

## Customers (T11)

- `/customers` (Customers.View): server-side search (name, NIPT, phone, email, dentist), status and currency filters, paging. `/customers/new` (Customers.Manage) and `/customers/:id` with the customer form, activation, deletion (with confirmation) and the customer's dentist contacts.
- Without Customers.Manage everything is read-only and no change action is shown; the API remains the authority.
- A taken NIPT is shown on the NIPT field; `customer_has_history` / `dentist_has_history` explain that deactivation keeps the history; a stale `version` offers "Ringarko".
- Financial sections are a placeholder until the order and billing modules exist.

## Catalog and customer prices (T14)

- `/products` (Products.View): server-side search (code, name), category and status filters, paging; ALL and EUR price columns only with Prices.View. The "Kategoritë" dialog lists categories (create, rename, delete with Products.Manage). `/products/new` (Products.Manage) creates a product without prices; `/products/:id` shows the product data (editable with Products.Manage) and, separately, the standard prices (visible with Prices.View, editable with Prices.Manage).
- Customer prices are a section of `/customers/:id` (Customers.View plus Prices.View to read, Prices.ManageCustomerPrices to change; Products.View to pick a product). There is no menu entry for them.
- **Money:** amounts are backend values formatted by `features/catalog/money.ts` (ALL 0 decimals, EUR 2, `sq-AL`, with the currency code); the UI never computes or converts amounts. Input accepts "." or ",", rejects out-of-scale and negative values (never rounds), and an empty field means no price (`null`), never 0.
- **Hidden vs missing:** `prices` absent from a response means the user may not see prices ("E fshehur" when shown at all); `null` means there is no price ("Pa çmim"). Neither is ever displayed as 0.
- **Cached prices:** product query keys include the Prices.View state and use `gcTime: 0`, so amounts fetched with Prices.View are not shown after it is revoked (the next `me` refresh).
- Unusual combinations (Prices.Manage or Prices.ManageCustomerPrices without Prices.View) show a notice instead of editors; see the T14 section of the decision log.

## Orders (T17)

- **Routes:** `/orders` (Orders.View; menu "Porositë"), `/orders/new` (Orders.Create), `/orders/:id` (Orders.View), lazy chunks behind the permission guard.
- **List:** server-side search, customer (with Customers.View), status, employee and due-date filters ("Afati nga data" / "Afati deri në datën", inclusive, either alone; "Pastro afatin" clears both; an inverted range is explained and not sent), paging; every filter change returns to page 1. Total per order in its own currency with Prices.View (otherwise the currency only); nothing is ever summed across currencies. "Me vonesë" marks open orders whose due date is before today in Europe/Tirane; it is not a status.
- **Creation:** one page. Customer lookup (Customers.View, active only, one server page at a time), the customer's active dentists, currency suggested from the customer (changeable; never converted), dates, notes, patient reference (initials or clinic code only), employees (Orders.Assign; employees without login included, through `/api/orders/assignable-users`), lines. Changing the customer clears the dentist; changing customer or currency clears manual prices. Needs Prices.View, Customers.View and Products.View (a notice otherwise).
- **Lines** (`OrderLinesEditor`, reusable for quotations and direct invoices): stable identity (`lineId` = backend line id, never the product, which may repeat), product lookup (Products.View), quantity, FDI teeth (`FdiSelector`: permanent teeth `18–11 | 21–28` / `48–41 | 31–38` as seen facing the patient, toggle buttons labelled with the FDI number, clear), arch, shade. The tooth count suggests the quantity only until the operator types one; existing lines keep theirs. Arch and teeth are independent.
- **Prices:** the backend prices. New lines show the suggestion from `/api/orders/price-preview` (customer → standard → missing; source shown); existing lines show their stored snapshot and are never repriced. A manual price needs Prices.Override (also when no price exists; empty = suggested, 0 = a price; out of scale or negative rejected; "Kthe çmimin e propozuar" resets). Unsaved line totals and the total are labelled previews, computed in exact minor units (`previewMoney.ts`); saved orders show the stored values. Requests never carry totals, sources or snapshots.
- **Idempotency** (`useIdempotentCreate`, revised in the T17 corrections): one `Idempotency-Key` (UUID, memory only) per logical attempt.
  - After an uncertain outcome (network error, unreadable answer, 5xx) the attempt stays **unresolved**: the original payload and key are kept in memory and the page shows "Nuk dihet nëse porosia u ruajt" with "Provo përsëri të njëjtën ruajtje" (resends exactly the original request with the original key; success opens the order, which is the existing one if the first send had succeeded).
  - While unresolved, saving changed data is **blocked** (it is never sent under a new key); saving unchanged data is the same retry. "Hiq dorë nga kjo përpjekje" ends the attempt after a warning that the order may already exist; only then does the next save get a new key.
  - Leaving the page (route change) while unresolved asks for confirmation with the same warning.
  - A rejection is confirmed only by a 4xx that proves it. After an ambiguous send, 401, 403, 408, 425, 429 and the antiforgery/password-change/authentication codes are inconclusive and keep the attempt unresolved (a 4xx on an attempt's first send ends it as before).
  - No automatic retries, nothing in browser storage.
- **Details:** separate editors (details: Orders.Edit; lines: Orders.Edit + Prices.View + Products.View, only Pending/InProgress/Ready; assignments: Orders.Assign), each keeping the version it started from. A 409 `concurrency_conflict` keeps the input and explains that another operation changed the order. "Ringarko" warns that unsaved changes will be discarded; confirming fetches the current order and **restarts** the editor from it (current values and version; for lines the full list is rebuilt from the server). Nothing is replayed, and a fresh version is never attached to the stale input (the full line-list replacement can't overwrite another user's lines). `order_not_editable` / `order_transition_not_allowed` reload the order.
- **Attachments (T18)** (`OrderAttachments`, on `/orders/:id` with Attachments.View): list with file-type icon, type, size, upload time and employee; "Shkarko" (all formats), "Shiko" (JPG/PNG only, in a modal), "Hiq" (Attachments.Manage, with confirmation). "Ngarko skedar" (Attachments.Manage, not on cancelled orders) accepts `.jpg,.jpeg,.png,.pdf,.stl,.ply,.obj`; the extension is pre-checked in the browser, the server decides (format, content, size). STL/PLY/OBJ are download-only: there is no 3D viewer.
  - Uploads go through `apiClient.send` (`fetch`), which has no upload-progress events, so the button shows a loading state instead of a percentage.
  - Downloads and previews are fetched with the session cookie into a `Blob` (never a direct link to a file path); object URLs are revoked after the download is started or when the preview closes, and an open preview request is aborted on close. Nothing is stored in the browser.
  - Errors are shown in Albanian by code (`attachment_type_not_allowed`, `attachment_content_invalid`, `payload_too_large`, `unsupported_media_type`, `attachment_file_missing`, `order_not_editable` — which also reloads the order); server text is never shown. The size limit is configured on the server only, so the browser doesn't pre-check it.
- **Lifecycle:** only the actions the status and the permissions allow (Orders.UpdateStatus, Orders.Cancel, Orders.Reopen). Cancel and reopen ask for a reason (≤ 500, with the patient-data warning) in a confirmation dialog; cancelling keeps the order.
- **Cached amounts:** order queries carry the Prices.View state in their key and use `gcTime: 0`.
- **Source quotation (T22):** with Quotations.View, an order converted from a quotation shows "Preventivi burimor" as a link; the reference survives edits (mutation responses don't carry it). "Krijo preventiv" (Quotations.Manage + Prices.View, not on cancelled orders) opens `/quotations/from-order/:orderId`.
- **Active invoice (T25):** every order response carries the non-financial flag `invoiced`. While it is true the page shows an info alert, offers only "Dorëzo" (Ready → Delivered) and hides rework, cancel, reopen and line editing; details, assignments and attachments stay. With Invoices.View the alert names the invoice ("Fatura aktive", link) from `activeInvoice` (details only; mutation responses keep the previous reference while still invoiced). A 409 `order_invoiced` reloads the order. "Krijo faturë" (Invoices.Create + Prices.View, Ready/Delivered, not invoiced) opens `/invoices/new?mode=orders&orderId=…` with the order preselected.

## Quotations (T22)

- **Routes:** `/quotations` (Quotations.View; menu "Preventivët"), `/quotations/new` (Quotations.Manage; also needs Prices.View, Customers.View, Products.View), `/quotations/from-order/:orderId` (Quotations.Manage; also Orders.View, Prices.View), `/quotations/:quotationId` (Quotations.View). Lazy chunks behind the permission guard.
- **List:** server-side search, customer, status, currency and issue-date filters plus paging; every filter change returns to page 1. Drafts show "Draft (pa numër)"; a converted quotation shows "Lëshuar" with the "Konvertuar në porosi" marker; source/converted orders are links only with Orders.View; totals only with Prices.View. Patient references are not listed.
- **Editing (drafts only):** details and lines editors like the order details page, reusing `OrderLinesEditor` with `/api/quotations/price-preview` (`useQuotationLinePreview`). Same conflict workflow: explain, warn, reload, rebuild the editor from the server (never a stale payload with a fresh version). Issued and cancelled quotations are read-only.
- **Creation is not idempotent** (no key in the T20 contract): a second click in flight is ignored; after an uncertain outcome the page explains that the draft may already exist, links to the list and asks for confirmation before saving again; nothing is retried automatically.
- **Issue and convert** (`useKeyedAttempt`): one UUID `Idempotency-Key` per attempt with the version reviewed; after an uncertain outcome only the explicit retry resends the same key and version, no new attempt starts, and 401/403/408/425/429/antiforgery on a retry keep it unresolved; "Rifresko preventivin" settles it only when the reloaded quotation shows the effect. Both have confirmation dialogs (numbering and edit lock; one-time conversion).
- **Cancel:** reason dialog (non-blank, ≤ 500) for drafts and issued, unconverted quotations; number, values and PDF stay.
- **PDF:** "Shkarko PDF" (Issued, or Cancelled after issue; Prices.View) through `api.send` → Blob → revoked object URL, named `{number}.pdf` from the quotation number (the server's `Content-Disposition` isn't used). 503 `document_pdf_unavailable` shows "PDF-ja po përgatitet" and re-enables the button after `Retry-After` (`ApiError.retryAfterSeconds`); no polling, no viewer, nothing stored.
- **Cached amounts:** quotation queries carry the Prices.View state in their key and use `gcTime: 0`.

## Invoices (T25)

- **Routes:** `/invoices` (Invoices.View; menu "Faturat"), `/invoices/new` (Invoices.Create), `/invoices/:invoiceId` (Invoices.View). Lazy chunks behind the permission guard. Every invoice page states that invoices are non-fiscal documents.
- **List:** server-side search, customer, status, kind, currency and issue-date filters plus paging (page 1 on every change). Kind is "Direkte", "Individuale (një porosi)" or "E përmbledhur (disa porosi)"; totals only with Prices.View, each in its own currency. No patient references.
- **One creation form, two modes** (`?mode=orders|direct`; a mode lists the permissions it still needs):
  - *From orders* (also Prices.View, Orders.View): `/api/invoices/eligible-orders`, paged on the server. The selection lives in memory across pages and searches; the first selected order fixes customer and currency (both become server filters, the customer filter is hidden, the currency select is disabled), so orders of another customer or currency can't be mixed. At most 50 orders. The preview total adds the selected orders' stored totals exactly (integer minor units) and is labelled as orientation only; the backend computes the invoice total. `?orderId=` preselects an order when it is still eligible.
  - *Direct* (also Prices.View, Customers.View, Products.View): customer, currency, optional dentist and patient reference, and lines in `OrderLinesEditor` with `clinical={false}` (no teeth, arch or shade), priced by `/api/invoices/price-preview` (`useInvoiceLinePreview`).
  - Draft creation is not idempotent: same in-flight guard and "may already exist" confirmation as quotations (`useNonIdempotentCreate`, `UncertainCreation`).
- **Details:** status, kind, currency, issue date, orders (links with Orders.View), lines with their source order, stored amounts with Prices.View. Drafts only: notes (direct: also dentist and patient reference) and, for direct drafts, lines (snapshots kept). Order lines are never edited here. Conflict workflow as quotations.
- **Issue** (`useKeyedAttempt`, Invoices.Create + Prices.View): confirmation (number `INV-YYYY-NNNNN`, today's date, orders released only by cancellation), one key per attempt, explicit same-key retry after an uncertain outcome, no new attempt while unresolved.
- **Changed billing data:** 409 `invoice_billing_data_changed` is a definite refusal. The page explains it and offers "Rifresko porositë" (confirmation, `PUT /api/invoices/{id}/orders` with the same orders and the current version). The operator reviews the new lines and total and issues again as a new attempt (new key). Nothing is refreshed or reissued automatically.
- **Cancel** (Invoices.Cancel; Draft or Issued): reason dialog (non-blank, ≤ 500). Number and original PDF stay; an issued order invoice releases its orders (eligible orders and orders are refetched).
- **PDF:** `DocumentPdfButton` (shared with quotations): Blob, `{number}.pdf`, `Retry-After` honoured without polling; Issued or Cancelled-after-issue, with Prices.View.
- **Cached amounts:** invoice queries carry the Prices.View state in their key and use `gcTime: 0`.
- **Payment state (T27):** with Payments.View the list shows a "Pagesa" column and issued invoices show a "Pagesa e faturës" card (derived status; paid and outstanding with Prices.View; "Regjistro pagesë" while something is owed); after a successful issue the details are fetched again so it appears at once. `invoice_has_active_payments` on cancel links to the invoice's payments.

## Payments (T27)

- **Routes:** `/payments` (Payments.View; menu "Pagesat"; tab "Faturat e papaguara" with `?view=outstanding`, Prices.View), `/payments/new` (Payments.Manage, also Payments.View and Prices.View), `/payments/:paymentId` (Payments.View). Lazy chunks behind the permission guard.
- **Registration:** outstanding invoices paged on the server; the selection and one amount per invoice live in memory across pages and searches; the first invoice fixes customer and currency (server filters). The payment amount is the exact sum of the allocations (integer minor units) and is what is sent. "Paguaj plotësisht" copies the outstanding amount last loaded into one allocation; nothing is allocated or redistributed automatically. `?invoiceId=&invoiceNumber=` preselects an invoice, `?customerId=&customerName=` starts filtered.
- **Idempotency:** `useIdempotentSubmission` (the T17 order-creation contract, generalized): one key per attempt, explicit same-key retry or abandon after an uncertain outcome, a changed request is refused while unresolved, leaving asks first, no automatic retry.
- **Refresh:** every record or reverse attempt invalidates all `payments` and `invoices` queries; a rejected payment (for example a concurrent overpayment) shows the refreshed amounts for review and is never resent.
- **Reversal:** Payments.Reverse, confirmation with a reason (≤ 500) and the version shown; never retried.
- **Customer card:** "Kartela financiare" (Payments.View + Prices.View) with ALL and EUR in separate sections, never added together.
- **Translations:** the `payments.*` strings live in `src/i18n/sq.payments.json` and are registered by `features/payments/translations.ts` (imported by every module that uses them), so they load with the payment chunks and stay out of the main bundle. Keys are typed through `i18next.d.ts`.

## Inventory (T30)

- **Routes:** menu "Inventari" (`/inventory`, Inventory.View or Materials.View) opens the first permitted section. Sections are tabs shown per permission: `/inventory/stock[/:materialId]` and `/inventory/movements` (Inventory.View), `/inventory/movements/new` (Inventory.Manage; the form also needs Inventory.View), `/inventory/materials[/:materialId]` and `/inventory/suppliers` (Materials.View), `/inventory/materials/new` (Materials.Manage). Lazy chunks behind the permission guard.
- **Quantities:** `features/inventory/quantities.ts` reads typed text exactly against the material's `quantityDecimals` (never rounded, at most 12 whole digits) and formats backend quantities at the unit's decimals. An adjustment's direction is chosen separately; the signed quantity is sent.
- **Recording:** `useIdempotentSubmission` (the T27 contract): one key per attempt, explicit same-key retry or abandon, no automatic retry, leaving asks first. Every attempt invalidates all `inventory` queries, so a shortage (`insufficient_stock`, `insufficient_batch_stock`) shows the refreshed stock and is never resent. A backdated movement is checked against the current stock (the form says so).
- **Indicators only:** below minimum and expired lots (from the day after the expiry date) are marked, never alerted or blocked.
- **History:** read-only; signed quantities as returned.
- **Cost:** a separate card with Materials.ViewCost (query key carries the cost-visibility state, `gcTime: 0`); changed only with Materials.Manage too.
- **Pickers:** suppliers are searched on the server (`SupplierPicker`, pages of 20); the order picker asks for `excludeCancelled=true`, so nothing is filtered out of a loaded page in the browser.
- **Translations:** `inventory.*` in `src/i18n/sq.inventory.json`, registered by `features/inventory/translations.ts`.

## Dashboard (T31)

- `/` shows the dashboard to users with Dashboard.View (lazy `features/dashboard/DashboardPage`, never downloaded without the permission); others see the welcome card.
- `GET /api/dashboard` returns only the sections the user may see: order figures and the deadline list (Orders.View), invoiced (Invoices.View + Prices.View), collected and outstanding (Payments.View + Prices.View). The UI shows the server's numbers for the server's Europe/Tirane `today`; amounts are only formatted, one column per currency, never added together. No charts.
- "Me afat sot" counts open orders due today and says so in its note; it never means deliveries already made (there is no delivery timestamp).
- Quick links appear per permission (new order, quotation, invoice, payment, inventory movement).
- Strings: `dashboard.*` in `src/i18n/sq.dashboard.json`, registered by `features/dashboard/translations.ts`.

## Backup and maintenance alert (T34)

- Users with Settings.Manage get `features/settings/OperationsStatusAlert` at the top of every page (lazy chunk, loaded only with the permission). It reads `GET /api/settings/operations-status` (`useOperationsStatusQuery`, refreshed every 10 minutes, no retry) and shows an alert only when the server is monitored and the overall state is not `ok`: failed tasks with their code, overdue, never run, unreadable status, warnings. Times are shown in Europe/Tirane.
- Strings: `operations.*` in `src/i18n/sq.operations.json`, registered by `features/settings/operationsTranslations.ts`. Tests: the global MSW server answers the endpoint with `monitored: false` (`operationsStatusHandler()` in `src/test/api.ts`).

## Settings and audit (T09)

- `/settings` (Settings.Manage): laboratory data, ALL/EUR bank accounts (IBAN/SWIFT checked), the patient-reference print flags and the logo (PNG/JPEG, max 1 MiB, multipart upload). Saving sends the loaded `version`; a stale version shows `concurrency_conflict`.
- `/audit` (Audit.View): read-only, server-filtered and paginated list (date range, action, entity type) with a compact description of the changes. Its strings (`audit.*`, including every action, entity and field label) are in `src/i18n/sq.audit.json`, registered by `features/audit/translations.ts` and loaded with the audit page.
- If Vitest reports "failed to find the runner", run it with an upper-case drive letter in the path (`npm --prefix D:/…/frontend test`) or from `frontend/`; a lower-case `d:` path loads Vitest twice. Clearing its cache (`npx vitest --clearCache`) helps after a build.
## Production output

`dist/` contains `index.html`, `web.config`, `favicon.svg` and content-hashed files under `assets/`. `web.config` (needs the IIS URL Rewrite Module):

- rewrites extensionless client routes to `/index.html`, but never existing files, `/assets/*` or any path with a file extension, so a missing `config.json` stays a 404;
- sends `no-cache` by default (`index.html` and client routes are always revalidated), `no-store` for `config.json`, and caches `/assets/*` for a year as immutable;
- (T32) accepts only GET and HEAD, removes `Server` and `X-Powered-By`, and sends `Content-Security-Policy`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer` and HSTS (30 days).

**Deployment step (CSP):** `connect-src` in `web.config` names the API origin, by default `https://api.dentallab.lan`. It must equal the origin of `apiBaseUrl` in the deployed `config.json` (scheme://host[:port]); replace it in the deployed `web.config` when the API host name differs. A mismatch fails closed: the browser blocks every API call and the console shows a CSP violation. `src/test/webConfig.test.ts` and `npm run verify:dist` check the policy (scripts only from `'self'`, one HTTPS API origin, no `unsafe-eval`, no wildcard). `style-src 'unsafe-inline'` is needed by Ant Design's runtime styles.

**T33 packaging and deployment:** `deploy\windows\New-WebPackage.ps1 -Version <x.y.z>` builds, runs `verify:dist` and writes `artifacts\DentalLab.Web-<x.y.z>.zip` (never `config.json`). On the server `Deploy-DentalLabWeb.ps1` copies the site, copies `config.json` from `<DataRoot>\config\frontend`, sets `connect-src` to its origin automatically and checks `/`, `/config.json` and a deep link; no database step. See `docs/runbooks/t33-deployment-and-rollback.md`.
