# ADR 0002 — Technology stack and module layout

- **Status:** Accepted (2026-11-29, T01). **Amended 2026-11-29: .NET 10 → .NET 9** (backlog v1.2). **Amended 2026-11-30: independent `backend/` and `frontend/` applications in one repository** (backlog v1.3). **Amended 2026-12-14 (T19): PDF library decided** (D020).
- **Decisions:** D019, D020, D021, D025, D032

## Context
A small team builds a minimalist, maintainable system for one laboratory. The design has to favor simplicity and data integrity over enterprise patterns. Financial correctness depends on exact decimals, real database constraints and transactions.

## Decision

### Stack
| Area | Choice | Licence |
|---|---|---|
| Runtime | .NET 9 (STS), target framework `net9.0` | MIT |
| API | ASP.NET Core 9 Web API (controllers), OpenAPI, ProblemDetails | MIT |
| Data access | EF Core 9 + Npgsql EF Core provider 9.x; EF Core tools 9.x for migrations and the migration bundle | MIT / PostgreSQL |
| Database | PostgreSQL (native Windows Service in production) | PostgreSQL |
| Identity | ASP.NET Core Identity (cookie authentication) | MIT |
| Logging | Serilog (with redaction) | Apache-2.0 |
| Validation | FluentValidation (validators in Application, applied by an MVC action filter); added in T04 | Apache-2.0 |
| Frontend | React 19, TypeScript 6 (strict), Vite 8, React Router 8: an independent application with its own `package.json`; Node.js is needed only to develop and build it (verified 26.14.0, Node 26 LTS; minimum supported `^22.22.2 || ^24.15.0 || >=26.0.0`), never on the server | MIT / Apache-2.0 (TypeScript) |
| UI kit | Ant Design 6 (system font stack, Albanian locale) | MIT |
| Server state | TanStack Query | MIT |
| Forms and validation | Zod 4 (runtime config and API responses, T05); React Hook Form added with the first form (T08) | MIT |
| i18n | react-i18next (Albanian only in the MVP; bundled, typed resources) | MIT |
| Frontend tests | Vitest, Testing Library, jsdom, MSW (API mocking) | MIT |
| PDF | PDFsharp + MigraDoc: NuGet `PDFsharp-MigraDoc` **6.2.4** (Core build, Infrastructure only; upgrades only to a verified MIT version, see D020: 6.5.0/6.5.1 declare AGPL-3.0-only). Fonts: Noto Sans Regular/Bold, embedded | MIT; fonts SIL OFL 1.1 |
| PDF tests | PdfPig 0.1.16 (test project only: text, font and image extraction) | Apache-2.0 |

- Versions are the latest stable releases **compatible with .NET 9**, pinned when each project is created (T02, T03, T05). Microsoft packages (ASP.NET Core, EF Core, EF tools, test host) use the 9.0.x line. Central package management is used for .NET.
- **Development environment:** Visual Studio 2022 **17.14 or later** within the VS 2022 line, with the .NET 9 SDK. The command-line `dotnet` CLI must also build and test the solution.
  - **Verified environment (T02, 2026-11-30):** Visual Studio Community 2022 17.14.45 and .NET SDK 9.0.321 (9.0.3xx feature band, which requires VS 17.14 or later), with ASP.NET Core runtime 9.0.23.
  - **SDK policy:** `backend/global.json` sets `9.0.100` with `rollForward: latestFeature`. Any installed 9.0 SDK at or above 9.0.100 is used (the highest available), prereleases are excluded, and a .NET 10 SDK is never picked.
  - Prefer the latest 9.0.3xx SDK; older 9.0.1xx and 9.0.2xx SDKs also work with VS 17.14.
  - Amended 2026-11-30: this replaces the earlier 17.12.0 requirement.

### .NET 9 support lifecycle (accepted risk)
- .NET 9 is a **Standard Term Support (STS)** release, **not LTS**. Under Microsoft's 24-month STS policy, its support **ended on 2026-11-10**. That date is before this amendment, so the runtime no longer receives security fixes or servicing updates.
- The product owner explicitly accepted this risk on 2026-11-29 to stay within Visual Studio 2022, which was then 17.12.0 and is now 17.14 or later.
- **Mitigations:**
  - Use the **last released 9.0.x patch** of the SDK, runtime and Hosting Bundle, not the original 9.0.0/9.0.100.
  - Exposure is limited to the lab LAN with no internet-facing endpoint (ADR 0001), together with the hardening in T32.
- **Recommended follow-up:** upgrade to a supported LTS release (currently .NET 10, supported until November 2028) as soon as practical, ideally before production use. That upgrade needs a newer IDE (Visual Studio 2026 or VS Code with the .NET 10 SDK) and must be approved as its own change. Keeping the code free of version-specific workarounds keeps that upgrade small.
- Every new dependency must state its purpose and licence when it is added.
- **Prohibited:** MediatR, AutoMapper, generic repository / unit-of-work wrappers over EF Core, message brokers, event buses, and frameworks with no concrete requirement.
- PDF rendering sits behind a simple `IPdfRenderer` interface (Application); the PDF library is referenced by Infrastructure only. No QuestPDF, Chromium/HTML-to-PDF or second PDF library. The licence notices of the library and fonts ship in `licenses\` of the published API.

### Repository and solution layout
**One Git repository holds two independent applications.** The backend uses the traditional `.sln` format. It is fully supported by every Visual Studio 2022 version and the `dotnet` CLI, while `.slnx` support in Visual Studio 2022 is preview-only.
```
CLAUDE.md                        project instructions (root)
docs/                            backlog, ADRs, decisions (shared)
backend/
  DentalLab.sln
  src/
    DentalLab.Domain/            entities, value objects (Money, Currency), domain rules — no EF/HTTP
    DentalLab.Application/       use-case services, DTOs, explicit mapping, ports (IClock, IFileStore, IPdfRenderer)
    DentalLab.Infrastructure/    DbContext, EF configurations, migrations, Identity, file store, PDF
    DentalLab.Api/               controllers, authorization policies, ProblemDetails, OpenAPI, CORS — REST API only
  tests/
    DentalLab.Domain.Tests/
    DentalLab.Application.Tests/
    DentalLab.Integration.Tests/ real PostgreSQL
    DentalLab.Architecture.Tests/
frontend/                        React + TypeScript + Vite SPA (own package.json, build, dev server)
deploy/                          PowerShell install/deploy/backup scripts (T33/T34)
```
- **Backend:** builds, tests, publishes and deploys **without Node.js or the frontend**. It serves no frontend files, keeps no SPA build output in `wwwroot`, and has no SPA fallback routing.
- **Frontend:** builds without building the backend, using its own scripts. It reaches the backend only through the REST API, at a base URL read from runtime configuration (`config.json`, ADR 0001). It has no database access. Its production build has no internet dependency (no CDN, remote fonts or assets).
- No code or build artifacts are shared between the two. API contracts are documented with OpenAPI (T04).

Each project uses the same module folders and namespaces: `Identity`, `Settings`, `Audit`, `Customers`, `Catalog` (products and pricing), `Orders` (including attachments), `Documents` (numbering, PDF, storage), `Quotations`, `Billing` (invoices and payments), `Inventory`, and `Reporting`.

```mermaid
flowchart TB
    Api[DentalLab.Api] --> Application[DentalLab.Application]
    Api --> Infrastructure[DentalLab.Infrastructure]
    Infrastructure --> Application
    Application --> Domain[DentalLab.Domain]
    Infrastructure --> Domain
```

```mermaid
flowchart LR
    CUS[Customers] --> CAT["Catalog and Pricing"]
    ORD[Orders] --> CUS
    ORD --> CAT
    QUO[Quotations] --> ORD
    QUO --> CAT
    BIL[Billing] --> ORD
    BIL --> CAT
    ORD --> DOC[Documents]
    QUO --> DOC
    BIL --> DOC
    INV[Inventory] -.optional order link.-> ORD
    REP[Reporting] -.read-only.-> ORD
    REP -.read-only.-> BIL
    REP -.read-only.-> INV
    IAM["Identity and Access"] --- AUD["Settings and Audit"]
```

### Rules
- **One shared DbContext**, so operations that span modules can run in a single transaction (for example, issuing an invoice and locking its orders).
- Modules interact through application services, not through each other's internals.
- Domain has no dependency on EF Core, ASP.NET Core or HTTP.
- Architecture tests enforce the layer direction and the Domain purity rule.
- Explicit transactions wherever atomicity is required. Optimistic concurrency uses PostgreSQL `xmin`.
- There is no project per module, no microservices and no distributed infrastructure.
- **Language:** the UI and PDFs are in Albanian. Code, database identifiers, API contracts, technical docs, ADRs and CLAUDE.md are in English. The backlog stays in Albanian.

### Testing approach
- **Unit tests** cover domain rules: pricing resolution, rounding, state transitions, allocation.
- **Integration tests** run against **real PostgreSQL**: constraints, transactions, concurrency, idempotency and authorization.
  - **Testcontainers only** (amended 2026-11-30, T03): one shared, disposable PostgreSQL 17 container per test run. Docker is required to run these tests.
  - Every test class gets its own database, migrated with the real EF Core migrations, and dropped afterwards.
  - Tests connect as a non-superuser application user, like production. No credentials are configured, and the developer's PostgreSQL is never contacted.
  - The API under test runs in a `Testing` environment that ignores developer user-secrets.
  - Without Docker the database tests fail with an explanation; they're never skipped.
  - **EF Core InMemory is never used** to prove constraints or transactions.
- **Frontend tests** use Vitest + Testing Library, with the API mocked (MSW), so they run without the backend. **E2E tests** use Playwright for the critical flows, against both IIS-deployed sites before release (T35).
- **Local development** mirrors production's cross-origin, same-site setup:
  - The API runs on `https://localhost:<port>` with the ASP.NET Core development certificate.
  - The Vite dev server runs on `https://localhost:5173` with the same certificate, exported.
  - CORS allows the dev origin. The details are finalized in T05 and T06.
- **Development database:** native PostgreSQL. Docker is used only to run integration tests. Docker Desktop's licence must be verified before it is adopted (D032). Production never requires Docker.

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| A project per module (×4 layers) | About 40 projects; excessive for one lab |
| A single project | Weak boundaries; Domain purity can't be enforced |
| MediatR / CQRS pipeline | Not needed; commercial licence since 2025 |
| AutoMapper | Hidden mapping errors; commercial licence since 2025 |
| Node/NestJS or Django | Weaker decimal ergonomics, or a mismatch with the chosen .NET baseline |
| .NET 10 LTS (the original T01 decision) | Superseded by the product owner on 2026-11-29: it isn't supported by the chosen IDE line (Visual Studio 2022). It remains the recommended upgrade target |
| .NET 8 LTS | Its support also ended on 2026-11-10, so it offers no lifecycle advantage over .NET 9 |
| `.slnx` solution format | Preview-only in Visual Studio 2022; not supported by the originally specified 17.12.0 |
| Frontend built into the API's `wwwroot` (the original T01 layout) | Superseded on 2026-11-30: the applications must be independently buildable and deployable |
| Two Git repositories | Unnecessary; one repository keeps docs, contracts and both apps in step |
| A native-PostgreSQL fallback for integration tests | Removed 2026-11-30: extra configuration, admin credentials and safety guards; Testcontainers alone gives isolated, credential-free tests |
| EF Core InMemory for tests | Can't prove constraints or transactions |

## Consequences
- **Positive:** low ceremony; easy cross-module transactions; a clear dependency direction; libraries that are licence-clean.
- **Negative:** module boundaries inside a project are enforced by convention and tests, not by the compiler.
- PostgreSQL integration tests need Docker on the developer or CI machine; without it they can't run.
- Two toolchains: the .NET 9 SDK for `backend/`, and Node.js for `frontend/`, the latter only on developer and build machines.
- Because API contracts cross an application boundary, contract changes must stay backward-compatible where practical (ADR 0005).
- **Lifecycle:** the runtime is past Microsoft's end of support (see above). Security patches for .NET itself are no longer available, and an LTS upgrade is a known future task.

## Related tasks
T02 (backend solution under `backend/`, analyzers, architecture tests), T03 (DbContext, test fixture), T04 (API conventions, CORS), T05 (independent frontend under `frontend/`, i18n, runtime config), T19 (PDF library decision), T35 (CI, E2E).
