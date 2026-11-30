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
dotnet ef migrations add <Name> --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Infrastructure --output-dir Persistence/Migrations

# Apply migrations to the development database
dotnet ef database update --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Infrastructure --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=..."

# Build the migration bundle used by the backend deployment (D030)
dotnet ef migrations bundle --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Infrastructure --configuration Release --target-runtime win-x64 --output artifacts/efbundle.exe --force

# Run the bundle (deployment step 3)
artifacts\efbundle.exe --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=..."
```

- The design-time factory (`DentalLabDbContextFactory`) never reads application configuration or secrets. Every command that touches a database takes the connection explicitly with `--connection`.
- The migrations history table is `migrations."__EFMigrationsHistory"`, kept apart from the module schemas. EF Core creates the `migrations` schema automatically.
- Prefer backward-compatible migrations where practical (D030).

## Application connection string

The API reads `ConnectionStrings:DentalLab` and refuses to start without it. It's never stored in committed files.

- **Development:** `dotnet user-secrets set "ConnectionStrings:DentalLab" "Host=localhost;Database=dentallab;Username=dentallab;Password=..." --project src/DentalLab.Api`
- **Production:** `{DataRoot}/config/appsettings.Secrets.json` (D028), set up in T33.

## Integration tests

PostgreSQL integration tests use **Testcontainers only** (D032). Docker is required to run them; nothing else needs configuring.

- One disposable `postgres:17-alpine` container is shared by the test run and removed afterwards.
- Like production, the tests connect as a non-superuser `dentallab` user with a random password.
- Every test class gets its own database, migrated with the real EF Core migrations and dropped afterwards, so classes are isolated from each other.
- **Your own PostgreSQL is never contacted.** Connection details come only from the container, and the test project has no user-secrets, local settings files or environment lookups (an architecture test enforces this).
- **No substitutes:** EF Core InMemory and SQLite are never used.
- **No silent skips:** if Docker isn't available, the database tests fail with "PostgreSQL integration tests need Docker". Docker Desktop's licence must be confirmed before adopting it (D032).
