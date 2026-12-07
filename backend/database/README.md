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

## Local development setup

1. Initialize the database and set the `dentallab` password (above). Use a password of its own, never the superuser's.
2. Copy `src/DentalLab.Api/appsettings.Local.example.json` to `src/DentalLab.Api/appsettings.Local.json` and replace `YOUR_PASSWORD`. The copy is git-ignored and never published. Never put the connection string in `appsettings.json` or another committed file.
3. Apply the migrations with `scripts/update-db.ps1`, or the `dotnet ef database update` command below. Both use the Development environment and the configured connection string.
4. Optionally, check in pgAdmin (connecting as `dentallab`) that the module schemas, the tables and `migrations."__EFMigrationsHistory"` exist.

**Verification record (2026-12-06):** the project owner verified this workflow manually on the Windows development machine with the native PostgreSQL:
- the `dentallab` user has its own password;
- the `dentallab` database is reachable as `dentallab`;
- the migrations were applied;
- pgAdmin, connected as `dentallab`, shows the schemas, the tables and the migration history.

This doesn't cover the IIS smoke test or the offline LAN check, which remain pending under T33.

## Migrations

`dotnet-ef` is a local tool pinned in `backend/.config/dotnet-tools.json`. Run from `backend/`:

```
dotnet tool restore

# Add a migration after changing the model (no database needed)
dotnet ef migrations add <Name> --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --output-dir Persistence/Migrations

# Check that the migrations match the model (no database needed)
dotnet ef migrations has-pending-model-changes --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext

# List migrations without a database (--no-connect); without it, the applied/pending status is read from the configured database
dotnet ef migrations list --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --no-connect

# Generate an idempotent SQL script (no database needed)
dotnet ef migrations script --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --idempotent --output ../.tmp/migrations.sql

# Apply migrations to the development database (connection string from appsettings.Local.json or user-secrets).
# Development is the default; append "-- --environment Development" if ASPNETCORE_ENVIRONMENT is set to something else.
dotnet ef database update --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext

# ... or with an explicit connection, which overrides any configured one
dotnet ef database update --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=..."

# Build the migration bundle used by the backend deployment (D030; no database or connection string needed)
dotnet ef migrations bundle --project src/DentalLab.Infrastructure --startup-project src/DentalLab.Api --context DentalLabDbContext --configuration Release --target-runtime win-x64 --output artifacts/efbundle.exe --force

# Run the bundle (deployment step 3), always with an explicit connection
artifacts\efbundle.exe --connection "Host=localhost;Database=dentallab;Username=dentallab;Password=..."
```

`scripts/update-db.ps1` runs `dotnet tool restore` and the `database update` command above in the Development environment, using the configured connection string. It stops at the first failure and holds no credentials.

**Migrations so far:** `20261130194739_InitialModuleSchemas` (T03), `20261203023500_AddIdentityUsers` (T06), `20261206205851_AddRolesAndPermissions` (T07).

- `AddRolesAndPermissions` creates `identity.permissions` (the seeded catalog), `identity.roles` and `identity.role_permissions`, and adds `FullName` and the required `RoleId` to `identity.users`.
- On a database that already has users (after T06, only the bootstrap administrator), it creates the `Administrator` role with every permission, assigns it to those users, and sets `FullName` to the user name.
- It's verified by the Testcontainers tests, including the upgrade from `AddIdentityUsers` and its `Down`. Apply it to your development database yourself with `scripts/update-db.ps1` (back the database up first).

**Which commands accept `--connection`** (verified with dotnet-ef 9.0.23):

| Command | `--connection` |
|---|---|
| `dotnet ef database update` | Yes |
| `dotnet ef migrations list` | Yes (or `--no-connect` to skip the database) |
| `efbundle.exe` (the migration bundle) | Yes |
| `dotnet ef migrations add`, `remove`, `script`, `bundle`, `has-pending-model-changes`; `dbcontext info`, `optimize`; `database drop` | No |

`migrations add`, `script`, `bundle` and `has-pending-model-changes` don't need a database. `migrations remove`, `database drop` and `dbcontext info` use the configured connection string; set it through configuration rather than `--connection`.

**Design-time factory.** `DentalLabDbContextFactory` lives in `DentalLab.Api` (`Configuration/`), so the startup project is always `src/DentalLab.Api`. The older `--startup-project src/DentalLab.Infrastructure` no longer works, and Infrastructure no longer references `Microsoft.EntityFrameworkCore.Design`.

- It finds `src/DentalLab.Api` from the current directory or the build output, so it works from `backend/` or from a project folder.
- Building the context never opens a connection, never migrates and never prints the connection string.
- **Missing connection string:** model-only commands still work. Any attempt to open a connection fails with an error that names `ConnectionStrings:DentalLab` and where to set it. A guard stops the attempt before Npgsql opens anything, so Npgsql can't fall back to defaults (localhost, or `PG*` environment variables) and reach some other database.
- **Environment for design-time commands:** `dotnet ef` and the bundle don't use `launchSettings.json`. The factory takes the environment from, in order: `-- --environment <Name>` after the other arguments, then `ASPNETCORE_ENVIRONMENT`, then `DOTNET_ENVIRONMENT`, otherwise **Development**. If your shell sets `ASPNETCORE_ENVIRONMENT` to something else, the local file and user-secrets are ignored; pass `-- --environment Development` or use `--connection`.
- `dotnet ef` may also try to build the API host and print a warning if that fails (for example, a missing data root outside Development). The warning is harmless, because the factory is used.

### Configuration precedence for `ConnectionStrings:DentalLab`

Later sources override earlier ones. Sources that don't exist are skipped.

| Scenario | Precedence |
|---|---|
| **Development runtime** (the API, `ASPNETCORE_ENVIRONMENT=Development`) | `appsettings.json` < `appsettings.Development.json` < user-secrets < `appsettings.Local.json` < environment variables < command line < `{DataRoot}/config/appsettings.Secrets.json` |
| **Development design-time** (`dotnet ef`, environment Development by default) | `appsettings.json` < `appsettings.Development.json` < user-secrets < `appsettings.Local.json` < environment variables < arguments after `--` < `--connection` (where supported) |
| **Production runtime** (IIS) | `appsettings.json` < `appsettings.Production.json` < environment variables < command line < `{DataRoot}/config/appsettings.Secrets.json`. The local file and user-secrets are never read |
| **Production migration bundle** (`efbundle.exe`, deployment step 3) | `--connection`, always passed by the deployment (D030). The bundle runs the same factory, but the API project folder isn't on the server, so no `appsettings*.json` or local file is found. Only environment variables, arguments after `--` and (if the environment is Development) the running account's user-secrets could supply a value, and `--connection` overrides them all |

**The secrets file is the deliberate difference.** At runtime, `{DataRoot}/config/appsettings.Secrets.json` is added **last** in every environment, so it overrides even environment variables and `appsettings.Local.json` (D028, unchanged). The design-time factory and the bundle **never read it**. If a development data root (default `backend/.data`) held a secrets file with a connection string, the API would use that value while `dotnet ef` used the local file or user-secrets. In development, keep the connection string in one place: `appsettings.Local.json` or user-secrets. In production the difference doesn't matter, because the bundle always gets `--connection`.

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
