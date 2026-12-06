# DentalLab database

PostgreSQL 17 with EF Core 9 (Npgsql provider). The API has one DbContext (`DentalLabDbContext`) with one schema per module. Migrations live in `src/DentalLab.Infrastructure/Persistence/Migrations` and run **only** as an explicit step, never at application startup (D030).

## Database and user (D029)

| Object | Notes |
|---|---|
| Database `dentallab` | Owned by the application user |
| User `dentallab` | **Not** a superuser. Used for the application, the explicit migrations and the backups (`pg_dump`) |

The superuser is used only once, to run the initialization below. The application connects with a single connection string, `ConnectionStrings:DentalLab`.

## Initializing a database

Run once per server as a PostgreSQL superuser. On Windows the tools are in `C:\Program Files\PostgreSQL\<version>\bin`.

```
psql -U postgres -d postgres -f init-database.sql
psql -U postgres -d postgres -c "\password dentallab"
```

- `init-database.sql` creates the user and the database it owns, and revokes the default `PUBLIC` access to the database.
- The password is set interactively, so it never appears in files, history or process lists.
- The script changes no existing role or database. It fails if `dentallab` already exists.

## Migrations

`dotnet-ef` is a local tool pinned in `backend/.config/dotnet-tools.json`. Run from `backend/`:

```
dotnet tool restore

# Add a migration after changing the model (no database needed)
dotnet ef migrations add <Name> --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --output-dir Persistence/Migrations

# List migrations (--no-connect: no database needed; without it, the applied/pending status is read from the database)
dotnet ef migrations list --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --no-connect

# Generate an idempotent SQL script (no database needed)
dotnet ef migrations script --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --idempotent --output ../.tmp/migrations.sql

# Apply migrations to the development database (connection string from appsettings.Local.json or user-secrets)
dotnet ef database update --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext

# ... or with an explicit connection, which overrides any configured one
dotnet ef database update --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=..."

# Build the migration bundle used by the backend deployment (D030)
dotnet ef migrations bundle --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --configuration Release --target-runtime win-x64 --output artifacts/efbundle.exe --force

# Run the bundle (deployment step 3), always with an explicit connection
artifacts\efbundle.exe --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=..."
```

**Design-time factory.** `DentalLabDbContextFactory` lives in `DentalLab.Api` (`Configuration/`), so the startup project is always `src/DentalLab.Api`. The older `--startup-project src/DentalLab.Infrastructure` no longer works.

- It reads `ConnectionStrings:DentalLab` with the API's Development precedence: `appsettings.json` < `appsettings.{Environment}.json` < user-secrets (Development) < `appsettings.Local.json` (Development) < environment variables < command line. `--connection` overrides all of them.
- It finds `src/DentalLab.Api` from the current directory or the build output, so it works from `backend/` or from a project folder.
- It doesn't read the production secrets file (`{DataRoot}/config/appsettings.Secrets.json`). Production migrations always pass `--connection` to the bundle.
- Building the context never opens a connection, never migrates and never prints the connection string. Without a connection string, model-only commands (`migrations add`, `migrations list --no-connect`, `migrations script`, `migrations bundle`) still work. A command that needs the database fails with an error that names `ConnectionStrings:DentalLab` and where to set it. There is no fallback to another database.
- **Environment for design-time commands:** `dotnet ef` doesn't use `launchSettings.json`. The factory takes the environment from, in order: `-- --environment <Name>` after the `dotnet ef` arguments, then `ASPNETCORE_ENVIRONMENT`, then `DOTNET_ENVIRONMENT`, otherwise **Development**. So with no variables set, `appsettings.Local.json` and user-secrets are used. If your shell sets `ASPNETCORE_ENVIRONMENT` to anything else, they're ignored; pass `-- --environment Development` or use `--connection`.
- `dotnet ef` may also try to build the API host and print a warning if that fails (for example, a missing data root outside Development). The warning is harmless, because the factory is used.

Other notes:

- The migrations history table is `migrations."__EFMigrationsHistory"`, kept apart from the module schemas. EF Core creates the `migrations` schema automatically.
- Prefer backward-compatible migrations where practical (D030).

## Application connection string

The API reads `ConnectionStrings:DentalLab` and refuses to start without it. It's never stored in committed files.

- **Development**, either of these. The local file wins if both are set:
  - copy `src/DentalLab.Api/appsettings.Local.example.json` to `appsettings.Local.json` (git-ignored, never published) and replace `YOUR_PASSWORD`;
  - `dotnet user-secrets set "ConnectionStrings:DentalLab" "Host=localhost;Database=dentallab;Username=dentallab;Password=..." --project src/DentalLab.Api`
- **Production:** `{DataRoot}/config/appsettings.Secrets.json` (D028), set up in T33.

## Integration tests

PostgreSQL integration tests use **Testcontainers only** (D032). Docker is required to run them; nothing else needs configuring.

- One disposable `postgres:17-alpine` container is shared by the test run and removed afterwards.
- Like production, the tests connect as a non-superuser `dentallab` user with a random password.
- Every test class gets its own database, migrated with the real EF Core migrations and dropped afterwards, so classes are isolated from each other.
- **Your own PostgreSQL is never contacted.** Connection details come only from the container, and the test project has no user-secrets, local settings files or environment lookups (an architecture test enforces this). The API under test runs in the `Testing` environment, so `appsettings.Local.json` is never loaded. The configuration tests that use Development work in temporary folders and remove the user-secrets source.
- **No substitutes:** EF Core InMemory and SQLite are never used.
- **No silent skips:** if Docker isn't available, the database tests fail with "PostgreSQL integration tests need Docker". Docker Desktop's licence must be confirmed before adopting it (D032).
