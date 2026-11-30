# ADR 0005 — Deployment, backup and recovery

- **Status:** Accepted (2026-11-29, T01). **Amended 2026-11-30:** separate backend and frontend deployment and rollback (backlog v1.3). The physical backup destination and off-site availability are deferred to T34; the server edition and hardware to T33.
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
| **Database recovery** | A failed or incompatible migration, or data damage | Stop the API app pool → restore the pre-deploy dump with `pg_restore` (`--clean --if-exists`, as the application user) → copy the previous package → start → verify health and spot-check counts. **Data entered after the deployment is lost**, so deploy outside working hours |
| **Full disaster recovery** | Server lost | Install prerequisites (T33) → restore the latest restic snapshot (database dump + files + keys + config, including the frontend `config.json`) → re-create the database user and database (`init-database.sql`) → restore the dump → deploy the matching backend and frontend packages → set NTFS permissions → bind the certificate on both sites → verify. Users may need to log in again (D028) |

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
- **Deferred to T34:** the physical destination (USB disk, NAS share or other) and whether an off-site copy is available. No destination is assumed before then.

### Scheduled maintenance (D031)
| Task | Frequency |
|---|---|
| Backup (above) | Nightly |
| `restic check` + `forget --prune` (retention) | Weekly |
| Log cleanup | Daily |
| Deferred file deletion (after grace period, outside backup window) | Daily |
| Disk space check | Daily |
| Certificate expiry check (warn 30 days ahead) | Daily |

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
| File copy without encryption | Backups contain patient references, secrets and keys |
| An external job scheduler or monitoring | Not justified; Task Scheduler + Event Log are enough |

## Consequences
- Deployments cause a short planned downtime, and recovery from a bad migration loses data entered after the deployment. Both are acceptable and documented.
- Frontend-only releases are lighter, with no backup and no migration. Version compatibility between the two applications must be tracked in the release notes.
- Administrators must follow written runbooks, and must practice them on a test machine (T33, T34).
- File storage code (T18, T19) must follow the write-once and ordering rules.

## Related tasks
T02 (backend package layout), T03 (migration bundle, roles), T05 (frontend build package), T18 and T19 (write-once storage), T33 (two deployment scripts, runbooks), T34 (backup, restore test, maintenance tasks), T35 (reproducible release).
