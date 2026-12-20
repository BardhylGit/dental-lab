# T34 — Verification checklist (backup, maintenance, recovery)

Procedure: `t34-backup-and-restore.md`. Decisions: D024, D029–D031, ADR 0005. Record every manual result with date,
machine and operator; never record passwords.

**Status:** implementation and automated verification approved 2026-12-20 (with the seven reported decisions);
**Awaiting Manual Verification**. Backup policy finalized 2026-12-20 (ADR 0005 "Backup policy (final)"). Release
gates across T33–T35: `t35-release-acceptance-checklist.md`.

## A. Automated verification (2026-12-20, isolated temporary environments)

No change was made to IIS, native PostgreSQL, Task Scheduler, local accounts, the event log, the firewall or
credentials. Packages `DentalLab.Api-1.0.0-t34.2` and `DentalLab.Web-1.0.0-t34.1` (built from an uncommitted tree:
`gitDirty`, not releasable).

| # | Check | Command | Result |
|---|---|---|---|
| A1 | Script syntax, ASCII, secret rules, step order, T33 amendments, operations units | `deploy\windows\tests\Test-Deployment.ps1` | **112/112** |
| A2 | Release packages (operations scripts included, deployment scripts identical) | `Test-ReleasePackages.ps1` | **11/11** |
| A3 | T33 database/runtime regression (disposable container, port 55433) | `Test-DatabaseAndRuntime.ps1` | **17/17** |
| A4 | Backup and recovery end to end (containers on 55436/55437, restic 0.20.0) | `Test-BackupAndRestore.ps1` | **29/29** |
| A5 | Backend build and tests | `dotnet build` / `dotnet test` | 0 warnings; **1,153/1,153** |
| A6 | Frontend lint, typecheck, tests, build, dist check | `npm run lint/typecheck/test/build/verify:dist` | pass; **421/421**; main chunk 1,192.82 kB |

A4 covers: database-first/files-second backup with dump and manifest in the snapshot; `*.tmp` excluded; off-site
copy; failures (lock held, wrong database password, missing repository, unreadable file) with their codes, the last
success kept, the alert endpoint; RPO evidence; orphan Report and Delete modes and the lock; restore refusals;
`restic restore --verify`; database recreation on a second server with refusals (corrupted dump, wrong confirmation,
owner mismatch); counts, schema, ownership, constraints and every file checksum; database guards after restore; the
API on the restored data with original PDF/attachment/logo bytes and the session kept; repository maintenance; no
secret in outputs. Measured on a developer workstation with a small data set (not representative of RTO):
backup 5.4 s, file restore 2.4 s, database restore 1.3 s, verification 0.2 s, API start 1.1 s.

## B. Manual checks on the server or a test VM (all Not run)

| # | Check | Expected | Result |
|---|---|---|---|
| B1 | `Register-DentalLabOperations.ps1 -PreflightOnly` on the server | All checks pass, nothing changed | Not run |
| B2 | Registration (elevated) | Account in no group; `ops` ACL Administrators/SYSTEM/account only; tasks in `\DentalLab\` run as the account, not elevated, "whether logged on or not" | Not run |
| B3 | Account hardening | Deny interactive and RDP logon; batch logon allowed | Not run |
| B4 | Manual backup run from Task Scheduler | `status\backup.json` state ok; event 4100; snapshot listed | Not run |
| B5 | Scheduled runs over 3 nights and one Sunday | Backup, daily and repository maintenance succeed on time | Not run |
| B6 | Failure visibility: disconnect the repository disk | Next backup fails `repository_unavailable`; event 4101; alert shown to an administrator in the browser, not to other users | Not run |
| B7 | Real destinations | Chosen location recorded (same disk, separate disk or NAS; same disk shows `repository_on_data_volume` and its risk is accepted in writing); off-site copy, if used, rotated and readable | Not run |
| B8 | Repository password custody | Two offline copies stored; a restore with the copy succeeds | Not run |
| B9 | Restore on an isolated Windows VM (quarterly test) | Snapshot restore, database recreation, `Test-DentalLabRestore.ps1` all pass; API started on restored data; documents open | Not run |
| B10 | RPO/RTO with real data size and hardware | RPO ≤ 24 h (last success time); RTO ≤ 4 h measured end to end | Not run |
| B11 | Disk-space and certificate warnings | Warnings appear in status and alert when thresholds are crossed (test thresholds on the VM) | Not run |
| B12 | Orphan report on real data | CSV contains no client file names; no referenced file listed | Not run |
| B13 | Backup sizing | First snapshot size and weekly growth recorded; destination capacity ≥ 3× | Not run |
| B14 | Password rotation of `dentallab` | After `Set-DentalLabDatabasePassword.ps1` + re-registration, the next backup succeeds | Not run |
| B15 | restic release signature (before release) | `gpg --verify SHA256SUMS.asc SHA256SUMS`: good signature from the restic release key (fingerprint checked against the restic documentation); the executable's SHA-256 is listed | Not run |
| B16 | Full repository integrity check (quarterly, part of B9) | `restic check --read-data` on every repository: no errors | Not run |
| B17 | Orphan Delete mode safety (only if Delete is ever proposed) | Verified that a file published by the API while the cleanup runs is never deleted (upload and PDF generation during cleanup, on the server); then approval | Not run — Delete **not approved** |

## C. Release blockers carried over
- Credential rotation (historical exposure) — open until the user confirms.
- T33 manual verification (`t33-verification-checklist.md`, section B).
- Section B of this checklist (backup and recovery verification on the server and a VM).
- Backup destination chosen and recorded (any of the three locations is allowed).
- restic release signature verified (B15).
