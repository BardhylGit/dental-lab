# Release notes: {{APPLICATION}} {{VERSION}}

Complete every field marked TO COMPLETE before the package is released. The deployment runbook
(`docs/runbooks/t33-deployment-and-rollback.md`) relies on them.

| Field | Value |
|---|---|
| Package | `{{PACKAGE}}` |
| SHA-256 | `{{SHA256}}` |
| Git commit | `{{COMMIT}}` |
| Latest migration in the package | {{MIGRATIONS}} |
| Build date (UTC) | TO COMPLETE |
| Compatible version of the other application | TO COMPLETE (for example "DentalLab.Web 1.0.x") |
| Breaking API change | TO COMPLETE: no / yes (yes means a coordinated deployment in a maintenance window: backend first, then frontend) |
| App-only rollback allowed | TO COMPLETE: yes / no (backend: "no" when a migration isn't backward-compatible with the previous version; then rollback needs the manual database recovery) |
| Previous version to roll back to | TO COMPLETE |

## Changes

TO COMPLETE (user-visible changes, fixed problems, new permissions).

## Database migrations

TO COMPLETE for the backend: the new migrations and whether the previous backend version still works with the migrated
schema. "Not applicable" for the frontend.

## Manual steps

TO COMPLETE: configuration changes (secrets file, config.json), new IIS settings, or "none".
