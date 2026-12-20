# ADR 0005 — Deployment, backup and recovery

- **Status:** Accepted (2026-11-29, T01). **Amended 2026-11-30:** separate backend and frontend deployment and rollback (backlog v1.3). The physical backup destination and off-site availability are deferred to T34; the server edition and hardware to T33.
- **Amended 2026-12-20 (T33 approval):** database recovery recreates the database and restores into it, with target validation, backup verification, explicit confirmation and ownership preservation (replaces `pg_restore --clean --if-exists`, see "Manual rollback and recovery").
- **T34 implementation (approved 2026-12-20, awaiting manual verification):** the backup, maintenance, alert and restore-test details below marked *(T34)*.
- **Backup policy finalized 2026-12-20 (T34 approval):** see "Backup policy (final)". Repositories may be on the same disk, a separate disk or a NAS (same disk is a documented risk, not a release blocker); a full repository integrity check is part of the quarterly recovery test; orphan-file deletion stays report-only; no WAL archiving or point-in-time recovery.
- **Decisions:** D024, D028, D029, D030, D031

## Context
One on-premise Windows server holds all of the laboratory's data. Deployments are done by a local administrator, without internet, release automation or a second server. Recovery has to be possible and practiced, but **automatic rollback is explicitly excluded**. Procedures must stay simple PowerShell plus Task Scheduler.

## Decision

### Deployment (D030)
The backend and the frontend are deployed **independently**, each with its own script, package store and manual rollback. Neither script deploys the other application.

### Backend deployment
- One fixed backend directory, `<AppRoot>\api\` (IIS site `DentalLab.Api`, app pool `DentalLabApi`). Release packages are kept in `<AppRoot>\packages\api\`, at least the **current and previous** ones.
- A package contains the published API, the EF Core migration bundle, and release notes. The notes state **whether app-only rollback is supported** and which frontend versions are compatible.

```mermaid
flowchart TD
    S1["1. Stop API app pool<br/>wait until stopped (no active writes)"] --> S2["2. pg_dump pre-deploy backup<br/>preliminary check: pg_restore --list"]
    S2 --> S3["3. Run migration bundle explicitly<br/>(application user dentallab)"]
    S3 --> S4["4. Copy backend package into API directory"]
    S4 --> S5["5. Start API app pool"]
    S5 --> S6["6. Verify /health/ready"]
    S6 --> OK(["Done - report success"])
    S1 -. failure .-> X(["STOP - report step, log, backup path, previous package"])
    S2 -. failure .-> X
    S3 -. failure .-> X
    S4 -. failure .-> X
    S5 -. failure .-> X
    S6 -. failure .-> X
```

- `Deploy-DentalLabApi.ps1` runs with `$ErrorActionPreference = 'Stop'` and writes a transcript to `<DataRoot>\logs\`. It **stops at the first failure and reports it**.
  - It **never** rolls back the application, reverses migrations or restores the database automatically.
  - It never runs migrations at application startup. There is no blue-green deployment and no release switching.
- **If `robocopy /MIR` is used in step 4:**
  - The destination must be exactly the configured backend directory.
  - Before running, the script validates that both paths exist, aren't equal, aren't a drive root, and that the destination neither is nor contains any persistent data path (the data root, keys, files, config, logs, backups).
  - Persistent data directories are never mirrored.
  - Exit codes 0–7 mean success and ≥ 8 means failure.
- `pg_restore --list` succeeding on a non-empty dump is only a **preliminary** check. Recoverability is proven by the restore tests in T34.
- **Migration policy:** prefer backward-compatible migrations where practical. They aren't restricted to additive changes. The release notes say when app-only rollback is impossible.

### Frontend deployment
- One fixed frontend directory, `<AppRoot>\web\` (IIS site `DentalLab.Web`, app pool `DentalLabWeb`). Release packages (the built SPA including its `web.config`) are kept in `<AppRoot>\packages\web\`, at least the **current and previous** ones.
- `Deploy-DentalLabWeb.ps1` runs with `$ErrorActionPreference = 'Stop'` and a transcript, and **stops at the first failure and reports it**:
  1. Stop the frontend site.
  2. Copy the package into the frontend directory.
  3. Copy `config.json` from `<DataRoot>\config\frontend\` into the site.
  4. Start the site.
  5. Verify that `/` and `/config.json` return 200 over HTTPS, and that a deep link returns `index.html`.
- **No database backup and no migrations**, because the frontend has no database access. There is no automatic rollback.
- The same `robocopy /MIR` safeguards apply, targeting only the frontend directory. Persistent data (including the master `config.json`) is never inside it.

### API compatibility between independently deployed applications
- **Backend changes** stay backward-compatible with the currently deployed frontend where practical: add fields and endpoints, and don't remove or rename them in the same release.
- **Backward-compatible changes** of either application may be deployed **independently**, at any normal deployment time.
- **Breaking API changes:**
  - When one is unavoidable, the release notes say so.
  - They require a **coordinated deployment of both applications during a maintenance window**: **backend first, then frontend**.
  - Rollback goes in reverse order: frontend, then backend.
- **Release notes** of each application record the compatible version of the other.
- Rollback stays manual.
- There is **no mandatory API versioning** and no compatibility infrastructure. Compatibility is managed by the rules above and the release notes.
- **Frontend-only release:** no backend action is needed. **Backend-only release:** deploy it alone if it's compatible with the deployed frontend.

### Manual rollback and recovery
| Procedure | When | Steps (administrator) |
|---|---|---|
| **Frontend rollback** | The new frontend misbehaves | Stop the frontend site → copy the previous frontend package → copy `config.json` → start → verify. No database action. Check that the previous frontend is compatible with the deployed backend (release notes) |
| **Backend app-only rollback** | The new API misbehaves, and the release notes say app-only rollback is supported | Stop the API app pool → copy the previous backend package into the backend directory → start → verify health. Check frontend compatibility |
| **Database recovery** | A failed or incompatible migration, or data damage | Stop the API app pool → recreate the database and restore the pre-deploy dump (or a backup dump) with `Restore-DentalLabDatabase.ps1` (procedure below) → copy the previous package → start → verify health and spot-check counts. **Data entered after the dump is lost**, so deploy outside working hours |
| **Full disaster recovery** | Server lost | Install prerequisites (T33) → restore the latest restic snapshot into a new folder (`Restore-DentalLabBackup.ps1`: database dump + manifest, files, keys, config including the frontend `config.json`) → copy `files`, `keys` and `config` into the new data root → create the database user and database (`init-database.sql`) and apply the password from the restored secrets file (`Set-DentalLabDatabasePassword.ps1`) → recreate and restore the database (`Restore-DentalLabDatabase.ps1`) → verify database and files together (`Test-DentalLabRestore.ps1`) → deploy the matching backend and frontend packages → set NTFS permissions → bind the certificate on both sites → verify. With the restored keys, sessions usually stay valid; otherwise users log in again (D028) |

**Database recreation and restore (amended 2026-12-20).** `pg_restore --clean --if-exists` is not used: it drops only the objects that are in the dump, so objects created by a later migration survive and a redeployment then fails (shown by the T33 evidence test). Instead, `Restore-DentalLabDatabase.ps1` (run by an administrator, never by another script or task) does, stopping at the first failure:
1. **Validate the target:** local server only (D029); valid names; never a system database; the owner role exists, can log in and is not a superuser; an existing database must already be owned by that role (ownership mismatch stops); no other session is connected (the API app pool must be stopped).
2. **Verify the backup:** SHA-256 and size against the backup manifest (when one exists), `pg_restore --list` readable, migration history present.
3. **Explicit confirmation:** the administrator types the exact database name; anything else stops with nothing changed.
4. **Safety copy** of the current database (`pg_dump` to `<DataRoot>\backups\prerestore\`), unless it doesn't exist or `-SkipSafetyDump` is given deliberately.
5. **Recreate** as the superuser: `DROP DATABASE ... WITH (FORCE)`, `CREATE DATABASE ... OWNER dentallab TEMPLATE template0`, `REVOKE ALL ... FROM PUBLIC`.
6. **Restore as the owner** (`pg_restore --exit-on-error --single-transaction`, without `--no-owner`), so every object keeps the application role as owner; then `ANALYZE`.
7. **Verify:** database owner, every object owned by it, no `NOT VALID` constraint and, with a manifest, the same last migration, row count per table and constraint, index, trigger and function names as the backup.

### Backup (D024)
```mermaid
sequenceDiagram
    participant T as Task Scheduler (svc account)
    participant PG as PostgreSQL
    participant FS as Data root files
    participant R as restic repository
    T->>PG: pg_dump -Fc (application user)
    PG-->>T: dump file (on failure the whole backup fails)
    T->>R: restic backup dump + files + keys + config + predeploy dumps
    FS-->>R: write-once files
    R-->>T: snapshot id (on failure the whole backup fails)
    T->>T: Event Log + status file (success/failure)
```
- **Nightly**, Task Scheduler runs `Backup-DentalLab.ps1` under a dedicated least-privilege local account. That account can read the data root, write the backup target, and use the application user's database credentials (a protected `pgpass.conf`). It is not SYSTEM.
- **Contents:** the database dump, documents, attachments, settings files (logo), the external configuration (API secrets file and the frontend `config.json`), the Data Protection keys and the relevant pre-deployment dumps. The two deployment directories aren't backed up, because they're rebuilt from the retained packages.
- **Encryption:** restic (BSD-2). The repository password is stored offline, and the lab owner holds a copy.
- **Retention:** 7 daily, 4 weekly and 12 monthly snapshots, plus a weekly `restic check`. The targets are proposed and confirmed in T34: **RPO 24 h, RTO 4 h**.
- **Consistency** (database first, files second):
  1. Files are fully written (temp file + atomic rename) **before** the database row that references them is committed.
  2. Persistent files are never overwritten (write-once, server-generated names).
  3. Physical deletion never happens during a backup. Deletion runs only in a maintenance job outside the backup window, after a grace period.
  4. The backup is successful only if **both** the dump and the file snapshot succeed.
  - Therefore every file referenced by the dump is present in the same snapshot. Files created after the dump are harmless extras.
- **Restore testing (T34):** restore into an isolated environment, then verify that row counts match, that every referenced file exists and that file checksums match the stored values.
- **Visibility:** each run writes a Windows Event Log entry and a status file. Administrators see backup failures (for example, as a banner for users with administration permissions).

### Backup implementation (T34)
- **One consistent dump** *(T34)*: a `psql` session opens a `REPEATABLE READ, READ ONLY` transaction, exports its snapshot, runs `pg_dump --snapshot` on it and computes the **manifest inventory** (row count per table; constraint, index, trigger and function names; last migration; ownership and validation state) in the same snapshot. The dump replaces `<DataRoot>\backups\database\dentallab.dump` only after it is complete and readable; `manifest.json` adds its size, SHA-256 and TOC entry count.
- **Then the files** *(T34)*: `restic backup` (tag `dentallab`) of `backups\database`, `files`, `config`, `keys` and `backups\predeploy`, with paths relative to the data root (a snapshot restores into any folder). Temporary `*.tmp` upload/render files are excluded. A file restic cannot read makes the snapshot incomplete (exit code 3) and the **backup fails**. The new snapshot must contain the dump and its manifest.
- **Off-site copy** *(T34)*: an optional secondary repository receives `restic copy` of each new snapshot; a failure there is a warning, not a failed backup. Repository maintenance runs on both.
- **Encryption** *(T34)*: restic's repository encryption (AES-256, keyed by the repository password). The password file sits in `<DataRoot>\ops\` (NTFS: the operations account and Administrators); a copy is kept offline. Without it no backup can be restored.
- **One operation at a time** *(T34)*: backup, repository maintenance, file cleanup (and, by convention, manual restores) take an exclusive lock file `<DataRoot>\ops\operations.lock`. A backup never waits (it fails with `operations_locked`); maintenance waits up to two hours.
- **Retention and integrity** *(T34)*: weekly `restic check --read-data-subset=10%` first (a failing repository is never pruned), then `forget --tag dentallab --keep-daily 7 --keep-weekly 4 --keep-monthly 12 --prune`, then `restic check` again.
- **Unreferenced files** *(T34)*: the daily maintenance lists the stored files **first**, then reads every reference from the database (attachments including logically removed ones, every PDF row's file, the logo of the settings and of every document snapshot). Only a file that is unreferenced, older than the grace period (default 7 days, minimum 1) and **present in the last successful snapshot** can be deleted, plus `*.tmp` files older than the grace period. Unknown names, reparse points and files changed since listing are never deleted. The mode is **Report** (CSV report, warning). **Delete** exists as a setting but is **not approved** (2026-12-20) until its safety against concurrent API file publication is verified (see the decision log).
- **Status and alert** *(T34)*: each task writes `<DataRoot>\status\<backup|repository|maintenance>.json` atomically (outcome, times, error code, warning codes, last success; never messages, paths or secrets) and an Event Log entry (source `DentalLab`: 4100/4101 backup, 4110/4111 repository, 4120/4121/4122 daily). `GET /api/settings/operations-status` (`Settings.Manage`) evaluates them: failed, overdue (no success within 26 h for the backup and the daily maintenance, 8 days for the repository), missing, unreadable, or warnings. The SPA shows an alert to administrators.
- **Accounts** *(T34)*: `Register-DentalLabOperations.ps1` (administrator, run once) creates the local account `svc-dentallab-ops` (no group membership, random password not shown), the event source, the operations folder and the three tasks (`\DentalLab\Backup`, `Repository maintenance`, `Daily maintenance`; not elevated). The account reads `files`, `config`, `keys` and `backups\predeploy`, modifies only where it writes (`backups\database`, `status`, the operations logs, `ops\work`, `ops\restic-cache`; `files` only in Delete mode), and uses the application user through `pgpass.conf`.

### Backup policy (final, 2026-12-20)
- **Database:** a nightly **full** dump with `pg_dump` (custom format), kept as the latest dump in the data root and, through the snapshots, for the whole retention period.
- **Files and dumps:** restic **incremental, deduplicated** snapshots: only new or changed data is written to the repository. Stored files (attachments, PDFs, logos) are write-once, so each is stored once however many snapshots contain it. The dump is compressed by `pg_dump` (custom format), so it deduplicates poorly between nights: each retained snapshot adds roughly one compressed dump. With the retention below that is at most about 23 dumps, small next to the files for one laboratory. Writing an uncompressed dump would deduplicate better but write more on the server every night; not done (the backup sizing check in T34/T35 confirms the growth).
- **Retention:** 7 daily, 4 weekly, 12 monthly snapshots.
- **Weekly:** partial integrity check (`check --read-data-subset=10%`), `forget --prune`, structural check again.
- **Quarterly** (recovery test, runbook): a **full** integrity check (`restic check --read-data`) of every repository, then the restore test.
- **Destination:** the repository may be on the same disk as the data, a separate disk or a NAS; an off-site copy is optional (see "Backup destination").
- **restic binary:** the official release, verified against `SHA256SUMS` **and its signature** before release.
- **Orphan cleanup:** report-only by default; Delete not approved yet.
- **Not used:** WAL archiving, point-in-time recovery, replication or any other backup infrastructure. RPO stays 24 h.

### Backup destination
The repository location (same disk, separate internal or USB disk, NAS share) and the optional off-site repository are **settings**. All three locations are allowed; choosing one, the rotation of an off-site disk and the safekeeping of the repository password are decisions of the laboratory and its administrator.
- **Same disk as the data** is allowed and is **not a release blocker**, but it is the weakest option: a disk failure, file-system damage, theft or ransomware on the server removes the data and every backup together. It only protects against mistakes, failed deployments and deleted or damaged files. The daily status carries the warning `repository_on_data_volume` as a standing reminder. An off-site copy (rotated disk) removes most of this risk.
- **Separate disk** protects against a failure of the data disk, not against loss of the whole server, theft, fire or ransomware that reaches the disk.
- **NAS** (other device) additionally survives the loss of the server; it should not be writable by other users.

### Scheduled maintenance (D031)
| Task | Frequency |
|---|---|
| Backup (above) | Nightly |
| `restic check` + `forget --prune` (retention) | Weekly (T34 default: Sunday 04:00) |
| Log cleanup (operations logs, 180 days; the API's own logs rotate in Serilog) | Daily (T34 default: 06:30) |
| Deferred file deletion (after grace period, outside backup window; Report mode by default) | Daily |
| Disk space check (10 GB and 10 % by default) | Daily |
| Certificate expiry check (warn 30 days ahead) | Daily |

The nightly backup defaults to 01:30 *(T34)*.

Every task writes to the Event Log (source `DentalLab`). There is no external scheduler or monitoring stack. A UPS with graceful shutdown is recommended.

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| Automatic rollback / release switching / blue-green | Explicitly excluded; more failure modes than benefit for one lab |
| A single combined deployment of frontend and backend | Superseded on 2026-11-30: each application deploys and rolls back independently |
| Deployment orchestration across both applications | Not justified; two simple scripts plus release-note compatibility rules suffice |
| Migrations at app startup | Uncontrolled schema changes; excluded |
| Additive-only migrations | Too restrictive; backward compatibility is preferred, not mandated |
| VSS snapshots for consistency | Unneeded given write-once files and dump-then-files ordering |
| `pg_restore --clean --if-exists` into the existing database | Leaves objects created after the dump (T33 evidence); replaced on 2026-12-20 by recreation and restore |
| Restoring with `--no-owner` or as the superuser | Objects would belong to the wrong role; ownership must be preserved |
| Deleting unreferenced files immediately or on a backup day without a snapshot check | A file could be removed before any backup holds a copy |
| File copy without encryption | Backups contain patient references, secrets and keys |
| An external job scheduler or monitoring | Not justified; Task Scheduler + Event Log are enough |
| WAL archiving / point-in-time recovery / replication | Rejected 2026-12-20: more infrastructure and operating effort than an RPO of 24 h needs for one laboratory |
| Full (non-incremental) file copies every night | More disk writes and storage; restic's deduplicated snapshots restore the same state |
| A full `restic check --read-data` every week | Reads the whole repository weekly; a 10 % sample weekly plus a full check quarterly is enough |

## Consequences
- Deployments cause a short planned downtime, and recovery from a bad migration loses data entered after the deployment. Both are acceptable and documented.
- Frontend-only releases are lighter, with no backup and no migration. Version compatibility between the two applications must be tracked in the release notes.
- Administrators must follow written runbooks, and must practice them on a test machine (T33, T34).
- File storage code (T18, T19) must follow the write-once and ordering rules.

## Related tasks
T02 (backend package layout), T03 (migration bundle, roles), T05 (frontend build package), T18 and T19 (write-once storage), T33 (two deployment scripts, runbooks), T34 (backup, restore test, maintenance tasks), T35 (reproducible release).
