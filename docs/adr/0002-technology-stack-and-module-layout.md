# ADR 0002 — Technology stack and module layout

- **Status:** Accepted (2026-11-29, T01). The PDF library is deferred to T19 (D020).
- **Decisions:** D019, D020, D021, D025, D032

## Context
A small team builds a minimalist, maintainable system for one laboratory. The design has to favor simplicity and data integrity over enterprise patterns. Financial correctness depends on exact decimals, real database constraints and transactions.

## Decision

### Stack
| Area | Choice | Licence |
|---|---|---|
| Runtime | .NET 10 LTS | MIT |
| API | ASP.NET Core Web API (controllers), OpenAPI, ProblemDetails | MIT |
| Data access | EF Core 10 + Npgsql | MIT / PostgreSQL |
| Database | PostgreSQL (native Windows Service in production) | PostgreSQL |
| Identity | ASP.NET Core Identity (cookie authentication) | MIT |
| Logging | Serilog (with redaction) | Apache-2.0 |
| Frontend | React, TypeScript, Vite | MIT |
| UI kit | Ant Design | MIT |
| Server state | TanStack Query | MIT |
| Forms and validation | React Hook Form + Zod | MIT |
| i18n | react-i18next (Albanian only in the MVP) | MIT |
| PDF | **Deferred to T19**: QuestPDF if licence-eligible, otherwise PDFsharp + MigraDoc (MIT) | — |

- Versions are the latest stable compatible releases, pinned when each project is created (T02, T03, T05). Central package management is used for .NET.
- Every new dependency must state its purpose and licence when it is added.
- **Prohibited:** MediatR, AutoMapper, generic repository / unit-of-work wrappers over EF Core, message brokers, event buses, and frameworks with no concrete requirement.
- PDF rendering sits behind a simple `IPdfRenderer` interface. No PDF library is installed before T19.

### Solution layout (`DentalLab.slnx`)
```
DentalLab.slnx
src/
  DentalLab.Domain/          entities, value objects (Money, Currency), domain rules — no EF/HTTP
  DentalLab.Application/     use-case services, DTOs, explicit mapping, ports (IClock, IFileStore, IPdfRenderer)
  DentalLab.Infrastructure/  DbContext, EF configurations, migrations, Identity, file store, PDF
  DentalLab.Api/             controllers, authorization policies, ProblemDetails, OpenAPI, static SPA hosting
tests/
  DentalLab.Domain.Tests/
  DentalLab.Application.Tests/
  DentalLab.Integration.Tests/   real PostgreSQL
  DentalLab.Architecture.Tests/
web/                         React SPA (built into DentalLab.Api/wwwroot on publish)
deploy/                      PowerShell install/deploy/backup scripts (T33/T34)
docs/                        backlog, ADRs, decisions
```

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
  - The default is Testcontainers (Docker) in development and CI.
  - A documented alternative points the tests at a native PostgreSQL instance through configuration.
  - **EF Core InMemory is never used** to prove constraints or transactions.
- **Frontend tests** use Vitest + Testing Library. **E2E tests** use Playwright for the critical flows, against an IIS-deployed instance before release (T35).
- Docker Desktop's licence must be verified before it is adopted (D032). Production never requires Docker.

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| A project per module (×4 layers) | About 40 projects; excessive for one lab |
| A single project | Weak boundaries; Domain purity can't be enforced |
| MediatR / CQRS pipeline | Not needed; commercial licence since 2025 |
| AutoMapper | Hidden mapping errors; commercial licence since 2025 |
| Node/NestJS or Django | Weaker decimal ergonomics, or a mismatch with the chosen .NET baseline |
| EF Core InMemory for tests | Can't prove constraints or transactions |

## Consequences
- **Positive:** low ceremony; easy cross-module transactions; a clear dependency direction; libraries that are licence-clean.
- **Negative:** module boundaries inside a project are enforced by convention and tests, not by the compiler.
- Integration tests need either Docker or a native PostgreSQL instance on the developer machine.

## Related tasks
T02 (solution, analyzers, architecture tests), T03 (DbContext, test fixture), T04 (API conventions), T05 (frontend, i18n), T19 (PDF library decision), T35 (CI, E2E).
