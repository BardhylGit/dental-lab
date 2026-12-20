# DentalLab 1.0.0 — Release notes (DRAFT, not released)

Status: **draft for the release candidate**. Not a final release; the project is not production-ready until the
gates of `docs/runbooks/t35-release-acceptance-checklist.md` are passed. The per-package notes
(`<package>.release-notes.md`, from `deploy/windows/release-notes-template.md`) are completed from this text.

## Packages

| Field | DentalLab.Api 1.0.0 | DentalLab.Web 1.0.0 |
|---|---|---|
| Package | `DentalLab.Api-1.0.0.zip` | `DentalLab.Web-1.0.0.zip` |
| SHA-256 | TO COMPLETE (from the tag build) | TO COMPLETE |
| Git commit / tag | TO COMPLETE / `v1.0.0` | TO COMPLETE / `v1.0.0` |
| Latest migration | `20261219221030_AddInventoryMovements` (16 migrations) | Not applicable |
| Compatible version of the other application | DentalLab.Web 1.0.0 | DentalLab.Api 1.0.0 |
| Breaking API change | First release (deploy backend first, then frontend) | First release |
| App-only rollback allowed | Not applicable (no previous version) | Not applicable |
| Previous version to roll back to | None | None |

Runtime: Windows Server 2022/2025 Standard, IIS 10, ASP.NET Core .NET 9 Hosting Bundle (latest 9.0.x; .NET 9 is
out of Microsoft support since 2026-11-10 — accepted risk), PostgreSQL 17, restic 0.20.0. No internet needed at
runtime.

## Contents (MVP, T02–T34)

- Users with exactly one role, configurable permissions checked by the API on every request, last-administrator
  protection, password change on first login; cookie authentication across the two same-site HTTPS sites.
- Laboratory settings (data, ALL/EUR bank accounts, logo, patient-reference printing); append-only audit with
  price/cost values hidden without permission.
- Customers and dentist contacts; product catalog with ALL/EUR standard prices and customer prices; manual price
  override with permission; price snapshots on every line.
- Orders (FDI teeth, statuses Pending → InProgress → Ready → Delivered, cancel and reopen with reason,
  assignments, attachments including scans); `ORD-` numbering.
- Quotations (draft, issue, cancel, one-time conversion to an order); `QUO-` numbering; non-fiscal PDF.
- Invoices: individual, consolidated (same customer and currency), direct; one active invoice per order;
  cancellation with reason; `INV-` numbering; non-fiscal PDF generated after commit, original preserved.
- Payments with allocations across invoices of one customer and currency, partial payments, reversal; derived
  paid state; per-currency balances.
- Materials, suppliers, costs (permission), batches; inventory ledger with derived stock, never negative.
- Dashboard per currency.
- Security headers, CSP, host filtering, no server banners.
- Windows/IIS installation, independent backend/frontend deployments with manual rollback; database recovery by
  recreation and restore.
- Encrypted nightly backups (database first, files second), weekly repository maintenance, daily checks,
  administrators' alert, restore and restore verification.

Out of scope (not in 1.0.0): fiscalization, VAT, discounts, credit notes, prepayments/overpayments/credit, partial
invoicing, FX, due dates, BOM and automatic consumption, other UI languages, automatic rollback.

## Database migrations

Sixteen migrations create the schema from an empty database through the migration bundle (deployment step 3).
They seed only the permission catalog and the empty laboratory settings row.

## Manual steps (first installation)

1. `docs/runbooks/t33-installation.md` (prerequisites, certificate, installation, database user and password,
   first administrator).
2. Backend deployment, then frontend deployment (`docs/runbooks/t33-deployment-and-rollback.md`).
3. Operations registration and first backup (`docs/runbooks/t34-backup-and-restore.md`).
4. Users and roles; laboratory settings; the short manual for staff (`docs/release/manuali-i-shkurter.md`).

## Known limitations and accepted risks

- .NET 9 out of support (upgrade to an LTS release recommended as a separate change).
- Database password restricted to 32–128 characters of `A-Z a-z 0-9 - _ . ~ ! @ # * +` (Windows PowerShell 5.1).
- During the migration bundle run the connection string is visible to local administrators in the process list.
- Backups: RPO 24 h (no point-in-time recovery); a same-disk repository does not survive a disk failure;
  orphan-file deletion is report-only; logically removed attachments are kept.
- PDFs are non-fiscal; accountant confirmation is a release gate.
- E2E browser tests run manually on the deployed sites; automated browser tests (Playwright) and CI are deferred
  until after the MVP release.
- The backend assemblies and the migration bundle are not bit-for-bit reproducible (accepted 2026-12-20): the
  deployed package is the exact zip identified by its SHA-256 and manifest, smoke-tested on the test VM before
  production.
- Dependency upgrades are deferred to separate post-release changes unless needed for security.
