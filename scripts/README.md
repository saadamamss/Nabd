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
