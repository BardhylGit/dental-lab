# DentalLab

Management system for a single dental laboratory, running on a local Windows/IIS server over the LAN, without internet.

The repository holds two independent applications:

| Folder | Application | Status |
|---|---|---|
| [`backend/`](backend/README.md) | ASP.NET Core 9 REST API (four-project modular monolith) | Solution set up (T02) |
| [`frontend/`](frontend/README.md) | React + TypeScript + Vite SPA | App shell set up (T05) |

Shared documentation:

- [`CLAUDE.md`](CLAUDE.md): project rules and conventions
- [`docs/DentalLab_MVP_Backlog.md`](docs/DentalLab_MVP_Backlog.md): tasks T01–T35 (in Albanian)
- [`docs/decisions/T01-business-rules.md`](docs/decisions/T01-business-rules.md): approved decisions D001–D032
- [`docs/adr/`](docs/adr/): architecture decision records
