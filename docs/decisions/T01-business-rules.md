# T01 — Business Rules and Decision Log

- **Task:** T01 — Finalize scope, ADRs and business rules
- **Backlog version:** v1.4 (`docs/DentalLab_MVP_Backlog.md`)
- **Date approved:** 2026-11-29
- **Amendment (2026-11-29, v1.2):** .NET 10 / EF Core 10 / `.slnx` became .NET 9 / EF Core 9 / `.sln` for compatibility with Visual Studio 2022 17.12.0 (D019, D021, D022, D032). No other decision changed.
- **Amendment (2026-11-30, v1.3):** the backend and frontend became **independent applications** (`backend/` and `frontend/` in one repository), hosted as two IIS sites. Cross-origin, same-site cookie authentication uses CORS. Deployment and rollback are separate. This supersedes the combined API + SPA hosting (D019, D021, D022, D023, D026, D027, D028, D030, D032). Business rules are unchanged.
- **Amendment (2026-11-30, v1.4, T03):** the three PostgreSQL roles became **one non-superuser application user** (D029), and PostgreSQL integration tests now use **Testcontainers only** (D032). D024, D028 and D030 were aligned. Business rules and application permissions are unchanged.
- **Clarification (2026-11-30, T02):** the development environment is Visual Studio 2022 **17.14 or later**, replacing 17.12.0. Verified environment: VS 17.14.45 + .NET SDK 9.0.321. No decision outcome changed.
- **Related ADRs:** [0001](../adr/0001-local-lan-windows-iis-deployment.md), [0002](../adr/0002-technology-stack-and-module-layout.md), [0003](../adr/0003-security-authentication-authorization.md), [0004](../adr/0004-money-rounding-numbering-documents.md), [0005](../adr/0005-deployment-backup-and-recovery.md)

This log is the authoritative record of the T01 decisions. If this log and the backlog disagree, this log wins until the backlog is corrected. Changing an approved decision requires explicit approval from the product owner.

## Status legend

| Status | Meaning |
|---|---|
| **Approved** | Final. Implement as written. |
| **Approved (partially deferred)** | The decision is final, but one named detail is resolved later in a named task. That detail does not block other tasks. |
| **Deferred** | No decision yet. It is resolved in the named task and must not be invented earlier. |

## Summary

| ID | Title | Status | Affected tasks |
|---|---|---|---|
| D001 | Customers and dentists | Approved | T10, T11, T15, T23, T27 |
| D002 | Patient reference | Approved | T09, T15, T17, T21, T24, T32 |
| D003 | Employees and users | Approved | T06, T08, T15, T17 |
| D004 | Tooth selection (FDI) | Approved | T15, T17, T21, T24 |
| D005 | Order statuses and reopening | Approved | T16, T17, T23, T24 |
| D006 | Quantities | Approved | T15, T20, T23, T28, T29 |
| D007 | Currency and rounding | Approved | T12, T13, T15, T20, T23, T26, T27, T31 |
| D008 | VAT | Approved (partially deferred) | T12, T20, T21, T23, T24, T35 |
| D009 | Discounts | Approved | T13, T20, T23 |
| D010 | Invoice price editing | Approved | T23, T25 |
| D011 | Quotations | Approved | T20, T21, T22 |
| D012 | Invoicing | Approved | T23, T24, T25 |
| D013 | Cancellations and corrections | Approved | T20, T24, T26 |
| D014 | Document numbering | Approved | T15, T19, T20, T23 |
| D015 | PDF content | Approved | T09, T19, T21, T24 |
| D016 | Payments | Approved | T26, T27, T31 |
| D017 | Inventory | Approved | T28, T29, T30 |
| D018 | Attachments | Approved | T18, T34 |
| D019 | Technology stack | Approved (amended: .NET 9; independent frontend) | all |
| D020 | PDF library | Approved (T19: PDFsharp + MigraDoc 6.2.4, MIT) | T19, T21, T24 |
| D021 | Solution architecture | Approved (amended: `.sln`; `backend/` + `frontend/`) | T02, T03, T05, all |
| D022 | Production deployment | Approved (amended: .NET 9 Hosting Bundle; two IIS sites; partially deferred) | T02, T04, T05, T06, T33 |
| D023 | LAN HTTPS | Approved (amended: two hostnames) | T06, T33, T34 |
| D024 | Backup and recovery | Approved (partially deferred) | T18, T19, T34 |
| D025 | Language | Approved | T05, T19, all docs |
| D026 | Permissions | Approved (clarified: cross-origin) | T07, T08, all API tasks |
| D027 | IIS application pools | Approved (amended: two pools) | T02, T19, T33 |
| D028 | Configuration and Data Protection | Approved (amended: CORS origins, frontend runtime config) | T02, T04, T05, T06, T33, T34 |
| D029 | PostgreSQL application user | Approved (amended: single user) | T03, T09, T33, T34 |
| D030 | Deployment and manual rollback | Approved (amended: separate deployments) | T02, T03, T05, T33, T34, T35 |
| D031 | Scheduled maintenance | Approved | T34 |
| D032 | Development and testing | Approved (amended: .NET 9 test packages; independent app testing; Testcontainers only; partially deferred) | T02, T03, T05, T06, T35 |

---

## A. Customers, patients, staff

### D001 — Customers and dentists
- **Status:** Approved
- **Decision:** The Customer is the billing party. A Customer may be a clinic or an independent dentist.
- **Rules:**
  - A clinic Customer may have several associated Dentist contacts.
  - An order may optionally reference one Dentist, who must belong to the order's Customer.
  - Invoices, payments and financial statements always belong to the Customer, never to a Dentist.
  - Dentists are not billable parties and have no prices or balances of their own.
- **Affected tasks:** T10, T11, T15, T23, T27

### D002 — Patient reference
- **Status:** Approved
- **Decision:** An optional free-text `PatientReference` on the order. There is no patient registry.
- **Rules:**
  - The UI recommends patient initials or a code supplied by the customer.
  - Two independent laboratory settings control printing: one for quotations and one for invoices.
  - Seeing a patient reference requires the permission for the order or financial document that contains it. There is no separate patient permission.
  - Patient references are never written to logs, audit "value" fields beyond what is necessary, or error responses (ProblemDetails).
  - Retention: kept for as long as the order exists. No automated purge in the MVP. T32 documents a manual minimization or anonymization procedure.
- **Affected tasks:** T09, T15, T17, T21, T24, T32

### D003 — Employees and users
- **Status:** Approved
- **Decision:** Employees are Users. Each User has exactly one Role.
- **Rules:**
  - A user can have login disabled (`CanLogin = false`). Such users can't authenticate but can still be assigned to orders.
  - Login-disabled is independent of deactivation. An inactive user can't log in and can't receive new assignments, but historical assignments are kept.
- **Affected tasks:** T06, T08, T15, T17

## B. Orders

### D004 — Tooth selection (FDI)
- **Status:** Approved
- **Decision:** Per order item, a multi-select of FDI permanent teeth (11–18, 21–28, 31–38, 41–48) plus an optional arch value `Upper | Lower | Both`.
- **Rules:**
  - Tooth and arch selection are informational only. They never drive pricing or quantity.
  - Quantity is edited independently. The UI may suggest the number of selected teeth as a default.
  - No deciduous teeth, surfaces, shade maps or other dental modelling in the MVP.
- **Affected tasks:** T15, T17, T21, T24

### D005 — Order statuses and reopening
- **Status:** Approved
- **Decision:** The statuses are `Pending`, `InProgress`, `Ready`, `Delivered` and `Cancelled`. No other workflow statuses exist.

```mermaid
stateDiagram-v2
    [*] --> Pending
    Pending --> InProgress
    InProgress --> Ready
    Ready --> InProgress : rework
    Ready --> Delivered
    Delivered --> Ready : reopen (Orders.Reopen + reason)
    Pending --> Cancelled
    InProgress --> Cancelled
    Ready --> Cancelled
    Cancelled --> [*]
```

- **Rules:**
  - Every transition is explicit and validated by the backend, timestamped and audited.
  - Reopening goes from `Delivered` to `Ready`. It requires `Orders.Reopen` and a mandatory reason.
  - Financial values (lines, quantities, prices, currency, customer) are editable only while the order is not `Delivered`, not `Cancelled`, and not linked to an active issued invoice.
  - Invoicing never changes the order status automatically.
  - `Cancelled` is terminal.
- **Orders linked to an active issued invoice:**

  | Change | Allowed? |
  |---|---|
  | `Ready → Delivered` | **Yes**, the only permitted status transition |
  | `Ready → InProgress` | No |
  | `Delivered → Ready` (reopen) | No |
  | Cancellation | No |
  | Any financial modification | No |

  Once the invoice is cancelled (D013), the normal order rules above apply again.
- **Responsibilities:**
  - **T16** defines and implements the transition rules that can be enforced at that stage.
  - **T23** adds the restrictions for actively invoiced orders, with their integration tests.
  - T16 must not introduce placeholder invoice entities, temporary tables or abstractions just to anticipate T23.
- **Affected tasks:** T16, T17, T23, T24

### D006 — Quantities
- **Status:** Approved
- **Decision:** Product quantities on order, quotation and invoice lines are positive **integers**. Material and inventory quantities are `numeric(18,3)` (up to three decimals).
- **Affected tasks:** T15, T20, T23, T28, T29

## C. Money and pricing

### D007 — Currency and rounding
- **Status:** Approved
- **Decision:** Currencies are `ALL` and `EUR` only. Money is stored as `numeric(18,2)` and calculated with .NET `decimal`.
- **Rules:**
  - Currency scale: **ALL = 0 decimals** (entry, rounding, display) and **EUR = 2 decimals**.
  - Unit prices are validated to the currency scale.
  - `LineTotal = Round(Quantity × UnitPrice, scale(currency), MidpointRounding.AwayFromZero)`.
  - `DocumentTotal = Σ LineTotal`. Each line is rounded before summing; the sum isn't rounded again.
  - The backend is authoritative for every financial value. The UI and PDF display backend-computed values only.
  - There is never a monetary total that mixes currencies, and there is no automatic conversion or FX.
  - `float` and `double` are never used for money.
- **Affected tasks:** T12, T13, T15, T20, T23, T26, T27, T31 (see ADR 0004)

### D008 — VAT
- **Status:** Approved (partially deferred)
- **Decision:** No VAT calculation engine in the MVP. Prices are final agreed amounts. Quotations and invoices are explicitly **non-fiscal** documents. Fiscalization is out of scope.
- **Deferred:** before production use, the laboratory's accountant must confirm the tax and fiscal obligations and that the non-fiscal documents are acceptable (see §Deferred). This does not block development.
- **Affected tasks:** T12, T20, T21, T23, T24, T35

### D009 — Discounts
- **Status:** Approved
- **Decision:** There is no line or document discount mechanism. Prices can be adjusted only through authorized manual unit-price overrides (`Prices.Override`) and customer-specific product prices.
- **Rules:** Customer percentage price adjustments (`PriceAdjustmentPercentage`) remain phase 2.
- **Affected tasks:** T13, T20, T23

### D010 — Invoice price editing
- **Status:** Approved
- **Decision:** Invoice lines that come from orders inherit the orders' financial snapshots and can't be edited on the invoice. Direct-invoice lines are priced by the resolver, and authorized users may override them manually (`Prices.Override`).
- **Rules:** Catalog or customer price changes never modify an issued financial document, or an order's existing line snapshots.
- **Affected tasks:** T23, T25

## D. Documents

### D011 — Quotations
- **Status:** Approved
- **Decision:** Quotations can be created **directly** or **from an existing order**. Statuses are `Draft`, `Issued` and `Cancelled`.

```mermaid
flowchart TD
    subgraph Direct["Direct quotation"]
        D1[Draft] -->|issue| D2[Issued]
        D2 -->|convert once| D3[New order<br/>inherits price snapshots]
        D1 -->|cancel| DX[Cancelled]
        D2 -->|cancel, only if not converted| DX
    end
    subgraph FromOrder["Quotation from existing order"]
        O0[Existing order] -->|copy lines + snapshots| O1[Draft]
        O1 -->|issue| O2[Issued]
        O1 -->|cancel| OX[Cancelled]
        O2 -->|cancel| OX
        O2 -.->|never converted| NO((no conversion))
    end
```

- **Rules:**
  - An issued **direct** quotation can be converted into an order **once only**, enforced by a unique link between the quotation and the order. Conversion copies the agreed price snapshots unchanged.
  - A quotation **created from an order** can't be converted into another order.
  - Editing a quotation never modifies its source order, and changing the source order never modifies the quotation.
  - `ValidUntil` is optional and informational. It doesn't block issue or conversion.
  - A converted quotation can't be cancelled.
  - Issued quotations are immutable.
  - Issue and conversion are idempotent (see Engineering requirements).
  - **Amendment (approved 2026-12-16, T20 correction):** a quotation may be created from an order in status `Pending`, `InProgress`, `Ready` or `Delivered`; **never from a `Cancelled` order** (409 `quotation_source_order_cancelled`). A quotation created before its source order was cancelled stays valid.
- **Affected tasks:** T20, T21, T22

### D012 — Invoicing
- **Status:** Approved
- **Decision:** Three ways to invoice: an individual order, a consolidated invoice of several orders, or a direct invoice with no order. Statuses are `Draft`, `Issued` and `Cancelled`.

```mermaid
flowchart LR
    R[Orders in Ready or Delivered<br/>same Customer + Currency<br/>not on an active issued invoice] --> DR[Draft invoice<br/>no reservation]
    DX[Direct lines<br/>no order] --> DR
    DR -->|issue: revalidate eligibility,<br/>lock orders, allocate number| IS[Issued invoice]
    IS -->|cancel: no active payments| CA[Cancelled<br/>order links released]
```

- **Rules:**
  - Eligible orders are in `Ready` or `Delivered`. `Pending`, `InProgress` and `Cancelled` orders are not eligible.
  - A consolidated invoice requires the same Customer and Currency for every order.
  - Only complete orders can be invoiced. Partial order invoicing is phase 2.
  - An order can belong to **at most one** active issued invoice, enforced by a database constraint plus locking at issue.
  - Drafts don't reserve orders.
  - **During issuance**, the current *billing-relevant* data and eligibility are validated again: customer, currency, products and quantities, financial snapshots and totals, an eligible status (`Ready`/`Delivered`), and existing active invoice links.
  - If any billing-relevant value differs from the draft, issuance returns **409 Conflict**. Unrelated non-financial changes (notes, assignments, attachments, the Ready → Delivered status change) don't invalidate the draft. No extra concurrency infrastructure is added; the details are finalized in T23.
  - Invoicing doesn't change the order status. Once an order is on an active issued invoice, its financial values are immutable.
  - The issue date is the Europe/Tirane business date at the moment of issuance and isn't editable.
  - There are no due dates in the MVP.
- **Affected tasks:** T23, T24, T25

### D013 — Cancellations and corrections
- **Status:** Approved
- **Decision:** Issued financial documents are never deleted.
- **Rules:**
  - Cancelling requires the matching permission (`Quotations.Cancel`, `Invoices.Cancel`) and a mandatory reason, and it is audited.
  - A cancelled document keeps its number, its original PDF and its audit history.
  - An invoice can't be cancelled while it has active payment allocations. Those payments must be reversed first (`Payments.Reverse`).
  - Cancelling an invoice releases its order links in the same transaction, so the orders become eligible again.
  - A corrected invoice is a new invoice with a new number. Credit notes are out of the MVP.
- **Affected tasks:** T20, T24, T26

### D014 — Document numbering
- **Status:** Approved
- **Decision:** Formats are `ORD-YYYY-NNNNN` (orders), `QUO-YYYY-NNNNN` (quotations) and `INV-YYYY-NNNNN` (invoices).
- **Rules:**
  - There is one sequence per document type and business year (Europe/Tirane).
  - Orders get their number at creation. Quotations and invoices get theirs at issuance, so drafts consume no numbers.
  - A cancelled number is never reused.
  - Numbers are allocated by a row-locked `DocumentSequence` update **inside the business transaction**, which makes them concurrency-safe and gap-free on rollback. Uniqueness is enforced by a unique index.
  - Drafts are shown in the UI as "Draft" with customer, date and total, never as an internal UUID.
  - Numbering is independent of PDF generation.
- **Dependency resolution:** the generic `DocumentSequence` mechanism is implemented in **T15**, which needs order numbers first. T19 reuses it for quotations and invoices and keeps the PDF and storage infrastructure. T19 now depends on T15, and T15 doesn't depend on T19. That way numbering isn't blocked by the deferred PDF-library decision (D020). Execution order is unchanged (T15 already comes before T19).
- **Affected tasks:** T15, T19, T20, T23

### D015 — PDF content
- **Status:** Approved
- **Decision:** Quotation and invoice PDFs contain:
  - laboratory information, including optional ALL and EUR bank account details;
  - customer information (with NIPT when present);
  - document number and date;
  - product descriptions, quantities, unit prices and line totals;
  - the document total and currency;
  - order references where applicable;
  - patient references according to the D002 settings;
  - the mandatory label **"Dokument jofiskal"**.
- **Rules:** PDFs are rendered only from the document's stored immutable snapshot (laboratory, customer, lines, logo), never from live data. The PDF language is Albanian (D025).
- **Affected tasks:** T09 (bank details and print settings), T19, T21, T24

## E. Payments

### D016 — Payments
- **Status:** Approved
- **Decision:** A payment is in the currency of the invoices it pays. It can be allocated to one or more invoices of the **same Customer and Currency**.
- **Rules:**
  - Partial and full payments are supported.
  - An allocation can't exceed the invoice's remaining balance, and the sum of a payment's allocations equals the payment amount.
  - **Not supported:** overpayments, prepayments, customer credit balances, cross-currency payments.
  - Methods are `Cash`, `BankTransfer` and `Other`.
  - The payment date is a business date and may be in the past.
  - Corrections are made by reversal (`Payments.Reverse`, with reason and audit), never by deletion.
  - Invoice payment status (Unpaid / PartiallyPaid / Paid) is derived from active allocations and never set manually.
  - Recording a payment is idempotent.
- **Affected tasks:** T26, T27, T31

## F. Inventory and attachments

### D017 — Inventory
- **Status:** Approved
- **Decision:** Manual `StockIn`, `StockOut` and `Adjustment` movements in an immutable ledger.
- **Rules:**
  - Quantities are decimal (D006).
  - Batch and expiry tracking is optional per material. When a material tracks batches, movements require a batch, and expiry is optional.
  - Negative stock is prohibited, both overall and per batch.
  - A `StockOut` may optionally reference an order.
  - Corrections are new movements.
  - Movements are idempotent.
  - Material cost is optional, informational and protected by `Materials.ViewCost`.
  - **Not included:** automatic consumption, BOM, stock valuation, purchase orders.
- **Affected tasks:** T28, T29, T30

### D018 — Attachments
- **Status:** Approved
- **Decision:** Order attachments may be photos (JPG/PNG), PDF documents and common dental scan formats (STL, PLY, OBJ).
- **Rules:**
  - An extension and content allowlist, and configurable size limits (both the IIS request limit and the application limit).
  - Files are stored locally outside the webroot with server-generated names, and they are write-once.
  - Uploads and downloads require `Attachments.Manage` / `Attachments.View`.
  - No CAD or 3D viewer.
- **Affected tasks:** T18, T34

## G. Technical

### D019 — Technology stack
- **Status:** Approved (amended 2026-11-29: .NET 10 → .NET 9; amended 2026-11-30: independent frontend and backend)
- **Decision:**
  - Backend: **.NET 9** (target `net9.0`), ASP.NET Core 9 Web API, **EF Core 9**, PostgreSQL with the Npgsql EF Core provider 9.x, EF Core tools 9.x (migrations and migration bundle), ASP.NET Core Identity, Serilog.
  - Frontend: React, TypeScript, Vite, Ant Design, TanStack Query, React Hook Form, Zod, react-i18next. An **independent application** with its own `package.json`, dev server and production build. Node.js is used only for frontend development and builds (version pinned in T05), never on the production server.
  - Development environment: Visual Studio 2022 **17.14 or later** with the .NET 9 SDK for the backend (verified on 2026-11-30: Visual Studio 2022 17.14.45 + .NET SDK 9.0.321). `backend/global.json` accepts any 9.0 SDK at or above 9.0.100.
  - The backend exposes **REST APIs only** and never serves the frontend.
- **Rules:**
  - Use stable versions compatible with .NET 9, pinned when each project is created (T02, T03, T05). Microsoft packages use the 9.0.x line.
  - **Lifecycle risk (accepted):**
    - .NET 9 is an STS release, not LTS. Its support ended on 2026-11-10, so it no longer receives security fixes.
    - Use the last released 9.0.x patch of the SDK, runtime and Hosting Bundle.
    - Upgrading to a supported LTS release (currently .NET 10) is recommended as soon as practical, ideally before production use. That upgrade is a separate, approved change.
  - Before adding any dependency, state its purpose and licence.
  - **Prohibited:** MediatR, AutoMapper, generic repositories, message brokers, unnecessary frameworks.
  - **Added in T04 (approved by the product owner, 2026-11-30):** FluentValidation for request validation (Apache-2.0).
  - **Frontend toolchain (T05, approved 2026-12-01):**
    - Node.js 26 LTS: 26.14.0 is the verified and recommended version (`.nvmrc`). The `engines` minimum, `^22.22.2 || ^24.15.0 || >=26.0.0`, is derived from the installed packages (jsdom, React Router).
    - TypeScript 6.0.3: TypeScript 7 is newer, but typescript-eslint doesn't support it yet.
    - React Hook Form is deferred to T08, with the first form.
    - Generating a TypeScript client from OpenAPI is deferred to T08, when real endpoints exist; until then the one shared error type is hand-written.
    - The menu shows only implemented areas: no disabled or "coming soon" entries.
    - Fonts use the system stack.
- **Affected tasks:** all (see ADR 0002)

### D020 — PDF library
- **Status:** **Approved (finalized by the user in T19, 2026-12-14)**
- **Decision:** **PDFsharp + MigraDoc under the MIT licence.** QuestPDF is not evaluated, installed or used.
  - Package: the official `PDFsharp-MigraDoc` NuGet package (Core build, no WPF/GDI+), pinned at **6.2.4** in `Directory.Packages.props`. Its only PDF dependency is `PDFsharp` 6.2.4 (MIT); the others are Microsoft packages (`Microsoft.Extensions.Logging.Abstractions` 8.0.3, `System.Security.Cryptography.Pkcs` 8.0.1).
  - **Licence verification (2026-12-15):** the upstream tag `v6.2.4` of `github.com/empira/PDFsharp` (the source repository named by both NuGet packages) has a single root `LICENSE`: MIT, "Copyright (c) 2001-2026 empira Software GmbH, Troisdorf (Cologne Area), Germany". The NuGet pages of `PDFsharp-MigraDoc` 6.2.4 and its dependency `PDFsharp` 6.2.4 declare MIT. The shipped notice reproduces that upstream text verbatim. That MigraDoc lives in the same repository is taken from the NuGet metadata; the repository tree was not browsed.
  - **Upgrade policy (approved 2026-12-15, replaces the earlier "never upgrade" wording):**
    - Do not upgrade to a non-MIT version. The NuGet metadata of 6.5.0 and 6.5.1 declares `AGPL-3.0-only`.
    - Do not upgrade without verifying the exact target version's licence and compatibility.
    - Any change of licensing model requires explicit approval.
    - Later MIT maintenance releases are not ruled out; each one is checked individually under these rules.
  - Referenced by `DentalLab.Infrastructure` only; Domain and Application have no PDF library types.
  - MigraDoc composes the document (styles, tables, repeated header rows, footer page numbers, pagination); PDFsharp writes the PDF.
  - Fonts: **Noto Sans** Regular and Bold (static hinted TTF, SIL Open Font License 1.1, "Copyright 2022 The Noto Project Authors"), embedded in the Infrastructure assembly and served by an explicit font resolver; no installed, user-profile or downloaded fonts.
  - Licence notices ship in `licenses\` of the published output (`PDFsharp-MigraDoc-LICENSE.txt`, `NotoSans-OFL.txt`).
- **Rules:**
  - PDF rendering sits behind the `IPdfRenderer` abstraction (Application); no Chromium, HTML-to-PDF, external service or second PDF library.
  - Fonts are embedded locally and support ë, Ë, ç and Ç; generation is fully offline.
- **Affected tasks:** T19, T21, T24

### D021 — Solution architecture
- **Status:** Approved (amended 2026-11-30: independent frontend and backend)
- **Repository:** one Git repository containing two independent applications:
  - `backend/`: `DentalLab.sln`, `src/DentalLab.Domain`, `src/DentalLab.Application`, `src/DentalLab.Infrastructure`, `src/DentalLab.Api`, `tests/`.
  - `frontend/`: the React + TypeScript + Vite application.
  - `docs/` and `CLAUDE.md` stay at the root.
- **Decision (backend):** A modular monolith in four projects (`DentalLab.Domain`, `DentalLab.Application`, `DentalLab.Infrastructure`, `DentalLab.Api`), with module folders and namespaces inside each. The solution file is **`DentalLab.sln`** (traditional format, fully supported by Visual Studio 2022 and the `dotnet` CLI; amended from `.slnx` on 2026-11-29).
- **Rules:**
  - One shared DbContext.
  - Dependencies point one way: Api → Application/Infrastructure, Infrastructure → Application → Domain. Domain has no dependency on EF Core or HTTP.
  - Application services and explicit mapping. Transactions wherever atomicity is required.
  - **Not allowed:** a project per module, microservices, an event bus, distributed infrastructure.
  - Architecture tests enforce the important boundaries.
  - The backend builds, tests, publishes and deploys without Node.js or the frontend. The frontend builds without the backend. They share no code or build artifacts, only the REST/OpenAPI contract.
- **Affected tasks:** T02, T03, T05, all (see ADR 0002)

### D022 — Production deployment
- **Status:** Approved (partially deferred) (amended 2026-11-30: independent frontend and backend)
- **Decision:** Native Windows with Microsoft IIS on one server, hosting **two independent IIS sites**. PostgreSQL runs as a Windows Service.
  - **Backend site:** the ASP.NET Core API with the **.NET 9 Hosting Bundle** (the last released 9.0.x patch).
  - **Frontend site:** the built SPA as static files.
- **Rules:**
  - Hostnames are configurable, for example `https://dentallab.lan` (frontend) and `https://api.dentallab.lan` (API).
  - Both must be subdomains of one private domain so they are *same-site*. Access by IP address is unsupported.
  - Separate sites, application directories, app pools, deployments and manual rollbacks.
  - The frontend site serves static files only. Its SPA routing fallback uses **IIS URL Rewrite** (`web.config` shipped with the frontend build).
  - The API keeps endpoints under `/api` and serves no frontend files.
  - No reverse proxy, API gateway or BFF connects the two.
  - Persistent data stays outside both deployment directories.
  - Access is over the local LAN only, and everything works without internet.
  - Production has no dependency on Docker, Docker Compose, Linux or Nginx.
- **Deferred → T33:** the exact Windows edition and the server hardware. These don't block T02–T32.
- **Affected tasks:** T02, T04, T05, T06, T33 (see ADR 0001)

### D023 — LAN HTTPS
- **Status:** Approved (amended 2026-11-30: independent frontend and backend)
- **Decision:** HTTPS for **both** sites, with a certificate issued by a trusted private CA and bound in IIS using host headers and SNI.
- **Rules:**
  - The root CA is created with built-in Windows PowerShell tools. Its private key is kept offline, not on the server.
  - One leaf certificate has SANs for **both hostnames** (frontend and API) and is renewed according to a documented procedure.
  - The root certificate is installed on each client device, following a documented procedure.
  - Compatibility is verified on the client devices the lab actually uses.
  - TLS 1.2+ only. Access is restricted to the LAN by Windows Firewall.
  - Normal operation never depends on the internet.
- **Affected tasks:** T06, T33, T34

### D024 — Backup and recovery
- **Status:** Approved (partially deferred)
- **Decision:**
  - Task Scheduler runs PowerShell scripts nightly: a `pg_dump` of the database, then a copy of the file store, all encrypted into a **restic** repository.
  - The backup contains the documents, attachments, configuration, persistent Data Protection keys and the relevant pre-deployment dumps.
- **Consistency rules** (database first, files second):
  - A file is completely written (temp file + atomic rename) **before** the database row that references it is committed.
  - Existing persistent files are never overwritten.
  - Files are never physically deleted while a backup is running. Deletion runs only in a maintenance job outside the backup window, after a grace period.
  - A backup succeeds only if **both** the database step and the file step succeed.
  - A restore test checks that every referenced file exists and that its checksum matches.
- **Visibility:** a backup failure is recorded in the Windows Event Log and shown to administrators.
- **Deferred → T34:** the physical backup destination and whether an off-site copy is available.
- **Affected tasks:** T18, T19, T34 (see ADR 0005)

### D025 — Language
- **Status:** Approved
- **Decision:** Albanian is the default and, for now, the only UI language. Frontend strings are centralized through **react-i18next**. No other languages are implemented in the MVP.
- **Rules:**
  - PDFs are in Albanian.
  - Source code, database identifiers, API contracts, technical documentation, ADRs and CLAUDE.md are in English.
  - The backlog stays in Albanian.
- **Affected tasks:** T05, T19, all docs

### D026 — Permissions
- **Status:** Approved
- **Decision:** Exactly one role per user. Roles have configurable permissions drawn from a permission catalog defined by the application.
- **Final catalog:** the backlog §5 permissions plus `Orders.Reopen`, `Attachments.View`, `Attachments.Manage`, `Materials.ViewCost`, `Inventory.View`, `Quotations.Issue`, `Quotations.Cancel`, `Payments.Reverse`.
- **Rules:**
  - Authorization is enforced by the backend, with deny by default. It is never based on role names.
  - The last active administrator is protected.
  - Sensitive financial data (prices, costs, totals, balances) is hidden from users without permission.
  - On each authenticated request, the current user's active status, login status, role and permissions are **resolved from the database**. Changes to permissions, roles or the user's active status apply on the next request.
  - There is **no permission caching** in the MVP unless measurements show it's needed. Periodic SecurityStamp validation alone is not relied on.
  - **Cross-origin clarification (2026-11-30):** separating the applications changes nothing in authorization.
    - The frontend reads the current user's permissions from the API only to shape menus and screens.
    - CORS is not an authorization mechanism. Every API endpoint still enforces authentication, permissions and antiforgery.
- **Affected tasks:** T07, T08, all API tasks (see ADR 0003)

### D027 — IIS application pools
- **Status:** Approved (amended 2026-11-30: independent frontend and backend)
- **Decision:** Two dedicated application pools, both running as ApplicationPoolIdentity and "No Managed Code":
  - `DentalLabApi`: in-process ASP.NET Core hosting, a single worker process, `AlwaysRunning` plus preload where supported, and no unnecessary periodic recycling.
  - `DentalLabWeb`: static files only, default settings, and no access to the data root.
- **Rules:**
  - The application must still tolerate recycles and process restarts without losing or corrupting data.
- **Affected tasks:** T02, T19, T33

### D028 — Configuration and Data Protection
- **Status:** Approved
- **Decision:** Standard ASP.NET Core configuration: `appsettings.json` and `appsettings.Production.json`, with no secrets in either.
  - Development secrets use `dotnet user-secrets`.
  - **Amendment (approved 2026-12-06):** development may also use an optional, developer-specific `appsettings.Local.json` in the API project.
    - It is loaded only when the ASP.NET Core environment is Development, never in Production or other environments.
    - It is git-ignored and excluded from the build and publish output. The template `appsettings.Local.example.json` is tracked and contains no real credential.
    - It overrides `appsettings.json`, `appsettings.Development.json` and user-secrets. Environment variables and the command line still override it.
    - The EF Core design-time factory reads the connection string with the same Development precedence, so `dotnet ef database update` works locally without `--connection`. Where a command supports `--connection` (`database update`, `migrations list`, the bundle executable), it still overrides the configured value, and production migrations always use it explicitly (D030).
    - The factory doesn't read the external secrets file, which the runtime adds last. A missing connection string fails with an explicit error; there is no fallback to another database.
  - Production secrets live in an **external, NTFS-protected configuration file** under the configurable data root, outside Git and the webroot. It is loaded through the standard JSON configuration provider.
- **Rules:**
  - Every persistent storage path is configurable. No drive letter (such as `D:`) is assumed.
  - **CORS:** the allowed frontend origins are configured in `Cors:AllowedOrigins`. They're non-secret, so they live in `appsettings.Production.json` or the external file. There's never a wildcard with credentials, and startup fails in Production if the list is empty or contains `*`.
  - **Frontend runtime configuration:** the frontend reads the API base URL from `config.json` at startup, so one build serves any hostname. The master copy is kept under the configurable data root (`config\frontend\config.json`, backed up, no secrets). The frontend deployment copies it into the site.
  - Data Protection keys persist to a configurable directory outside the deployment directory, protected by NTFS. The application name is fixed as `DentalLab`.
  - Data Protection keeps its standard lifetime and rotation behavior.
  - **Not used:** mandatory DPAPI, custom key encryption, custom rotation, external secret managers, extra key-management infrastructure.
  - Sessions survive IIS recycles and deployments.
  - **Accepted limitations:**
    - Keys are stored unencrypted at rest and are protected only by NTFS permissions. ASP.NET Core logs a warning about this at startup; the warning is expected.
    - Anyone with administrator access, or access to a backup, can read the keys and the secrets file. Backups are therefore encrypted (D024).
    - After a restore onto another machine, users may need to log in again. This is acceptable.
- **Affected tasks:** T02, T04, T05, T06, T33, T34 (see ADR 0003, ADR 0005)

### D029 — PostgreSQL application user
- **Status:** Approved (amended 2026-11-30, T03: one application user replaces the three roles)
- **Decision:** One dedicated PostgreSQL user `dentallab`, **not a superuser**, owns the database `dentallab`.
  - The same user runs the application, the explicit migrations (bundle) and the backups (`pg_dump`).
  - There is a single connection string, `ConnectionStrings:DentalLab`.
- **Rules:**
  - PostgreSQL listens on localhost only. The superuser is used only once, to run `backend/database/init-database.sql`.
  - The password is configurable and set interactively (`\password`); it's stored only in user-secrets (development) or the protected secrets file (production).
  - The migrations history lives in its own `migrations` schema.
  - **Accepted trade-off:** the application user can change the schema and any data in its own database.
    - The original runtime-role restriction on audit tables (INSERT and SELECT only) no longer exists at the database level.
    - Audit protection is application-level (no edit or delete endpoints). Any database-level guard, such as a trigger, is decided in T09.
  - **Superseded:** the migrator, runtime and backup role separation (original T01 decision).
- **Affected tasks:** T03, T09, T33, T34

### D030 — Deployment and manual rollback
- **Status:** Approved (amended 2026-11-30: independent frontend and backend)
- **Decision:** The backend and the frontend are **deployed and rolled back independently**. Each has one fixed IIS application directory, its own script, and at least the current and previous packages retained.
  - **Backend deployment:** the steps below, including the pre-deployment database backup and explicit migrations.
  - **Frontend deployment:** stop the frontend site, copy the package, copy `config.json` from the data root, start, verify. **No database backup or migrations.**

```mermaid
flowchart TD
    S1["1. Stop API app pool<br/>confirm writes stopped"] --> S2["2. pg_dump pre-deploy backup<br/>preliminary check: pg_restore --list"]
    S2 --> S3["3. Run migrations explicitly<br/>migration bundle, application user"]
    S3 --> S4["4. Deploy backend package into API directory"]
    S4 --> S5["5. Start API app pool"]
    S5 --> S6["6. Verify /health/ready"]
    S1 & S2 & S3 & S4 & S5 & S6 -. any failure .-> F["STOP and report<br/>no automatic action"]
```

- **Rules:**
  - Stop and report on any failure.
  - **Never** automatically roll back the application, reverse migrations, or restore the database.
  - Never run migrations at application startup.
  - Keep the previous package and the pre-deployment backup.
  - The manual application rollback procedure and the manual database recovery procedure are documented.
  - Every release note states whether **app-only rollback** is supported.
  - Prefer backward-compatible migrations where practical. There is no additive-only restriction.
  - **Not used:** blue-green deployment, automated release switching, release-management infrastructure, cross-application deployment orchestration.
  - **API compatibility:**
    - Backend changes stay backward-compatible with the deployed frontend where practical.
    - **Backward-compatible changes** of either application may be deployed independently.
    - **Breaking API changes** require a **coordinated deployment of both applications in a maintenance window**. They are announced in the release notes and deployed backend first, then frontend, with rollback in reverse order.
    - Rollback remains manual.
    - **No mandatory API versioning** and no compatibility infrastructure (version negotiation, compatibility gateways or similar).
    - Each release note records the compatible version of the other application.
  - Manual rollback is available separately for the frontend (previous package, no database action) and for the backend (app-only, or database recovery).
  - **If `robocopy /MIR` is used:**
    - it targets only the respective application directory (backend or frontend);
    - the source and destination paths are validated first (they must exist, must not be equal, must not be a drive root, and must not be or contain a persistent data directory);
    - persistent data directories are never mirrored;
    - exit codes **0–7 mean success and ≥ 8 means failure**.
  - `pg_restore --list` is only a **preliminary** validation. Real recoverability is proven by restore tests in T34.
- **Affected tasks:** T02, T03, T33, T34, T35 (see ADR 0005)

### D031 — Scheduled maintenance
- **Status:** Approved
- **Decision:** Windows Task Scheduler runs simple PowerShell scripts under a dedicated least-privilege local account for:
  - backups;
  - backup verification (`restic check`) and retention (`forget --prune`);
  - log cleanup;
  - disk-space checks;
  - certificate-expiry checks.
- **Rules:** Results go to the Windows Event Log and to a status file the application can surface to administrators. No external job scheduler or monitoring stack.
- **Affected tasks:** T34

### D032 — Development and testing
- **Status:** Approved (partially deferred)
- **Decision:** PostgreSQL integration tests use **Testcontainers only**: real PostgreSQL 17 in a disposable container (amended 2026-11-30, T03; the native fallback was removed). EF Core InMemory and SQLite are never substitutes. The development database is native PostgreSQL. Docker is required only to run the integration tests.
- **Rules:**
  - Production never requires Docker.
  - Test packages (test host, Testcontainers and the architecture-test library) must be stable versions compatible with `net9.0`.
  - Tests must run both from Visual Studio 2022 (17.14 or later) and from the `dotnet` CLI.
  - **Test database setup (T03):**
    - One shared PostgreSQL 17 container per test run, created and removed automatically.
    - Each test class gets its own database, migrated with the real migrations, and connects as a non-superuser application user.
    - No credentials or configuration are needed, and the developer's PostgreSQL is never contacted (enforced by an architecture test).
    - Without Docker the tests fail with an explanation; they're never skipped.
  - **Independent testing:** backend tests don't need Node.js or the frontend. Frontend tests (Vitest) mock the API and don't need the backend. E2E (Playwright) runs against both deployed sites.
  - **Local development** mirrors production's cross-origin, same-site setup:
    - The API runs on `https://localhost:<port>` and the Vite dev server on `https://localhost:5173`, both using the ASP.NET Core development certificate.
    - CORS allows the dev origin.
    - There's no dev proxy that hides the cross-origin behavior. The details are finalized in T05 and T06.
- **Deferred → before adopting Docker Desktop:** verify that the Docker Desktop licence terms apply to the developer or organization. Until Docker is available, the PostgreSQL integration tests can't run.
- **Affected tasks:** T02, T03, T05, T35

---

## Identity and session parameters (approved with T06, 2026-12-03)

These fill in values that ADR 0003 required but didn't fix. They are implementation parameters, not new business rules.

| Parameter | Decision |
|---|---|
| Session cookie | Browser-session cookie (no persistent "remember me"). Sliding idle timeout **60 minutes**, absolute lifetime **12 hours** after sign-in |
| Cookie names | `__Host-DentalLab.Auth` and `__Host-DentalLab.Antiforgery`. The `__Host-` prefix makes browsers enforce Secure, Path=/ and no Domain (host-only), as ADR 0003 requires |
| Password policy | Minimum **6 characters**, at least **1** unique character, no forced uppercase, lowercase, digit or special characters (confirmed by the product owner, 2026-12-04) |
| Lockout | **5** failed attempts lock the account for **15 minutes** (confirmed by the product owner, 2026-12-04) |
| Login identifier | User name (case-insensitive). Email is optional and not used to sign in |
| Login failures | **Fully generic**: unknown user, wrong password, inactive, login-disabled and locked out all return 401 `invalid_credentials` |
| Bootstrap administrator | Explicit one-time command `DentalLab.Api bootstrap-admin`, with the user name and initial password from `Bootstrap__AdminUserName` / `Bootstrap__AdminPassword` for that run only. It works only while no user exists, never runs at startup, and the account must change its password. Its administrator role is assigned in T07 |
| Identity roles | ASP.NET Core Identity's role tables aren't used. The single application role per user is T07's custom Role (D026) |
| Antiforgery validation | The framework's `IAntiforgery` validates every POST/PUT/PATCH/DELETE through one MVC filter. MVC's own `AutoValidateAntiforgeryToken` needs view services, which a REST API doesn't register. Failures return 400 `antiforgery_validation_failed` |
| Sign-in gate | `SignIn.RequireConfirmedAccount = true`, so Identity consults `ActiveUserConfirmation` and only active users with application access can sign in. "Confirmed" means `IsActive` and `CanLogin`, not a confirmed email (email and phone confirmation stay off). Added after the Windows test run found that inactive and login-disabled users could sign in (2026-12-04) |

**Left to T07** (recorded in the backlog's T07 requirements and acceptance criteria):
- Server-side enforcement of `mustChangePassword`: blocking other protected endpoints until the password is changed. In T06 the flag is stored, returned by login and `me`, and cleared by the password change.
- Per-request enforcement of `IsActive` and `CanLogin`, so access is revoked for users who are already signed in. In T06 these flags are enforced only at sign-in, and an existing session ends only when the user's security stamp changes.
- Atomic bootstrap: the first administrator and its administrator role are created in one transaction.

All three items were implemented in T07 (see below).

**Verification moved to T33 (approved planning decision, 2026-12-04):** the early two-site IIS smoke test and login without internet, originally T06 acceptance criteria, are mandatory acceptance criteria of T33, where the real Windows/IIS deployment is set up. The procedure is `docs/runbooks/t06-windows-verification.md`, Part B. These checks have not been run yet. T06 is complete on the basis of the Windows backend test results (194/194, twice).

## Roles, permissions and user management parameters (T07, 2026-12-07)

Implementation parameters for D003, D026 and ADR 0003. They don't change any business rule. They are pending approval together with T07.

| Parameter | Decision |
|---|---|
| Model | `identity.permissions` (the fixed catalog, seeded by the migration with exactly the D026 identifiers), `identity.roles` (unique name, ignoring case; `xmin` version) and `identity.role_permissions` (primary key role + permission, foreign key to the catalog). `identity.users.RoleId` is required. No per-user overrides, hierarchy or inheritance |
| Permission check | `[RequirePermission(...)]` on controllers or actions; several permissions mean any one of them. The user's account state, role and permissions are read from the database once per request (one query) while the session cookie is validated. No cache |
| Default deny | An MVC convention adds a deny-all policy to every action that declares neither a policy nor `[AllowAnonymous]`. An architecture test fails the build's tests for such an action. There's no global fallback policy, so unknown routes stay 404 |
| Session checks | Every authenticated request rejects the session (401, cookie cleared) when the user no longer exists, is inactive, has `CanLogin = false`, or the security stamp in the cookie differs from the database. This replaces the periodic security-stamp check |
| Session-ending events | Role change, deactivation, revoking `CanLogin` and an administrator password reset renew the security stamp. Permission changes on a role don't end sessions; they apply on the next request. A user's own password change keeps the current session (T06) |
| Pending password change | With `MustChangePassword`, every protected endpoint returns 403 `password_change_required`, except `GET /api/auth/me` and `POST /api/auth/change-password`. `POST /api/auth/logout` and `GET /api/antiforgery/token` are anonymous. Account-state checks still apply |
| Eligible administrator | An active user with `CanLogin = true` whose role grants both `Users.Manage` and `Roles.Manage`. Role names are never used |
| Last administrator | Every user or role change that could reduce the eligible administrators takes one PostgreSQL transaction-level advisory lock (`pg_advisory_xact_lock`), applies the change, counts the eligible administrators, and rolls back with 409 `last_administrator` when none would remain. The lock serializes concurrent changes, so two requests can't each remove one of the last two administrators |
| Role deletion | Only a role without users can be deleted (409 `role_in_use` otherwise), because every user has exactly one role |
| Role list | `GET /api/roles` is allowed with `Roles.Manage` or `Users.Manage` (assigning a role needs the list). Everything else on roles and the catalog needs `Roles.Manage` |
| User name | The login identifier; set at creation and not changed by updates |
| New users | Active. With `CanLogin` they get an initial password and `MustChangePassword = true`; without it they have no password |
| Password reset | `Users.Manage` sets a new password (T06 policy). It sets `MustChangePassword`, clears the lockout and ends the user's sessions |
| Concurrency | Roles and users carry `version` (`xmin`); a stale version returns 409 `concurrency_conflict` |
| `me` contract | `id`, `userName`, `fullName`, `mustChangePassword`, `role { id, name }`, and `permissions` (catalog order). The UI mirrors permissions only; the API remains the security boundary |
| Bootstrap | `bootstrap-admin` creates or completes the role `Administrator` with every permission and creates the user in one transaction under the same advisory lock. It still runs only while no user exists |
| Existing databases | Migration `20261206205851_AddRolesAndPermissions` assigns users that already exist (only the bootstrap administrator can exist after T06) to a new `Administrator` role with every permission, and sets their `FullName` to the user name. An empty database gets the catalog and no role |

## Frontend authentication and administration parameters (T08, 2026-12-07)

Implementation parameters for the SPA. They don't change any business rule. Approved 2026-12-08 together with T08, subject to the permission-subset rule and route-level code splitting below (both implemented).

| Parameter | Decision |
|---|---|
| Session source | `GET /api/auth/me` through TanStack Query, in memory only. Nothing about the session, the user or permissions is written to localStorage or sessionStorage; the HttpOnly cookie is the only credential |
| Initial load | Protected routes wait for `me`. 401 → login page (remembering the in-app path); a network or server failure → error screen with retry, never "signed out" |
| Session end | Any query or mutation answered with 401 `unauthorized`, or `me` returning 401, ends the local session once: in-flight requests are cancelled, every query except `me` is removed, the antiforgery token is dropped, and the login page shows "session ended". Concurrent 401s don't repeat this |
| Identity change | After login, logout or a different user in `me`, all previous user data is removed before the new user's pages load |
| 403 | `forbidden` or `password_change_required` from any request refreshes `me`, so menus, routes and the mandatory password change follow the backend |
| Antiforgery | The token is dropped before login, after login, logout and the own password change, and after a 400 `antiforgery_validation_failed`. Failed requests are never replayed automatically |
| Logout failure | A network failure during logout keeps the user signed in (the server session is still valid) and shows the error |
| Permission UI | `useCan()` and `RequirePermission` check the exact catalog identifiers from `me`, any-of. No role names, no administrator bypass. The menu shows Users (Users.Manage) and Roles (Roles.Manage) |
| Forms | React Hook Form with Ant Design layout (the T08 backlog item). API validation errors are shown on the matching fields with the form's own Albanian messages; keys are matched case-insensitively, so ASP.NET Core's PascalCase keys (implicit required) also land on the right field |
| API client | No OpenAPI client generation (the decision deferred from T05). Each feature keeps small hand-written contracts next to its hooks; `me` is validated with Zod. Revisit if the API grows enough to justify generation |
| Administration UI | Users: paged list with search and status filter, create, edit (name, email, role, active, application access), password reset. Roles: list, create, edit with permissions grouped by module and Albanian labels, delete (only without users). Stale `version` → message with "Reload" |
| Code splitting | Administration pages (users, roles, role editor, settings, audit) are `React.lazy` route chunks inside `RequirePermission` with `Suspense` + `LoadingState`. Auth and route guards stay in the main bundle and run first, so a user without the permission or without a session never downloads the page. All chunks are hashed local assets (`verify:dist`); no manual chunking |

## Permission-subset rule (T08 security fix, approved 2026-12-08)

Fixes two privilege-escalation paths found during T08: `Users.Manage` alone could assign any role, create privileged users or reset an administrator's password; `Roles.Manage` alone could add any permission to its own role. No new permissions, hierarchy or role-name checks.

| Parameter | Decision |
|---|---|
| Rule | A caller may act only on roles whose permissions are all among the caller's own (current, from the database). Roles: create → requested set ⊆ caller; update → existing set ⊆ caller **and** requested set ⊆ caller; delete → existing set ⊆ caller. Users: create → assigned role ⊆ caller; update (including activation, deactivation, `CanLogin`, name and email) → current role ⊆ caller **and** requested role ⊆ caller; admin password reset → target's role ⊆ caller |
| Self-management | No exception: the same rule applies to the caller's own role and account. Narrowing one's own role is allowed (the requested set is still a subset) |
| Response | 403 ProblemDetails `permission_delegation_forbidden`. Existing checks keep their order and codes (`not_found`, `role_in_use`, `last_administrator`, `concurrency_conflict`) |
| Consistency | Checked inside the transaction that holds the identity-administration advisory lock (`AdministratorInvariant`). Role creation and the admin password reset now take that lock too. A caller who is no longer active or lost application access has no permissions for the check |
| Administrators | A role holding the whole catalog satisfies every check, so full administrators keep every capability |
| UI | The role editor disables permissions the user doesn't hold and makes a role with permissions beyond the user's own read-only. The user form can't pre-filter roles without exposing role permissions, so the API's 403 is shown with an Albanian message. The backend stays authoritative |

## Laboratory settings and audit parameters (T09, 2026-12-08)

Implementation parameters for T09 (D002, D015, D029, ADR 0003). They don't change any business rule. Approved together with T09 (2026-12-08).

| Parameter | Decision |
|---|---|
| Settings model | One typed row `settings.laboratory_settings` (`Id = 1`, check constraint; created by the migration), `xmin` version. Fields: name, address, phone, email, website, business identifier (NIPT, letters and digits, upper-cased), ALL and EUR bank accounts (bank name, IBAN, SWIFT; each optional), print patient reference on quotations, print patient reference on invoices, logo metadata. No key-value store; infrastructure configuration stays in configuration files |
| Defaults | Empty name; both patient-reference print settings **off** (privacy by default, D002); no logo |
| Validation | Name required (≤ 200). IBAN: ISO 13616 shape + mod-97 check digits, stored without spaces in upper case. SWIFT/BIC: 8 or 11 characters. A bank account with a bank name or SWIFT needs an IBAN |
| Endpoints | `GET`/`PUT /api/settings`, `PUT`/`GET`/`DELETE /api/settings/logo`, all `Settings.Manage`. `PUT` carries `version` (stale → 409 `concurrency_conflict`) |
| Logo | PNG or JPEG identified by signature bytes (declared type and name ignored; SVG rejected), ≤ 1 MiB (413 `payload_too_large`; request limit 1 MiB + 64 KiB). Stored write-once as `{DataRoot}\files\settings\logo-{guid}.{png|jpg}`: temporary file, flush, rename without overwrite, then the database reference (with SHA-256, size, type, time) is committed. Replacing or removing the logo never deletes a file. Without a configured data root (Development only) the upload returns 503 |
| Audit model | `audit.entries`: identity id, UTC time, actor user id and user name (snapshot; null for failed logins and `bootstrap-admin`), action, entity type, entity id, correlation id, `changes` (jsonb). No foreign key to users |
| Audited events | `auth.login_succeeded`, `auth.login_failed` (reason; for an unknown user name nothing identifying is stored), `auth.logout`, `auth.password_changed`; `user.created`, `user.updated` (role, `isActive`, `canLogin` with old → new; name and email only as "changed"), `user.password_reset`; `role.created`, `role.updated` (name, description, permissions added/removed), `role.deleted`; `settings.updated` (changed fields old → new), `settings.logo_changed`, `settings.logo_removed` |
| Never recorded | Passwords, hashes, security stamps, cookies, tokens, connection strings, secrets, typed login names that match no user. The writer refuses field names that look like secrets |
| Atomicity | The entry is added to the shared DbContext and saved by the change's own `SaveChanges` inside the same transaction, so a rolled-back change (403, 409, validation) leaves no entry. Authentication events are saved on their own; logout signs out first and only logs a warning if its entry can't be saved |
| Database protection | Triggers on `audit.entries` reject `UPDATE`, `DELETE` and `TRUNCATE` (SQLSTATE 42501). The application has no write endpoint. The database owner `dentallab` could still drop the triggers (accepted, D029); this is not tamper-proofing against the owner |
| Reading | `GET /api/audit` with `Audit.View`: newest first, paged, filters `from` (inclusive), `to` (exclusive), `action`, `entityType`, `entityId`, `actorUserId` |
| Retention | Kept indefinitely in the MVP; no purge job |

## Customer and dentist-contact parameters (T10, 2026-12-08)

Implementation parameters for T10 (D001, D007). They don't change any business rule. **Approved together with T10 (2026-12-08)**, including the rows marked **(approval)**. Approved in particular: optional but unique NIPT, normalized to upper case; deletion only without historical business references; deactivation as the normal way to retire customers and contacts; no customer type field (clinic vs. individual dentist); the customer as the only billing party; contacts never move between customers; `DefaultCurrency` only proposes the currency of new documents; minimal transactional audit.

| Parameter | Decision |
|---|---|
| Customer model | `customers.customers`: name (required, ≤ 200, not blank), optional business identifier (NIPT, letters and digits, upper-cased, ≤ 20), phone, email, address, `DefaultCurrency` (`ALL`/`EUR`, check constraint), `IsActive`, `xmin` version. No clinic/dentist type field: a customer is simply the billing party (D001) |
| Dentist contacts | `customers.dentists`: customer id (FK, required), full name (required, ≤ 200), phone, email, `IsActive`, `xmin` version. Not billing parties; no prices or balances. A contact never moves to another customer |
| Ownership | Contacts are reached only as `/api/customers/{customerId}/dentists/{dentistId}`; a contact under another customer's id is 404 and nothing changes |
| Unique NIPT **(approval)** | A business identifier belongs to one customer only (partial unique index, 409 `customer_business_identifier_taken`), so one taxpayer can't be split across two billing parties. Customers without NIPT are unrestricted |
| Default currency | Only proposes the currency of new documents; changing it never touches existing data and converts nothing. Exact codes only (`eur` is rejected) |
| Deactivation | `PUT` with `isActive`; customers and contacts keep all history. An inactive customer or contact can't be used on a new document: `CustomerService.CheckUsableForNewDocumentAsync(customerId, dentistId?)` returns 409 `customer_inactive`/`dentist_inactive`, and 400 on `customerId`/`dentistId` for an unknown customer or a dentist of another customer. Order, quotation and invoice tasks call it when creating documents |
| Deletion **(approval)** | `DELETE` is allowed only while nothing references the customer or contact (for example one created by mistake); the contacts are deleted with their customer. Later document tables reference them with restricting foreign keys, so a customer or contact with history returns 409 `customer_has_history`/`dentist_has_history` and stays. Deactivation is the way to retire it |
| Endpoints | `GET /api/customers` (`search`, `isActive`, `currency`, paging), `GET /api/customers/{id}` (with contacts), `GET /api/customers/{id}/dentists` (`isActive`), `GET /api/customers/{id}/dentists/{dentistId}`: `Customers.View`. `POST`/`PUT`/`DELETE` on the same resources: `Customers.Manage`. `PUT` carries `version` (stale → 409 `concurrency_conflict`) |
| Search | Case-insensitive "contains" on name, NIPT, phone, email and the names of the customer's contacts; wildcards are literal. Ordered by name |
| Audit | `customer.created` (currency, active), `customer.updated` (currency and `isActive` old → new; name, NIPT, phone, email, address only as "changed"), `customer.deleted` (number of contacts); `dentist.created`/`updated`/`deleted` (customer id; `isActive` old → new; name, phone, email only as "changed"). Saving unchanged values isn't audited. Same transaction as the change |

### Requirements for the document tasks (from T10, approved 2026-12-08)

Not implemented yet; they apply to the order, quotation and invoice tasks (T15, T20, T23):

- Creating an order, quotation or invoice calls `CustomerService.CheckUsableForNewDocumentAsync` for its customer and, where applicable, its dentist.
- The eligibility check runs in the document-creation transaction and is coordinated with it (for example by locking the customer and dentist rows), so a concurrent deactivation can't slip in between check and creation.
- Document tables reference customers and dentists with restricting foreign keys (`ON DELETE RESTRICT`), never cascading.
- The T10 history tests use a stand-in table; add real document-reference integration tests once those modules exist.
- Changing a customer's `DefaultCurrency` never modifies existing documents or converts historical amounts.

### Customer management UI (T11, approved 2026-12-08)

Approved together with T11, including the financial-section placeholder and the requirements for the document tasks above.

- Routes: `/customers` (`Customers.View`), `/customers/new` (`Customers.Manage`), `/customers/:id` (`Customers.View`; read-only without `Customers.Manage`). Code-split pages behind the permission check; menu entry "Klientët" with `Customers.View`.
- Dentist contacts are managed only inside their customer's page; there is no separate dentist module or menu entry.
- Deletion always asks for confirmation; a 409 for history explains that the customer or contact should be deactivated instead.
- The customer page shows a static placeholder for the financial sections (orders, documents, payments) that later tasks add; no amounts are shown.

## Product catalog and standard price parameters (T12, approved 2026-12-08)

Implementation parameters for T12 (D007, D026). They don't change any business rule. **Approved together with T12 (2026-12-08)**, including the rows marked **(approval)**: optional category; codes in upper case, unique ignoring case and changeable; category names unique ignoring case; no deletion of a category in use; products created without prices; standard prices through the separate `Prices.Manage` endpoint; price changes advance the product version; `prices` omitted entirely without `Prices.View`; independent ALL/EUR prices; missing price distinct from zero; deactivation instead of deletion for products with history; actual amounts kept in audit storage, with the response correction below. Customer prices and the price resolver are T13; the catalog UI is T14.

| Parameter | Decision |
|---|---|
| Categories | `catalog.product_categories`: name (required, ≤ 100, not blank), unique ignoring case (`NormalizedName`, 409 `category_name_taken`), `xmin` version. **(approval)** A category can't be deleted while products use it (409 `category_in_use`); it is renamed or emptied first |
| Products | `catalog.products`: code (required, ≤ 30, letters, digits, `.`, `_`, `-`, starting with a letter or digit), name (≤ 200), unit (free text, ≤ 20, e.g. "copë"), optional category (restricting FK), `IsActive`, `xmin` version. **(approval)** The category is optional |
| Product code **(approval)** | Trimmed and stored in upper case, so codes are unique ignoring case (unique index plus check constraint `Code = upper(btrim(Code))`; 409 `product_code_taken`). The code may be changed later; documents keep their own snapshot of it |
| Standard prices | `catalog.product_prices`: primary key (`ProductId`, `Currency`), so at most one price per currency; `Currency` `char(3)` limited to `ALL`/`EUR`; `Amount` `numeric(18,2)`, check `>= 0`, and ALL amounts must be whole (`ck_product_prices_all_whole`). Prices are deleted with their product (only possible without history) |
| Currency scale | Validator: `Currencies.IsValidAmount` (ALL 0 decimals, EUR 2, non-negative, ≤ the `numeric(18,2)` maximum); out-of-scale values are rejected (400), never rounded. Responses render ALL without decimals |
| Missing price | No row means "no price in this currency" and is returned as `null`; it is never treated as zero. An explicit `0` is a real price. ALL and EUR are independent; nothing is converted |
| Price changes **(approval)** | Products are created without prices. Prices are set only through `PUT /api/products/{id}/prices` (`all`, `eur`, `version`; `null` removes that currency's price). The product row is locked and its version checked, so a price change advances the product version and concurrent changes give one success and one 409 `concurrency_conflict` |
| Price visibility **(approval)** | Without `Prices.View`, product responses (list, detail, and the responses to create and update) omit the `prices` property entirely, not just its values |
| Lifecycle **(approval)** | `DELETE` only while nothing references the product (later document lines use restricting FKs → 409 `product_has_history`); deactivation (`isActive: false`) is the way to retire it. `CatalogService.CheckUsableForNewDocumentAsync(productId)`: unknown → 400 on `productId`, inactive → 409 `product_inactive` |
| Endpoints | `GET /api/product-categories`, `GET /api/products` (`search` on code or name, `categoryId`, `isActive`, paging; ordered by name then code), `GET /api/products/{id}`: `Products.View`. `POST`/`PUT`/`DELETE` on categories and products: `Products.Manage`. `PUT /api/products/{id}/prices`: `Prices.Manage` (`Products.Manage` alone is refused). `PUT` carries `version` (stale → 409 `concurrency_conflict`) |
| Audit **(approval)** | `product_category.created`/`updated`/`deleted` (name, old → new on rename); `product.created` (code, name, unit, category name, active), `product.updated` (only changed fields, old → new), `product.deleted` (code, name); `product.prices_updated` with the old → new amount per changed currency, stored in full. Unchanged saves aren't audited. Same transaction as the change |
| Migration | `20261208152138_AddProductCatalog` (schema `catalog`, three tables, the checks and indexes above) |

### Corrections required with the T12 approval (2026-12-08)

- **Audit price visibility:** `Audit.View` alone must not reveal prices. Audit entries keep their complete values in the database (append-only, never rewritten), and `GET /api/audit` hides them in the response for callers without the needed permission, using their current permissions (`AuditValueProtection`, Application/Audit). A user with `Audit.View` but without `Prices.View` sees that a price change happened (action, entity, actor, time, and the identifying fields `customerId`, `productId`, `productCode`, `currency`), while every other field `x` is replaced by `"xChanged": true`. Unknown fields are hidden by default. `Audit.View` plus `Prices.View` sees everything; `Prices.View` without `Audit.View` gets no audit access. Protected actions: `product.prices_updated` and `customer_price.*`.
- **Future requirement (Materials.ViewCost):** when inventory or material costs are audited (T28–T30), their actions are added to `AuditValueProtection` with `Materials.ViewCost`, so `Audit.View` alone never reveals costs either.
- **Local-settings regression:** commit `c15dcbf` replaced the `DentalLab.Api.csproj` exclusion of `appsettings.Local.example.json` with an entry for a different name, so the tracked template (`appsettings.Local.example.json`, placeholder password only) was copied to the build output and would have been published, the tracked `appsettings-example.Local.example.json` was not excluded either, and two `LocalSettingsPolicyTests` failed. Corrected: one `<Content Update>` excludes `appsettings.Local.json`, `appsettings.Local.example.json`, `appsettings-example.Local.json` and `appsettings-example.Local.example.json` from build and publish output; `appsettings.Development.json` is copied to the build output only; `appsettings.json` and `appsettings.Production.json` are unchanged. New tests require an exclusion for every other `appsettings*.json` in the Api folder and check the real build output. A fresh Release publish contains only `appsettings.json` and `appsettings.Production.json`.

### Requirements for the pricing and document tasks (from T12)

The T13 items are implemented (see the T13 section below); the others apply to T14, T15, T20 and T23:

- **T13 (done):** the resolver uses the standard price of the document currency when there is no customer price. A missing price in that currency is an explicit error (the line can't be priced), never zero, and never taken from the other currency.
- **T13 (done):** customer prices follow the same per-currency scale, non-negative and uniqueness rules, with their own permission checks.
- **Documents (T15, T20, T23):** lines snapshot product code, name, unit, currency and the standard/suggested/final price with its source. Later catalog changes (code, name, prices, deactivation) never alter existing lines or issued documents.
- **Documents:** creating a line calls `CatalogService.CheckUsableForNewDocumentAsync`, coordinated with the creation transaction like the customer check.
- **Documents:** line tables reference `catalog.products` with restricting foreign keys (`ON DELETE RESTRICT`). The T12 history test uses a stand-in table; add real document-reference tests once those modules exist.
- **T14 (done):** Albanian audit labels for `product_category.*` and `product.*` (actions and entity types), prices hidden in the UI without `Prices.View`, price editing only with `Prices.Manage`, and amounts formatted by currency scale from backend values.

## Customer-specific prices and price resolution (T13, approved 2026-12-08)

Implementation parameters for T13 (D007, D009, D010, D026). They don't change any business rule. **Approved together with T13 (2026-12-08)**, including the rows marked **(approval)**: `Customers.View` is required on every customer-price endpoint; deleting a customer or product may cascade to its customer prices; inactive customers and products may keep and change prices; an authorized manual price is allowed when no configured price exists; a manual override requires `Prices.Override`; there is no public resolution endpoint; batch resolution without caching; the existing concurrency and audit implementations; the audit price-value protection; and the local-settings exclusions.

| Parameter | Decision |
|---|---|
| Model | `catalog.customer_prices`: `Id`, `CustomerId` (FK `customers.customers`), `ProductId` (FK `catalog.products`), `Currency` (`char(3)`, `ALL`/`EUR`), `Amount` (`numeric(18,2)`), `xmin` version. Unique (`CustomerId`, `ProductId`, `Currency`); index on `ProductId`. Checks: currency, `Amount >= 0`, ALL whole. Dentist contacts have no prices. No discounts, percentages, tiers, validity periods or versioned price lists |
| Validation | Same as standard prices: `Currencies.IsValidAmount` on the request (create: request currency; change: the price's own currency); out-of-scale or negative amounts are rejected (400), never rounded. An explicit `0` is a real price |
| Lifecycle **(approval)** | Customer prices are current configuration, not history: removing one (`DELETE`, audited) restores the standard-price fallback. They are deleted with their customer or product (cascade), which is only possible while those have no history. Inactive customers and products may keep and change their prices; only their use on new documents is restricted |
| Resolution | `PriceResolver.ResolveAsync(customerId, currency, productIds)`: one query for all products; per product the customer price in the requested currency, otherwise the standard price in that currency, otherwise missing (`ResolvedPrice.IsMissing`, source null). Never zero for a missing price, never the other currency, never the customer's default currency instead of the requested one. No caching; it uses the shared DbContext, so it runs inside the caller's document transaction |
| Snapshot | `PriceResolver.Finalize(resolved, manualPrice, canOverride)` → `PriceSnapshot(Currency, StandardPrice, SuggestedPrice, FinalPrice, Source)` with source `Customer`/`Standard`/`Manual`. A manual price needs `Prices.Override` (else 403 `price_override_forbidden`) and the currency scale (else 400); a missing price without a manual one is 409 `price_missing`. **(approval)** An authorized manual price is allowed even when no configured price exists (the backlog diagram checks the manual price first). Quantities, line totals and rounding stay in the document tasks |
| Endpoints **(approval)** | Under the customer, all needing `Customers.View`: `GET /api/customers/{customerId}/prices` (`search` on product code/name, `currency`, paging; ordered by product name, code, currency) and `GET .../prices/{id}` also need `Prices.View`; `POST .../prices` (`productId`, `currency`, `amount`), `PUT .../prices/{id}` (`amount`, `version`) and `DELETE .../prices/{id}` need `Prices.ManageCustomerPrices` (`Prices.Manage` doesn't suffice). Responses carry a `prices` object (`amount`, `standardAmount` for comparison) only with `Prices.View`; otherwise the property is omitted. There is no public resolution endpoint (not required by T13) |
| Concurrency | The unique index decides between concurrent creations (one 201, one 409 `customer_price_exists`). Changes and removals carry the row's `xmin` version (stale → 409 `concurrency_conflict`). No advisory locks |
| Audit | `customer_price.created`/`updated`/`deleted`, entity type `customer_price`, entity id = the price id; changes: `customerId`, `productId`, `productCode`, `currency` and `amount` (old → new on change). Unchanged saves and rejected operations aren't audited. Same transaction as the change. Amounts are hidden from callers without `Prices.View` (T12 correction above) |
| Migration | `20261208173208_AddCustomerPrices` (one table in schema `catalog`) |

### Requirements for the document tasks (from T13)

Not implemented yet; they apply to T15, T20 and T23:

- Price lines with `PriceResolver` (customer, product, the document's selected currency) and store `PriceResolver.Finalize`'s snapshot (standard, suggested, final price and source) with the product code, name and unit.
- Keep the selected document currency; never reprice from the customer's default currency or the other currency.
- Run the customer, dentist and product eligibility checks and price resolution inside the document-creation transaction.
- A manual price requires `Prices.Override` from the caller's current permissions (`canOverride`), validated to the currency scale.
- Compute line totals and document totals with the D007 rules from the final price; the snapshot never changes afterwards.
- Never reprice existing documents automatically when standard or customer prices change.
- **T14 (done):** Albanian audit labels for `customer_price.*` (actions and entity type) and for the redacted `…Changed` fields (`amountChanged`, `ALLChanged`, `EURChanged`); customer price screens need `Customers.View` plus `Prices.View` to read and `Prices.ManageCustomerPrices` to change.

Recorded with the T13 approval (2026-12-08) for T15, T20 and T23:

- A missing standard or suggested price stays `null` in the snapshot, never `0`; an explicit `0` remains a valid price.
- Manual overrides are enforced by the backend (`Prices.Override` from the caller's current permissions), never by the UI alone.
- Snapshots keep the prices actually resolved and the final price actually used.
- Existing documents are never repriced automatically.
- Eligibility checks (customer, dentist, product) are coordinated transactionally with document creation.
- Historical document references (restricting foreign keys) prevent cascading deletion of customers, products and their prices.

## Catalog and customer pricing UI (T14, approved 2026-12-10)

Implementation parameters for T14. No backend change; no business rule changed. **Approved together with T14 (2026-12-10):**
- Verification accepted: backend baseline 486/486, frontend 256/256, lint, typecheck, build and `verify:dist`.
- Product and category management UI, and standard-price editing as a separate action.
- Customer-specific pricing inside the customer page, with a server-side product lookup.
- The listed UI limitations for independent price read/write permissions.
- The hidden / missing / explicit-zero distinction, and the 12-whole-digit input limit.
- Vitest `testTimeout` 5 → 20 s and Testing Library `asyncUtilTimeout` 4 → 10 s.
- Deferred to **T32**: the unrelated Ant Design deprecation warnings and broader frontend performance optimization.

| Parameter | Decision |
|---|---|
| Routes and menu | `/products` (`Products.View`), `/products/new` (`Products.Manage`), `/products/:id` (`Products.View`; product data read-only without `Products.Manage`). Code-split pages behind the permission check; menu entry "Katalogu" with `Products.View`. Customer prices live only inside the customer page (no menu entry) |
| Product list | Server-side search (code or name), category and status filters, paging (20 per page). Price columns ALL and EUR only with `Prices.View` |
| Categories | A compact dialog from the product list: list with product counts (`Products.View`); create, rename and delete with `Products.Manage`. `category_name_taken` is shown on the name field; `category_in_use` explains that the products must be moved first; a stale rename offers a reload |
| Standard prices | A separate card and save (`PUT /api/products/{id}/prices`) from the product data, with the loaded product version; the response replaces the cached product (new version). ALL whole, EUR up to 2 decimals, non-negative, "." or "," as decimal separator, no grouping; values out of scale are rejected, never rounded. Empty field = no price (`null`), `0` = a price. Amounts above 12 whole digits are rejected in the UI so every value stays exact as a JSON number |
| Display | Amounts come only from the backend and are formatted at the currency scale (`sq-AL`) with the currency code. A missing price shows "Pa çmim"; prices the response didn't carry show "E fshehur"; neither is ever shown as 0 |
| Customer prices | In the customer page: list with server-side product search, currency filter and paging (10 per page), showing the customer price, the standard price in the same currency ("Pa çmim standard" when missing) and inactive products. Create (product looked up through `GET /api/products`, one page of 20, never the whole catalog), change amount (from the latest version), remove (the confirmation says the standard price applies again, or that the price will be missing when there is no standard price) |
| Permission combinations (limitations) | `Prices.Manage` without `Prices.View`: no standard-price editing, only a notice (the endpoint replaces both currencies, so a save could overwrite a hidden price). `Prices.ManageCustomerPrices` without `Prices.View`: notice only (the list isn't readable). Creating a customer price also needs `Products.View` for the product lookup; without it the dialog explains this and can't be saved. `Products.Manage` alone sees no prices. `Prices.Override` isn't used by these screens |
| Cached prices | Product queries carry the `Prices.View` state in their key and aren't kept once unused (`gcTime` 0); customer-price queries exist only while the section is shown with `Prices.View`. When `me` reports that `Prices.View` was revoked, price columns, cards and cached amounts disappear; an identity change drops all data (T08) |
| Errors | Albanian messages for `product_code_taken`, `category_name_taken`, `category_in_use`, `product_has_history`, `product_inactive`, `customer_price_exists`, `price_missing`, `price_override_forbidden`; field mapping for `code`, `name`, `unit`, `categoryId`, `all`, `eur`, `productId`, `currency`, `amount`. A stale version offers "Ringarko" and never replays the change. Deletion blocked by history advises deactivation |
| Audit labels | Albanian labels for `product_category.*`, `product.*` (including `prices_updated`) and `customer_price.*`, their entity types, and the catalog fields including the redacted `amountChanged`/`ALLChanged`/`EURChanged` (shown as "u ndryshua", never with a value). Unknown actions are still shown with their code |

## Orders, numbering and idempotent creation (T15, approved 2026-12-10)

Implementation parameters for T15 (D001–D007, D010, D014, D026, ADR 0004). No business rule changed. **T15 approved on 2026-12-10** (backend 569/569; integration 1 min 27 s). Also approved with it:
- Request validation may answer 400 before the action-level `Prices.View` check.
- An idempotent creation retry returns the current representation of the original order.
- Short row-lock waits during concurrent eligibility changes are acceptable.
- Line numbers need no unique constraint while they only order the display.

**Approved on 2026-12-10, before T15 verification:** these seven implementation decisions:
1. Assigning employees at creation also needs `Orders.Assign`.
2. Customer and currency are fixed after creation.
3. Lines are edited by replacing the complete list; existing lines keep their snapshot, and a different unit price on an existing line is a manual price (`Prices.Override`).
4. Orders of a customer deactivated later remain editable (deactivation restricts new documents only).
5. The number's year is the Europe/Tirane business year at creation, not the received date.
6. The dentist FK is `(DentistId, CustomerId)`, which adds the unique constraint `AK_dentists_Id_CustomerId` to `customers.dentists`.
7. `Prices.View` is checked inside the create and replace-lines actions (the endpoint attribute takes one permission set).

| Parameter | Decision |
|---|---|
| Model | `orders.orders`: `Number` (unique, `ORD-YYYY-NNNNN`), `CustomerId`, optional `DentistId`, optional `PatientReference` (≤ 100), `ReceivedDate` (`date`, default today in Europe/Tirane), optional `DueDate` (≥ received), `Notes` (≤ 2000), `Currency` (`ALL`/`EUR`), `Status` (`Pending` at creation), `Total` (`numeric(18,2)`), `CreatedAt`/`UpdatedAt` (UTC), `CreatedByUserId`, `IdempotencyKey` (unique), `RequestFingerprint`, `xmin` version. `orders.order_items`: line number, product, product code/name/unit snapshot, `Quantity` (integer > 0), `Teeth` (`integer[]`, permanent FDI 11–48, sorted, distinct), optional `Arch` (`Upper`/`Lower`/`Both`), optional `Shade` (≤ 20), `StandardPrice`/`SuggestedPrice` (null when missing), `UnitPrice`, `PriceSource`, `LineTotal`. `orders.order_assignments` (order, user, assigned at). No patient registry, no other fields |
| Database guarantees | Restricting FKs to customers, dentists, products and users; the dentist FK is `(DentistId, CustomerId)` → dentists `(Id, CustomerId)`, so the dentist always belongs to the order's customer; lines reference `(OrderId, Currency)` → orders `(Id, Currency)`, so one currency per order. Checks: currency, status, number format, non-negative amounts, ALL whole, positive quantity, FDI teeth, arch, price source, `LineTotal = round(Quantity × UnitPrice, scale)`, due ≥ received. Lines and assignments cascade with their order (orders are never deleted) |
| Quantity and teeth | Quantity is independent of the teeth; when omitted it defaults to the number of teeth (then at least one tooth is required). Teeth and arch are informational |
| Numbering | `documents.document_sequences` (PK `DocumentType`, `Year`; `LastNumber`). `DocumentNumberAllocator.AllocateAsync(type)` requires an open transaction and runs one statement, `INSERT … ON CONFLICT ("DocumentType", "Year") DO UPDATE SET "LastNumber" = "LastNumber" + 1 RETURNING`: the row lock is held until the document commits, a rollback releases the increment, and a new type/year is initialized safely. Year = today's Europe/Tirane business year at creation (not the received date). Types `ORD`, `QUO`, `INV`, independent per type and year; numbers above 99 999 continue with six digits. Reused unchanged by T19/T20/T23. This statement is the "equivalent atomic operation" to ADR 0004's `SELECT … FOR UPDATE` + `UPDATE` |
| Eligibility and locks | Inside the creation transaction, before anything is written: customer and dentist (`CustomerService.CheckUsableForNewDocumentAsync`), products (`CatalogService.CheckUsableForNewDocumentAsync`, batch), new assignees (`UserAdministrationService.LockActiveStatesForAssignmentAsync`). Each reads its rows `FOR SHARE`, always in the order customer → dentist → products by id → users by id, so a concurrent deactivation or deletion waits for the order and is then seen; concurrent orders never deadlock on them. Errors: unknown → 400 on the field (`customerId`, `dentistId`, `items[i].productId`, `assigneeIds`); inactive → 409 `customer_inactive`, `dentist_inactive`, `product_inactive`, `assignee_inactive` (new) |
| Pricing | Batch `PriceResolver.ResolveAsync` in the order's currency, then `PriceResolver.Finalize` per line (`items[i].unitPrice` for errors). Client totals, sources and snapshots are never accepted. `Money.LineTotal`/`Money.Total` (Domain, D007, shared with quotations and invoices); a line or total above `numeric(18,2)` is a 400, never a 500 |
| Creation | `POST /api/orders` with header `Idempotency-Key` (a UUID; missing/invalid → 400 `validation_failed` on `Idempotency-Key`). Needs `Orders.Create` **and** `Prices.View` (financial document, backlog §5; the second permission is checked in the action → 403 `forbidden`). Assignees on creation need `Orders.Assign` **(approval)** |
| Idempotency | Key and fingerprint (SHA-256 of the normalized request) are stored on the order in the creating transaction behind a unique index. Same key, same user and same request → 201 with the existing order (its current state, shaped by the caller's current permissions). Same key with another request or another user → 409 `idempotency_key_reused` (nothing about the original is revealed). Concurrent duplicates: the loser's insert hits the unique index, it rolls back (its number increment too) and replays the winner. Only order creation is idempotent |
| Editing **(approval)** | Customer and currency are fixed after creation. `PUT /api/orders/{id}` (`Orders.Edit`): dentist (a newly chosen one must be an active contact of the customer), patient reference, dates, notes. `PUT /api/orders/{id}/items` (`Orders.Edit` + `Prices.View`): the complete line list; existing lines (by `id`) keep product and price snapshot, may change quantity/teeth/arch/shade, and a different `unitPrice` is a manual price (`Prices.Override`, source `Manual`, standard/suggested kept); new lines need active products and are priced now; omitted lines are removed; no automatic or explicit repricing of existing lines. `PUT /api/orders/{id}/assignments` (`Orders.Assign`): newly assigned users must be active (users without login included); already assigned users deactivated later may stay. Every edit carries the order `version` (stale → 409 `concurrency_conflict`, also when nothing changed). Lines of an existing order may be edited even if its customer was deactivated since (deactivation restricts new documents) |
| Reading | `GET /api/orders` (`Orders.View`): newest first; `search` (number, customer name, patient reference), `customerId`, `status`, `assigneeId`, paging. `GET /api/orders/{id}`. Line `prices` and `total` only with `Prices.View`, otherwise omitted. No public price-resolution endpoint |
| Audit | Entity type `order`. `order.created` (`number`, `customerId`, `dentistId`, `currency`, `itemCount`, `assigneeCount`, `total`), `order.updated` (`dentistId`, `receivedDate`, `dueDate` old → new; `notesChanged`, `patientReferenceChanged`), `order.items_updated` (`number`, `currency`, `itemCount` old → new, `addedCount`, `removedCount`, `changedCount`, `total` old → new), `order.assignments_updated` (`number`, `added`, `removed` user ids). The patient reference value is never audited. `order.created` and `order.items_updated` need `Prices.View` for their values (`AuditValueProtection`; `number`, `dentistId`, `itemCount`, `assigneeCount`, `addedCount`, `removedCount`, `changedCount` stay visible). Rejected operations and unchanged saves aren't audited |
| Privacy | Validation messages never repeat values; request bodies and query strings aren't logged; the patient reference is absent from error responses and logs (tested) |
| Migration | `20261209235246_AddOrdersAndDocumentNumbering` (tables in `orders` and `documents`; adds the unique constraint `AK_dentists_Id_CustomerId` on `customers.dentists` for the dentist FK) |

### For later tasks (from T15)

- **T16:** status transitions (with timestamps and audit), rework and reopening; financial edits (`PUT …/items`) only while the order isn't Delivered, Cancelled or actively invoiced. T15 adds no status endpoint; every order is `Pending`.
- **T17:** Albanian audit labels for `order.created`, `order.updated`, `order.items_updated`, `order.assignments_updated`, entity type `order`, and fields `number`, `dentistId`, `receivedDate`, `dueDate`, `notesChanged`, `patientReferenceChanged`, `itemCount`, `assigneeCount`, `addedCount`, `removedCount`, `changedCount`, `added`, `removed`, `total`/`totalChanged`; Albanian messages for `assignee_inactive` and `idempotency_key_reused`; the client sends a new UUID `Idempotency-Key` per creation attempt and reuses it on retries.
- **T19/T20/T23:** reuse `DocumentNumberAllocator` (types `QUO`, `INV`) inside the issuing transaction, `Money` for totals, the locked eligibility checks and the same idempotency pattern (key and fingerprint stored with the result, unique index).
- **T23:** block financial edits and status changes of actively invoiced orders.

## Order lifecycle (T16, approved 2026-12-10)

Implementation parameters for T16 (D005, D013, D026). No business rule changed. **T16 approved on 2026-12-10** (backend 683/683; integration 3 min 13 s). Items marked **(approval)** were approved with it, together with:
- Cancellation requires a non-blank reason (as reopening does); the 500-character limit applies to both.
- Details and assignments remain editable on Delivered orders.
- The error codes `order_transition_not_allowed` and `order_not_editable`.
- A stale `version` (409 `concurrency_conflict`) takes precedence over every other business check of an order mutation.
- The audit log is the status history; no history table and no migration.

| Parameter | Decision |
|---|---|
| Matrix | Exactly D005: `Pending → InProgress`, `InProgress → Ready`, `Ready → InProgress` (rework), `Ready → Delivered`, `Delivered → Ready` (reopen only), `Pending`/`InProgress`/`Ready → Cancelled`. `Cancelled` is terminal; nothing returns to `Pending`; no same-status transitions. New orders are `Pending`. Centralized in `DentalLab.Domain.Orders.OrderLifecycle` (operation-aware: a transition is allowed only through its operation) |
| Endpoints | `POST /api/orders/{id}/status` `{status, version}` (`Orders.UpdateStatus`; only the four work-progress transitions), `POST /api/orders/{id}/cancel` `{reason, version}` (`Orders.Cancel`), `POST /api/orders/{id}/reopen` `{reason, version}` (`Orders.Reopen`). All return 200 with the order; none needs `Prices.View` (amounts omitted without it). Existing permissions only. The general update endpoint has no status property |
| Reasons **(approval)** | Required for cancel (D013 pattern) and reopen (D005): non-blank, ≤ 500 characters, stored trimmed; 400 `validation_failed` on `reason` |
| Edit restrictions **(approval)** | Lines (`PUT …/items`, financial) only in `Pending`, `InProgress`, `Ready`. Details (`PUT /api/orders/{id}`) and assignments (`PUT …/assignments`), being non-financial, in every status except `Cancelled`. Otherwise 409 `order_not_editable` (new). A transition outside the matrix is 409 `order_transition_not_allowed` (new). No repricing on any transition |
| Cancellation | Keeps the order, lines, snapshots, assignments, number and history; never deletes it and never releases or reuses the number |
| Concurrency | Every lifecycle operation and edit loads the order, rejects a stale `version` (409 `concurrency_conflict`), checks the status and writes the order row with that version as the expected `xmin`. A concurrent mutation that commits first changes `xmin`, so the second write updates no row → 409 `concurrency_conflict` (proven with forced row-lock races: deliver vs line edit, deliver vs cancel, double transition, transition vs assignments/details). No explicit locks added |
| Audit and history | `order.status_changed`, `order.cancelled`, `order.reopened` with `number`, `status` (`from` → `to`) and, for cancel/reopen, `reason`; actor, time and correlation id come from the audit entry. Saved by the same `SaveChanges` as the status. Not price-protected (no amounts). Rejections aren't audited. The audit log is the status history: no history table, no migration |
| Financial status | Orders have no financial or invoicing status that can be set; invoicing never changes the order status (D005) |

### For later tasks (from T16)

- **T17:** Albanian labels: statuses `Pending` "Në pritje", `InProgress` "Në punim", `Ready` "Gati", `Delivered` "Dorëzuar", `Cancelled` "Anuluar"; actions "Fillo punën", "Gati", "Ripunim", "Dorëzo", "Anulo", "Rihap". Audit labels for `order.status_changed`, `order.cancelled`, `order.reopened` and fields `status`, `reason`. Messages for `order_transition_not_allowed` and `order_not_editable`. Offer only the transitions of the current status that the user's permissions allow; ask for a reason on cancel and reopen; hide line editing outside `Pending`/`InProgress`/`Ready`.
- **T23:** while an order is on an active issued invoice, keep `Ready → Delivered` and block: `Ready → InProgress` in `ChangeStatusAsync`, reopen (`ReopenAsync`), cancel (`CancelAsync`), and line edits (`ReplaceItemsAsync`). Add the check in `OrderService.TransitionAsync`/`CheckEditable` from the invoice links, inside the same transaction, and lock order rows at invoice issue so the check and the issue can't interleave.

## Orders UI (T17, approved)

Implementation parameters for T17. No business rule changed. Items marked **(approval)** were approved in the T17 review; the corrections below were verified on 2026-12-14.

| Parameter | Decision |
|---|---|
| Routes and menu | `/orders` (`Orders.View`), `/orders/new` (`Orders.Create`), `/orders/:id` (`Orders.View`); lazy chunks behind the guard; menu entry "Porositë" with `Orders.View`. No kanban, calendar, wizard or extra statuses |
| List | `GET /api/orders` with search, customer (`Customers.View` only), status, assignee and due-date filters, server paging. Columns: number, customer, received, due, status (+ overdue), assignees, total (with `Prices.View`) or currency. The patient reference isn't a column (it stays searchable). Overdue = open status and due date before today's Europe/Tirane date; not a status. The due-date filter was added in the T17 corrections (below) |
| Lookups **(approval)** | Order entry must not need `Users.Manage`: new `GET /api/orders/assignable-users` (`Orders.View` or `Orders.Assign`; active users incl. no-login; id and full name only). The customer and product lookups keep their permissions, so creation also needs `Customers.View` and `Products.View` (a notice explains it); line editing on the details page also needs `Products.View`. The dentist of an existing order can be changed only with `Customers.View` |
| Price preview **(approval)** | `GET /api/orders/price-preview` (authorized in the T17 instructions): batch, `PriceResolver` precedence customer → standard → missing, no conversion, `Orders.Create`/`Orders.Edit` + `Prices.View`, no persistence/number/audit. This revises T15's "no public price-resolution endpoint" |
| Prices in the form | New lines show the suggestion and its source; existing lines their stored snapshot (never repriced). Manual price with `Prices.Override` only; empty = suggested, 0 = price, negative/out of scale rejected; a "Manual" tag and a reset. Changing customer or currency clears manual prices. Unsaved totals are labelled previews and computed in exact integer minor units; saved orders show stored snapshots and total |
| Idempotency | One UUID key per logical attempt, memory only; an uncertain outcome keeps key and request for an explicit retry; no automatic retries. Revised by the T17 corrections (below) |
| Editing | Separate editors for details, lines and assignments, each with its own start version; never replays. `order_not_editable`/`order_transition_not_allowed` reload the order (and show the reason). Conflict reload revised by the T17 corrections (below) |
| Lifecycle | Buttons per status ∩ permissions; cancel/reopen need a reason (≤ 500) in a confirmation dialog with "Mos përfshini emrin ose të dhëna personale të pacientit në këtë fushë."; cancel is described as keeping the order. No invoice checks (T23) |
| List response **(approval)** | `GET /api/orders` rows gain `assignees` (backward-compatible) |
| Audit labels | `order.*` actions, entity `order`, order fields including the redacted `totalChanged`/`itemCountChanged`; status values shown with their Albanian labels |

### Approved T17 decisions (T17 review)

The user approved: `GET /api/orders/price-preview`; `GET /api/orders/assignable-users`; `assignees` in list rows; `Products.View` for line editing in the UI; `Customers.View` to change the dentist; the patient reference not a list column (still searchable); the two adjusted earlier frontend tests; no migration. The missing due-date filter was **not** approved and was added in the corrections.

### T17 corrections (2026-12-14)

| Correction | Decision |
|---|---|
| Due-date filter | `GET /api/orders?dueDateFrom=&dueDateTo=`: optional business dates, inclusive, each usable alone, filtered on the server before paging. With any bound, orders without a due date are excluded. `dueDateFrom > dueDateTo` → 400 `validation_failed` on `dueDateTo`. UI: two compact native date inputs ("Afati nga data", "Afati deri në datën") and "Pastro afatin"; changing them returns to page 1; an inverted range is explained inline and not requested. No calendar view, no new status. Backward-compatible API addition, no migration |
| Uncertain creation outcome | The original payload and key stay in memory while the outcome is unresolved. Changed data is **never** sent under a new key while unresolved (the save is blocked with an explanation); the explicit retry resends the original payload with the original key and opens the order on success (the existing one if the first send had committed). "Abandon" ends the attempt after warning that the order may already exist; only then does a new key start. Navigation away (router blocker) shows the same warning. No automatic retries, no browser storage. A rejection is confirmed by a 4xx on the attempt's first send; **after an ambiguous send**, 401/403/408/425/429 and the codes `antiforgery_validation_failed`, `password_change_required`, `unauthorized`, `forbidden` don't prove that nothing was created and keep the attempt unresolved; other 4xx (validation, 409 business rules) confirm the rejection |
| Concurrency reload | A 409 `concurrency_conflict` explains that another operation changed the order and keeps the input. "Ringarko" first warns that unsaved changes will be discarded; confirming fetches the current order and remounts the editor from it (current values **and** version). The stale input is never re-sent and a fresh version is never attached to it; for the full line-list replacement this means the operator re-enters changes on the server's current list. Nothing is replayed automatically |

### For later tasks (from T17)

- **T18:** attachments section on `/orders/:id` (done, see below).
- **T22 / T25:** reuse `OrderLinesEditor`, `FdiSelector`, `useLinePreview` (with a document-specific preview endpoint or the same resolver) and the `useIdempotentCreate` pattern for quotation issue and direct invoices.
- **T23:** the details page shows backend 409s for actively invoiced orders through the existing error mapping; hide the blocked actions once the order response exposes the invoice link.

## Order attachments (T18, approved 2026-12-14)

Implementation parameters for T18 within D018, D024 and D026. No business rule changed and no permission added.

**Approved by the user (2026-12-14):** logical deletion; physical cleanup of logically deleted and orphaned files deferred to **T34**; default maximum file size 100 MiB; IIS request limit 102 MiB; configurable application upload limits; mutations allowed on `Delivered` and blocked on `Cancelled` orders; mutations don't change the order version; native date inputs for the T17 due-date filter; a loading state instead of upload progress; basic format validation without an integrated malware scanner in the MVP; published orphan files are retained when the database commit outcome is uncertain.

**Verification history:** the first full backend run had 2 integration failures returning 401 (`OrderTests`, `OrderLifecycleTests`); both classes then passed on their own and the whole integration project passed on rerun (390/390, 1 min 42 s). A host clock jump is a plausible explanation, not an established root cause; investigate only if it recurs.

| Parameter | Decision |
|---|---|
| API | `GET`/`POST /api/orders/{orderId}/attachments`, `GET …/{attachmentId}/download`, `DELETE …/{attachmentId}`. Every endpoint needs `Orders.View` plus `Attachments.View` (list, download) or `Attachments.Manage` (upload, remove). An attachment is only found through its own order (another order's id → 404) |
| Formats | Allowlist JPG/JPEG, PNG, PDF, STL (binary + ASCII), PLY, OBJ, chosen by the file-name extension and verified against the content (first 64 KiB plus the total length); `Content-Type` is ignored. 415 `attachment_type_not_allowed` / 400 `attachment_content_invalid`. The checks confirm the format, they **don't** prove a file is free of malware. 3D formats are download-only (`application/octet-stream`); no 3D viewer |
| Limits | `Attachments:MaxFileSizeBytes`, default 100 MiB (D018), 1 byte – 2 GiB. Request limit = file limit + 1 MiB multipart overhead (`IHttpMaxRequestBodySizeFeature` on the upload action only; `MultipartReader` header limits 8 headers / 8 KiB). Counted while streaming; Content-Length isn't trusted (an over-limit value is refused early). 413 `payload_too_large`. IIS `maxAllowedContentLength` = 102 MiB in the API project's `web.config`, kept just above the application limit so the application's ProblemDetails wins; raising the application limit requires raising it too (documented in `backend/README.md`; IIS configuration otherwise unchanged, verification on IIS in T33) |
| Storage | `{DataRoot}/files/attachments/{32 hex}.{ext}`: server-generated name, temp file created new, SHA-256 while streaming, flush, content check, then move without overwrite. Client names are cleaned metadata (≤ 255 characters), never paths; no path is returned. No static route |
| Consistency | The final file exists before the database reference commits (D024). A commit failure after the move leaves an unreferenced orphan file (logged as event 1801 with the stored name only), never a row without a file; temp files are removed on every failure. The application never deletes attachment files. No background cleanup in the MVP |
| Removal | Logical only (`DeletedAt`, `DeletedByUserId`): hidden from the list, download 404, file kept on disk and in backups. The backlog's "physical deletion after the backup window" is **deferred** (no job in T18); see open items |
| Lifecycle | Read in every status. Upload/remove only while `OrderLifecycle.AllowsAttachmentChanges` (all except `Cancelled`, the same rule as details edits) → 409 `order_not_editable`. The check runs in the commit transaction with the order row `FOR SHARE` (the attachment row `FOR UPDATE` on removal), so a concurrent cancellation can't slip in between. Attachments don't change the order `version` (they aren't part of the order's concurrency token) |
| Audit and privacy | `order_attachment.added` (`orderId`, `number`, `format`, `sizeBytes`, `sha256`), `order_attachment.removed` (`orderId`, `number`, `format`, `sizeBytes`); entity `order_attachment`. No file names (they may contain patient names), paths, content or patient references; file names aren't logged either. Refused uploads aren't audited. Albanian labels in the audit UI |
| Frontend | Section "Bashkëngjitjet" on `/orders/:id` (Attachments.View). Upload button only with Attachments.Manage and outside `Cancelled`; extension pre-check only (the server decides). No upload progress: the fetch-based API client has no progress events, so a loading state is shown. Downloads and image previews (JPG/PNG) are fetched as blobs; object URLs are revoked; nothing persisted |
| Migration | `20261214002257_AddOrderAttachments`: one table `orders.order_attachments` with checks (format, size > 0, SHA-256 hex, stored-name pattern, deletion fields together), unique stored name, index (order, upload time), restricting FKs to the order and the users. No file content in the database |

### Backup and restore implications (for T34)

- Attachment files live under `{DataRoot}/files/attachments`; the D024 order (dump first, then files) covers every committed reference, because files are published before their row commits and never deleted.
- Orphans (published, commit failed) and logically removed files are included in backups; they are harmless and can be identified by comparing the folder with `orders.order_attachments.stored_name`.
- Attachments can make backups large (up to 100 MiB per file by default); T34 must size the backup destination accordingly.

### Open items (T18)

- Physical deletion of logically removed files and orphan cleanup: not implemented; assigned to **T34** (after the backup window, D024), together with attachment backup sizing.
- Malware scanning: not in scope; files are only format-checked.
- IIS request-limit behaviour on the real server: T33.

## Document PDF infrastructure (T19)

Implementation within D014, D015, D020, D024 and ADR 0004. No business rule, permission or endpoint added; quotation and invoice workflows are **not** part of T19 (T20–T25).

| Parameter | Decision |
|---|---|
| Library | D020: PDFsharp-MigraDoc 6.2.4 (MIT), Infrastructure only; Noto Sans Regular/Bold (OFL 1.1) embedded as assembly resources with an explicit `IFontResolver`; licence notices in `licenses\` of the publish output |
| Architecture | Application: `DocumentSnapshot` (+ laboratory, customer, line, bank and logo records), `DocumentSnapshotRules` (validation and printed formats), `PdfTemplates`, `IPdfRenderer`. Infrastructure: `MigraDocPdfRenderer` (pure: snapshot + verified logo bytes → PDF bytes), `DocumentPdfStore` (files), `DocumentPdfService` (lifecycle). Api: `DocumentPdfRecoveryService` (`BackgroundService`). No reporting engine, no job framework |
| Snapshot | Type, number, issue date, currency; laboratory (name, NIPT, address, phone, email, website, the bank account **of the document currency** only, logo file name + SHA-256); customer (name, NIPT, address, phone, email); optional dentist; quotation `ValidUntil` (never on invoices); the document type's patient-reference print setting (D002); lines (code, description, order number, patient reference, quantity, final unit price, line total); total; optional notes. Validated on enqueue and before every render: number pattern and type, currency, required names, scales, `LineTotal = Money.LineTotal(...)` and `Total = Money.Total(...)`. No VAT, discounts, fiscal data or payment terms. Rendering never reads current customer, catalog or price data and never re-resolves or re-rounds an amount |
| Layout (template version 1) | A4, Albanian labels; laboratory block with the logo top right; title PREVENTIV / FATURË + "Dokument jofiskal"; customer and document details; table Nr. / Përshkrimi / Sasia / Çmimi për njësi / Vlera with the header row repeated on every page; a reference line per line (Kodi, Porosia, Pacienti — the last only when printing is on); total row kept with the last line; notes; bank details for the currency; footer "{type} {number} · Dokument jofiskal · Faqja X nga Y". Long words are broken to the column width, so nothing is clipped |
| Amounts and dates | `FormatAmount`: currency scale (ALL 0, EUR 2), "," decimals, space thousands, explicit code ("12 500 ALL", "1 234,50 EUR", "0 ALL"); culture-independent. Dates `dd.MM.yyyy` |
| Template versioning | `PdfTemplates.Current = 1` is stored with each PDF row; the renderer refuses an unknown version (`template_version`). A future layout change adds a version and keeps the old one renderable for pending rows |
| Storage | `{DataRoot}/files/documents/{pdfId:N}.pdf`, separate from attachments. Temp file `{random}.pdf.tmp` created new and flushed, then moved **without overwrite** to the single final name; SHA-256 and size are recorded. No path in any result; no static route. Stale temp files (> 1 h) are removed at startup. Published PDFs are never deleted or replaced |
| Table | `documents.document_pdfs` (migration `20261214215407_AddDocumentPdfs`): id, document type + id (unique), number (unique, pattern), template version, snapshot (`jsonb`), created at, file fields (all-or-none, stored name unique), attempts, claim token + until (together), retry after, last failure code, `xmin`. Trigger `documents.protect_document_pdf` rejects DELETE, TRUNCATE, any change of identity/number/template/snapshot/creation time, and any change of the file fields once recorded |
| Lifecycle | `Enqueue` (in the issuing transaction, after numbering) → Pending. Claim: one `UPDATE … RETURNING` with a fresh token, lease 5 min, attempts + 1, only when no file is recorded, the claim is free or expired, and (background only) the retry time has passed. Render with no transaction or lock → temp → publish → record with an `UPDATE` that requires the same token. A file already published by a dead attempt is adopted (complete PDF header/trailer), never rendered again; an incomplete one is kept and reported (`published_file_invalid`). Failure: claim released, `LastFailure` = code (`render_failed`, `storage_failed`, `database_failed`, `snapshot:<rule>`, `snapshot:logo_changed` …), background retry after 1, 2, 4 … min (max 1 h); on-demand requests ignore the wait |
| Recovery | `DocumentPdfRecoveryService`: at startup and every `Documents:PdfRecovery:IntervalSeconds` (default 120, 5–86 400), batch of 20, oldest first; `Documents:PdfRecovery:Enabled` (default true). Never stops the host. Single IIS worker (D027); the claim keeps overlapped recycles safe |
| Logo | The snapshot keeps the settings logo file name + hash at issuance; logo files are write-once, so a later logo change never affects an issued document. The bytes are hash-checked before rendering (`snapshot:logo_changed` / `logo_missing` → failure, never a different logo) |
| Privacy | Logs carry PDF id, type, attempt, reason code and exception type only — no number, names, patient references, amounts or exception messages. Exception messages of `InvalidDocumentSnapshotException` contain only the rule code. No audit entries in T19 (issuance is audited by T20/T23) |
| Tests | 12 rendering tests (PdfPig text/font/image extraction: Albanian letters, embedded Noto subsets, no external links/actions, patient visibility, logo, 140-line pagination, long-text bounds, refusal codes), 11 PostgreSQL lifecycle tests, 28 Application rule tests |

### Backup implications (T34)

- PDFs live under `{DataRoot}/files/documents`; the D024 order (dump first, then files) still holds: a recorded PDF row always has its file, because the file is published before the row records it, and files are never deleted.
- A restored dump may contain Pending rows (no file yet) or rows whose file was published after the dump: recovery generates the former and adopts the latter (same deterministic name), so a restore needs no manual PDF step.
- Sample PDFs from the tests are written to the git-ignored `.tmp/pdf-samples/` only.

### Deferred integration (exact requirements)

- **T20 (quotation issue):** inside the issuing transaction, after every check and `DocumentNumberAllocator.AllocateAsync(QUO)`: build the snapshot from the quotation's own stored lines (`CaptureLaboratoryAsync(QUO, currency)` for laboratory + print flag, customer and dentist as locked for issue), call `DocumentPdfService.Enqueue(quotationId, snapshot)` before `SaveChanges`, commit; then call `GenerateAsync(pdfId, onDemand: false)` after the commit (a failure is left to recovery). Add a restricting FK or equivalent consistency check from `document_pdfs` to the quotation table if the table design allows it, and reuse the idempotency pattern so a replay never enqueues twice (the unique (type, document id) index also refuses it).
- **T21 (quotation PDF download/UI):** an authorized endpoint (`Quotations.View` + price visibility rules) using `OpenAsync(QUO, id)`: stream with `application/pdf`, `Content-Disposition` from the number, no path; 404/"being generated" state when it returns null.
- **T23/T24 (invoices):** the same with `INV`; `Invoices.View` for download; cancellation never touches the PDF row or file (the UI marks the cancelled state).
- The recovery service is already registered; the IIS app pool settings (AlwaysRunning, preload) stay a T33 item.

### T19 approval (2026-12-15)

- **Approved:** PDFsharp-MigraDoc 6.2.4 (MIT, licence verified against upstream tag `v6.2.4`, see D020, with the D020 upgrade policy); the shared `documents.document_pdfs` table and the ADR 0004 amendment; PdfPig 0.1.16 (Apache-2.0) as a test-only dependency; embedded Noto Sans Regular/Bold; the 5-minute claim lease; the configurable 120-second recovery interval; exponential retry backoff capped at 1 hour.
- **Safety review (finalization):** an expired claim can't overwrite (publish moves without overwrite; the recording `UPDATE` requires the claim token); a stale attempt can't record metadata (same token rule); an incomplete file never becomes official (adoption checks the PDF header and trailer; regression test `AnIncompleteFileUnderTheFinalNameNeverBecomesTheOfficialPdf` added); content comes only from the stored snapshot; a failure only sets `LastFailure` and the retry time.
- **Assigned:** actual idempotent issuance is T20 (quotations) and T23 (invoices).

## Quotations (T20)

Implementation of D011, D013, D014, D015 and the engineering requirements for quotations. No conversion to an order (T21), no PDF download (T21), no UI (T22).

| Parameter | Decision |
|---|---|
| Tables | `quotations.quotations` and `quotations.quotation_items` (migration `20261215211807_AddQuotations`). Quotation: customer, optional dentist **of that customer** (composite FK), optional patient reference, optional source order (composite FK on (order, currency), so currencies always match), currency, status, number (null until issue), issue date, `ValidUntil`, notes, total, created/updated/issued metadata, issue idempotency key + request fingerprint, `PdfId`, `xmin`. Items mirror order items (product, code/name/unit snapshot, quantity > 0, teeth, arch, shade, standard/suggested/final price, source, line total) with the same database checks (`LineTotal = round(qty × price, scale)`, ALL whole) and `(QuotationId, Currency)` FK. No VAT, discount, fiscal, payment-term or patient-registry fields; no Accepted/Rejected/Expired/Converted status |
| Constraints | Number pattern `QUO-YYYY-NNNNN`, unique; `Draft ⇔ no number`, `Issued ⇒ number`; number, issue date, issued-at, `PdfId`, key and fingerprint are all null or all set; total ≥ 0. Every reference (customer, dentist, product, source order, users, PDF row) is `RESTRICT`, so history can't be deleted |
| PDF integrity | FK `(PdfId, Id, Number)` → `document_pdfs (Id, DocumentId, DocumentNumber)` (new alternate key on the T19 table). An issued quotation therefore always points at the PDF row of the **same** document and number; the row can't be deleted (trigger + FK) and the quotation number can't change. Plain `TRUNCATE` of `document_pdfs` is now refused by this FK (previously by the trigger; `CASCADE` still hits the trigger). **T23** gives `billing.invoices` the same pattern; no fake invoice entities are created |
| Lifecycle | `Draft → Issued`, `Draft → Cancelled`, `Issued → Cancelled`; `Cancelled` is terminal. Only drafts are edited. **No draft deletion** (approved; a draft is cancelled). `ValidUntil` never changes the status; no expiry job. A converted quotation can't be cancelled (T21) |
| Direct creation | Customer → dentist → products checked and locked `FOR SHARE` in the transaction (`CheckUsableForNewDocumentAsync`), so a concurrent deactivation can't slip through. Prices only through `PriceResolver` (customer price → standard price in the quotation currency → 409 `price_missing`; explicit zero valid; no conversion); a manual price needs `Prices.Override` (403 `price_override_forbidden`) and is allowed even without a catalog price. Client totals and sources are never accepted. `Money.LineTotal`/`Money.Total` with storability checks (400 on overflow or wrong scale). Creation is not idempotent (only issue is, per the targeted-idempotency list) |
| From an order | `POST /api/quotations/from-order`: copies customer, dentist, patient reference, currency and every line **with its stored snapshots unchanged** (no repricing), and records the source order (number shown in responses and on the PDF lines). The order is never changed. Customer, dentist and products must still be usable (same checks). Needs `Orders.View` in addition, because it reads order data. **Source-order status (T20 correction, D011 amendment):** the order row is locked `FOR SHARE` first (before customer → dentist → products) and must not be `Cancelled` (409 `quotation_source_order_cancelled`); a concurrent order cancellation either waits for the copy or is seen by it |
| Draft editing | `PUT /{id}` (dentist, patient reference, `ValidUntil`, notes) and `PUT /{id}/items` (full replacement): row `FOR UPDATE`, version check (409 `concurrency_conflict`), then `Draft` check (409 `quotation_not_editable`). A kept line (sent with its id) keeps its product and price snapshot unless a different manual price is sent (`Prices.Override`); changing its product, or an unknown line id, → 400; new lines are priced now |
| Issue | `POST /{id}/issue` with `Idempotency-Key` (UUID, required) and `{ version }`; `Quotations.Issue` + `Prices.View`. One transaction: replay check → row `FOR UPDATE` → version → `Draft` → customer, dentist, products usable (`FOR SHARE`, no repricing) → laboratory settings (`CaptureLaboratoryAsync`; a blank laboratory name → 409 `laboratory_settings_incomplete`) → issue date = Europe/Tirane today → `DocumentNumberAllocator.AllocateAsync(QUO)` → snapshot from the stored lines (laboratory, customer, dentist, `ValidUntil`, quotation print-patient setting, source order number) → `DocumentPdfService.Enqueue` → audit `quotation.issued` → commit. Any failure rolls back the number, the PDF row and the audit entry |
| Idempotency | Key + SHA-256 fingerprint (`quotation-issue|id|version`) stored on the quotation (unique index). A replay by the same user with the same fingerprint returns the stored result **before** the status/version checks (so a retry after success is not 409); a different quotation, version or user → 409 `idempotency_key_reused`. Concurrent duplicates serialize on the row lock; a unique-violation race is caught and replayed. Authorization is enforced before any replay |
| PDF | Generated right after the commit (`GenerateAsync`, `onDemand: false`, no transaction); a failure (`render_failed` …) leaves the quotation issued and is retried by the recovery service or on demand (T21 download). No renumbering, no second row |
| Cancel | `POST /{id}/cancel` with `{ reason, version }`; `Quotations.Cancel`. Row `FOR UPDATE`, version, then `Draft`/`Issued` (409 `quotation_transition_not_allowed` otherwise). Number, lines, snapshots, PDF row and file are kept; the reason goes to the audit entry only (as for orders) |
| Read API | `GET /api/quotations` (filters `search` (number, customer name, patient reference), `customerId`, `status`, `currency`, `issueDateFrom`/`issueDateTo`; applied before paging; order `CreatedAt` desc, `Id` desc) and `GET /{id}`; `Quotations.View`. Without `Prices.View` the `prices` of each line and the `total` are **omitted** (never 0) |
| Permissions | View: `Quotations.View`; create/edit: `Quotations.Manage` (+ `Prices.View` for create and line replacement; + `Orders.View` for from-order); issue: `Quotations.Issue` + `Prices.View`; cancel: `Quotations.Cancel`; manual prices: `Prices.Override`. No role names |
| Audit | `quotation.created`, `quotation.updated`, `quotation.items_updated`, `quotation.issued`, `quotation.cancelled` (entity type `quotation`). Created/items/issued values are protected by `Prices.View` (`AuditValueProtection`); `number`, `issueDate`, `sourceOrderId`, `sourceOrderNumber` stay visible. The patient reference is recorded only as `patientReferenceChanged`; no document content, snapshots or paths |
| Errors | `quotation_not_editable`, `quotation_transition_not_allowed`, `laboratory_settings_incomplete` (new); reused: `validation_failed`, `concurrency_conflict`, `price_missing`, `price_override_forbidden`, `customer_inactive`, `product_inactive`, `idempotency_key_reused`, `forbidden` |

### For T22 (UI) — proposed Albanian texts

| Key | Albanian |
|---|---|
| `quotation.created` / `updated` / `items_updated` / `issued` / `cancelled` | Preventivi u krijua / Preventivi u ndryshua / Rreshtat e preventivit u ndryshuan / Preventivi u lëshua / Preventivi u anulua |
| Entity `quotation` | Preventiv |
| Statuses Draft / Issued / Cancelled | Draft / I lëshuar / I anuluar |
| `quotation_not_editable` | Vetëm preventivat draft mund të ndryshohen. |
| `quotation_transition_not_allowed` | Ky veprim nuk lejohet për statusin aktual të preventivit. |
| `laboratory_settings_incomplete` | Plotësoni emrin e laboratorit te Konfigurimet përpara lëshimit. |
| `quotation_source_order_cancelled` | Nuk mund të krijohet preventiv nga një porosi e anuluar. |

### T20 approval (2026-12-16)

Approved: no draft deletion; `Orders.View` for creation from an order; `laboratory_settings_incomplete`; issued-quotation immutability by the service and database constraints (no extra trigger); idempotency for issuance only; the composite FK to the PDF row; cancellation of Draft and Issued quotations with a reason; the updated `TRUNCATE` regression test; the shared PDF infrastructure. Correction implemented: no quotation from a cancelled order (D011 amendment).

## Quotation conversion and PDF download (T21)

Implementation of D011 (conversion), D014 (numbering), D015 (PDF) and the targeted idempotency rule. No UI (T22), no invoices.

| Parameter | Decision |
|---|---|
| Eligibility | Only an `Issued` quotation created **directly** (no source order) and not converted yet. Draft or Cancelled → 409 `quotation_transition_not_allowed`; created from an order → 409 `quotation_created_from_order`; already converted → 409 `quotation_already_converted`. `ValidUntil` (even past) and the PDF state are not conditions. No Expired/Converted status: the quotation stays `Issued` and its number, issue date, snapshots and PDF are unchanged |
| Relationship | Nullable `orders.orders.SourceQuotationId` (migration `20261216082837_AddQuotationConversion`): unique index (one order per quotation), composite FK `(SourceQuotationId, Currency)` → `quotations (Id, Currency)` `RESTRICT` (same currency; the quotation can't be deleted). Set once at order creation, never changed by any service. An order-origin quotation keeps its own `SourceOrderId` (the opposite direction); the two links are distinct. Responses: `convertedOrder {id, number}` on quotation details and list rows (null otherwise) |
| Order created | `Pending`; customer, dentist, patient reference, currency and every line (product id, code, name, unit, quantity, teeth, arch, shade, standard/suggested/final price, source, line total) copied unchanged, total equal. No repricing; a copied `Manual` price needs no `Prices.Override`; `Money.LineTotal`/`Money.Total` verify the copy (a mismatch aborts). Operational defaults as for a new order without them: received date = Europe/Tirane today, no due date, **no notes** (the quotation's notes are customer-facing text and aren't copied), no assignments |
| Eligibility of parties | The new-order rules apply: customer, dentist and products active, checked `FOR SHARE` inside the transaction (customer → dentist → products), so a concurrent deactivation waits or is seen (409 `customer_inactive`, `dentist_inactive`, `product_inactive`). No approved decision exempts conversions; nothing is substituted |
| Transaction | Replay check → quotation row `FOR UPDATE` → (same key already converted it → replay) → version → eligibility rules → parties → order from snapshots → `ORD` number (`DocumentNumberAllocator`, last) → audit `order.created` + `quotation.converted` → commit. Any failure rolls back the order, the number, the link, the key and both audit entries |
| Idempotency | `Idempotency-Key` (UUID) required; stored as the order's `IdempotencyKey` with fingerprint SHA-256(`quotation-convert|id|version`) — the existing order-creation mechanism, no new table. A retry by the same user returns the same order (201) **before** the version/conversion checks; another quotation, version, user, or the key of an ordinary order creation → 409 `idempotency_key_reused`. Concurrent same-key requests serialize on the quotation lock and replay; different keys → one 201, the rest 409 `quotation_already_converted` |
| Cancellation guard | `CancelAsync` locks the quotation row first (like the conversion) and refuses a converted quotation with 409 `quotation_already_converted`, also after the order was cancelled. Of a concurrent conversion and cancellation exactly one succeeds (the loser gets `quotation_already_converted` or `concurrency_conflict`) |
| Permissions | Conversion: `Orders.Create` (it creates an order, so no bypass) + `Quotations.View` + `Prices.View` (amounts are copied and returned, as for order creation). No new permission; `Quotations.Manage` is not required because the quotation itself isn't modified. Response: the order (201, `Location: /api/orders/{id}`), amounts only with `Prices.View` |
| PDF download | `GET /api/quotations/{id}/pdf`: `Quotations.View` + `Prices.View` (the PDF shows amounts). The PDF is found through the quotation's own `PdfId`/document id (no client path or PDF id). 200 `application/pdf`, `Content-Disposition: attachment` with `{number}.pdf`, `X-Content-Type-Options: nosniff`, `Cache-Control: no-store`, `Content-Security-Policy: default-src 'none'; sandbox`; no static route, no path. 404 unknown quotation; 409 `quotation_not_issued` (draft or cancelled draft); a cancelled issued quotation still serves its original |
| Pending PDF | `DocumentPdfService.OpenAsync` generates on demand under the T19 claim (never a second concurrent attempt, never from live data, never replacing a published file). If no file can be served now (claim held elsewhere, generation failed, file missing) → **503 `document_pdf_unavailable` with `Retry-After: 30`**; the quotation is unaffected and the recovery service keeps retrying |
| Audit | `quotation.converted` (`number`, `orderId`, `orderNumber`; no amounts, not protected) and `order.created` with `sourceQuotationId`/`sourceQuotationNumber` (protected by `Prices.View`; these two stay visible). Nothing for rejected requests or replays. Downloads aren't audited (no read audit in the backlog) |

### For T22 (UI) — proposed Albanian texts

| Key | Albanian |
|---|---|
| `quotation.converted` | Preventivi u konvertua në porosi |
| `quotation_already_converted` | Ky preventiv është konvertuar tashmë në porosi; nuk mund të konvertohet ose anulohet. |
| `quotation_created_from_order` | Preventivi i krijuar nga një porosi nuk konvertohet në porosi. |
| `quotation_not_issued` | Preventivi nuk është lëshuar, prandaj nuk ka PDF. |
| `document_pdf_unavailable` | PDF-ja po përgatitet ose nuk është ende e disponueshme. Provoni përsëri pas pak. |
| Action labels | "Konverto në porosi", "Shkarko PDF", "Porosia e krijuar" |

### T21 approval (2026-12-16)

- **Approved:** conversion needs `Orders.Create` + `Quotations.View` + `Prices.View` (not `Quotations.Manage`); converted orders get the Europe/Tirane business date as received date, no due date, no assignments and no notes; dental and financial snapshots are copied without repricing; 503 `document_pdf_unavailable` with `Retry-After: 30`; conversion-link immutability enforced by the services (no trigger); PDF downloads are not audited; the conversion relationship, idempotency and cancellation rules as implemented.
- **Verification history:** the first full run had one 401 failure in `IssuanceIsIdempotentAndConcurrentRequestsIssueOnce` with a reported duration of 12 h 38 m (machine sleep or a clock jump is plausible, **not confirmed**; similar to the T18 incident). Session lifetimes, authentication tests and timeouts were not changed. The integration project rerun passed 439/439 in 2 min 19 s.

## Quotation UI (T22)

Frontend for D011 (T20/T21 API) plus two small backend contract additions. No new status, permission, migration or dependency; no invoices.

| Parameter | Decision |
|---|---|
| Routes | `/quotations` (list, `Quotations.View`), `/quotations/new` (direct draft, `Quotations.Manage`; the page also requires `Prices.View`, `Customers.View`, `Products.View` and explains what is missing), `/quotations/from-order/:orderId` (`Quotations.Manage`; the page also requires `Orders.View` + `Prices.View`), `/quotations/:quotationId` (details and draft editing, `Quotations.View`). Lazy `guarded(...)` chunks; menu entry "Preventivët" with `anyOf: ['Quotations.View']` |
| List | Server-side `search`, `customerId` (with `Customers.View`), `status`, `currency`, inclusive `issueDateFrom`/`issueDateTo` (an inverted range is shown, not sent) and paging; every filter change returns to page 1. Columns: number (drafts: "Draft (pa numër)"), customer, issue date, validity, status (+ "Konvertuar në porosi" marker for a converted quotation, which stays `Issued`), currency, total (`Prices.View` only, never 0 for omitted), linked orders (source/converted; links only with `Orders.View`). No patient reference column |
| Editing | Drafts only: details (dentist, patient reference, validity, notes) with `Quotations.Manage`; lines also with `Prices.View` + `Products.View`, reusing the order line editor (FDI selector, quantities, manual price with `Prices.Override`, preview totals). The editor keeps the version it started from; `concurrency_conflict` is explained, reload discards the input only after a warning and rebuilds the editor from the reloaded quotation (never a stale payload with a fresh version, never a replay). `quotation_not_editable`/`quotation_transition_not_allowed`/`quotation_already_converted`/`quotation_created_from_order` reload the quotation. Issued and Cancelled quotations are read-only |
| Price preview | **Backend addition:** `GET /api/quotations/price-preview` (same query and answer as `GET /api/orders/price-preview`, same `PriceResolver` rules: customer price → standard price in the currency → missing; explicit 0 valid; no cross-currency fallback), requiring `Quotations.Manage` + `Prices.View`. Reason: the order preview needs `Orders.Create`/`Orders.Edit`, so a quotation editor without order permissions couldn't use it; broadening that endpoint was rejected |
| Creation | Direct and from-order creation are **not idempotent** (T20 contract: drafts have no key and no number). The UI ignores a second click while a request is in flight; after an uncertain outcome (no answer, unreadable answer, 5xx) it never retries, says the draft may already exist, links to the list to verify, and asks for confirmation before saving again (which may create a second draft). A confirmed 4xx rejection shows the error. Known limitation: a duplicate draft is possible only after the operator confirms a re-save; drafts consume no number and can be cancelled |
| Create from order | "Krijo preventiv" on order details with `Quotations.Manage` + `Prices.View` (the page already needs `Orders.View`) for Pending/InProgress/Ready/Delivered, never for Cancelled; `quotation_source_order_cancelled` is shown in Albanian. Success opens the new draft |
| Issue | `Quotations.Issue` + `Prices.View`, Draft only, after a confirmation that explains numbering (`QUO-YYYY-NNNNN`, today's date) and the edit lock. UUID `Idempotency-Key` per attempt with the version reviewed. An uncertain outcome keeps key and version; only the explicit "Provo përsëri të njëjtin lëshim" sends exactly them again; no new attempt (new key) while unresolved; 401/403/408/425/429/antiforgery on a retry prove nothing and keep it unresolved (same rule as T17 `isConfirmedRejection`). "Rifresko preventivin" settles the attempt only when the reloaded quotation shows the effect (no longer Draft) |
| Cancel | `Quotations.Cancel`; offered for Draft and for Issued not converted; never for Cancelled or converted. Non-blank reason (≤ 500), current version. Number, values and PDF stay; no delete action anywhere |
| Convert | "Krijo porosi" with `Orders.Create` + `Quotations.View` + `Prices.View`, only for Issued, direct, not converted (elapsed `ValidUntil` or a pending PDF don't block it); confirmation; `POST /api/quotations/{id}/convert-to-order` with key + version, same unresolved-attempt rules as issue (cancel is also disabled while a conversion is unresolved). Success reloads the quotation: "Porosia e krijuar" shown (link only with `Orders.View`), convert and cancel hidden, status stays `Issued`. `quotation_already_converted` is explained and reloads |
| PDF | "Shkarko PDF" for Issued and for Cancelled-after-issue (number present) with `Prices.View`; never for drafts or cancelled drafts. Authenticated `api.send` → Blob → temporary object URL (revoked) → file name `{number}.pdf` from the quotation number (letters, digits, dashes only; `Content-Disposition` is not trusted). No viewer, no storage. 503 `document_pdf_unavailable` → "PDF-ja po përgatitet" (not a quotation failure), the button is disabled until `Retry-After` (fallback 30 s, bounded 1–3600) and then re-enabled; no automatic polling. `ApiError` now keeps `retryAfterSeconds` (delta-seconds only) |
| References | **Backend addition:** `sourceQuotation {id, number}` in `GET /api/orders/{id}` only for callers with `Quotations.View` (null otherwise); from the existing `SourceQuotationId`, one extra query only when present, no amounts, order list contract unchanged, mutation responses carry null (the UI keeps the immutable reference across edits). Order details show "Preventivi burimor" as a link; quotation details show "Porosia burimore"/"Porosia e krijuar" (links only with `Orders.View`) |
| Financial visibility | Every quotation query key carries the `Prices.View` state with `gcTime: 0`; omitted amounts are never shown as 0; a revoked `Prices.View` drops cached amounts (tested) |
| Albanian texts | Status labels "Draft" / "Lëshuar" / "Anuluar" (the T22 request; the T20 proposal "I lëshuar"/"I anuluar" was not used). Actions "Lësho preventivin", "Krijo porosi" (conversion; the T21 proposal "Konverto në porosi" was not used), "Shkarko PDF", "Krijo preventiv". All eight quotation error codes, the six `quotation.*` audit actions, entity `quotation` and the new audit fields (`issueDate`, `validUntil`, `orderNumber`, `sourceOrderId/Number`, `sourceQuotationId/Number`) are translated; audit value protection is unchanged (backend). Permission display labels were corrected to "Preventivët" terminology with the T22 approval (see below) |
| Forms | React Hook Form + the shared `FormField`/`applyServerErrors` rules like the order forms (T17); no separate Zod schemas were added for these forms |

### T22 approval (2026-12-18)

- **Approved results:** backend 859/859, frontend 331/331, zero warnings, errors, failures and skips; integration run 2 min 16 s; lint, typecheck, build and `verify:dist` pass; main chunk 1,180.67 kB (below the unchanged 1,200 kB threshold); no migration.
- **Approved decisions:** the `sourceQuotation` reference on order details; `GET /api/quotations/price-preview` (`Quotations.Manage` + `Prices.View`); status labels "Draft" / "Lëshuar" / "Anuluar"; the label "Krijo porosi"; React Hook Form without extra Zod schemas; explicit retry for unresolved issue and convert operations; manual PDF retry honouring `Retry-After`; the residual risk of duplicate drafts after a confirmed re-save.
- **Still open:** the deployed E2E acceptance criterion stays pending until T35. Vitest + MSW tests plus separate backend integration tests are not a deployed E2E test.
- **Terminology correction (with the approval):** permission display labels now use "Preventivët": group "Preventivët"; `Quotations.View` "Shiko preventivët", `Quotations.Manage` "Përgatit preventivët", `Quotations.Issue` "Lësho preventivë", `Quotations.Cancel` "Anulo preventivë". Identifiers and authorization are unchanged. The remaining non-permission "oferta" texts (customer-form placeholder, the quotation patient-reference print setting and its help text, the matching audit field label) were changed to "preventiv" terminology in T24.

## Invoices (T23)

Backend only (D010, D012, D013, D005 amendment for invoiced orders). No invoice UI (T25), no cancellation or PDF download endpoint (T24), no payments (T26). Migration `20261218062709_AddInvoices`.

| Parameter | Decision |
|---|---|
| Aggregate | `billing.invoices` (Id, Number?, Status `Draft`/`Issued`/`Cancelled`, Kind `Direct`/`Orders`, CustomerId, DentistId?, PatientReference?, Currency, IssueDate?, Notes, Total `numeric(18,2)`, created/updated/issued time and users, issue idempotency key + fingerprint, PdfId?, `xmin` version). No Paid/PartiallyPaid/Overdue status (payment state is derived in T26); no VAT, discounts, due date or fiscal fields |
| Lines | `billing.invoice_items`: product id/code/name/unit snapshot, integer quantity, standard/suggested/unit price, price source, line total. Order lines also carry `SourceOrderId` (FK to the invoice's order link) and `SourceOrderItemId` (no FK: the order line may later be removed after the invoice is cancelled; the value is history). No teeth, arch or shade on invoice lines |
| Order links | `billing.invoice_orders` (InvoiceId, OrderId, CustomerId, Currency, InvoiceKind, InvoiceStatus). FK `(OrderId, CustomerId, Currency)` → orders, so a linked order always has the invoice's customer and currency; FK `(InvoiceId, InvoiceStatus)` → `invoices (Id, Status)` **ON UPDATE CASCADE**, so the link status follows the invoice. Partial unique index `IX_invoice_orders_OrderId_active` on `OrderId WHERE InvoiceStatus = 'Issued'`: **at most one active issued invoice per order**. Drafts never block; a cancelled invoice keeps its links as history and releases the orders (T24 only sets `Status = 'Cancelled'`) |
| Kinds | Direct (lines priced now, no order, optional dentist and patient reference) or Orders (one order: individual; several: consolidated). Never mixed; database checks enforce kind/source consistency and that order invoices carry no dentist or patient reference |
| Direct pricing | Through `PriceResolver` (customer price → standard price in the invoice currency → 409 `price_missing`; explicit zero is a price; never another currency). A manual price needs `Prices.Override`. Customer, dentist and products checked `FOR SHARE` inside the transaction, at creation and again at issue |
| Order invoices | Orders must exist, be `Ready` or `Delivered`, share one customer and currency, not be on an active issued invoice, and the customer must be usable for a new document. Whole orders only; every line copied with its stored snapshot (never repriced; a copied manual price needs no `Prices.Override`; product status not rechecked because the lines are history). Source orders are only read (`FOR SHARE`), never modified. 1–50 orders per invoice. Lines ordered by order number, then order line |
| Drafts | Drafts reserve nothing; several drafts may select the same order; the eligible-orders list includes orders on drafts. Editing (Draft only, version checked): `PUT /{id}` notes (and on direct invoices dentist/patient reference; on order invoices 400); `PUT /{id}/items` (direct only, else 409 `invoice_kind_mismatch`; kept lines keep their snapshot); `PUT /{id}/orders` (order invoices only; every listed order is copied again). No draft deletion or draft cancellation in T23 |
| Billing-relevant data (D012) | Compared at issue for every order: the same order line ids; for each line the same product id/code/name/unit, quantity, standard/suggested/unit price, price source and line total; and the same order total. **Not** billing data: teeth, arch, shade, line order, notes, dates, dentist, patient reference, assignments, attachments and the status change `Ready → Delivered` (or a rework round trip back to `Ready`) |
| Operator recovery after `invoice_billing_data_changed` | The draft is never refreshed silently. Recovery: reload the draft's orders with `PUT /api/invoices/{id}/orders` (same order list, current version) → review the new lines and total → issue again with a **new** idempotency key |
| Issuance transaction | Endpoint permissions → replay check (key) → invoice row `FOR UPDATE` → version and Draft status → (Orders kind) order rows `FOR UPDATE` by id, then status, customer/currency, no active issued link, billing data → customer (+ dentist, products for direct) `FOR SHARE` → laboratory settings (name required) → number `INV-YYYY-NNNNN` (allocated last) → Europe/Tirane issue date → PDF snapshot (laboratory, logo, customer, lines with order number and the order's current patient reference, invoice patient-reference print setting) → Pending PDF row → status `Issued` (links become active through the cascade) + idempotency data → audit → commit. PDF generated after the commit; a failure leaves the invoice issued and the PDF pending. Order status never changes |
| Idempotency | UUID `Idempotency-Key` required for issue (400 otherwise). Same key + same user + same invoice/version → replay of the issued invoice (even after it is issued); otherwise 409 `idempotency_key_reused`. A concurrent duplicate waits for the invoice row lock and replays. Unique index on the key |
| Locks and deadlocks | Order: invoice → orders by id → customer → dentist → products. Order mutations take only their own order row; no global or advisory lock |
| Invoiced orders (D005) | On an active issued invoice only `Ready → Delivered` is allowed; rework (`Ready → InProgress`), reopen, cancel and line replacement are 409 `order_invoiced`. Details, assignments and attachments stay available. Guard: checked before the change and again after the order row write inside the same transaction (an issuance holding the order lock until its commit wins; the change rolls back). No `Invoiced` status |
| PDF | T19 infrastructure and the existing invoice template ("Faturë", "Dokument jofiskal"); per-line order number and patient reference (printed only if `PrintPatientReferenceOnInvoices`). No download endpoint (T24) |
| Error codes | `invoice_not_editable`, `invoice_transition_not_allowed`, `invoice_kind_mismatch`, `invoice_order_not_eligible`, `invoice_order_already_invoiced`, `invoice_orders_mismatch`, `invoice_billing_data_changed`, `laboratory_settings_incomplete`, `idempotency_key_reused`; orders: `order_invoiced`. Reused: `price_missing`, `price_override_forbidden`, `customer_inactive`, `dentist_inactive`, `product_inactive`, `concurrency_conflict`, `validation_failed`, `forbidden` |
| Audit | `invoice.created`, `invoice.updated`, `invoice.items_updated`, `invoice.orders_updated`, `invoice.issued` (entity `invoice`). Amount-bearing actions (created, items_updated, orders_updated, issued) are protected by `Prices.View` in `AuditValueProtection`. Visible fields: number, status, kind, customer, currency, issue date, counts, order numbers. Never patient references (only `patientReferenceChanged`), PDF content, file names or paths. Rejected requests and replays write no entry |
| Proposed Albanian labels (for T25, not yet in `sq.json`) | Statuses "Draft" / "Lëshuar" / "Anuluar"; kinds "Direkte" / "Nga porositë"; actions "Lësho faturën", "Rifresko porositë"; audit actions "Fatura u krijua", "Detajet e faturës u ndryshuan", "Rreshtat e faturës u ndryshuan", "Porositë e faturës u ndryshuan", "Fatura u lëshua" |

**Permission matrix (no new permissions; `Invoices.Create` covers issuing, catalog label "Krijo dhe lësho fatura"):**

| Endpoint | Permissions |
|---|---|
| `GET /api/invoices`, `GET /api/invoices/{id}` | `Invoices.View` (amounts only with `Prices.View`; omitted, never 0) |
| `GET /api/invoices/eligible-orders` | `Invoices.Create` + `Orders.View` (totals only with `Prices.View`; no patient reference) |
| `POST /api/invoices` (direct) | `Invoices.Create` + `Prices.View` (+ `Prices.Override` for manual prices) |
| `POST /api/invoices/from-orders` | `Invoices.Create` + `Prices.View` + `Orders.View` |
| `PUT /api/invoices/{id}` (details) | `Invoices.Create` |
| `PUT /api/invoices/{id}/items` | `Invoices.Create` + `Prices.View` (+ `Prices.Override` for manual prices) |
| `PUT /api/invoices/{id}/orders` | `Invoices.Create` + `Prices.View` + `Orders.View` |
| `POST /api/invoices/{id}/issue` | `Invoices.Create` + `Prices.View` + UUID `Idempotency-Key` |

**Deferred:** cancellation with reason (`Invoices.Cancel`, D013, refused with active payments) and draft cancellation, PDF download → T24; invoice UI, an `activeInvoice` reference on order details and an invoice price preview → T25; payment guard and derived payment state → T26.

### T23 approval (2026-12-18)

- **Approved**, subject to the real cancellation and order-release verification in T24 (done in T24, see below). Accepted results: backend 911/911 (Domain 193, Application 219, Architecture 37, Integration 462), integration 3 min 58 s, zero warnings, errors, failures and skips in the final verification; frontend 331/331, lint, typecheck, build, `verify:dist`; main chunk 1,180.70 kB; migration `20261218062709_AddInvoices`.
- **Verification history:** a focused run took 2 h 56 m with one HTTP 401; it coincided with Windows Modern Standby from 18:08:55 to 21:06:22 (Kernel-Power 506/507), so session expiry is a plausible explanation. The rerun passed 22/22 in 23 s. One existing T22 frontend test failed once right after wake-up and passed on the rerun. No authentication lifetime, timeout, power or Docker setting was changed.
- **Approved decisions:** `Invoices.Create` covers creation and issuance (no `Invoices.Issue`); at most 50 source orders per invoice; Direct and Orders kinds, never mixed; dentist and patient reference on the invoice only for direct invoices; per-order patient references in order-origin PDFs, subject to the invoice print setting; no product-status revalidation for historical lines copied from eligible orders; `SourceOrderItemId` is a historical identifier without a foreign key; historical foreign keys to source orders stay required; no teeth, arch or shade on invoice lines; no draft deletion; the composite FK with `ON UPDATE CASCADE` for link status; the partial unique index for one active issued invoice per order; the billing-relevant revalidation; the issuance, numbering, idempotency and PDF behaviour as implemented.
- The SQL-simulated cancellation test was accepted as preliminary verification only; T24 replaced it with real API cancellations.

## Invoice cancellation and PDF download (T24)

Backend only. No migration, no new permission or status, no payments, no UI.

| Parameter | Decision |
|---|---|
| Endpoint | `POST /api/invoices/{id}/cancel` with `{ reason, version }` (reason non-blank, trimmed, ≤ 500). `Invoices.Cancel` only (no `Prices.View` needed); the response is the invoice with amounts only for callers with `Prices.View`. No idempotency key: the version and the terminal status make a repeat 409 |
| Eligibility (D013) | Draft or Issued; Cancelled → 409 `invoice_transition_not_allowed`. Stale version → 409 `concurrency_conflict`; unknown → 404; invalid reason → 400 `validation_failed`; missing permission → 403 |
| Draft cancellation | Status Draft → Cancelled; lines, totals and the selected orders kept as history (its links become `Cancelled`); no number, no issue date, no PDF; read-only (`invoice_not_editable`, `invoice_transition_not_allowed`). Orders were never reserved |
| Issued cancellation | Status Issued → Cancelled only. Number, issue date, issued time and user, lines, prices, totals, snapshot, PDF row and file, and the order links are kept. The original PDF is not regenerated or watermarked; the status is shown separately. No credit note, refund or accounting reversal; correction = a new invoice with a new number |
| Release of the orders | The status update moves the invoice's links to `Cancelled` in the same statement (cascading `(InvoiceId, InvoiceStatus)` FK), so the partial unique index no longer counts them; rows are never deleted. The orders become eligible again; re-invoicing copies them anew and gets the next `INV` number; the old number is never reused |
| Orders | Cancellation never changes an order (status, lines, prices, assignments, version). A Delivered order stays Delivered until an explicit reopen (`Orders.Reopen` + reason). After cancellation the normal T16 rules apply again (rework, order cancellation, reopen, line editing where the status allows) |
| Transaction and locks | One transaction: invoice row `FOR UPDATE` → version → status → (Issued order invoices) the linked order rows `FOR UPDATE` by id → status update (links follow) → audit → commit. Same order as issuance (invoice, then orders by id); order mutations lock only their own order row. Verified races: concurrent cancellations (one wins, others `concurrency_conflict`), cancellation vs issuance of the same draft (one wins), cancellation vs issuance of an overlapping grouped invoice (never two active links for one order), cancellation vs rework (rework refused while the invoice is active). Deadlock freedom is not claimed in general; PostgreSQL deadlock or serialization errors would surface as the existing 500/409 conventions |
| Payment guard | **Implemented and verified in T26 (2026-12-19); see "Payments (T26)".** Original T24 note: not implemented and not verified. Payments don't exist; no placeholder tables, fake entities or always-zero service were added. T26 must add inside `InvoiceService.CancelAsync`'s transaction, under the invoice row lock (and with payment allocation taking the same invoice lock), a check that refuses cancellation while active payment allocations exist (payments must be reversed first), so allocation and cancellation can't race into an invalid state |
| PDF download | `GET /api/invoices/{id}/pdf`, `Invoices.View` + `Prices.View`; resolved only through the invoice's own PDF reference; `application/pdf`, `Content-Disposition: attachment; filename={number}.pdf` (server-controlled), `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, sandbox CSP. Issued and cancelled-after-issue invoices only; drafts and cancelled drafts → 409 `invoice_not_issued`. Downloads are not audited (quotation policy) |
| Pending PDF | Same contract as T21: on-demand generation under the T19 claim/lease; if no file can be served now → 503 `document_pdf_unavailable` with `Retry-After: 30`; no polling, no new worker. Generation never touches the invoice (status, version, number, snapshot). A cancelled invoice with a pending PDF still generates its original document from the issuance snapshot |
| Audit | `invoice.cancelled` (entity `invoice`): `number` (null for drafts), `status` from/to, `kind`, `reason`, `orderNumbers` and, for issued invoices, `releasedOrderCount`. No amounts (not listed in `AuditValueProtection`), no patient references, PDF content, file names or paths. Rejected requests write nothing |
| Raw-SQL constraints | `AK_invoices_Id_Status` and `FK_invoice_orders_invoices_InvoiceId_InvoiceStatus` (ON UPDATE CASCADE, ON DELETE RESTRICT) exist only in migration SQL, not in the EF model; `has-pending-model-changes` reports no changes, so EF won't generate drops for them. They break if a later migration renames/retypes `invoices.Status`, `invoice_orders.InvoiceStatus` or rebuilds those tables: such a migration must recreate them by hand. The integration test `TheRawSqlInvoiceConstraintsSurviveTheFullMigrationChain` fails if they or the partial unique index disappear |
| Proposed Albanian texts for T25 | Action "Anulo faturën"; reason label "Arsyeja e anulimit"; confirmation "Fatura do të anulohet. Numri dhe PDF-ja origjinale ruhen; porositë lirohen për faturim të ri."; status "Anuluar"; audit action "Fatura u anulua"; errors: `invoice_not_issued` "Fatura nuk është lëshuar ende, prandaj nuk ka PDF.", `invoice_transition_not_allowed` "Fatura është tashmë e anuluar ose nuk lejon këtë veprim.", `invoice_not_editable` "Vetëm draftet mund të ndryshohen.", `invoice_order_already_invoiced` "Një nga porositë është tashmë në një faturë të lëshuar.", `invoice_billing_data_changed` "Të dhënat e faturimit të një porosie kanë ndryshuar. Rifresko porositë dhe rishiko draftin.", `invoice_order_not_eligible` "Porositë duhet të jenë Gati ose Dorëzuar.", `invoice_orders_mismatch` "Porositë duhet të kenë të njëjtin klient dhe monedhë.", `invoice_kind_mismatch` "Ky veprim nuk vlen për këtë lloj fature.", `order_invoiced` "Porosia është në një faturë aktive; anulo faturën para këtij ndryshimi." Not yet in `sq.json` |

**T25 integration requirements:** cancel with reason + current version, offered for Draft and Issued only, with `Invoices.Cancel`; reload on `concurrency_conflict`/`invoice_transition_not_allowed`; show the cancelled status beside the unchanged number and PDF; PDF download like quotations (Blob, `Retry-After` honoured, no polling), offered only when `number` is present and the caller has `Prices.View`; after cancellation, refresh the eligible-orders list and the affected orders.

### T24 approval (2026-12-18)

- **Approved** together with the T23 approval. Accepted results: backend 926/926 (Domain 194, Application 223, Architecture 37, Integration 472), integration 7 min 31 s, zero warnings, errors and skips; frontend 331/331 after one rerun (the existing T22 test "shows the source quotation on order details…" failed once under full-suite load and passed alone and on the rerun; investigated in T25), lint, typecheck, build, `verify:dist`; main chunk 1,180.72 kB; no migration.
- **Approved decisions:** the error code `invoice_not_issued`; cancellation needs `Invoices.Cancel` only, not `Prices.View`; a cancelled draft keeps its order links as `Cancelled` history rows; the audit fields `releasedOrderCount` and `orderNumbers` on `invoice.cancelled`.
- **Still mandatory for T26:** the active-payment-allocation guard inside `CancelAsync`'s transaction (the backlog criterion stays unchecked until then).

## Invoice UI (T25)

Frontend for D010/D012/D013 (T23/T24 API) plus three small backend contract additions. No migration, permission, status or dependency; no payments.

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Routes | `/invoices` (`Invoices.View`, menu "Faturat"), `/invoices/new` (`Invoices.Create`), `/invoices/:invoiceId` (`Invoices.View`); lazy `guarded(...)` chunks |
| Creation form | One page, two modes (`?mode=orders|direct`). Orders mode also needs `Prices.View` + `Orders.View`; direct mode `Prices.View` + `Customers.View` + `Products.View`; a mode without them explains which permissions are missing |
| Order selection | Server-paged eligible orders; the selection is kept in memory across pages and searches; the first selected order fixes customer and currency, which become server filters (customer picker hidden, currency disabled); at most 50. `?orderId=` preselects an order when it is still eligible (otherwise a warning). The preview total sums the selected orders' stored totals in integer minor units and is labelled as orientation only; the backend total is authoritative |
| Direct lines | Shared `OrderLinesEditor` with a new optional prop `clinical = false` (no teeth, arch or shade); priced by the new invoice price preview |
| Draft creation | Not idempotent (T23 contract): in-flight double click ignored; uncertain outcome → "may already exist" warning, link to the list, confirmation before saving again (shared `UncertainCreation`, now with optional title/description/list props) |
| Details and editing | Drafts only; notes (direct: also dentist, patient reference); direct lines with snapshots kept. Order-invoice lines are never edited (D010). Same conflict/reload workflow as quotations |
| Issue | `useKeyedAttempt`; confirmation (`INV-YYYY-NNNNN`, today's date, orders released only by cancellation); explicit same-key retry; no new attempt while unresolved |
| Billing-data recovery | `invoice_billing_data_changed` is shown as a definite refusal with an explanation and a "Rifresko porositë" action (confirmation → `PUT /{id}/orders` with the same orders and current version). The operator reviews the new lines/total and issues again with a new key. Never refreshed or reissued automatically (tested) |
| Cancel | `Invoices.Cancel`, Draft or Issued, reason ≤ 500; afterwards the eligible orders and orders are refetched |
| PDF | Extracted the quotation download button into the shared `DocumentPdfButton` (Blob, safe `{number}.pdf`, `Retry-After` honoured, no polling); invoices use it for Issued and Cancelled-after-issue with `Prices.View` |
| Order screens | **Backend addition:** `invoiced` (bool, non-financial) on every order response (details and mutation responses; not the list), and `activeInvoice {id, number}` in `GET /api/orders/{id}` only with `Invoices.View` (null otherwise and in mutation responses); one indexed query. The UI offers only "Dorëzo" while invoiced, hides line editing, shows an info alert (invoice link with `Invoices.View`), reloads on `order_invoiced`, and offers "Krijo faturë" for Ready/Delivered uninvoiced orders with `Invoices.Create` + `Prices.View` |
| Price preview | **Backend addition:** `GET /api/invoices/price-preview` (`Invoices.Create` + `Prices.View`), identical answer to the order preview, so direct invoicing needs no order or quotation permission |
| Translations | `invoices.*` texts (using the T23/T24 proposals: statuses, kinds, "Lësho faturën", "Rifresko porositë", "Anulo faturën", "Arsyeja e anulimit", the cancellation confirmation, error texts); audit actions `invoice.*` (`orders_updated` labelled "Porositë e faturës u rifreskuan", `updated` "Fatura u ndryshua"), entity `invoice`, fields `kind`, `orderCount`, `orderNumbers`, `releasedOrderCount`; kind values shown in Albanian |
| Flaky T22 test | Root cause: `getByText('Shënim')` also matches the editor's controlled textarea, so the assertion could resolve against the textarea that is detached when the save closes the editor (a fast failure, not a timeout). Fixed by waiting for the editor to close and asserting on the read-only text; the same latent pattern was fixed in one order test. No timeout or retry was added (evidence: `.tmp/t25-flake-investigation.md`) |
| Existing backend tests | Three T23/T24 tests compared the whole order JSON before and after issue/cancel; the new derived `invoiced`/`activeInvoice` fields change by design. They now compare every stored field exactly (helper `StoredOrder`) and assert the expected `invoiced` value at each point |

**Verification (2026-12-19):** backend 928/928 (Domain 194, Application 223, Architecture 37, Integration 474), build 0 warnings/0 errors, integration 4 min 42 s; TRX in `.tmp/t25-trx-2` (slowest single test 9.2 s, health-check with PostgreSQL unavailable; no slow outliers). Frontend lint, typecheck, 359/359, build, `verify:dist`; main chunk 1,191.65 kB (below 1,200 kB, about 8 kB headroom).

**Still open:** deployed E2E (T35); the active-payment cancellation guard (T26).

### T25 approval (2026-12-19)

- **Approved**, including all five groups of decisions in the report: the backend contract additions (`invoiced`, `activeInvoice` with `Invoices.View`, `GET /api/invoices/price-preview`); the shared frontend changes (`OrderLinesEditor` `clinical` prop, the shared `DocumentPdfButton`, the optional `UncertainCreation` props); the client-side orientation-only preview total; the test changes (the source-quotation flake fix and the same pattern in one order test; the `StoredOrder` comparison in three T23/T24 backend tests); the Albanian labels ("Fatura u ndryshua", "Porositë e faturës u rifreskuan"). The parameter table above is therefore approved as implemented.
- **Accepted results:** backend 928/928 (Domain 194, Application 223, Architecture 37, Integration 474), build 0/0, integration 4 min 42 s; frontend 359/359, lint, typecheck, build, `verify:dist`; main chunk 1,191.65 kB.
- **Verification history:** the first full backend run was 925/928 (three existing T23/T24 tests compared whole order JSON that now carries the derived `invoiced` flag); after the `StoredOrder` change the rerun was 928/928. Both runs are kept as history.
- Frontend bundle optimization, if it becomes necessary, is deferred to T27. Deployed E2E stays in T35.

## Payments (T26)

Backend only (D016, the D013 payment guard deferred from T24). No UI (T27), no new permission. Migration `20261219084018_AddPayments`.

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Aggregate | `billing.payments` (Id, CustomerId, Currency, Amount `numeric(18,2)` > 0 at the currency scale, Method `Cash`/`BankTransfer`/`Other`, PaymentDate `date`, Reference? ≤ 100, Notes? ≤ 2000, Status `Active`/`Reversed`, created time and user, idempotency key + request fingerprint, reversal time/user/reason, `xmin` version). **No payment number** (only ORD/QUO/INV are numbered); payments are identified by date, customer, amount and invoice numbers |
| Allocations | `billing.payment_allocations` (PK PaymentId + InvoiceId, CustomerId, Currency, Amount > 0, PaymentStatus and InvoiceStatus copies). FKs `(PaymentId, CustomerId, Currency)` → payments and `(InvoiceId, CustomerId, Currency)` → invoices (new EF alternate key on invoices): one customer and one currency across a payment and all its invoices, enforced by the database. 1–50 distinct invoices per payment; Σ allocations = amount (validation) |
| Status copies (raw SQL) | `AK_payments_Id_Status`; FK `(PaymentId, PaymentStatus)` → `payments (Id, Status)` and FK `(InvoiceId, InvoiceStatus)` → `invoices (Id, Status)` (reusing T23's `AK_invoices_Id_Status`), both `ON UPDATE CASCADE ON DELETE RESTRICT`; check `ck_payment_allocations_active_invoice_issued` (`PaymentStatus <> 'Active' OR InvoiceStatus = 'Issued'`). Consequences: an allocation can only be created on an issued invoice; **cancelling an invoice with active allocations fails in the database** (the cascaded status hits the check); a reversal releases its allocations in the same statement. T23's raw-SQL invoice constraints are not modified |
| Triggers | `payment_allocations_within_total` (AFTER INSERT, active rows): locks the invoice row and refuses active allocations above the invoice total (`check_violation`, constraint name `ck_payment_allocations_within_invoice_total`). `payments_guard`: no DELETE; the only UPDATE allowed is `Active → Reversed` with the reversal fields. `payment_allocations_guard`: no DELETE; only the status copies change, never back from `Reversed` |
| Recording | `POST /api/payments` with a UUID `Idempotency-Key`. Transaction: replay check → invoice rows `FOR UPDATE` by id (unknown → 400 `allocations[i].invoiceId`) → replay check again (a concurrent duplicate committed while waiting) → each invoice `Issued` (else 409 `payment_invoice_not_payable`), of the payment's customer and currency (else 409 `payment_invoices_mismatch`), allocation ≤ outstanding read under the lock (else 409 `payment_exceeds_outstanding`) → payment + allocations + audit → commit. All or nothing. A unique-key race replays; a database guard violation (unreachable through the service) maps to the same 409 codes |
| Payment date | Required business date, today (Europe/Tirane) or earlier, not before 2000-01-01; future → 400 `paymentDate`. Not compared with the invoice issue date (a payment recorded after the fact may predate the invoice) |
| Idempotency | Same key + same user + same normalized request (customer, currency, amount, method, date, trimmed reference/notes, allocations sorted by invoice) → the original payment (201), even after a reversal; otherwise 409 `idempotency_key_reused`. Unique index on the key. A failed attempt doesn't consume the key |
| Reversal | `POST /api/payments/{id}/reverse` `{ reason, version }` (reason trimmed ≤ 500), `Payments.Reverse` only. Locks the allocated invoices by id, then the payment row; stale version → 409 `concurrency_conflict`; already reversed → 409 `payment_transition_not_allowed`. Only the status changes (+ reversal time, user, reason); amounts, date, method and allocations stay as history. No idempotency key (version + terminal status). No partial reversal, no re-allocation: correction = reverse + record a new payment |
| Derived state (D016) | Paid = Σ active allocations; outstanding = total − paid; status `Unpaid` (paid 0), `PartiallyPaid`, `Paid` (paid = total; **an issued zero-total invoice is `Paid`**). Only for issued invoices; drafts and cancelled invoices have none. Nothing stored on the invoice; recording or reversing a payment never changes the invoice row or its version |
| Cancellation guard (D013) | `InvoiceService.CancelAsync` checks for active allocations under the invoice row lock (409 `invoice_has_active_payments`); recording and reversal take the same invoice lock first, so a concurrent payment and cancellation are serialized: either the payment commits and the cancellation is refused, or the cancellation commits and the payment gets `payment_invoice_not_payable`. The database check is the final guard. A draft never has allocations |
| Lock order | Invoice rows by id → payment row. Issuance/cancellation: invoice → its orders by id. Recording never locks orders or existing payments; reversal never locks orders. No advisory or global lock. Deadlock freedom isn't claimed in general; PostgreSQL deadlock errors would surface as the existing 500 convention |
| Reads | `GET /api/payments` (filters customer, currency, status, method, invoice, date range; newest payment date first) and `GET /api/payments/{id}`: `Payments.View`, amounts only with `Prices.View`. `GET /api/payments/outstanding-invoices` (issued invoices with outstanding > 0, oldest issue date first) and `GET /api/payments/balances?customerId=` (per currency: invoiced, paid, outstanding, issued and open invoice counts; never across currencies; issued invoices only; reversed payments don't count): `Payments.View` + `Prices.View`. `GET /api/invoices[/{id}]` add `payment {status, paidAmount?, outstandingAmount?}` to issued invoices for `Payments.View` (amounts with `Prices.View`); mutation responses don't carry it |
| Permissions | Record: `Payments.Manage` + `Prices.View`. Reverse: `Payments.Reverse` only. Read: `Payments.View` (+ `Prices.View` for amounts). No new permission |
| Audit | `payment.recorded` (entity `payment`): customer, currency, amount, method, payment date, allocation count, invoice numbers, per-invoice allocation amounts; protected by `Prices.View` in `AuditValueProtection` (visible without it: customer, currency, method, date, count, invoice numbers). `payment.reversed`: status from/to, reason, customer, currency, method, date, count, invoice numbers; no amounts, so `Audit.View` suffices. Reference and notes are never audited. Rejected requests and replays write nothing |
| Not implemented | Prepayments, overpayments, customer credit, refunds, FX, cross-currency payments, partial reversal, payment numbers, payment PDFs/receipts, due dates, any UI (T27). The frontend doesn't translate `invoice_has_active_payments` yet (T27) |

**Proposed Albanian labels (for T27, not yet in `sq.json`):** methods "Para në dorë" / "Transfertë bankare" / "Tjetër"; statuses "Aktive" / "E kthyer"; invoice payment statuses "E papaguar" / "Pjesërisht e paguar" / "E paguar"; actions "Regjistro pagesë", "Kthe pagesën", reason "Arsyeja e kthimit"; audit "Pagesa u regjistrua", "Pagesa u kthye"; errors `invoice_has_active_payments` "Fatura ka pagesa aktive; kthe pagesat para anulimit.", `payment_exceeds_outstanding` "Shuma e alokuar kalon detyrimin e mbetur të faturës.", `payment_invoices_mismatch` "Faturat duhet të jenë të të njëjtit klient dhe monedhë me pagesën.", `payment_invoice_not_payable` "Fatura nuk është e lëshuar (draft ose e anuluar).", `payment_transition_not_allowed` "Pagesa është kthyer tashmë."

**Approved (2026-12-19):** the schema, business rules, permissions, audit behavior and test changes above, as reported; the table's "proposed" status is superseded. Accepted results: backend 974/974, frontend 359/359 (after the documented Modern Standby interruption).

**Verification (2026-12-19):** backend build 0 warnings / 0 errors; `dotnet test DentalLab.sln` 974/974 (Domain 205, Application 248, Architecture 37, Integration 484 on Testcontainers PostgreSQL 17), 0 skipped. The migration was applied only to Testcontainers databases; `has-pending-model-changes` reported none. History: the first focused invoice run had 40/43, because three existing invoice tests compared mutation responses with `GET` responses that now carry the derived `payment` field. They were changed to compare the stored fields and to assert the payment state separately, and the rerun passed 43/43. A Modern Standby (15:16–17:00) during that rerun's container start-up didn't affect it. Frontend (no source changes): lint, typecheck, build (main chunk 1 191,65 kB, unchanged), `verify:dist` passed. The first `npm test` run had 11 failures from 359, one in-flight test per file, each ~1 300 s, caused by a Modern Standby (17:05:11–17:27:17). The rerun of `npm test` alone passed 26/26 files, 359/359 tests.

## Payments UI (T27)

Frontend for D016 and the D013 guard (T26 API). No backend change, migration, permission or dependency.

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Routes | `/payments` (`Payments.View`, menu "Pagesat"), `/payments/new` (`Payments.Manage`; the form also needs `Payments.View` and `Prices.View` and names any that are missing), `/payments/:paymentId` (`Payments.View`); lazy `guarded(...)` chunks |
| Payment list | Server-filtered and paged (customer, currency, status, method, payment-date range; `?customerId=&customerName=` and `?invoiceId=&invoiceNumber=` from the customer card and the invoice); amount column only with `Prices.View`. Tab "Faturat e papaguara" (`?view=outstanding`): the T26 outstanding list, shown only with `Prices.View` (otherwise an explanation and no request), with "Regjistro pagesë" per invoice |
| Registration | Outstanding invoices paged on the server; selection with one amount per invoice, kept in memory across pages and searches; the first selected invoice fixes customer and currency (server filters; customer picker hidden, currency disabled); at most 50 invoices. **The payment amount is derived as the exact sum of the typed allocations** (integer minor units, the T17 preview arithmetic) and is the amount sent; the backend checks it again. Method required (no default), payment date default today (Europe/Tirane, ≤ today, ≥ 2000-01-01), optional reference ≤ 100 and notes |
| Allocation checks | Before sending: amount required, positive, at the currency scale (ALL whole, EUR 2 decimals; never rounded) and not above the outstanding amount last loaded. Advisory only (the backend decides under its lock) |
| Pay in full | "Paguaj plotësisht" copies the outstanding amount last loaded into that one allocation (selecting the invoice if needed); partial amounts stay manual. Nothing is ever allocated, redistributed or adjusted automatically |
| Preselection | From an invoice's details: `?invoiceId=&invoiceNumber=`; found through the outstanding list (search by number, match by id), so it needs no `Invoices.View`; preselected with an empty amount; a warning if it owes nothing |
| Idempotency | The T17 order-creation contract, generalized without behaviour change into `useIdempotentSubmission` (`useIdempotentCreate` now delegates to it): one UUID key per attempt; an ambiguous outcome keeps key and request, offers only an explicit same-key retry or an explicit abandon (warning that the payment may exist), refuses a changed request while unresolved and asks before leaving the page; a confirmed rejection resolves the attempt; no automatic retry; double clicks ignored |
| Rejections | Albanian texts for `payment_exceeds_outstanding` (with "the amounts were refreshed, review and save again"), `payment_invoice_not_payable`, `payment_invoices_mismatch`, `payment_transition_not_allowed`, `concurrency_conflict`; validation errors on the fields (allocation errors by position mapped to the invoice). A rejected payment is never resent or redistributed |
| Refresh | Every record or reverse attempt, successful or not, invalidates all `payments` queries (list, details, outstanding, balances) and all `invoices` queries (derived payment state). Invoice issue and cancel also invalidate the payment queries |
| Reversal | Details page, `Payments.Reverse`, active payments only: confirmation with a mandatory reason (≤ 500) and the version shown; not idempotent and never retried; a stale version or an already reversed payment is explained with a reload; an uncertain outcome asks to reload before trying again. A reversed payment shows its reason, time and allocations as history |
| Invoice details | Card "Pagesa e faturës" for issued invoices with `Payments.View`: derived status, paid and outstanding (amounts only with `Prices.View`, otherwise "hidden"); "Regjistro pagesë" (`Payments.Manage` + `Prices.View`, only while something is owed) and "Pagesat e kësaj fature". A mutation response has no payment state: the card says so and offers a reload (superseded after approval: the details are now fetched again after a successful issue, see "T27 approval"). Invoice list: column "Pagesa" with the derived status for `Payments.View` |
| Cancellation guard | `invoice_has_active_payments` is a core error text ("Fatura ka pagesa aktive; kthe pagesat para anulimit.") with a link to the invoice's payments |
| Customer card | "Kartela financiare" with `Payments.View` + `Prices.View`: invoiced, paid, outstanding and invoice counts per currency, exactly as `GET /api/payments/balances` returns them, ALL and EUR in separate sections, never added; links to the customer's payments and to a new payment. Without those permissions the existing placeholder stays |
| Bundle | Payment strings in `src/i18n/sq.payments.json`, registered by the payment code (`registerTranslations`, typed through `i18next.d.ts`), so they load with the payment chunks; only `nav.payments` and `errors.invoiceHasActivePayments` were added to `sq.json` |
| Translations | The T26 proposals (methods, statuses, invoice payment statuses, "Regjistro pagesë", "Kthe pagesën", "Arsyeja e kthimit", error texts) plus the form, list, card and uncertain-outcome texts in `sq.payments.json` |

**Verification (2026-12-19):** frontend lint, typecheck, 384/384 (27 files; 24 new payment tests and 1 new localization test; no existing test changed), build, `verify:dist` (65 files); main chunk 1,193.69 kB (was 1,191.65 kB; below the unchanged 1,200 kB threshold, 6.31 kB headroom); payment translations 5.42 kB in their own lazy chunk. Backend unchanged (not rerun; last result 974/974 in T26).

**Still open:** deployed E2E for partial and full payment (T35).

### T27 approval (2026-12-19)

- **Approved**, including all seven reported decisions: the client-side exact payment total derived from the typed allocations; `useIdempotentSubmission` (generalized from `useIdempotentCreate` without behaviour change); module translation files (`sq.payments.json`, `registerTranslations`); no default payment method and today as default payment date; a preselected invoice with an empty amount; the customer placeholder kept without `Payments.View` + `Prices.View`; the Albanian labels. The parameter table above is approved as implemented.
- **Accepted results:** backend 974/974 (T26, unchanged), frontend 384/384, main chunk 1,193.69 kB.
- **Follow-ups done before T28 (2026-12-19):**
  - After a successful issue the invoice details are fetched again (`useIssueInvoiceMutation`), so the derived payment state appears without a manual reload. The response is still shown first; the reload card remains only as a fallback.
  - The two existing customer test files register a `GET /api/payments/balances` handler. No more unhandled MSW requests; this was checked once with a temporary listener for unhandled requests, which was then removed.
  - CLAUDE.md clarifies that exact UI aggregations of user input and previews are allowed while the backend stays financially authoritative.
- **Verification of the follow-ups (2026-12-19):** frontend `npm test` 385/385 (27 files; the new issue-refetch test), lint, typecheck, build (main chunk 1,193.69 kB, unchanged), `verify:dist` passed.

## Materials and suppliers (T28)

Master data for D017 (API only). Uses the existing permissions `Materials.View`, `Materials.Manage` and `Materials.ViewCost`; no new permission, no UI (T30), no stock or movements (T29).

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Tables | Schema `inventory`: `material_categories`, `suppliers`, `materials`, `material_batches`. Migration `20261219214052_AddMaterials`, plain EF model (no raw SQL, no triggers) |
| Material | Unique upper-case code (same shape as product codes; 409 `material_code_taken`), name, unit (free text), optional category, optional supplier, `TracksBatches`, `IsActive`. No stock column |
| Unit precision (D006) | Each material has `QuantityDecimals` 0–3: how many decimals its unit allows ("deri 3 shifra sipas njësisë", T29). Quantities are `numeric(18,3)` and validated against it with `Domain/Inventory/MaterialQuantities` (not negative, ≤ 999,999,999,999,999.999, never rounded); T29 reuses the same rules for movements |
| Minimum | Optional `MinimumQuantity` (`null` = no minimum), not negative, at the unit's decimals (validator and check constraint `round(MinimumQuantity, QuantityDecimals)`). Only stored; the minimum-stock check is T29 |
| Cost (D017) | Optional, informational, no valuation: `CostAmount numeric(18,2)` + `CostCurrency` (`ALL` whole, `EUR` 2 decimals, not negative, both or neither; check constraints). Separate endpoint `PUT /api/materials/{id}/cost` requiring **`Materials.Manage` + `Materials.ViewCost`**, so a user who can't see a cost can't overwrite it; new materials have no cost. Responses omit `cost` without `Materials.ViewCost`; a missing cost is `null`, never zero. A cost change advances the material version |
| Cost audit | Only `material.cost_updated` carries cost values (old → new amount and currency) and is registered in `AuditValueProtection` with `Materials.ViewCost` (the requirement noted at T12); `material.created/updated/deleted` never contain a cost. Without `Materials.ViewCost`, `Audit.View` (even with `Prices.View`) sees `amountChanged`/`currencyChanged` only |
| Batches (D017) | `material_batches`: lot number (≤ 50, unique per material ignoring case; 409 `batch_lot_taken`), optional expiry date (business `date`), `IsActive`. Only for `TracksBatches` materials (409 `material_not_batch_tracked`). Ordered by expiry (none last), then lot. Expired batches may be recorded (no date rule) |
| Tracking switch | Turning `TracksBatches` off while the material has batches → 409 `material_has_batches`. The material update locks the row `FOR UPDATE`, batch creation reads it `FOR SHARE`, so a concurrent pair can't leave a batch on an untracked material (tested). Turning it on is allowed; T29 must restrict switching once movements exist |
| Supplier | Name unique ignoring case (409 `supplier_name_taken`), optional phone, email, address, `IsActive`. An inactive supplier can't be newly assigned to a material (409 `supplier_inactive`, supplier row read `FOR SHARE`); a material keeps a supplier deactivated later |
| Categories | Like product categories: unique name ignoring case (409 `material_category_name_taken`), material count, deletion only when empty (409 `material_category_in_use`); no activation flag |
| History | Restricting foreign keys only (category, supplier → material; material → batch). Deactivate instead of delete; `DELETE` only without references: 409 `material_has_history`, `batch_has_history`, `supplier_has_history` (also from a foreign-key violation, so T29's restricting ledger references are covered without changes) |
| Ledger compatibility | T29 movements can reference `materials.Id` and `material_batches.Id` with restricting foreign keys and reuse `MaterialQuantities` and `QuantityDecimals`; no table or column was added for T29 |
| Concurrency | `xmin` versions on all four tables (stale → 409 `concurrency_conflict`); unique-index races map to the 409 codes above. Not idempotent (plain CRUD; D017 idempotency applies to T29 movements) |
| Audit | `material_category.created/updated/deleted`, `supplier.created/updated/deleted` (contact data only as `phoneChanged`/`emailChanged`/`addressChanged`), `material.created/updated/deleted`, `material.cost_updated` (protected), `material_batch.created/updated/deleted` (material id, lot, expiry) |
| Not implemented | Stock, movements, minimum-stock checks, `Inventory.View/Manage` endpoints (T29); UI and Albanian labels (T30); BOM, automatic consumption, valuation, purchase orders (out of MVP). The frontend audit page has no labels for the new actions yet (shown raw, T30) |

**Verification (2026-12-19):** backend build 0 warnings / 0 errors; `dotnet test DentalLab.sln` 1,047/1,047 (Domain 224, Application 284, Architecture 37, Integration 502 on Testcontainers PostgreSQL 17), 0 skipped; 73 new tests (Domain 19, Application 36, Integration 18), no existing test changed. The migration was applied only to Testcontainers databases; `has-pending-model-changes` reported none. History: the first focused integration run had 25/26, because one new test expected unit and decimals changes its own setup didn't make; the test was corrected and the rerun passed 18/18 material tests. No frontend change.

**Approved (2026-12-19):** T28, including all six groups of reported decisions (per-material unit precision, the separate cost endpoint with `Materials.Manage` + `Materials.ViewCost`, the separate protected cost audit action, the batch rules, the supplier rules, the optional minimum quantity) and the completed T27 follow-ups; the table's "proposed" status is superseded. Accepted results: backend 1,047/1,047, frontend 385/385. The missing frontend audit labels for the payment and material actions are deferred to T30.

## Inventory movements (T29)

The D017 ledger (API only). Uses the existing permissions `Inventory.View` and `Inventory.Manage`; no new permission, no UI (T30), no automatic consumption, BOM, valuation or purchase orders.

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Table | `inventory.inventory_movements`, migration `20261219221030_AddInventoryMovements`. Columns: type, material, optional batch, signed `Quantity numeric(18,3)`, `MovementDate` (business `date`), optional order, reason, `CreatedAt`, `CreatedByUserId`, idempotency key + request fingerprint. No cost or value column. Restricting foreign keys to the material, to the batch through the composite `(BatchId, MaterialId)` → `material_batches (Id, MaterialId)` (new alternate key `AK_material_batches_Id_MaterialId`, so a batch of another material is impossible), to `orders.orders` and to `identity.users` |
| Types and signs | `StockIn`: positive quantity. `StockOut`: positive quantity entered, **stored negative**. `Adjustment`: signed, non-zero quantity with a **mandatory reason** (one type for count differences in both directions). Reason optional (≤ 500) on in/out. Check constraints for type, sign, adjustment reason, non-blank reason, order only on `StockOut` |
| Stock | Never stored: material stock = sum of its movements, batch stock = sum of the batch's movements. `GET /api/inventory/stock` (filters `search`, `categoryId`, `isActive`, `belowMinimum`; paged) and `GET /api/inventory/stock/{materialId}` (material plus each batch). Quantities are returned at the unit's decimals |
| Minimum stock | `belowMinimum` = stock strictly below the material's optional minimum (equal is not below; no minimum → never below). Shown and filterable only; no alerts or blocking |
| Negative stock | Refused for the material (409 `insufficient_stock`) and for the batch (409 `insufficient_batch_stock`); stock may reach exactly zero |
| Precision | The quantity must fit the material's `QuantityDecimals` (400 `quantity`; never rounded) and at most 3 decimals (validator). Batch tracking: a batch is required exactly for `TracksBatches` materials and must belong to the material (400 `batchId`) |
| Locking and atomicity | One transaction: material row `FOR UPDATE`, then batch row and the optional order row `FOR SHARE`; balances are read under the material lock; movement and audit entry share the commit. Every movement of a material serializes on that lock, so concurrent stock-outs can't overdraw (tested at material and batch level) |
| Database guards | Triggers: movements are never updated, deleted or truncated (`restrict_violation`). An inserted movement locks its material row and is refused if its batch doesn't match the tracking (`ck_inventory_movements_batch_tracking`), its quantity exceeds the unit's decimals (`ck_inventory_movements_quantity_scale`), or the material or batch stock would become negative (`ck_inventory_movements_material_stock_not_negative`, `..._batch_stock_not_negative`). On `materials`: tracking and unit can't change once movements exist (`ck_materials_movement_history`), decimals can't drop below what any movement needs (`ck_materials_movement_decimals`). The triggers are raw SQL in the migration (not in the EF model) |
| Material configuration | `PUT /api/materials/{id}` under its existing row lock: changing `TracksBatches` or `Unit` with movements → 409 `material_has_movements`; lowering `QuantityDecimals` below a recorded quantity's precision → 409 `material_quantity_decimals_incompatible`; a compatible reduction, an increase and other edits are allowed. Concurrent configuration changes and movements serialize on the material row (tested) |
| Inactive material or batch | Accepts only stock-reducing movements (using up or writing off what is left); `StockIn` or a positive adjustment → 409 `material_inactive` / `batch_inactive`. Expired batches are not restricted (no date rule, as in T28) |
| Order reference | Optional, only on `StockOut`: the order must exist (400 `orderId`) and not be cancelled (409 `movement_order_cancelled`); any other status is allowed. Responses show order id and number only (no patient data). Recorded movements keep the reference if the order is cancelled later |
| Dates | `movementDate` optional, default today's business date (Europe/Tirane); past dates allowed (≥ 2000-01-01), future dates → 400 |
| Idempotency | `POST /api/inventory/movements` requires a UUID `Idempotency-Key` (payments pattern): same user and normalized request → the original movement (201); otherwise 409 `idempotency_key_reused`; checked again under the material lock and by a unique index; a failed attempt doesn't consume the key |
| Permissions | Reads (`GET /api/inventory/movements[/{id}]`, `/stock[/{materialId}]`) need `Inventory.View`; recording needs `Inventory.Manage` only (like other create endpoints). Neither needs `Materials.View`: movements and stock carry material code, name and unit, never a cost |
| History | `DELETE` of a material or batch with movements → 409 `material_has_history` / `batch_has_history` (explicit check plus the restricting foreign keys) |
| Audit | `inventory_movement.recorded` (entity `inventory_movement`): type, material id and code, batch id and lot, signed quantity, date, order id and number, reason. No cost, so not in `AuditValueProtection` |
| Not implemented | Inventory UI and Albanian labels for the new audit action (T30, together with the deferred payment and material labels); automatic consumption, BOM, valuation, purchase orders (out of MVP) |

**Verification (2026-12-19):** backend build 0 warnings / 0 errors; `dotnet test DentalLab.sln` 1,106/1,106 (Domain 256, Application 299, Architecture 37, Integration 514 on Testcontainers PostgreSQL 17), 0 skipped; 59 new tests (Domain 32, Application 15, Integration 12). One existing T28 test was changed on purpose: `TheSchemaHasNoStockBomOrMovementsYet` became `TheSchemaHasNoStockColumnOrBom` (the ledger table and its order/user references now exist; still no stock column, no product reference). The migration was applied only to Testcontainers databases; `has-pending-model-changes` reported none. History: the first focused run had 29/30, because one new test expected a specific constraint name for a row that breaks two check constraints at once (PostgreSQL reports only one); the assertion was relaxed to the SQL state and the rerun passed 12/12 movement tests. No frontend change.

**Approved (2026-12-19):** T29, including all ten reported decisions (signed adjustment with mandatory reason; optional reason on in/out; `StockOut` stored negative; inactive material or batch accepts only reductions; expired batches unrestricted; order reference rules; movement date default and no future dates; strict below-minimum without alerts; `Inventory.Manage`/`Inventory.View` without `Materials.View`; stock under `/api/inventory/stock` and the two material-change error codes), the database triggers and the test changes; the table's "proposed" status is superseded. Accepted results: backend 1,106/1,106, frontend 385/385.

## Inventory UI (T30)

Frontend for D017 (T28 and T29 APIs). No backend change, migration, permission or dependency.

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Menu and sections | One menu entry "Inventari" (`/inventory`), shown with `Inventory.View` or `Materials.View`; `/inventory` opens the first permitted section. Four sections as tabs, each shown only with its own permission: "Gjendja" and "Lëvizjet" (`Inventory.View`), "Materialet" and "Furnitorët" (`Materials.View`). Every route has its own guard: `/inventory/stock[/:materialId]`, `/inventory/movements` (`Inventory.View`), `/inventory/movements/new` (`Inventory.Manage`), `/inventory/materials[/:materialId]`, `/inventory/suppliers` (`Materials.View`), `/inventory/materials/new` (`Materials.Manage`). Lazy `guarded(...)` chunks |
| Stock | Server-filtered and paged (search, below minimum yes/no, status, category with `Materials.View`); default shows **all statuses**, so an inactive material with stock left stays visible. Quantity with unit at the unit's decimals and a "Nën minimum" tag. Details page: current stock, minimum, per-lot stock with expiry, the last 10 movements and a link to the filtered history |
| Indicators | Below minimum and expired lots are **indicators only**: no alerts, notifications or blocking. A lot is expired from the day after its expiry date (business date, Europe/Tirane); it is marked in the stock details, the material's lot list and the movement form's lot choice, and a movement for it shows a warning but is allowed (T28/T29 rule). The stock list has no expired indicator (the T29 list response has no expiry data; adding it would be a backend change) |
| Movement form | `Inventory.Manage`; the material and lot lookups use the stock endpoints, so the form also needs `Inventory.View` and names it when missing (payments pattern). Fields: type (Hyrje/Dalje/Korrigjim), material (server search), lot (only for batch-tracked materials; inactive lots offered only for decreases), quantity, movement date (default today, 2000-01-01 … today), order (only on a stock-out and with `Orders.View`; cancelled orders not offered), reason (required for an adjustment, ≤ 500). An adjustment has a direction (Shtim/Pakësim) and a positive quantity; the signed quantity is sent. Current material and lot stock are shown. `?materialId=` preselects the material |
| Quantity precision | The quantity is typed as text and checked exactly against the material's `quantityDecimals` (0: whole numbers only; 1–3: at most that many decimals; "." or ","; trailing zeros ignored); never rounded, no float arithmetic. At most 12 whole digits in the UI (exact as a JSON number; the backend allows more). The backend checks everything again |
| Backdated movements | A past movement date is allowed; the form says that **the quantity is checked against the current stock, not against a balance reconstructed at that date** (the T29 rule: balances are read under the material lock at recording time) |
| Idempotency | `useIdempotentSubmission` (T27) unchanged: one UUID `Idempotency-Key` per attempt; an uncertain outcome keeps key and request and offers only an explicit same-key retry or an explicit abandon (warning that the movement may exist); a changed request is refused while unresolved; leaving asks first; no automatic retry; double clicks ignored |
| Rejections and refresh | Albanian texts for `insufficient_stock`, `insufficient_batch_stock`, `material_inactive`, `batch_inactive`, `movement_order_cancelled`, `idempotency_key_reused` and the T28 codes; field errors from `validation_failed`. Every recording attempt, successful or not, invalidates all `inventory` queries, so a shortage shows the refreshed stock for review; nothing is resent. After success the material's stock page opens |
| History | Read-only (no edit or delete action); signed quantities (+ in, − out) shown exactly as returned, with the decimals they have (a movement carries no unit decimals); filters material, type and movement-date range; order number linked with `Orders.View` |
| Materials | List (search, status, category, supplier filters; no cost column), categories dialog, editor (code, name, unit, decimals 0–3, optional minimum checked at the chosen decimals, category, active supplier, batch tracking, active flag on edit); read-only without `Materials.Manage`. T29 configuration conflicts (`material_has_movements`, `material_quantity_decimals_incompatible`) are shown on the form. The supplier choices load the first 100 suppliers |
| Cost | Separate card only with `Materials.ViewCost` (never requested, rendered or cached for others: the cost-visibility state is in the query key, `gcTime: 0`); changed or removed only with `Materials.Manage` too, amount at the currency scale (ALL whole, EUR 2 decimals). Informational, never used for valuation |
| Lots and suppliers | Lots on the material page for batch-tracked materials (lot, optional expiry, active flag; deletion only without history). Suppliers: paged list with search and status, create/edit dialog, delete (409 `supplier_has_history` explained) |
| Audit labels and filters | The audit page now lists and labels `payment.*`, `material_category.*`, `supplier.*`, `material.*` (including `material.cost_updated`), `material_batch.*`, `inventory_movement.recorded` and their entity types, with Albanian field labels; payment method and status and movement type values are translated; the `amount` field is labelled by action ("Shuma e pagesës", "Kosto", otherwise "Çmimi"). These strings are shared and stay in `sq.json`, so the audit page doesn't load module translation files. `describeChanges` takes an optional action (existing callers unchanged) |
| Bundle | Inventory strings in `src/i18n/sq.inventory.json`, registered by `features/inventory/translations.ts`, loaded with the inventory chunks; `sq.json` gained only `nav.inventory` and the audit labels |

**Verification (2026-12-20):** frontend `npm run lint`, `npm run typecheck`, `npm test` 404/404 (28 files; 18 new inventory tests and 1 new localization test; no existing test changed), `npm run build`, `npm run verify:dist` (80 files, 77 hashed assets) all passed. Main chunk 1,198.95 kB (was 1,193.69 kB; +5.26 kB from the audit labels, the menu entry and the route stubs; below the unchanged 1,200 kB threshold, **1.05 kB headroom**). Inventory chunks: `InventoryShared` 14.87 kB (includes the inventory strings), `MaterialEditorPage` 14.97 kB, `MovementCreatePage` 10.28 kB, `MaterialsPage` 7.25 kB, `SuppliersPage` 6.06 kB, smaller page chunks below 4.5 kB. Backend unchanged (not rerun; last result 1,106/1,106 in T29). History: the first focused inventory run failed 8 of 18 on test-code mistakes (an already-built ProblemDetails response wrapped again; clicks on hidden radio inputs; an unscoped button query matching the layout's header); after fixing the tests the run passed 18/18, then lint flagged a state update inside an effect (preselected material), replaced by derived state, and the full verification above passed.

**Still open:** deployed E2E for a movement and an insufficient-stock rejection (T35).

**Approved (2026-12-20):** T30, including all ten reported decisions (one "Inventari" menu entry with per-permission tabs; the movement form also needing `Inventory.View`; a lot expired from the day after its expiry date, as an indicator only; adjustment as direction plus positive quantity; order choice only on a stock-out with `Orders.View`; at most 12 whole digits; the material's stock page after success; history quantities with their own decimals; the action-dependent audit amount label with the optional `describeChanges` action; the stock list defaulting to all statuses); the table's "proposed" status is superseded. Accepted results: backend 1,106/1,106 (T29), frontend 404/404, main production chunk 1,198.95 kB.

### T30 corrections required with the approval (done before T31, 2026-12-20)

| Item | Change |
|---|---|
| Audit translations | The `audit.*` strings moved from `sq.json` into `src/i18n/sq.audit.json`, registered by `features/audit/translations.ts` (imported by `auditApi`) and loaded with the lazy audit page; the audit page reads its label tables from that file. Strings are unchanged (two duplicate keys in `audit.fields`, `sizeBytes` and `sha256` from T19/T24, collapsed to the value that was already in effect). New audit actions now get their labels in `sq.audit.json`. Orders and invoices strings were not moved (not needed for the threshold; they are shared by several features). The 1,200 kB threshold is unchanged |
| Supplier choices | The 100-supplier limit is gone: a `SupplierPicker` searches `GET /api/suppliers` on the server (debounced, pages of 20; active suppliers only in the material editor, all in the materials filter), and keeps the current supplier shown even when it isn't on the page (e.g. inactive). Supersedes the T30 "first 100 suppliers" note |
| Order choices | `GET /api/orders` gained the optional `excludeCancelled=true` filter (server-side, before paging; additive, no migration). The inventory order picker uses it, so eligible orders are never hidden by filtering the first 20 results in the browser. The backend still refuses a cancelled order (`movement_order_cancelled`) |

## Dashboard (T31)

The backlog's "Dashboard dhe raporte bazë": one read-only endpoint and the landing page. No new permission, migration, dependency, reporting infrastructure, background aggregation, cache or stored balance; no charts.

| Parameter | Decision (proposed, awaiting approval) |
|---|---|
| Endpoint | `GET /api/dashboard` (`Dashboard.View`), computed on each request by `DashboardService` (Reporting module, read-only queries over the shared DbContext as ADR 0002 allows). The response has `today` (the Europe/Tirane business date every figure uses) and the optional sections `orders` and `finance` |
| Section permissions | A section is **omitted and never computed** without its permissions, which are the ones that show the same data elsewhere: `orders` needs `Orders.View`; `finance.invoiced` needs `Invoices.View` + `Prices.View`; `finance.collected` and `finance.outstanding` need `Payments.View` + `Prices.View` (as the T26 balances). A user without these gets no financial figure (backlog AC). `Reports.View` stays unused (no separate report screens in the MVP) |
| Order indicators | No amounts, no patient data. *Active* = open orders (`Pending`, `InProgress`, `Ready`); *Me afat sot* ("dorëzime sot") = open orders whose due date is today; *Me vonesë* = open orders whose due date is before today; *Gati* = `Ready`. Cancelled and delivered orders are never counted. Orders without a due date have no deadline. There is no delivery timestamp, so "deliveries today" means orders due today, not orders delivered today |
| Deadline list | Open orders due up to 7 days from today, overdue ones included, earliest due date first (then number), at most 10 rows plus the total count ("Shfaqen 10 nga N"). Number (linked), customer, due date, status with the overdue marker |
| Financial figures | One value per currency, always ALL then EUR (zero when nothing matched), never converted or added together. *Faturuar këtë muaj*: issued invoices with an issue date from the first day of the current business month to today (drafts and cancelled invoices excluded). *Arkëtuar këtë muaj*: active payments with a payment date in that period (reversed payments excluded; a backdated payment counts in the month of its payment date). *Detyrime të papaguara*: all issued invoices' totals minus active allocations, now (same derivation as the customer balance; nothing stored) |
| Business dates | Today, the month and every comparison use `BusinessCalendar.Today` (Europe/Tirane) from the injected `TimeProvider`; due, issue and payment dates are compared as dates. Tested at the Tirane midnight and month boundaries with a controlled clock |
| Queries | Database aggregates only: one grouped count query for the order indicators, one bounded query for the deadline list, and grouped sums per currency for the amounts; no entity collection is loaded into memory |
| UI | The landing page `/` shows the dashboard to users with `Dashboard.View` (a lazy chunk with its own strings in `sq.dashboard.json`; never downloaded without the permission); otherwise the existing welcome card. Four order figures, the deadline table, a per-currency finance table (rows only for the sections returned), a refresh button, and quick links to "Porosi e re" (`Orders.Create`), "Preventiv i ri" (`Quotations.Manage`), "Faturë e re" (`Invoices.Create`), "Regjistro pagesë" (`Payments.Manage`), "Regjistro lëvizje inventari" (`Inventory.Manage` + `Inventory.View`). No menu change. Amounts are formatted only, never computed; the query key carries the permission state, `gcTime: 0` |
| Not implemented | Inventory indicators (not in the backlog scope), charts, report exports, other periods or date pickers, per-customer reports |

**Verification (2026-12-20):** backend build 0 warnings / 0 errors; `dotnet test DentalLab.sln` **1,120/1,120** (Domain 256, Application 307, Architecture 37, Integration 520 on Testcontainers PostgreSQL 17), 0 skipped; 14 new tests (Application 8, Integration 6: section permissions and a role change, order indicators with cancelled/delivered orders and the 7-day window, the capped deadline list, per-currency amounts with drafts, cancellations, reversals and a payment from the previous month, the Tirane day and month boundaries, the `excludeCancelled` order filter). No migration: the model is unchanged (`PersistenceModelTests` asserts no pending model changes). Frontend `npm run lint`, `npm run typecheck`, `npm test` **414/414** (29 files; 6 new dashboard tests, 2 new inventory picker tests, 2 new localization tests), `npm run build` (no chunk warning), `npm run verify:dist` (83 files, 80 hashed assets) all passed. One existing test changed on purpose: the T08 mandatory-password-change test now expects the dashboard heading ("Paneli") after the change, because an administrator's landing page is the dashboard. **Main chunk 1,192.50 kB** (was 1,198.95 kB after T30; moving the audit strings alone gave 1,192.12 kB, −6.83 kB; the dashboard loader, the order filter parameter and the picker changes added 0.38 kB; 7.50 kB below the unchanged 1,200 kB threshold). New chunks: `DashboardPage` 11.85 kB (includes the dashboard strings), `SupplierPicker` 1.02 kB, `useDebounced` 0.21 kB; `AuditPage` 14.18 kB now includes the audit strings. History: the first focused dashboard test run had 5/6, because the test read the customer balance's `outstanding` instead of `outstandingAmount`; the first run of the two picker tests failed because their mock handlers were registered after the shared default handlers (MSW uses the first match); both were test-code fixes.

**Still open:** deployed E2E of the dashboard (T35).

**Approved (2026-12-20):** T31, including all eight reported decisions (section permissions with `Prices.View`; "dorëzime sot" as open orders due today; the month-to-date periods and all-time outstanding; the 7-day, 10-row deadline list; the dashboard on `/` without a menu entry; the quick links and their permissions; no inventory indicators; the additive `excludeCancelled` filter) and the three T30 corrections; the table's "proposed" status is superseded. Accepted results: backend 1,120/1,120, frontend 414/414, main production chunk 1,192.50 kB. Required with the approval: the due-today label must not suggest completed deliveries. Done in T32: the figure "Me afat sot" now shows the line "Porosi të hapura me afat dorëzimi sot; jo dorëzime të kryera" (tested).

## Security hardening (T32)

Review of the whole application (backend, frontend, configuration, dependencies, Git history) against the backlog's T32 list. Findings are classified as **verified** (a defect that exists in the code or configuration) or **theoretical** (a risk without a demonstrated defect). No migration, no new permission, no new dependency (one transitive version pin), no change to an approved business rule. Server-level IIS, TLS, NTFS, firewall and PostgreSQL settings stay with T33 (installation) and are listed there as checks.

### Findings and fixes

| # | Severity | Kind | Finding | Fix |
|---|---|---|---|---|
| 1 | Medium (advisories: High and Moderate) | Verified (dependency), not reachable | `System.Security.Cryptography.Pkcs` **8.0.1**, pulled in by PDFsharp 6.2.4, is affected by CVE-2026-84008 (GHSA-846f-f764-76mx, CPU exhaustion in `SignedCms.CheckSignature`) and CVE-2026-70162 (GHSA-2fmv-rv2c-59x7, `EnvelopedCms.Decode` on Windows). DentalLab never signs PDFs or parses CMS/PKCS#7 data, so the vulnerable code isn't reachable | Transitive pin to **8.0.2** (the patched release of the same line; MIT, Microsoft) in `Directory.Packages.props` (central transitive pinning). PDFsharp itself stays 6.2.4 (D020). `dotnet list package --vulnerable --include-transitive` now reports nothing |
| 2 | Low | Verified (configuration) | API responses other than file downloads had no `X-Content-Type-Options`, framing protection, CSP or `Cache-Control`, and the API sent no HSTS. JSON with prices, balances and patient references could stay in a shared workstation's browser cache | `SecurityHeadersMiddleware` on every response (also ProblemDetails from the exception handler and status-code pages): `nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; sandbox`, and `Cache-Control: no-store` unless the endpoint set its own. HSTS `max-age=2592000` (30 days, no subdomains, no preload) on HTTPS outside Development |
| 3 | Low | Verified (configuration) | Both IIS sites would send `Server` and `X-Powered-By`; the frontend site had no CSP or other security headers and accepted every HTTP verb | API `web.config`: `removeServerHeader`, `X-Powered-By` removed. Frontend `web.config`: the same, only `GET`/`HEAD`, and `Content-Security-Policy` (`default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self' https://api.dentallab.lan; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`), `nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, HSTS 30 days. Takes effect when the sites are installed (T33) |
| 4 | High (operational) | Verified (Git history) | A 5-character password literal was committed on 2026-12-06 in `dfe186a` (`appsettings.Local.example.json`, `scripts/update-db.ps1`, for the `postgres` superuser connection) and `773bfcd` (`appsettings.json`, for the `dentallab` user). It is not in the current tree (placeholders only), but it remains in history, which is on `origin/main` (GitHub). No other secret file, key or certificate was ever committed; the bootstrap admin script reads the password interactively | **Not fixed in code** (no rotation, no history rewrite, by instruction). Manual action required: see "Credential rotation" below |

Reviewed with **no defect found** (existing tests cover them; T32 added the regression tests listed under Verification):
- **Authorization:** every action declares `[RequirePermission]`, `[Authorize]` or `[AllowAnonymous]` (deny-by-default convention, `AuthorizationPolicyTests`); the only anonymous endpoints are login, logout, the antiforgery token, the two health checks and (outside Production only) the OpenAPI document. Every financial endpoint needs its permission plus `Prices.View` for amounts, PDFs, balances, outstanding invoices, price preview and creation; responses omit amounts otherwise. Costs need `Materials.ViewCost`. Child resources (attachments) are reached only through their parent (another order's id is 404). Role and user administration follow the permission-subset rule and the last-administrator invariant under one advisory lock.
- **Authentication and sessions:** `__Host-` cookies (HttpOnly, Secure, SameSite=Strict, host-only), 60-minute idle and 12-hour absolute lifetime, account state, role, permissions and security stamp read from the database on every request (immediate revocation), lockout after 5 failures for 15 minutes, one generic `invalid_credentials`.
- **CSRF and CORS:** antiforgery on every POST/PUT/PATCH/DELETE action; explicit origin allow-list, no wildcard, HTTPS required in Production, startup fails otherwise.
- **XSS:** no `dangerouslySetInnerHTML`, `eval` or inline script in the frontend; React escapes all text; downloads are `attachment` with `nosniff` and a sandbox CSP; uploads are checked by content (JPG/PNG/PDF/STL/PLY/OBJ; logo PNG/JPEG), never by `Content-Type`; no SVG or HTML is accepted. No token, session or permission is kept in browser storage.
- **Files:** attachments, PDFs and the logo are stored under server-generated names below the data root (no client path is ever used), write-once, published before the row commits, never served statically, streamed only through authorized endpoints; uploads are size-limited while streaming.
- **Financial and inventory integrity under concurrency:** unchanged and covered by the existing concurrency tests (row locks in the documented order, `xmin` versions, idempotency keys with fingerprints, partial unique index for active invoice links, append-only payments and ledger with triggers).
- **Audit:** complete for the backlog's list (roles and permissions, prices, documents, order reopening, payments and reversals, stock, plus users, settings, customers, catalog, attachments, materials); price- and cost-bearing entries are protected by `AuditValueProtection`; patient references and client file names are never audit values; the table is append-only.
- **Logging and errors:** sensitive names masked, no request bodies, headers or query strings logged, no stack traces or exception messages in responses (existing tests).
- **Production configuration:** no secret in committed settings, OpenAPI only outside Production, `appsettings.Local.json` read only in Development and never published, secrets file outside the webroot, Data Protection keys outside the app folder.
- **npm:** `npm audit` reports 0 vulnerabilities (all and production-only).

### Theoretical risks (not fixed; documented)

| Risk | Assessment |
|---|---|
| No request rate limit on login | Per-account lockout (5 failures, 15 minutes) stops guessing against one account; spraying one password over all accounts from the LAN is still possible at a slow rate. LAN-only, a handful of accounts. A per-IP limiter (ASP.NET Core built-in, no dependency) is possible but needs a decision on limits shared by the lab's workstations |
| `style-src 'unsafe-inline'` in the frontend CSP | Needed by Ant Design's runtime styles (no nonce is possible on a static site). Script execution stays restricted to `'self'` |
| The CSP `connect-src` names the API host | The default `https://api.dentallab.lan` must be replaced at deployment when the API host name differs (T33 step). A wrong value fails closed (the browser blocks API calls) |
| Patient references in issued documents | Immutable by design; see the runbook below and "What needs a separate decision" there |
| OpenAPI document | Anonymous outside Production; a non-Production environment name on the server would expose the API description (no data). T33 must set `ASPNETCORE_ENVIRONMENT=Production` (default when unset) |
| .NET 9 out of support since 2026-11-10 | **Accepted risk** (approved stack decision). No .NET runtime security patches after the last 9.0.x release; the deployment uses the latest 9.0.x Hosting Bundle. Upgrading to a supported LTS release is a separate change that needs approval |
| Database owner can drop the protection triggers | Accepted in D029; the new guard test detects a migration that loses them, not a manual change on the server |

### Credential rotation (manual, outstanding)
The values are not repeated here. Required before production use and recommended now:
1. Change the password of the native PostgreSQL **`postgres`** superuser and of the **`dentallab`** application user on every machine where either ever used the value committed in `dfe186a`/`773bfcd` (`ALTER ROLE ... PASSWORD` through `\password`, as in `backend/database/README.md`), and anywhere else that value was reused.
2. Update the developer's `dotnet user-secrets` or git-ignored `appsettings.Local.json` with the new `dentallab` password (and any tool that stored the old one, e.g. pgAdmin).
3. Production uses its own passwords set interactively at installation (T33), never the historical value.
4. History is not rewritten (by instruction): the value stays readable to anyone with access to the repository, so it must be treated as public. The rotation closes the exposure; deleting history would not, because clones may exist.
Status: **open until the user confirms the rotation.**

### Patient-reference minimization
Manual procedure (D002): `docs/runbooks/patient-reference-minimization.md`. Order and draft references can be cleared in the application (audited as "changed", no value); issued and cancelled documents, their PDFs and cancelled orders keep theirs (immutable financial records). Changing those would need a new decision.

### Verification (2026-12-20)
Backend: `dotnet restore`, `dotnet build` 0 warnings / 0 errors; `dotnet test DentalLab.sln` **1,132/1,132** (Domain 256, Application 307, Architecture 39, Integration 530 on Testcontainers PostgreSQL 17), 0 skipped; 12 new tests (`SecurityHeadersTests` 8, `DatabaseGuardTests` 2, `ApiWebConfigTests` 2); no existing test changed; no migration (`PersistenceModelTests` asserts no pending model changes). `dotnet list package --vulnerable --include-transitive`: two advisories before the pin, none after. Frontend: `npm run lint`, `npm run typecheck`, `npm test` **417/417** (29 files; 3 new `web.config` tests, the due-today note added to an existing dashboard test), no warnings in the test output (the Ant Design deprecation warnings deferred from T14 no longer occur), `npm run build` (no chunk warning), `npm run verify:dist` (83 files, 80 hashed assets, new CSP and header checks), `npm audit` 0 vulnerabilities. **Main chunk 1,192.50 kB** (unchanged; `DashboardPage` 11.97 kB). History: the first focused run failed `UniquenessGuaranteesExist` because PostgreSQL stores the partial-index predicate with a cast; the assertion was relaxed to the meaning, but the first full run used binaries built before that fix and failed the same test (1 of 530); after a rebuild the full run passed.

### Checks for T33 (server installation, not done in T32)
TLS 1.2+ only (Schannel), certificate and SNI bindings for both sites, NTFS ACLs (app pool identities, data root, secrets file, keys), firewall (443 from the LAN only, no 5432), PostgreSQL `listen_addresses='localhost'` and `scram-sha-256`, `ASPNETCORE_ENVIRONMENT=Production`, replacing `connect-src` in the frontend `web.config` when the API host name differs, and checking the response headers of both sites over HTTPS.

### T32 approval (2026-12-20)
**Approved:** T32, including all six reported decisions. A per-IP login rate limit is **not required** for the LAN-only MVP (the per-account lockout stays the protection; the "No request rate limit on login" risk above is accepted). Accepted results: backend **1,132/1,132**, frontend **417/417**, main production chunk **1,192.50 kB**. The rotation of the credential exposed in the Git history **remains an outstanding manual action and is a production release blocker** (status open until the user confirms the rotation).

## IIS deployment (T33)

Preparation and automated verification only (2026-12-20). Nothing was installed or changed on the machine: no IIS, Windows feature, certificate, firewall, hosts, PostgreSQL service, credential or system setting. The manual checks are in `docs/runbooks/t33-verification-checklist.md`, all **Not run**. No backend or frontend source changed; no migration, permission or dependency was added.

### Deliverables
- `deploy/windows/` (Windows PowerShell 5.1, ASCII): `DentalLab.Deployment.psm1` (shared helpers), `Install-DentalLab.ps1` (repeatable installation, `-PreflightOnly`), `Deploy-DentalLabApi.ps1` and `Deploy-DentalLabWeb.ps1` (D030 linear steps, stop at the first error, no automatic rollback), `New-DentalLabAdministrator.ps1` (production wrapper of the existing `bootstrap-admin` command), `New-ApiPackage.ps1` and `New-WebPackage.ps1` (release packages with a SHA-256 manifest, git commit, migration list, `.sha256` file and release-notes template), `README.md`, and three test scripts under `tests/`.
- Runbooks: `docs/runbooks/t33-installation.md` (offline media, PostgreSQL, private CA and certificate, installation, first administrator), `docs/runbooks/t33-deployment-and-rollback.md` (both deployments, "When a deployment stops", frontend rollback, backend app-only rollback, database recovery, coordinated deployment), `docs/runbooks/t33-verification-checklist.md`; `t06-windows-verification.md` Part B now points to them.

### Implementation parameters

| Parameter | Implementation |
|---|---|
| Layout | `<AppRoot>\api`, `\web`, `\packages\api`, `\packages\web` (current and previous packages kept, `current.json` records version and previous version); `<DataRoot>\config` (secrets file, `frontend\config.json`), `\keys`, `\files`, `\logs` (`install`, `deploy`), `\backups\predeploy`. The roots must be absolute, not drive roots and not nested |
| App pools / sites | As ADR 0001/D027; environment variables `ASPNETCORE_ENVIRONMENT=Production` and `Storage__DataRoot` on the API pool; exactly one `https *:443:<host>` SNI binding per site (other bindings on the two sites removed); certificate binding replaced when the thumbprint changes (renewal); preload on the API site; anonymous authentication as the pool identity; directory browsing off. Default Web Site not touched |
| NTFS | Inheritance removed on both roots; Administrators and SYSTEM full control; Users, Authenticated Users, Everyone removed; `DentalLabApi` RX on `api` and `config` (and on the data root folder itself only), Modify on `keys`/`files`/`logs`; `DentalLabWeb` Read on `web` only |
| Secrets and config | `appsettings.Secrets.json` created once from a SecureString prompt (`ConnectionStrings:DentalLab` on localhost, `Cors:AllowedOrigins` with the frontend origin), never overwritten, validated without printing values; `config.json` master copy created once, never overwritten |
| Frontend CSP | The deployment sets `connect-src 'self' <origin>;` in the deployed `web.config` to the origin of `config.json` and checks the served CSP header |
| Backend deployment | Manifest check → pool stopped and no `w3wp` left → `pg_dump -Fc` + `pg_restore --list` → bundle with `--connection` (application user, `ASPNETCORE_ENVIRONMENT=Production` for that process) → validated `robocopy /MIR` (≥ 8 fails) → start → `/health/ready` → package kept |
| Database password | Must not contain spaces or `= ; ' "`: the connection string is one argument to the bundle and Windows PowerShell 5.1 can't pass embedded quotes; checked before any step runs |

### Automated verification (2026-12-20)
Final run on packages `1.0.0-t33.2` (built from a working tree with uncommitted changes, so marked `gitDirty` and not releasable): `Test-Deployment.ps1` **55/55**, `Test-ReleasePackages.ps1` **11/11**, `Test-DatabaseAndRuntime.ps1` **17/17**; frontend build main chunk 1,192.50 kB, `verify:dist` passed. Backend and frontend test suites were not rerun because no source changed (T32 results stand). Scripts: `Test-Deployment.ps1` (unit checks), `Test-ReleasePackages.ps1` (built zips) and `Test-DatabaseAndRuntime.ps1` (disposable `postgres:17-alpine` on port 55433, never the native service; the published API under Kestrel in Production). History: the first unit-test run found three script defects, all fixed before packaging: a drive root normalised to `D:` (drive-relative), `DbConnectionStringBuilder.ConnectionString` hidden by PowerShell's dictionary adapter (`set_`/`get_` accessors now), and connection strings needing quotes that PowerShell 5.1 would corrupt on the bundle's command line (now refused). The first runtime runs failed only in the test itself (history table is in the `migrations` schema; quotes in `docker exec` arguments).

### Decisions requiring approval
1. **Windows edition and hardware (D022, open):** proposal Windows Server 2022/2025 Standard (Windows 10/11 Pro limits IIS to 10 simultaneous requests), 4+ cores, 16 GB RAM, SSD, separate data volume, UPS, static IP.
2. **Database recovery wording in ADR 0005:** replace `pg_restore --clean --if-exists` with "recreate the database as `postgres` (`DROP DATABASE ... WITH (FORCE)`, `CREATE DATABASE ... OWNER dentallab`, `REVOKE`), then `pg_restore --exit-on-error` as `dentallab`". Reproduced: `--clean --if-exists` leaves tables and schemas created after the dump while the restored history no longer lists their migration. The runbook already documents the verified procedure; ADR 0005 is **not** changed without approval.
3. **Root `deploy/windows/` folder** for the scripts shared by both applications; each package carries its own copy, so the deployments stay independent.
4. **TLS 1.0/1.1:** reported by the preflight; disabled only with `-DisableLegacyTls` (Schannel registry, restart). Recommendation: apply it on the dedicated server.
5. **Firewall:** the installer disables IIS's built-in "World Wide Web Services" inbound rules (any address) and adds one 443 rule from `LocalSubnet` on Private/Domain.
6. **Secrets file** created by the installer from a password prompt (instead of a manual file).
7. **Hosts entries** on the server only with `-HostsFileAddress`; router DNS preferred for clients.
8. **Default Web Site** left unchanged; stop it or remove its bindings manually.
9. **Database password character rule** (above).
10. **`New-DentalLabAdministrator.ps1`**: new server helper around the existing `bootstrap-admin` command (no code change).
11. **Packages:** semantic version names, never overwritten, `gitDirty` packages not releasable, release notes completed manually.
12. **Accepted risks:** during the bundle run the connection string is visible in the process list to local administrators; `AllowedHosts` stays `*` (the IIS host-header bindings restrict the host names).

### Outstanding (not verified)
Every item of `docs/runbooks/t33-verification-checklist.md` section B: installation from zero, reboot, LAN devices without certificate warnings, operation without internet, 5432 unreachable, failing-step deployment, both rollbacks and the database recovery on a test VM, the T06 checks 1–21 and the T32 server checks. Credential rotation (production blocker). T34 (backups, scheduled tasks, restore tests) and T35 (deployed E2E) are not started.

### T33 approval (2026-12-20)
**Approved:** the T33 implementation and its automated verification. **Status: Awaiting Manual Verification** (checklist section B). Recorded results: `Test-Deployment.ps1` **55/55**, `Test-ReleasePackages.ps1` **11/11**, `Test-DatabaseAndRuntime.ps1` **17/17** (packages `1.0.0-t33.2`). The twelve reported decisions are approved with these amendments (implemented during T34, 2026-12-20):
1. **Database recovery (item 2):** ADR 0005 now prescribes database recreation followed by restore, with explicit confirmation (typing the database name), target validation, backup verification before any change, and ownership preservation (`CREATE DATABASE ... OWNER dentallab`, restore as `dentallab`, ownership checked after). Implemented by `Restore-DentalLabDatabase.ps1`; the runbook calls it.
2. **Firewall (item 5):** existing IIS inbound rules are **not** disabled automatically. The installer detects other enabled inbound allow rules that open TCP 80/443 besides the managed rule, lists them and stops; it disables them only with the explicit switch `-DisableConflictingFirewallRules` (administrator approval).
3. **Database password (item 9):** the PowerShell 5.1 restriction stays for the MVP. Passwords are generated randomly by the installer (40 characters) from the alphabet `A-Z a-z 0-9 - _ . ~ ! @ # * +`; a typed password must be 32–128 characters of that alphabet. `Set-DentalLabDatabasePassword.ps1` sets the role password from the secrets file as a SCRAM-SHA-256 verifier through `psql` standard input (never on a command line or in a log).
4. **AllowedHosts (item 12):** production `AllowedHosts` is the actual API host name, written into the secrets file by the installer and checked by the deployment (`Assert-AllowedHosts`); other host names get 400.
Item 1 (Windows Server 2022/2025 Standard, 4+ cores, 16 GB RAM, SSD, separate data volume, UPS, static IP) is approved as the target; the purchase/assignment of the actual server remains a manual step. Items 3, 4, 6, 7, 8, 10 and 11 are approved as reported. The remaining accepted risk of item 12 (connection string visible to local administrators in the process list during the bundle run) stays accepted. Credential rotation remains a **production release blocker**.

## Backup and recovery (T34)

Implementation and automated verification (2026-12-20) in isolated temporary environments only: disposable PostgreSQL containers (ports 55436/55437), temporary folders under `.tmp/`, the published API under Kestrel. Nothing was changed on the machine: no IIS, native PostgreSQL, Task Scheduler task, local account, event log source, firewall, credential or Windows setting. No migration, permission or NuGet/npm dependency was added. New external tool: **restic 0.20.0** (BSD-2-Clause, single `restic.exe`, already named in D024) — server tool on the offline media, not a build dependency.

### Deliverables
- `deploy/windows/` (Windows PowerShell 5.1, ASCII): `DentalLab.Operations.psm1` (settings, operations lock, status files, event log, `pg_dump` in an exported snapshot, manifest, restic wrapper, orphan classification, inventory comparison), `Backup-DentalLab.ps1`, `Invoke-DentalLabRepositoryMaintenance.ps1`, `Invoke-DentalLabDailyMaintenance.ps1`, `Register-DentalLabOperations.ps1` (one-time set-up, `-PreflightOnly`), `Restore-DentalLabBackup.ps1`, `Restore-DentalLabDatabase.ps1`, `Test-DentalLabRestore.ps1`, `Set-DentalLabDatabasePassword.ps1` (T33 amendment), tests `tests/Test-BackupAndRestore.ps1` (end to end) and new checks in `tests/Test-Deployment.ps1`. The API package carries every script.
- Backend: `GET /api/settings/operations-status` (`Settings.Manage`): reads the three status files from `<DataRoot>\status` (64 KB limit, codes only, unreadable files reported but never echoed), evaluates ok/warning/failed/overdue/missing/unreadable with configurable maximum ages (`Operations:Status:{Backup,Repository,Maintenance}MaxAgeHours`, defaults 26/192/26, 1–2160) and returns ok/warning/error overall. Enabled by `Operations:Status:Enabled` (true in `appsettings.Production.json`); otherwise `monitored: false`.
- Frontend: `OperationsStatusAlert` (lazy chunk with its own translations `sq.operations.json`), shown at the top of every page to users with `Settings.Manage` when the overall state is not ok; refreshed every 10 minutes.
- Docs: ADR 0005 (amended; T34 implementation and destination sections), `docs/runbooks/t34-backup-and-restore.md`, `docs/runbooks/t34-verification-checklist.md`, T33 runbooks updated for the amendments.

### Implementation parameters

| Parameter | Implementation |
|---|---|
| Consistency (D024) | Database first: one `psql` session opens `REPEATABLE READ READ ONLY`, exports the snapshot, runs `pg_dump -Fc --snapshot` and computes the manifest (row count per table, constraint/index/trigger/function names, owners, last migration) in that snapshot; the dump is checked with `pg_restore --list` and its SHA-256 before it replaces the previous one. Files second: `restic backup` of `backups\database`, `files`, `config`, `keys`, `backups\predeploy` (relative paths; `*.tmp` excluded). The snapshot must contain the dump and the manifest; restic exit 3 (unreadable file) is a failure |
| Repositories | Encrypted restic repositories; primary required, secondary (off-site) optional via `restic copy` (failure = warning). Locations are settings; the repository may not be inside the data or application root; on the same volume as the data root = warning `repository_on_data_volume` |
| Retention and checks | Weekly: `restic check --read-data-subset=10%` → `forget --keep-daily 7 --keep-weekly 4 --keep-monthly 12 --prune` → `check` again; prune never runs after a failed check |
| Schedule (defaults) | Backup daily 01:30; repository maintenance Sunday 04:00; daily maintenance 06:30 (log retention 180 days, free space ≥ 10 GB and 10 %, certificate expiry 30 days, orphan files) |
| Least privilege (D031) | Local account `svc-dentallab-ops`, no group, random password known only to Task Scheduler, tasks not elevated; read on `files`/`config`/`keys`/`backups\predeploy`, modify only where it writes (`files` only in Delete mode); `pgpass.conf` for the application user (D029) and the restic password file in `<DataRoot>\ops` (Administrators, SYSTEM, the account) |
| Failure reporting | Exclusive lock `<DataRoot>\ops\operations.lock` (backup, maintenance and cleanup never overlap); status files written atomically (codes, timestamps, last success kept after a failure); event log source `DentalLab` (4100/4101, 4110/4111, 4120/4121/4122); logs in `logs\maintenance`; administrators' alert in the UI |
| Orphan files | Files listed first, references read after; never deleted: referenced files (attachments including logically removed ones, every PDF, current and snapshot logos), unknown names, reparse points, files changed since listing. Deletable only in `Delete` mode: unreferenced files older than the grace period (7 days) that are in the last successful snapshot, and `*.tmp` older than the grace period. Default `Report` (CSV without content or client file names) |
| Restore | Snapshot only into a new empty folder not overlapping the data root, `restic restore --verify`, dump checked against the manifest; database recreation per ADR 0005 (amended) with a pre-restore safety dump; `Test-DentalLabRestore.ps1` compares the restored database with the manifest and checks every referenced file's SHA-256 and size (original PDFs byte for byte) |
| RPO / RTO | RPO ≤ 24 h (alert after 26 h without a successful backup); RTO target 4 h, measured by the restore test |

### Automated verification (2026-12-20)
- `Test-Deployment.ps1` **112/112** (55 T33 checks plus the T33-amendment and T34 operations checks).
- `Test-ReleasePackages.ps1` **11/11** (API `1.0.0-t34.2`, Web `1.0.0-t34.1`; `gitDirty`, not releasable).
- `Test-DatabaseAndRuntime.ps1` **17/17** (T33 regression on `1.0.0-t34.2`).
- `Test-BackupAndRestore.ps1` **29/29** on `1.0.0-t34.2`: real data through the API (quotation with its original PDF, conversion, attachments including a logically removed one, two logos); two backups with an off-site copy; failures with their codes (lock held, wrong database password, missing repository, unreadable file) keep the last success and appear in the alert endpoint; RPO evidence (data after the last backup is the loss); orphan Report and Delete modes and the lock; restore refusals; restic restore `--verify`; database recreation on a second server with refusals (corrupted dump, wrong confirmation, owner mismatch); inventory, ownership, constraint and file-checksum verification; database guards after restore; the API on the restored data (original bytes, session kept with the restored keys); repository maintenance; no secret in any output. Timings on this workstation with a small data set: backup 5.4 s, file restore 2.4 s, database restore 1.3 s, verification 0.2 s, API start 1.1 s (RTO portion ≈ 5 s); dump 174,706 bytes, files 50,830 bytes, repository 126,663 bytes.
- Backend `dotnet build` 0 warnings / 0 errors; `dotnet test` **1,153/1,153** (Architecture 39, Application 318, Domain 256, Integration 540). Frontend lint, typecheck, `npm test` **421/421** (30 files), build (main chunk **1,192.82 kB**, alert chunk 2.03 kB), `verify:dist` passed.
- History: the tests found four script defects, all fixed: `File.Replace` with `$null` fails in PowerShell 5.1 (`[NullString]::Value` now); `restic ls` without `--recursive` listed only the top level (orphan Delete never deleted and the snapshot check of `/` failed); the pre-restore safety dump of an empty database has no TOC entries (`-AllowEmpty`); `Restore-DentalLabDatabase.ps1` removed an existing `-WorkDirectory` (now only a folder it created). Test-harness fixes: native stderr in PowerShell 5.1, leftover API process, shared log reads.

### Decisions requiring approval
1. **Backup destination and off-site copy (D024, open):** primary on a separate disk or NAS share (not the data volume), off-site copy on a rotated disk or a second-building NAS; configurable, decided by the laboratory.
2. **restic 0.20.0** (BSD-2-Clause) as the backup tool on the offline media, checked by SHA-256 (the GPG signature was not checked here).
3. **Orphan cleanup:** default `Report`; `Delete` only after approval, with the 7-day grace period and the "in the last successful snapshot" rule. Logically removed attachments are kept forever (they stay referenced).
4. **Administrators' alert:** new endpoint `GET /api/settings/operations-status` (`Settings.Manage`, no new permission) and the alert in the UI.
5. **Schedule and parameters:** 01:30 / Sunday 04:00 / 06:30; retention 7/4/12; check subset 10 %; maximum ages 26 h / 8 days / 26 h; log retention 180 days; free space 10 GB and 10 %; certificate warning 30 days.
6. **Account hardening:** grant "Log on as a batch job" if a policy restricts it, and deny interactive and remote-desktop logon for `svc-dentallab-ops` (manual Local Security Policy step).
7. **Repository password custody:** at least 20 characters, two offline copies held by the laboratory; loss makes every backup unreadable.

### Outstanding (not verified)
Every item of `docs/runbooks/t34-verification-checklist.md` section B: registration on the real server (account, ACLs, tasks, event source), scheduled runs, real destinations and off-site rotation, a restore on an isolated Windows VM, RPO/RTO with the real data size and hardware, the alert in a browser, disk and certificate warnings. T33 manual verification. Credential rotation (production blocker). T35 (deployed E2E) is not started.

### T34 approval and final backup policy (2026-12-20)
**Approved:** the T34 implementation and automated verification, all seven reported decisions and the four T33 amendments. **T33 and T34: Awaiting Manual Verification.** Recorded results: `Test-Deployment.ps1` 112/112, `Test-ReleasePackages.ps1` 11/11, `Test-DatabaseAndRuntime.ps1` 17/17, `Test-BackupAndRestore.ps1` 29/29, backend 1,153/1,153, frontend 421/421 (main chunk 1,192.82 kB).

Final backup policy (ADR 0005 "Backup policy (final)"); the existing implementation already satisfies it, so no script changed:
- **Destination:** the repository may be on the same disk (another folder, never inside the data root), a separate disk or a NAS. **Same disk is not a production release blocker**; its risk (disk failure, theft, fire or ransomware takes data and backups together) is documented, and the warning `repository_on_data_volume` stays as a reminder. Off-site copy optional, recommended.
- **Database:** nightly full `pg_dump` (custom format). **Files:** restic incremental, deduplicated snapshots (write-once files stored once; the compressed dump adds about one dump per retained snapshot).
- **Retention:** 7 daily / 4 weekly / 12 monthly. **Weekly:** partial check (10 %), `forget --prune`, check. **Quarterly:** full `restic check --read-data` as part of the recovery test (runbook section 7).
- **restic:** the official release's `SHA256SUMS` signature must be verified before release (not done during development; checklist T34 B15).
- **Orphan cleanup:** report-only. **Delete mode is not approved** until its safety against concurrent API file publication is verified (checklist T34 B17).
- **Not introduced:** WAL archiving, point-in-time recovery, replication or other backup infrastructure. RPO 24 h, RTO 4 h.
Approved decisions recorded: restic 0.20.0 (BSD-2-Clause) as the backup tool; the administrators' alert endpoint and UI; schedule 01:30 / Sunday 04:00 / 06:30 and the reported parameters; account hardening (deny interactive/RDP logon) as a manual step; repository password custody (≥ 20 characters, two offline copies).

## Final verification and release (T35)

Preparation only (2026-12-20): complete automated verification, dependency checks, release documentation and the
consolidated manual acceptance checklist. **No release was published, nothing was tagged, and the project is not
production-ready.** No feature, migration, permission, dependency or source change; nothing changed on the machine
(the local `node_modules` was reinstalled from the unchanged lockfile, see below).

### Deliverables
- `docs/runbooks/t35-release-acceptance-checklist.md`: verified results vs outstanding manual checks for T33, T34 and
  T35, the production release gates G1–G7, the deployed end-to-end acceptance E1–E13, UAT U1–U4.
- `docs/runbooks/t35-release-procedure.md`: compatible versions, release candidate and tag, reproducible build from a
  clean clone, automated verification of the candidate, release sequence.
- `docs/release/DentalLab-1.0.0-release-notes.md` (draft for both applications) and
  `docs/release/manuali-i-shkurter.md` (short user manual in Albanian, for UAT).

### Verified (2026-12-20, commit `d2d16ff`, packages `1.0.0-t35.1`, `gitDirty: false`)
Backend build 0 warnings; tests **1,153/1,153**; no vulnerable package; frontend lint, typecheck, tests **421/421**,
build (main chunk 1,192.82 kB), `verify:dist`, `npm audit` 0; `Test-Deployment.ps1` **112/112**;
`Test-ReleasePackages.ps1` **11/11**; `Test-DatabaseAndRuntime.ps1` **17/17**; `Test-BackupAndRestore.ps1` **29/29**.
Reproducibility: two builds of the same commit and version — frontend package identical (88/88 files); backend
80/83 identical, `DentalLab.Api.dll` (+ `.pdb`) and `efbundle.exe` differ by a few build-identity bytes. Hence the
built zip (SHA-256 + manifest) is the artifact of record and is never rebuilt under the same version.
History: `npm ci` failed because a running local Vite dev server locks native binaries; it had already removed part
of `node_modules`, which was restored with `npm install` (lockfile unchanged, `npm ls` clean). The first `npm test`
run, in parallel with the backend integration tests, had 10 timeouts; the rerun alone passed.
Dependency notes (no change made): `xunit` 2.9.3 is marked legacy (tests only; xunit.v3 is the successor); 16
frontend packages have newer patch/minor releases (TypeScript 7 is a new major).

### Not done in T35 (reasons)
- **CI:** no CI exists in the repository. A workflow (GitHub Actions: backend build/test with Docker, frontend
  lint/test/build, Windows script checks) runs third-party actions on GitHub and needs approval; not added.
- **Automated browser E2E (Playwright):** would be a new dependency (Apache-2.0) and needs the deployed IIS sites;
  not added. The critical flows are covered by the integration and frontend tests and must be accepted manually on
  the deployed sites (checklist C3).
- Every manual check, UAT and accountant confirmation (gates G2–G6).

### Release blockers (open)
G1 credential rotation; G2 real IIS verification (T33 B); G3 backup and recovery verification (T34 B, including the
restic signature and a full repository check); G4 deployed end-to-end acceptance (C3); G5 UAT; G6 accountant
confirmation; G7 packages built from a clean tag with completed release notes.

### Decisions requiring approval
1. CI workflow on GitHub Actions (or none for the MVP).
2. Playwright browser E2E suite against the deployed sites (new dev dependency) or manual E2E only for 1.0.0.
3. Investigating the non-deterministic bytes in `DentalLab.Api.dll` / `efbundle.exe`, or accepting "built zip is the
   artifact of record".
4. Dependency maintenance after release (patch updates; xunit.v3) as separate changes.
5. The release sequence in `t35-release-procedure.md` section 6.

### T35 approval and feature freeze (2026-12-20)
**Approved:** the T35 preparation and automated verification. **T33, T34 and T35 remain Awaiting Manual Acceptance**; no outstanding check is passed and the application is **not production-ready**. The five decisions:
1. **CI (GitHub Actions): deferred** until after the MVP release. Not completed; no workflow exists.
2. **Playwright browser E2E: deferred** until after the MVP release. Not completed; deployed end-to-end acceptance for 1.0.0 is manual (checklist C3).
3. **Backend binary reproducibility: limitation accepted.** `DentalLab.Api.dll` (+ `.pdb`) and `efbundle.exe` are not bit-for-bit reproducible. Release packages are immutable and versioned, identified by their SHA-256 and `manifest.json`; a version is never rebuilt or replaced.
4. **Dependency upgrades: deferred** to separate post-release tasks, unless a security fix requires one (then a separate approved change with the full verification).
5. **Release sequence: approved** (`t35-release-procedure.md` section 6), including a **smoke test of the exact final packages** (the `1.0.0` zips by SHA-256) on the test VM before the production deployment.
The finalized backup policy (T34 approval) is unchanged.

**MVP implementation phase closed; feature freeze from 2026-12-20.** Only defects found during acceptance testing (T33/T34/T35 manual checks, UAT, accountant review) are fixed, each as a separate change with its verification; no new features, dependencies or infrastructure. Handover: `docs/release/handover.md`.

## Engineering requirements (approved with T01)

### Financial integrity
- Database constraints and transactions enforce critical invariants (uniqueness, non-negative amounts, currency checks, one active issued invoice per order).
- Duplicate invoicing is prevented under concurrent requests by a partial unique index plus a lock at issuance. Duplicate payment recording is prevented by idempotency.
- Historical financial snapshots are preserved.
- Optimistic concurrency (PostgreSQL `xmin`) is used where appropriate. Explicit locking is used only in critical operations (numbering, invoice issuance, payment allocation, stock-out).

### Targeted idempotency
Applies **only** to these operations:
- order creation;
- quotation issuance;
- quotation-to-order conversion;
- invoice issuance;
- payment recording;
- inventory movements.

The client sends an idempotency key, which is stored with the result. A repeat returns the original result. There is no universal idempotency framework for ordinary CRUD.

### PDF generation and recovery
- A PDF is generated **after** the financial transaction commits, from a complete immutable document snapshot. The template version is stored with the document.
- An original PDF that was generated successfully is preserved and never regenerated.
- Coordination uses a simple persistent claim or lease (`PdfClaimedUntil`, `PdfAttempt`). Background recovery and on-demand generation use the same claim.
- No database transaction or row lock is held while rendering. An expired claim (for example, after the process was killed or the pool recycled) can be reclaimed.
- Files are written atomically: render to a unique temp file, then publish only if no final file exists and the claim is still held. That way concurrent attempts can't publish conflicting files.
- The checksum is stored.
- A PDF failure never invalidates an issued document, and a retry never modifies financial data.
- No Hangfire, RabbitMQ or external job infrastructure.

---

## Deferred decisions

| Decision | Resolve during | Blocks | Does not block |
|---|---|---|---|
| Exact Windows edition (D022) | ✅ Resolved 2026-12-20 (T33 approval): Windows Server 2022/2025 Standard | — | — |
| Physical server hardware (D022) | ✅ Target approved 2026-12-20 (4+ cores, 16 GB, SSD, data volume, UPS); the actual machine is a manual step | Production installation | — |
| Physical backup destination (D024) | ✅ Policy resolved 2026-12-20: same disk, separate disk or NAS all allowed (same disk = documented risk, not a blocker); the laboratory records its choice at registration | — | — |
| Off-site backup availability (D024) | ✅ Resolved 2026-12-20: optional, recommended | — | — |
| Docker Desktop licence verification (D032) | Before adopting Docker Desktop | **Running the PostgreSQL integration tests** (Testcontainers only) | Development, build, unit and architecture tests |
| Accounting and non-fiscal document compliance (D008) | Before production use | Production go-live (T35 UAT) | All development tasks |
| Upgrade from .NET 9 (out of support since 2026-11-10) to a supported LTS release (D019) | Recommended as soon as practical, ideally before production; a separate approved change | Nothing (accepted risk) | All tasks |

## Explicitly out of MVP (confirmed)

- Fiscalization
- VAT calculation
- Dentist portal
- Multi-tenancy
- Cloud sync and distributed offline synchronization
- Native apps
- Microservices
- Customer percentage price adjustments (phase 2)
- Partial order invoicing
- FX and cross-currency payments
- Prepayments, overpayments and customer credit
- Credit notes
- Due dates
- Line and document discounts
- BOM, automatic material consumption, stock valuation, purchase orders
- Production workflow and time tracking
- Advanced reports
- CAD/STL/3D viewer
- Additional UI languages
- Automatic deployment rollback
