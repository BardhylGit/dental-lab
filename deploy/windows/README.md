# Windows/IIS deployment and operations scripts (T33, T34)

Windows PowerShell 5.1, ASCII only. Nothing here runs at application startup; the backend and frontend
stay independent (each package carries its own copy of the scripts it needs).

| File | Runs on | Purpose |
|---|---|---|
| `DentalLab.Deployment.psm1` | both | Shared helpers: step runner (stop at the first failure, no rollback), path and robocopy validation, package manifests, configuration parsing, CSP rewrite, `pg_dump` check, migration bundle, HTTP checks, app pool stop/start |
| `Install-DentalLab.ps1` | server | Repeatable installation: IIS features, app pools, sites, SNI bindings, folders and NTFS, `config.json`, secrets file, firewall; `-PreflightOnly` reads only |
| `Deploy-DentalLabApi.ps1` | server | Backend deployment (D030): stop pool, `pg_dump`, migration bundle, copy, start, `/health/ready` |
| `Deploy-DentalLabWeb.ps1` | server | Frontend deployment: stop site, copy, `config.json` + CSP, start, checks; no database step |
| `New-DentalLabAdministrator.ps1` | server | First administrator through `DentalLab.Api.exe bootstrap-admin` (Production configuration) |
| `New-ApiPackage.ps1` | dev machine | `artifacts\DentalLab.Api-<version>.zip` (+ `.sha256`, release notes) |
| `New-WebPackage.ps1` | dev machine | `artifacts\DentalLab.Web-<version>.zip` (+ `.sha256`, release notes) |
| `release-notes-template.md` | dev machine | Release notes template (compatibility and rollback fields) |
| `Set-DentalLabDatabasePassword.ps1` | server | Sets the `dentallab` role password from the secrets file as a SCRAM verifier (T33 amendment) |
| `DentalLab.Operations.psm1` | server | T34 helpers: settings, operations lock, status files, event log, snapshot dump + manifest, restic, orphan classification, inventory comparison |
| `Register-DentalLabOperations.ps1` | server | One-time T34 set-up: account `svc-dentallab-ops`, `<DataRoot>\ops`, ACLs, repositories, event source, three scheduled tasks; `-PreflightOnly` reads only |
| `Backup-DentalLab.ps1` | server (task) | Nightly backup: database first, files second, snapshot check, optional off-site copy |
| `Invoke-DentalLabRepositoryMaintenance.ps1` | server (task) | Weekly `check` → `forget --prune` → `check` |
| `Invoke-DentalLabDailyMaintenance.ps1` | server (task) | Log retention, disk space, certificate expiry, unreferenced files (Report/Delete) |
| `Restore-DentalLabBackup.ps1` | server (manual) | Snapshot into a new empty folder, `--verify`, dump checked against its manifest |
| `Restore-DentalLabDatabase.ps1` | server (manual) | Database recreation and restore (ADR 0005): validation, verification, confirmation, safety dump, owner preserved |
| `Test-DentalLabRestore.ps1` | server (manual) | Restored database vs manifest, every referenced file's SHA-256 and size |

Procedures: `docs/runbooks/t33-installation.md`, `docs/runbooks/t33-deployment-and-rollback.md`,
`docs/runbooks/t33-verification-checklist.md`, `docs/runbooks/t34-backup-and-restore.md`,
`docs/runbooks/t34-verification-checklist.md`.

## Automated checks (no IIS, no elevation, nothing changed on the machine)

From the repository root:

```
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-Deployment.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\New-ApiPackage.ps1 -Version 1.0.0-test.1
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\New-WebPackage.ps1 -Version 1.0.0-test.1
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-ReleasePackages.ps1 -ApiPackage artifacts\DentalLab.Api-1.0.0-test.1.zip -WebPackage artifacts\DentalLab.Web-1.0.0-test.1.zip
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-DatabaseAndRuntime.ps1 -ApiPackage artifacts\DentalLab.Api-1.0.0-test.1.zip
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-BackupAndRestore.ps1 -ApiPackage artifacts\DentalLab.Api-1.0.0-test.1.zip -ResticPath <path>\restic_0.20.0_windows_amd64.exe
```

- Temporary files go to `.tmp\` (git-ignored).
- `Test-DatabaseAndRuntime.ps1` needs Docker and the PostgreSQL 17 client tools. It starts a **disposable** `postgres:17-alpine` container on `127.0.0.1:55433` (refuses port 5432), never touches the native PostgreSQL service, and stops the container at the end. It runs the published API under Kestrel on ports 5098/5099 (HTTPS with the .NET development certificate).
- `Test-BackupAndRestore.ps1` needs the same plus `restic.exe`. It starts two disposable containers (`127.0.0.1:55436` source, `55437` target), runs the published API on ports 5110–5113, uses the event source `DentalLabT34Test` only if it already exists (otherwise the warning `event_log_unavailable` is expected), and registers no task, account or event source.

## Rules kept by the scripts

- Stop at the first failing step and report (failed step, completed steps, dump, previous version, log); never undo automatically.
- Migrations only through the package's bundle in the backend deployment; never at startup; never reversed.
- `robocopy /MIR` only into `<AppRoot>\api` or `<AppRoot>\web` after path validation; exit code 8 or higher fails.
- Secrets file and `config.json` master copy under `<DataRoot>\config` are created once and never overwritten; connection strings and passwords are never printed or logged.
- Database passwords are 32–128 characters of `A-Z a-z 0-9 - _ . ~ ! @ # * +` (Windows PowerShell 5.1 can't pass a quoted connection string to the bundle); the installer generates them and the scripts check the rule before anything runs.
- Backup, maintenance and cleanup never overlap (`<DataRoot>\ops\operations.lock`); the database is always dumped before the files are copied; stored files are deleted only by the orphan cleanup under the rules of `t34-backup-and-restore.md` section 5.
- No script calls the manual recovery scripts.
