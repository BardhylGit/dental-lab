# DentalLab — Project handover (2026-12-20)

## Status
- **MVP implementation closed (T01–T35); feature freeze.** Only defects found during acceptance testing are fixed,
  each as a separate, verified change. No new features, dependencies or infrastructure.
- **T33, T34, T35: Awaiting Manual Acceptance.** Implementation and automated verification approved.
- **Not released and not production-ready.** No final package or tag exists.
- Last automated run (commit `d2d16ff`, verification packages `1.0.0-t35.1`): backend 1,153/1,153, frontend
  421/421, scripts 112/112, packages 11/11, database/runtime 17/17, backup/restore 29/29, no known vulnerable
  dependency. Details: `docs/runbooks/t35-release-acceptance-checklist.md` section E.

## Production release blockers
| Gate | What | Reference |
|---|---|---|
| G1 | Rotate the credential exposed in the Git history; owner confirms | Decision log (T32/T33) |
| G2 | Real IIS verification on a test VM/server | `docs/runbooks/t33-verification-checklist.md` B |
| G3 | Backup and recovery verification (incl. restic signature, full repository check, restore on a VM, RPO/RTO) | `docs/runbooks/t34-verification-checklist.md` B |
| G4 | End-to-end acceptance on the deployed sites (WAN off, two users, ALL/EUR, permissions) | `t35-release-acceptance-checklist.md` C3 |
| G5–G6 | UAT with the laboratory; accountant confirms the non-fiscal PDFs | `t35-release-acceptance-checklist.md` C4 |
| G7 | Packages from a clean tag, release notes completed, smoke test of the exact final packages | `docs/runbooks/t35-release-procedure.md` steps 8–8a |

## Remaining manual steps (approved sequence)
1. Rotate credentials (G1).
2. Commit the documentation, tag `v1.0.0-rc.1`, build both packages from a fresh clone, run the automated checks
   — `t35-release-procedure.md` sections 2–4.
3. Test VM: install and verify IIS — `docs/runbooks/t33-installation.md`, `t33-deployment-and-rollback.md`,
   `t33-verification-checklist.md`.
4. Test VM: register backups, choose and record the destination, verify the restic signature, restore and measure
   RPO/RTO — `docs/runbooks/t34-backup-and-restore.md`, `t34-verification-checklist.md`.
5. End-to-end acceptance E1–E13, UAT with `docs/release/manuali-i-shkurter.md`, accountant review —
   `t35-release-acceptance-checklist.md` C3–C4. Defects → fix → `rc.2` → repeat affected checks.
6. Tag `v1.0.0`, build, complete the release notes (`docs/release/DentalLab-1.0.0-release-notes.md`), smoke-test
   the exact `1.0.0` zips on the VM; owner signs.
7. Production: installation, backend then frontend deployment, operations registration, first backup, spot checks
   — `t35-release-procedure.md` steps 10–12.

## Operating references
| Topic | Document |
|---|---|
| Installation, certificate, first administrator | `docs/runbooks/t33-installation.md` |
| Deployments, rollback, database recovery | `docs/runbooks/t33-deployment-and-rollback.md` |
| Backups, alert codes, restore, disaster recovery, quarterly test | `docs/runbooks/t34-backup-and-restore.md` |
| Patient-reference minimization | `docs/runbooks/patient-reference-minimization.md` |
| Scripts overview | `deploy/windows/README.md` |
| Decisions and policies | `docs/decisions/T01-business-rules.md`, `docs/adr/0001`–`0005` |

## Deferred after the MVP release (not completed)
GitHub Actions CI; Playwright browser E2E; dependency upgrades (xunit.v3, frontend patch/minor versions) unless
needed for security; the .NET 9 → LTS upgrade (accepted risk until then); orphan-file Delete mode (not approved).

## Accepted limitations
.NET 9 out of support; backend assemblies not bit-for-bit reproducible (the SHA-256-identified zip is the artifact);
RPO 24 h without point-in-time recovery; a same-disk backup repository doesn't survive a disk failure; database
password alphabet restricted (PowerShell 5.1); non-fiscal documents only.
