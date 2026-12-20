# T34 — Backup, maintenance and recovery

For the administrator of the DentalLab server. Decisions: D024 (backup), D028 (keys), D029 (database user), D031
(scheduled maintenance), ADR 0005 (amended 2026-12-20). All scripts are in the API package's `deploy\` folder and run
in Windows PowerShell 5.1. They never print passwords.

Example paths: `C:\DentalLab` (`<AppRoot>`), `D:\DentalLabData` (`<DataRoot>`), PostgreSQL client tools in
`C:\Program Files\PostgreSQL\17\bin`.

## 1. What is backed up, and how

| Part | Where | In the backup |
|---|---|---|
| Database | PostgreSQL `dentallab` | `backups\database\dentallab.dump` + `manifest.json`, taken first |
| Attachments, PDFs, logos | `<DataRoot>\files` | Yes (temporary `*.tmp` files excluded) |
| Secrets file, frontend `config.json` | `<DataRoot>\config` | Yes |
| Data Protection keys | `<DataRoot>\keys` | Yes |
| Pre-deployment dumps | `<DataRoot>\backups\predeploy` | Yes |
| Logs, status files, `ops` (restic password, pgpass) | `<DataRoot>\logs`, `\status`, `\ops` | No |
| Application folders | `<AppRoot>\api`, `\web` | No (rebuilt from the kept packages) |

Every night (`\DentalLab\Backup`, 01:30 by default):
1. The **database first**: one `psql` session opens a read-only snapshot, `pg_dump` dumps it, and the manifest (row
   count of every table, constraint, index, trigger and function names, last migration) is computed in the same
   snapshot. The dump is checked with `pg_restore --list` before it replaces the previous one.
2. **Then the files**: `restic backup` of the parts above into the **encrypted** repository. If restic can't read a
   file, the backup **fails** (an incomplete snapshot never counts as a backup).
3. The new snapshot must contain the dump and its manifest.
4. Optional: the snapshot is copied to a second (off-site) repository. A failure there is a warning.

Because files are written before the database row that refers to them is committed, and are never overwritten or
deleted during a backup, every file the dump refers to is in the same snapshot.

## 2. Choose the backup destination (decision of the laboratory)

The scripts take the locations as settings. Before production, decide and record the choice (decision log,
"Backup and recovery (T34)"). All three locations are allowed (policy of 2026-12-20):

| Primary repository | Protects against | Does not protect against |
|---|---|---|
| Same disk as the data (another folder, e.g. `D:\DentalLabBackup`; never inside `<DataRoot>`) | Mistakes, deleted or damaged files, failed deployments | Disk failure, file-system damage, theft, fire, ransomware on the server: data and backups are lost together |
| Separate internal or USB disk | The above plus failure of the data disk | Loss of the whole server, theft, fire, ransomware reaching the disk |
| NAS share (`\\nas\dentallab-backup`) | The above plus loss of the server | Loss of the building; a NAS writable by other users |

- **Same disk** is allowed and not a release blocker. The daily status then always carries the warning
  `repository_on_data_volume` (shown in the administrators' alert as a reminder of the risk). An off-site copy
  removes most of the risk.
- **Off-site copy (strongly recommended):** a second repository on a disk that is rotated and taken off site, or on
  another building's NAS. Configure it as `-SecondaryRepository`; when the rotated disk is absent, the backup still
  succeeds with the warning `secondary_repository_unavailable`.
- **Repository password:** chosen when registering (at least 20 characters; prompted twice, not shown). Write it
  down and keep **two offline copies** (for example, with the lab owner and in a safe). **Without it, no backup can
  be restored.** The same password protects the secondary repository.
- **Size:** the first snapshot holds everything; later ones add only new data (incremental, deduplicated). Stored
  files are written once and stored once. The nightly full `pg_dump` is compressed, so each retained snapshot
  adds about one compressed dump (at most about 23 with the 7/4/12 retention). Plan at least three times the size
  of `<DataRoot>\files` plus 25 times the dump, and watch the free-space warning.

## 3. One-time set-up

1. On an internet-connected workstation (not the server), download `restic_0.20.0_windows_amd64.zip`,
   `SHA256SUMS` and `SHA256SUMS.asc` from the official restic release page (github.com/restic/restic/releases).
   **Before release, verify the signature** with GnuPG (for example Gpg4win on that workstation):
   ```
   gpg --recv-keys CF8F18F2844575973F79D4E191A6868BD3F7A907
   gpg --verify SHA256SUMS.asc SHA256SUMS
   ```
   The result must be "Good signature" from the restic release key. Check the fingerprint against the restic
   documentation ("Verifying releases") rather than trusting this runbook alone. Then check that the zip's SHA-256
   is in `SHA256SUMS`, unpack it and copy `restic.exe`, `SHA256SUMS` and `SHA256SUMS.asc` to the offline media.
   SHA-256 of the 0.20.0 `windows_amd64` executable used in the tests:
   `bba9061c3dce081701ab353ec8cb73a78be73b71a538aad560f2d1067602b7fe` (matched `SHA256SUMS`; the signature was
   **not** verified during development).
2. Preflight (read-only, changes nothing):
   ```
   .\deploy\Register-DentalLabOperations.ps1 -AppRoot C:\DentalLab -DataRoot D:\DentalLabData `
       -ResticSource E:\tools\restic_0.20.0_windows_amd64.exe -ResticSha256 bba9061c... `
       -Repository F:\DentalLabBackup -SecondaryRepository G:\DentalLabOffsite `
       -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' -CertificateThumbprint <thumbprint> -PreflightOnly
   ```
3. Run it again without `-PreflightOnly` (elevated). It:
   - copies the operations scripts and restic to `<AppRoot>\ops`;
   - registers the event source `DentalLab` (Application log);
   - creates the local account `svc-dentallab-ops` with a random password that nobody sees, in **no** group;
   - creates `<DataRoot>\ops` (restic password file, `pgpass.conf` for `dentallab` from the secrets file, settings,
     lock file) readable only by that account and Administrators; prompts for the repository password;
   - grants the account: read on `files`, `config`, `keys` and `backups\predeploy`; modify on `backups\database`,
     `status`, `logs\maintenance|install|deploy`, `ops\work` and `ops\restic-cache` (modify on `files` only with
     `-OrphanCleanupMode Delete`); read on `<AppRoot>\ops`; the API pool keeps read-only access to `status`;
   - initializes the repositories (or checks an existing one with the password);
   - registers three tasks in `\DentalLab\` that run whether or not anyone is signed in, **not elevated**:

     | Task | Default | Script |
     |---|---|---|
     | `Backup` | daily 01:30 | `Backup-DentalLab.ps1` |
     | `Repository maintenance` | Sunday 04:00 | `Invoke-DentalLabRepositoryMaintenance.ps1` |
     | `Daily maintenance` | daily 06:30 | `Invoke-DentalLabDailyMaintenance.ps1` |
4. Grant the account "Log on as a batch job" if a local policy restricts it, and **deny** interactive and
   remote-desktop logon for it (Local Security Policy → User Rights Assignment).
5. For a NAS share: give `svc-dentallab-ops` (or a matching local account on the NAS) modify rights on the share,
   and nobody else write access.
6. Run the backup once by hand and check the result:
   ```
   Start-ScheduledTask -TaskPath '\DentalLab\' -TaskName 'Backup'
   Get-Content D:\DentalLabData\status\backup.json
   Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'DentalLab' } -MaxEvents 5
   ```

Settings live in `<DataRoot>\ops\operations.settings.json` (retention 7/4/12, check subset 10 %, log retention 180
days, free space 10 GB / 10 %, certificate warning 30 days, orphan mode `Report`, grace 7 days). Edit it as
administrator; the next run validates it (`settings_invalid` otherwise).

## 4. Daily checks and the administrators' alert

- Users with `Settings.Manage` see an alert at the top of every page when a task **failed** (with its code),
  is **overdue** (no success for 26 hours — backup, daily maintenance — or 8 days — repository), was **never run**,
  has an **unreadable** status file, or reported **warnings**.
- Details: Event Viewer → Application, source `DentalLab` (4100/4101 backup, 4110/4111 repository, 4120/4121/4122
  daily), and the logs in `<DataRoot>\logs\maintenance`.

| Code | Meaning | What to do |
|---|---|---|
| `operations_locked` | Another operation was running | Usually resolves next night; check for a stuck `powershell.exe` |
| `repository_unavailable` | Disk/share missing, wrong password file | Connect the disk / check the share and the password file |
| `database_dump_failed` | PostgreSQL down or `pgpass.conf` wrong | Check the service; after a password change re-run the `pgpass` step of `Register-DentalLabOperations.ps1` |
| `file_backup_incomplete` / `file_backup_failed` | restic couldn't read a file / failed | Read the log; check antivirus locks and disk errors |
| `snapshot_verification_failed` | The snapshot lacks the dump | Run the backup again; check the repository |
| `repository_check_failed` / `prune_failed` | Repository damage or I/O error | Nothing was pruned. Run `restic check` by hand; consider a new repository |
| `disk_space_low` | Below 10 GB or 10 % | Free space or enlarge the disk |
| `certificate_expiring` / `certificate_expired` / `certificate_missing` | TLS certificate | Renew (`t33-installation.md` section 4.7) |
| `orphan_files_found` / `unknown_files_found` | Files no row refers to / names the server never creates | See section 5 |
| `repository_on_data_volume` | Repository on the data drive (allowed, documented risk) | Expected with a same-disk repository; reduce the risk with an off-site copy or move to another disk |
| `secondary_*` | Off-site copy failed or absent | Connect the off-site disk |
| `event_log_unavailable` | The event source isn't registered | Re-run the registration |

## 5. Unreferenced files

The daily maintenance compares `files\attachments|documents|settings` with the database. It lists the files
**first**, then reads the references, so a file published just before is seen as referenced.

- **Never deleted:** files the database refers to (attachments, including logically removed ones; every PDF; the
  current logo and every logo in a document snapshot), names the server never creates (`unknown_files_found`),
  links/reparse points, and files changed since they were listed.
- **Deletable** in `Delete` mode only: unreferenced files older than the grace period (7 days) **that are in the
  last successful snapshot**, and temporary `*.tmp` files older than the grace period. Deletion never runs during
  a backup (operations lock).
- Mode is **Report**: a CSV in `logs\maintenance\orphans-<time>.csv` (folder, name, size, state; no content, no
  client file names) and the warning `orphan_files_found`. After a restore, extra unreferenced files are normal
  (files saved after the dump).
- **Delete mode is not approved** (2026-12-20) and must not be enabled until its safety against concurrent API file
  publication (an upload or PDF published while the cleanup runs) has been verified and approved. Technically it
  would be enabled by running `Register-DentalLabOperations.ps1` again with `-OrphanCleanupMode Delete`. Until
  then, unreferenced files stay on disk; review the CSV occasionally.

## 6. Restore

**Restic snapshot → new folder** (never over the live data):
```
.\ops\Restore-DentalLabBackup.ps1 -ResticPath C:\DentalLab\ops\tools\restic.exe -Repository F:\DentalLabBackup -ListSnapshots
.\ops\Restore-DentalLabBackup.ps1 -ResticPath C:\DentalLab\ops\tools\restic.exe -Repository F:\DentalLabBackup `
    -Target D:\Restore\2026-12-20 -DataRoot D:\DentalLabData -PostgresBin 'C:\Program Files\PostgreSQL\17\bin'
```
The password is prompted (or `-PasswordFile`). The target must be new or empty and must not overlap the data root.
It runs `restic restore --verify`, checks the dump against its manifest and prints a summary with the restore time.

**Database recreation and restore** (ADR 0005, amended): stop the API (`Stop-WebAppPool DentalLabApi`), then
```
.\ops\Restore-DentalLabDatabase.ps1 -DumpPath D:\Restore\2026-12-20\backups\database\dentallab.dump `
    -ManifestPath D:\Restore\2026-12-20\backups\database\manifest.json `
    -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' -DataRoot D:\DentalLabData
```
It validates the target, verifies the dump, asks you to type the database name, takes a safety copy to
`<DataRoot>\backups\prerestore\`, recreates the database owned by `dentallab`, restores as `dentallab` in one
transaction and checks owner, constraints, counts and schema against the manifest.

**Verify database and files together:**
```
.\ops\Test-DentalLabRestore.ps1 -FilesRoot D:\Restore\2026-12-20\files `
    -ManifestPath D:\Restore\2026-12-20\backups\database\manifest.json -PostgresBin 'C:\Program Files\PostgreSQL\17\bin' -DataRoot D:\DentalLabData
```
Every referenced attachment, PDF and logo must exist with the SHA-256 and size stored in the database. The original
PDFs are restored byte for byte; they are never regenerated.

### Disaster recovery (server lost)
1. Install the new server (`t33-installation.md` sections 2–5) with the **same** host names, certificate and
   `<DataRoot>` path; do not deploy yet.
2. Restore the latest snapshot into a temporary folder (above), then copy its `files`, `keys` and `config` into the
   new `<DataRoot>` (as administrator; `Install-DentalLab.ps1` re-applies the ACLs when run again).
3. `init-database.sql`, then `Set-DentalLabDatabasePassword.ps1 -DataRoot D:\DentalLabData` (the password comes
   from the restored secrets file).
4. `Restore-DentalLabDatabase.ps1` with the restored dump and manifest; `Test-DentalLabRestore.ps1` against the new
   `<DataRoot>\files`.
5. Deploy the backend package of the version in the manifest's last migration (or later), then the frontend.
6. `Register-DentalLabOperations.ps1` again; run a backup.
7. Sign in and spot-check. With the restored keys, existing sessions usually stay valid; otherwise users sign in again.

## 7. Restore test (quarterly) and RPO/RTO

- **RPO (approved target 24 h):** at most the time since the last successful backup (`lastSuccessStartedAtUtc` in
  `status\backup.json`); the alert reports a backup overdue after 26 hours.
- **RTO (approved target 4 h):** measured by the restore test: snapshot restore + database restore + verification +
  API start, plus deployment time on a new server.
- Every quarter:
  1. **Full repository integrity check** of every repository (primary and off-site), on the server as
     administrator, outside the backup window (it reads the whole repository and can take long on a NAS or USB
     disk; the weekly task only reads a 10 % sample):
     ```
     C:\DentalLab\ops\tools\restic.exe -r F:\DentalLabBackup --password-file D:\DentalLabData\ops\restic-password.txt check --read-data
     ```
     It must end with "no errors were found". Do not run it while the backup task runs (it takes a repository
     lock; a backup started meanwhile would fail and be reported).
  2. On a separate test machine or VM: restore the latest snapshot, recreate and restore the database, run
     `Test-DentalLabRestore.ps1`, start the API on the restored data, open a few documents.
  3. Record the check result, the times, the snapshot date and the result in
     `docs/runbooks/t34-verification-checklist.md` (section B).
- WAL archiving and point-in-time recovery are not used (policy of 2026-12-20): a restore returns to the last
  nightly backup.

## 8. Changing the database password later

After rotating the `dentallab` password (`Set-DentalLabDatabasePassword.ps1` applies the value in the secrets file),
update `<DataRoot>\ops\pgpass.conf` by running `Register-DentalLabOperations.ps1` again (it rewrites `pgpass.conf`
from the secrets file and keeps everything else), otherwise the next backup fails with `database_dump_failed`.
