# ADR 0005 — Deployment, backup and recovery

- **Status:** Accepted (2026-11-29, T01). The physical backup destination and off-site availability are deferred to T34; the server edition and hardware to T33.
- **Decisions:** D024, D028, D029, D030, D031

## Context
One on-premise Windows server holds all of the laboratory's data. Deployments are done by a local administrator, without internet, release automation or a second server. Recovery has to be possible and practiced, but **automatic rollback is explicitly excluded**. Procedures must stay simple PowerShell plus Task Scheduler.

## Decision

### Deployment (D030)
- One fixed IIS application directory, `<AppRoot>\app\`. Release packages are kept in `<AppRoot>\packages\`, at least the **current and previous** ones.
- A package contains the published app with its SPA, the EF Core migration bundle, and release notes that state **whether app-only rollback is supported**.

```mermaid
flowchart TD
    S1["1. Stop IIS app pool<br/>wait until stopped (no active writes)"] --> S2["2. pg_dump pre-deploy backup<br/>preliminary check: pg_restore --list"]
    S2 --> S3["3. Run migration bundle explicitly<br/>(dentallab_migrator)"]
    S3 --> S4["4. Copy package into app directory"]
    S4 --> S5["5. Start IIS app pool"]
    S5 --> S6["6. Verify /health/ready"]
    S6 --> OK(["Done - report success"])
    S1 -. failure .-> X(["STOP - report step, log, backup path, previous package"])
    S2 -. failure .-> X
    S3 -. failure .-> X
    S4 -. failure .-> X
    S5 -. failure .-> X
    S6 -. failure .-> X
```

- `Deploy-DentalLab.ps1` runs with `$ErrorActionPreference = 'Stop'` and writes a transcript to `<DataRoot>\logs\`. It **stops at the first failure and reports it**.
  - It **never** rolls back the application, reverses migrations or restores the database automatically.
  - It never runs migrations at application startup. There is no blue-green deployment and no release switching.
- **If `robocopy /MIR` is used in step 4:**
  - The destination must be exactly the configured application directory.
  - Before running, the script validates that both paths exist, aren't equal, aren't a drive root, and that the destination neither is nor contains any persistent data path (the data root, keys, files, config, logs, backups).
  - Persistent data directories are never mirrored.
  - Exit codes 0–7 mean success and ≥ 8 means failure.
- `pg_restore --list` succeeding on a non-empty dump is only a **preliminary** check. Recoverability is proven by the restore tests in T34.
- **Migration policy:** prefer backward-compatible migrations where practical. They aren't restricted to additive changes. The release notes say when app-only rollback is impossible.

### Manual rollback and recovery
| Procedure | When | Steps (administrator) |
|---|---|---|
| **App-only rollback** | The new version misbehaves, and the release notes say app-only rollback is supported | Stop the app pool → copy the previous package into the app directory → start → verify health |
| **Database recovery** | A failed or incompatible migration, or data damage | Stop the app pool → restore the pre-deploy dump with `pg_restore` (`--clean --if-exists`, migrator role) → copy the previous package → start → verify health and spot-check counts. **Data entered after the deployment is lost**, so deploy outside working hours |
| **Full disaster recovery** | Server lost | Install prerequisites (T33) → restore the latest restic snapshot (database dump + files + keys + config) → re-create the DB roles → restore the dump → set NTFS permissions → bind the certificate → verify. Users may need to log in again (D028) |

### Backup (D024)
```mermaid
sequenceDiagram
    participant T as Task Scheduler (svc account)
    participant PG as PostgreSQL
    participant FS as Data root files
    participant R as restic repository
    T->>PG: pg_dump -Fc (dentallab_backup)
    PG-->>T: dump file (on failure the whole backup fails)
    T->>R: restic backup dump + files + keys + config + predeploy dumps
    FS-->>R: write-once files
    R-->>T: snapshot id (on failure the whole backup fails)
    T->>T: Event Log + status file (success/failure)
```
- **Nightly**, Task Scheduler runs `Backup-DentalLab.ps1` under a dedicated least-privilege local account. That account can read the data root, write the backup target, and use the `dentallab_backup` credentials. It is not SYSTEM.
- **Contents:** the database dump, documents, attachments, settings files (logo), the external configuration, the Data Protection keys and the relevant pre-deployment dumps.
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
| Migrations at app startup | Uncontrolled schema changes; excluded |
| Additive-only migrations | Too restrictive; backward compatibility is preferred, not mandated |
| VSS snapshots for consistency | Unneeded given write-once files and dump-then-files ordering |
| File copy without encryption | Backups contain patient references, secrets and keys |
| An external job scheduler or monitoring | Not justified; Task Scheduler + Event Log are enough |

## Consequences
- Deployments cause a short planned downtime, and recovery from a bad migration loses data entered after the deployment. Both are acceptable and documented.
- Administrators must follow written runbooks, and must practice them on a test machine (T33, T34).
- File storage code (T18, T19) must follow the write-once and ordering rules.

## Related tasks
T02 (package layout), T03 (migration bundle, roles), T18 and T19 (write-once storage), T33 (deployment script, runbooks), T34 (backup, restore test, maintenance tasks), T35 (reproducible release).
