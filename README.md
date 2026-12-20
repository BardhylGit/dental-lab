# DentalLab

Management system for a single dental laboratory, running on a local Windows/IIS server over the LAN, without internet.

The repository holds two independent applications:

| Folder | Application | Status |
|---|---|---|
| [`backend/`](backend/README.md) | ASP.NET Core 9 REST API (four-project modular monolith) | MVP implemented (T02–T34) |
| [`frontend/`](frontend/README.md) | React + TypeScript + Vite SPA | MVP implemented (T05–T34) |
| [`deploy/windows/`](deploy/windows/README.md) | Installation, deployment, backup and recovery scripts (PowerShell 5.1) | T33, T34 |

**Release status (2026-12-20):** release 1.0.0 is prepared but **not released and not production-ready**. Feature
freeze: only defects found in acceptance testing are fixed. T33, T34 and T35 await manual acceptance; start with
the [handover](docs/release/handover.md) and the open release gates in
[`docs/runbooks/t35-release-acceptance-checklist.md`](docs/runbooks/t35-release-acceptance-checklist.md).

Shared documentation:

- [`CLAUDE.md`](CLAUDE.md): project rules and conventions
- [`docs/DentalLab_MVP_Backlog.md`](docs/DentalLab_MVP_Backlog.md): tasks T01–T35 (in Albanian)
- [`docs/decisions/T01-business-rules.md`](docs/decisions/T01-business-rules.md): approved decisions D001–D032
- [`docs/adr/`](docs/adr/): architecture decision records
- [`docs/runbooks/`](docs/runbooks/): installation, deployment, rollback, backup, recovery and release procedures
- [`docs/release/`](docs/release/): draft release notes and the short user manual (Albanian)
