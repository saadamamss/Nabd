# scripts/ — the manuals live in the scripts

Each script's header is its manual: why it exists, who runs it, and what it refuses to
do. This file covers only the **destructive** ones, because a wrong flag there is
unrecoverable.

## `erase-tenant.sh` — erase one tenant (spec 04 S3, NFR-13)

Owner's hand, dev rig only. Dry run by default; `execute` deletes.

```bash
bash scripts/erase-tenant.sh <tenant-uuid>            # prints a count per table
bash scripts/erase-tenant.sh <tenant-uuid> execute    # deletes, atomically
```

- Runs `erase-tenant.sql` as the DB **owner** (`nabd`): RLS would hide the rows from the
  app role, so the deletes would "succeed" touching nothing.
- One transaction: any failure, including the end-of-run verification, rolls back —
  a half-erased tenant is impossible.
- It **aborts and names the table** if any base table carries a `tenant_id` column but is
  not in the script's list. A new feature must therefore be added to the list before it
  ships; erasure cannot silently miss a person's rows.
- It does **not** touch backups. There is no backup job yet, so no page may claim
  deletion from backups until that horizon is real (spec 04 D4/D9).
- The SQL is exercised byte for byte by `tests/Nabd.IsolationSuite/TenantErasureTests.cs`.

`purge-demo-tenant.sql` is the older, narrower tool (P5 spec 09b): it is pinned to one
fake tenant id and never touched `telemetry.*`. Keep it for its record; use
`erase-tenant.sh` for real erasure.

## `export-tenant.sh` — export one tenant to CSV (spec 04 S4, NFR-13)

Owner's hand, dev rig only. Reads only; nothing is changed in the database.

```bash
bash scripts/export-tenant.sh <tenant-uuid>            # writes into ./exports/
bash scripts/export-tenant.sh <tenant-uuid> /path/dir  # writes into /path/dir
```

- Writes **eight modules** — tenant + users, assets, devices (+ their current status), rules (+ mute
  windows), readings (**one file per UTC month**), alerts (+ events and notification rows as JSON),
  feedback, notification channels — plus a `manifest.csv` with every file's row count.
- Runs as the DB **owner** (`nabd`): through RLS the app role would see zero rows and every file would
  be an empty header.
- Writes the manifest **last** and deletes its scratch directory on exit, because files are not
  transactional: a run without a manifest did not finish.
- **Aborts and names the table** if any base table carries a `tenant_id` column but is neither exported
  nor excluded with a reason in the manifest. Three are excluded today, on purpose:
  `telemetry.raw_rejects` (input the platform refused), `telemetry.rules_outbox` (internal queue),
  `assets.device_credentials_log` (security log).
- Never writes `password_hash`, `token_hash` or `link_code_hash`: those are ours to protect, not data
  the tenant can use.
- An **unknown tenant is not an error** (an empty export damages nothing) but it is loud: a `WARNING`,
  `tenant-found,0` in the manifest, and headers with zero rows.
- The SQL is exercised byte for byte by `tests/Nabd.IsolationSuite/TenantExportTests.cs`.
- The output holds personal data. Deliver it over a channel you trust and delete your copies once the
  tenant has them. `exports/` is gitignored.

