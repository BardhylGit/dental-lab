# T35 — Release procedure (reproducible build, release sequence)

For the maintainer and the administrator. Nothing here is automated: each step is run by a person, and every
step stops on error. Release sequence **approved 2026-12-20**. Feature freeze: only defects found in acceptance
are fixed (decision log "T35 approval and feature freeze"). CI and Playwright are deferred until after the MVP
release; dependency upgrades only for security fixes until then. The project is **not production-ready** until the gates G1–G7 of
`t35-release-acceptance-checklist.md` are passed.

## 1. Compatible versions (DentalLab 1.0.0)

| Component | Version |
|---|---|
| DentalLab.Api | 1.0.0 (16 migrations, last `20261219221030_AddInventoryMovements`) |
| DentalLab.Web | 1.0.0 — compatible only with DentalLab.Api 1.0.0 |
| Windows | Windows Server 2022 or 2025 Standard, IIS 10 with URL Rewrite Module 2 and Application Initialization (`t33-installation.md`) |
| .NET | ASP.NET Core .NET 9 Hosting Bundle, latest 9.0.x patch (.NET 9 out of support since 2026-11-10, accepted risk) |
| PostgreSQL | 17.x (EDB installer), Windows service, localhost only |
| restic | 0.20.0 (BSD-2-Clause), signature verified (T34 B15) |
| Build machine | .NET SDK 9.0.3xx (`backend/global.json`, verified 9.0.321); Node.js 26.14.0 (`frontend/.nvmrc`), npm from that Node; Git |

The server never needs the SDK, Node.js, Docker or internet.

## 2. Release candidate

1. **Credential rotation (G1)** done and confirmed by the owner.
2. All changes committed; the working tree is clean (`git status` shows nothing).
3. Automated verification passes on that commit (section 4).
4. Tag the commit: `git tag -a v1.0.0-rc.1 -m "DentalLab 1.0.0 release candidate 1"` (by the maintainer; pushing
   the tag is the maintainer's decision).

## 3. Reproducible build from the tag

On the build machine, in a **new clone** (never the development working folder):

```
git clone <repository> dentallab-release
cd dentallab-release
git checkout v1.0.0-rc.1
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\New-ApiPackage.ps1 -Version 1.0.0-rc.1
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\New-WebPackage.ps1 -Version 1.0.0-rc.1
```

- `New-WebPackage.ps1` runs `npm ci` from the lockfile; `New-ApiPackage.ps1` restores NuGet packages from the
  central versions and the local `dotnet-ef` tool. Both need internet **on the build machine only**.
- Check in each `manifest.json`: `gitDirty` is `false` and `gitCommit` is the tag's commit
  (`git rev-list -n 1 v1.0.0-rc.1`). A `gitDirty: true` package is never released.
- Reproducibility (checked in T35 by building the same commit and version twice and comparing the manifests):
  the **frontend package is identical file for file** (88/88). The **backend package** is identical except
  `DentalLab.Api.dll`, its `.pdb` and `migrations\efbundle.exe` (same size, a few bytes of build identity differ;
  the other 80 files, including the Domain, Application and Infrastructure assemblies, are identical). Between
  different commits or versions, every DentalLab assembly differs because the version and commit are stamped in.
- Therefore the **built zip is the artifact of record**: the package that passed acceptance is the one deployed,
  identified by its SHA-256 (`.sha256`) and `manifest.json`. A package is never rebuilt with the same version
  number (the scripts refuse to overwrite one). Keep the zips, their `.sha256` files and the completed release
  notes together on the offline media.

## 4. Automated verification of the candidate

From the clone, with Docker running (disposable containers only, never the native PostgreSQL):

```
dotnet build backend/DentalLab.sln
dotnet test backend/DentalLab.sln
dotnet list backend/DentalLab.sln package --vulnerable --include-transitive
npm --prefix frontend run lint
npm --prefix frontend run typecheck
npm --prefix frontend test
npm --prefix frontend audit
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-Deployment.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-ReleasePackages.ps1 -ApiPackage artifacts\DentalLab.Api-1.0.0-rc.1.zip -WebPackage artifacts\DentalLab.Web-1.0.0-rc.1.zip
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-DatabaseAndRuntime.ps1 -ApiPackage artifacts\DentalLab.Api-1.0.0-rc.1.zip
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\windows\tests\Test-BackupAndRestore.ps1 -ApiPackage artifacts\DentalLab.Api-1.0.0-rc.1.zip -ResticPath <offline media>\restic.exe
```

Every command must pass, with no known vulnerability. Record the results in the release notes.

## 5. Release notes

Complete `<package>.release-notes.md` next to each zip from `docs/release/DentalLab-1.0.0-release-notes.md`
(first release: no previous version, no rollback target; compatible version of the other application: the same
1.0.0 / rc number).

## 6. Release sequence

| Step | What | Gate |
|---|---|---|
| 1 | Credential rotation confirmed | G1 |
| 2 | Commit, tag `v1.0.0-rc.1`, build both packages from the tag (sections 2–4) | G7 (candidate) |
| 3 | Test VM: installation and IIS checks, T33 checklist B | G2 |
| 4 | Test VM: operations registration, backups, restore with full repository check, RPO/RTO, T34 checklist B | G3 |
| 5 | Test VM: end-to-end acceptance on the deployed sites, WAN disconnected, two users (C3) | G4 |
| 6 | UAT with the laboratory; accountant confirmation of the non-fiscal PDFs (C4) | G5, G6 |
| 7 | Fixes, if any: new commit → `v1.0.0-rc.2` → repeat from step 2 for what the fix touches | — |
| 8 | Tag the accepted commit `v1.0.0`; build `1.0.0` packages from it; compare with the accepted candidate (same file list; only the DentalLab assemblies, the bundle and the manifest differ); rerun the automated package checks (section 4) on the `1.0.0` zips; complete the release notes | G7 |
| 8a | **Smoke test of the exact final packages** (approved 2026-12-20): on the test VM, deploy the `1.0.0` zips whose SHA-256 is recorded in the release notes (backend, then frontend); T33 smoke test 1–21, one quotation → order → invoice → payment flow with a PDF, a backup with status ok. The same zips (same SHA-256) go to production | G7 |
| 9 | Owner signs the release decision | U4 |
| 10 | Production server: installation (`t33-installation.md`), backend deployment, then frontend deployment, first administrator | — |
| 11 | Operations registration (`t34-backup-and-restore.md` section 3), first backup checked | — |
| 12 | Production spot checks: T33 smoke test 1–21 and O1–O3, a backup status ok in the alert, a test login per role; then remove test users if any | — |

## 7. After the release

- Rollback of a later release: `t33-deployment-and-rollback.md`. Recovery: `t34-backup-and-restore.md`.
- Quarterly restore test with a full repository check (`t34-backup-and-restore.md` section 7).
- Recommended separate, approved change: upgrade from .NET 9 to a supported LTS release.
