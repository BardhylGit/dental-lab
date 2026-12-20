# T35 — Consolidated release acceptance checklist (T33, T34, T35)

One place to see what has been **verified** and what is still **outstanding** before DentalLab 1.0.0 can be released
to production. The detailed steps stay in the task checklists; this list points to them.

Rules: an item is **Passed** only with the date, the operator and the evidence written next to it. Until every
gate in section B is passed, the project is **not production-ready**, and no package is a final release.

Status on 2026-12-20: **T33, T34 and T35 Awaiting Manual Acceptance** (implementation and automated verification
approved). Feature freeze: only defects found here are fixed. **Deferred, not completed:** GitHub Actions CI and
Playwright browser E2E (after the MVP release). Accepted limitation: the backend assemblies are not bit-for-bit
reproducible; the immutable, versioned zip with its SHA-256 and manifest is the release artifact.

## A. Verified (automated, development machine, isolated environments)

Nothing was installed or changed on the machine. Results are from real runs; see section E for the final T35 run.
Earlier approved runs: T33 (55/11/17 on `1.0.0-t33.2`), T34 (112/11/17/29, backend 1,153, frontend 421 on
`1.0.0-t34.2`).

| Area | Evidence | Result |
|---|---|---|
| Backend build | `dotnet build` (warnings are errors) | See E |
| Backend tests (unit, architecture, integration on Testcontainers PostgreSQL 17) | `dotnet test DentalLab.sln` | See E |
| Backend dependencies | `dotnet list package --vulnerable --include-transitive` | See E |
| Frontend | `npm ci` (lockfile), lint, typecheck, `npm test`, build, `verify:dist`, `npm audit` | See E |
| Deployment and operations scripts | `Test-Deployment.ps1` | See E |
| Release packages | `Test-ReleasePackages.ps1` | See E |
| Database, migration bundle, published API in Production (Kestrel) | `Test-DatabaseAndRuntime.ps1` | See E |
| Backup, failure reporting, restore and verification end to end | `Test-BackupAndRestore.ps1` | See E |
| Package reproducibility (same sources → same files) | Manifest comparison of two builds | See E |

**What these do not prove:** IIS behaviour, certificates on real devices, the firewall, reboot, operation without
internet on the LAN, Task Scheduler and the operations account, real backup destinations, recovery on a Windows VM,
the critical user flows in a browser against the deployed sites, and UAT.

## B. Production release gates (all open)

| # | Gate | Where | Status |
|---|---|---|---|
| G1 | **Credential rotation** of the credential exposed in the Git history, confirmed by the owner | Decision log T32/T33 | **Open — blocker** |
| G2 | **Real IIS verification**: T33 checklist section B (installation, hardening, the T06 smoke test 1–21, reboot, LAN devices, no internet, deployments, rollbacks, database recovery) | `t33-verification-checklist.md` | **Open — blocker** |
| G3 | **Backup and recovery verification**: T34 checklist section B (registration, scheduled runs, failure alert, destination, restore on a Windows VM with a full `restic check --read-data`, RPO/RTO, restic signature) | `t34-verification-checklist.md` | **Open — blocker** |
| G4 | **Deployed end-to-end acceptance**: section C3 below on both deployed IIS sites | This document | **Open — blocker** |
| G5 | **UAT** with the laboratory, signed | Section C4 | Open |
| G6 | **Accountant confirmation** that the non-fiscal documents are acceptable (D008) | Section C4 | Open |
| G7 | Release packages built from a clean **tag**, release notes completed, **smoke test of the exact final packages** (same SHA-256) on the test VM | `t35-release-procedure.md` (steps 8, 8a) | Open |
| G8 | .NET 9 out of support since 2026-11-10 — accepted risk, recorded | Decision log (D019) | Accepted (not a gate) |

## C. Outstanding manual checks

### C1. T33 — installation and IIS (details: `t33-verification-checklist.md` section B)

| Group | Items | Status |
|---|---|---|
| Installation | I1–I4 (preflight, from zero, repeatability, edition/hardware recorded) | Not run |
| Hardening | H1–H13 (app pools, bindings, TLS, headers, verbs, Production, NTFS, firewall incl. conflicting rules, host filtering, database password, PostgreSQL exposure, secrets) | Not run |
| Two-site smoke test (from T06) | 1–21 | Not run |
| Operation | O1–O4 (reboot, LAN devices, without internet, uploads through IIS) | Not run |
| Deployments | D1–D7 (independent deployments, failing step, both rollbacks, database recovery, CSP) | Not run |

### C2. T34 — backup and recovery (details: `t34-verification-checklist.md` section B)

| Items | Status |
|---|---|
| B1–B3 registration, account, hardening | Not run |
| B4–B6 manual and scheduled runs, failure visible in the alert | Not run |
| B7–B8 destination recorded (same disk / separate disk / NAS; same-disk risk accepted in writing), password custody | Not run |
| B9–B10, B16 restore on an isolated Windows VM, full repository check, RPO ≤ 24 h, RTO ≤ 4 h | Not run |
| B11–B14 warnings, orphan report, sizing, password rotation | Not run |
| B15 restic release signature verified | Not run |
| B17 orphan Delete mode — **not approved**; only if ever proposed | Not applicable |

### C3. T35 — end-to-end acceptance on the deployed sites (G4)

On the test VM or the server after C1 passed, with both sites deployed from the release candidate packages, the
**WAN disconnected and the LAN up**, from at least two client devices. Use test data only (no real patients).
Record the result of each line.

| # | Flow | Expected | Status / evidence |
|---|---|---|---|
| E1 | Administrator creates two roles (e.g. reception, technician) with different permissions and a user for each; users change their initial password | Menus show only permitted areas; a forbidden page or action is refused; prices hidden without `Prices.View` | Not run |
| E2 | Customer with a dentist; products with ALL and EUR prices and one customer price | Customer price used; a missing price is reported, never 0 | Not run |
| E3 | Quotation in ALL: draft → issue → PDF → convert to order | `QUO-` number, PDF opens, order has the same prices; second conversion refused | Not run |
| E4 | Order in EUR directly: create (double-click the save button) → In progress → Ready → Delivered; attachment upload and download | One order only; `ORD-` number; statuses follow the rules | Not run |
| E5 | Individual invoice for a delivered order; consolidated invoice for two orders of the same customer and currency; direct invoice | `INV-` numbers, PDFs open and say non-fiscal; an order can't be on two active invoices | Not run |
| E6 | Payment: partial, then the rest; one payment across two invoices; reversal | Statuses Unpaid → Partially paid → Paid; reversal restores; overpayment refused; ALL and EUR balances separate | Not run |
| E7 | Invoice cancellation with an active payment refused; after reversal, cancellation with reason; the order becomes invoiceable again | As described; audit entries present | Not run |
| E8 | **Two users at the same time**: both edit the same order; both try to invoice the same order; both record a payment on the same invoice | One wins, the other gets a clear conflict message; no duplicate invoice, no over-allocation | Not run |
| E9 | Inventory: stock in, stock out for an order, adjustment; stock out above balance | Balance correct; negative stock refused | Not run |
| E10 | Dashboard, audit page, settings (logo, bank accounts) | Figures per currency; audit hides prices without permission | Not run |
| E11 | Without internet for the whole session (WAN unplugged) | Every flow above works; browser DevTools show only the two DentalLab host names | Not run |
| E12 | Backend deployment of the next package during the test (D1) and frontend rollback (D4) | Users sign in again at most; data intact | Not run |
| E13 | Backup taken after the test, restored on the VM (C2 B9) | The test documents, PDFs and attachments are restored byte for byte | Not run |

### C4. UAT and approvals

| # | Item | Status |
|---|---|---|
| U1 | UAT by laboratory staff with `docs/release/manuali-i-shkurter.md` on the test VM; findings recorded; no open financial or security finding | Not run |
| U2 | Accountant confirms the non-fiscal quotation and invoice PDFs (content, "Dokument jofiskal" label, bank details) | Not run |
| U3 | Laboratory data, users and roles prepared for production on a fresh database (the migrations seed only the permission catalog and the settings row; no demo or test data exists in the packages; UAT data stays on the VM) | Not run |
| U4 | Owner signs the release decision after G1–G7 | Not run |

## D. Release sequence

See `t35-release-procedure.md`. In short: rotate credentials → commit and tag the release candidate → build both
packages from the tag → C1 on the VM → C2 on the VM → C3 → UAT and the accountant → production installation (T33
runbook) → backend deployment, then frontend → operations registration and a first backup → C1/C2 spot checks on
production → owner sign-off.

## E. Final automated run for T35 (2026-12-20)

Commit `d2d16ff` (T33/T34, clean for `backend`, `frontend` and `deploy`); packages `DentalLab.Api-1.0.0-t35.1` and
`DentalLab.Web-1.0.0-t35.1` (`gitDirty: false`; **verification builds, not a release**). Docker containers only on
ports 55433/55436/55437, all removed.

| Check | Command | Result |
|---|---|---|
| Backend restore / build | `dotnet restore`, `dotnet build` | OK; 0 warnings, 0 errors |
| Backend tests | `dotnet test --no-build` | **1,153/1,153** (Domain 256, Application 318, Architecture 39, Integration 540) |
| Backend vulnerabilities | `dotnet list package --vulnerable --include-transitive` | none |
| Backend deprecations | `dotnet list package --deprecated` | `xunit` 2.9.3 "Legacy" (test projects only) |
| Frontend install | `npm install` from the unchanged lockfile (see note) | OK, lockfile unchanged, `npm ls` clean |
| Frontend lint / typecheck | `npm run lint`, `npm run typecheck` | pass |
| Frontend tests | `npm test` | **421/421** (30 files) |
| Frontend build / dist | `npm run build`, `npm run verify:dist` | pass; main chunk 1,192.82 kB; 85 files, 82 hashed, nothing external |
| Frontend vulnerabilities | `npm audit` | 0 |
| Frontend outdated | `npm outdated` | 16 newer patch/minor versions (TypeScript 7 major); pinned versions kept |
| Scripts | `Test-Deployment.ps1` | **112/112** |
| Packages | `Test-ReleasePackages.ps1` | **11/11** |
| Database and runtime | `Test-DatabaseAndRuntime.ps1` | **17/17** |
| Backup and recovery | `Test-BackupAndRestore.ps1` | **29/29** (backup 6.7 s, file restore 2.8 s, database restore 2.7 s, verification 1 s, API start 2 s; small data set) |
| Reproducibility | Same commit and version built twice, manifests compared | Web identical (88/88); API 80/83 identical — `DentalLab.Api.dll`, `.pdb`, `efbundle.exe` differ in build identity bytes |

Notes:
- `npm ci` could not run because a local `npm run dev` (Vite) holds native binaries open; it had removed part of
  `node_modules` before failing, which was restored with `npm install` from the unchanged lockfile. The web
  packages were built with `-SkipInstall`. A clean-clone build (`t35-release-procedure.md` section 3) runs `npm ci`.
- A first `npm test` run while the backend integration tests ran in parallel had 10 timeouts (waits of 11–20 s);
  the rerun alone passed 421/421 with no warnings.
