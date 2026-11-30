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
Directory.Packages.props   central NuGet package versions
src/
  DentalLab.Domain/          domain model; no EF Core, ASP.NET Core or Npgsql
  DentalLab.Application/     use cases and ports; depends on Domain
  DentalLab.Infrastructure/  persistence, Identity, files, PDF; depends on Application and Domain
  DentalLab.Api/             REST API host; depends on Application and Infrastructure
tests/
  DentalLab.Domain.Tests/        unit tests (domain rules)
  DentalLab.Application.Tests/   unit tests (application services)
  DentalLab.Integration.Tests/   API hosted in memory; real PostgreSQL from T03
  DentalLab.Architecture.Tests/  layer direction and frontend independence
```

Every source project uses the same module folders: Identity, Settings, Audit, Customers, Catalog, Orders, Documents, Quotations, Billing, Inventory, Reporting.

## Commands

Run from this `backend/` folder:

```
dotnet restore DentalLab.sln
dotnet build DentalLab.sln
dotnet test DentalLab.sln
dotnet run --project src/DentalLab.Api --launch-profile https
dotnet publish src/DentalLab.Api -c Release -p:PublishProfile=IIS-win-x64
```

- `dotnet run` listens on `https://localhost:7230` and `http://localhost:5230`. Health check: `GET /health` returns `Healthy`.
- The publish output (`src/DentalLab.Api/bin/Release/net9.0/win-x64/publish/`) is framework-dependent `win-x64` with an in-process `web.config` for IIS. The server needs the ASP.NET Core .NET 9 Hosting Bundle.

## Configuration

Standard ASP.NET Core configuration (D028). The committed `appsettings*.json` files never contain secrets.

| Source | Use |
|---|---|
| `appsettings.json` | Defaults for every environment |
| `appsettings.Development.json` | Local development; not published |
| `appsettings.Production.json` | Non-secret production settings |
| `dotnet user-secrets` | Secrets during development, for example `dotnet user-secrets set "Key" "value" --project src/DentalLab.Api` |
| Environment variables | For example `Storage__DataRoot` on the IIS application pool |
| `{DataRoot}/config/appsettings.Secrets.json` | Production secrets file; optional, outside Git and the webroot, NTFS-protected |

**Data root (`Storage:DataRoot`):** the folder for persistent data (secrets file, Data Protection keys, files, logs), kept outside the deployment directory.

- **Development:** it defaults to `backend/.data` (git-ignored), and relative paths are resolved against the API project folder.
- **Outside Development:**
  - It must be set, for example with the `Storage__DataRoot` environment variable.
  - It must be an absolute path that isn't inside the application directory. Otherwise the API refuses to start.
  - No drive letter is assumed.
