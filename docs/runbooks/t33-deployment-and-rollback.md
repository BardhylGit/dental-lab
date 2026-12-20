# Runbook: deployment, manual rollback and database recovery (T33)

Backend and frontend are deployed **separately**, each with its own script and package store (D030,
ADR 0005). Each script runs linear steps and **stops at the first error** with a report. There is **no
automatic rollback**, no reverse migration and no automatic restore. Rollback and recovery are the manual
procedures below. Deploy outside working hours: a database recovery loses data entered after the deployment.

Run the scripts in an elevated Windows PowerShell 5.1 from the package's extracted `deploy\` folder:
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\deploy\<script>.ps1 ...`.

## Building the packages (development machine)

```
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\New-ApiPackage.ps1 -Version 1.0.0
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\New-WebPackage.ps1 -Version 1.0.0
```

- Output in `artifacts\` (git-ignored): `<name>.zip`, `<name>.zip.sha256`, `<name>.release-notes.md`. An existing package name is never overwritten: every build gets a new version.
- The backend package: `app\` (dotnet publish, IIS-win-x64), `migrations\efbundle.exe`, `deploy\` (scripts, `init-database.sql`), `manifest.json` (version, git commit, migrations, SHA-256 of every file). The frontend package: `site\` (Vite build with `web.config`, never `config.json`), `deploy\`, `manifest.json`.
- A package built from a working tree with uncommitted changes is marked `"gitDirty": true` and must not be released.
- **Complete the release notes** (compatible version of the other application, breaking change yes/no, **app-only rollback allowed** yes/no, previous version) before the package leaves the development machine.
- Checks without a server: `deploy\windows\tests\Test-ReleasePackages.ps1 -ApiPackage ... -WebPackage ...` (`deploy/windows/README.md`).

## Deploy the backend (`Deploy-DentalLabApi.ps1`)

1. Copy the zip, its `.sha256` and release notes to the server; check the hash (`Get-FileHash`). Extract the zip to a working folder (only to reach `deploy\`; the script extracts again into its own staging folder).
2. Run:
   ```
   .\deploy\Deploy-DentalLabApi.ps1 -PackagePath D:\Releases\DentalLab.Api-1.0.0.zip -AppRoot C:\DentalLab -DataRoot D:\DentalLabData `
       -ApiBaseUrl https://api.dentallab.lan -PostgresBin 'C:\Program Files\PostgreSQL\17\bin'
   ```
3. Steps (each one must succeed before the next starts):
   1. Check: elevated, paths, the package manifest (kind, SHA-256 of every file, nothing extra), required files, the secrets file (connection string parsable and safe to pass to the bundle), `pg_dump`/`pg_restore`, the app pool and site exist.
   2. Stop the `DentalLabApi` app pool and wait until it is stopped **and** no `w3wp.exe` of that pool is left (no more writes).
   3. `pg_dump --format=custom` to `<DataRoot>\backups\predeploy\dentallab-<timestamp>-before-api-<version>.dump`, then `pg_restore --list` (preliminary check only; restore tests are T34).
   4. The package's migration bundle with an explicit `--connection` (the application user). On a first installation the first lines include a "Failed executing DbCommand ... __EFMigrationsHistory" message: that's EF Core probing the history table before creating it, not an error.
   5. `robocopy /MIR` of `app\` into `<AppRoot>\api` (paths validated: source and destination exist, differ, not nested, destination not a drive root and not overlapping `<DataRoot>` or the package store; exit code 8 or above fails).
   6. Start the app pool.
   7. `GET https://<API host>/health/ready` (20 attempts, 3 s apart).
   8. Keep the package in `<AppRoot>\packages\api` and record `current.json` (version, package, previous version and package).
4. Log: `<DataRoot>\logs\deploy\api-<timestamp>.log`. The connection string and passwords are never written to the console or the log.

## Deploy the frontend (`Deploy-DentalLabWeb.ps1`)

```
.\deploy\Deploy-DentalLabWeb.ps1 -PackagePath D:\Releases\DentalLab.Web-1.0.0.zip -AppRoot C:\DentalLab -DataRoot D:\DentalLabData `
    -WebBaseUrl https://dentallab.lan
```

1. Check: the manifest, `site\index.html` and `site\web.config` present, **no** `config.json` in the package; `<DataRoot>\config\frontend\config.json` valid (`apiBaseUrl` an https URL with a host name, a different host of the same site as the frontend).
2. Stop the `DentalLab.Web` site.
3. `robocopy /MIR` of `site\` into `<AppRoot>\web` (validated as above).
4. Copy `config.json` from the data root and set the API origin in `web.config`'s CSP `connect-src 'self' <origin>;` to the origin of `config.json`, so the two always match.
5. Start the site.
6. Check `/` (the app shell and the CSP header with the API origin), `/config.json` (`Cache-Control: no-store`, same API origin) and a deep link (`/orders` by default, `-DeepLinkPath`) through URL Rewrite.
7. Keep the package in `<AppRoot>\packages\web` and record `current.json`.

No database step, no backup, no migration. Log: `<DataRoot>\logs\deploy\web-<timestamp>.log`.

## When a deployment stops

The script prints the failed step, the error, the completed steps, the pre-deployment dump (backend), the previous version and package, the app pool or site state, the staging folder and the log. **Nothing was undone.** Decide manually:

| Failed step | State | What to do |
|---|---|---|
| Backend 1 (check) | Nothing changed | Fix the cause (package, secrets file, tools) and run again |
| Backend 2 (stop) | Pool may be stopping | Find the reason (`Get-WebAppPoolState DentalLabApi`, worker processes); start it again (`Start-WebAppPool DentalLabApi`) or retry |
| Backend 3 (dump) | Pool stopped, database unchanged | Fix the cause (disk space, password, PostgreSQL service); start the pool to resume the old version, or retry |
| Backend 4 (migrations) | Pool stopped; the database may be partly migrated (each migration is its own transaction) | Read the log. If the release notes allow it and nothing was applied, start the pool (old version). Otherwise **database recovery** (below) with the dump from step 3 |
| Backend 5 (copy) | Database migrated; the API folder may be mixed | Run the same deployment again (the bundle is then a no-op), or roll back (app-only if allowed, otherwise database recovery) |
| Backend 6/7 (start, health) | New version installed but not healthy | Read `<DataRoot>\logs` and the Windows event log (IIS AspNetCore Module); fix configuration and start, or roll back |
| Frontend 1–6 | Site stopped or new files in place | Fix and run again, or run the frontend rollback |

Staging folders (`<AppRoot>\packages\<app>\_staging\...`) of failed runs are kept for diagnosis; delete them manually afterwards.

## Manual rollback: frontend

Allowed when the previous frontend is compatible with the deployed backend (its release notes).
Run `Deploy-DentalLabWeb.ps1` with the **previous** package from `<AppRoot>\packages\web` (the name is in `current.json`). It replaces the files, copies `config.json` again, sets the CSP and checks the site. No database action.

## Manual rollback: backend (app only)

Only when the release notes of the version being rolled back say **"App-only rollback allowed: yes"** (the previous backend works with the migrated schema).
Run `Deploy-DentalLabApi.ps1` with the **previous** package from `<AppRoot>\packages\api`. It takes a new dump, runs the previous package's bundle (its migrations are already applied, so nothing changes; the bundle never reverts migrations), copies the previous files and checks `/health/ready`. Then check that the deployed frontend is compatible.

## Manual database recovery (incompatible or failed migration)

Restores the database to the state of a pre-deployment dump. **Data entered after that dump is lost.** Needs the `postgres` superuser password.

1. Stop the API: `Stop-WebAppPool DentalLabApi` (wait until `Get-WebAppPoolState DentalLabApi` is `Stopped`). Optionally stop the frontend site so users see that the system is down.
2. Choose the dump: `<DataRoot>\backups\predeploy\dentallab-<timestamp>-before-api-<version>.dump` of the failed deployment (the deployment report prints it).
3. Recreate the database and restore the dump with the recovery script (ADR 0005, amended 2026-12-20). It validates the target (local server, owner role exists, logs in and isn't a superuser, the existing database belongs to it, no session connected), checks the dump (`pg_restore --list`, migration history; with `-ManifestPath` also SHA-256 and row counts), asks you to **type the database name**, takes a safety copy of the current database to `<DataRoot>\backups\prerestore\`, recreates the database as `postgres` and restores it as `dentallab` in one transaction, then checks ownership and constraints. Passwords: `postgres` is prompted; the `dentallab` password is read from the secrets file.
   ```
   .\deploy\Restore-DentalLabDatabase.ps1 -DumpPath <dump> -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' -DataRoot D:\DentalLabData
   ```
   If it stops, nothing after the failed step ran; before step "Recreate" nothing was changed.
4. Deploy the **previous** backend package with `Deploy-DentalLabApi.ps1` (its bundle finds every migration of that version applied and changes nothing).
5. Check `/health/ready`, sign in, and spot-check recent orders, invoices and payments against the time of the dump. Record what was lost.

Why not `pg_restore --clean --if-exists` (the earlier ADR 0005 wording): it drops and recreates only the objects contained in the dump. Tables or schemas created by the failed migration stay, while the restored migration history no longer lists that migration, so the next deployment would fail. This was reproduced on a disposable PostgreSQL 17 container (`Test-DatabaseAndRuntime.ps1`). The recreate-then-restore procedure was approved on 2026-12-20 and is verified end to end by `Test-BackupAndRestore.ps1` (T34).

## Coordinated deployment (breaking API change)

In a maintenance window: backend first, then frontend. Rollback in reverse order: frontend first, then backend (app-only or with database recovery, as the release notes say). No API versioning infrastructure is used.
