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

## `demo-rehearsal.sh` — the demo, proven on today's build (spec 05 S2)

Not destructive, but it does **write** into the demo tenant, which is why it is listed here. It creates a
fresh asset and device, asserts the seeded rule is 2–8 °C over 60 s, feeds the `warmup-demo` profile for
310 s, and checks three facts: no alert before t0+120 (the door's silence), an alert that opened on the
**first reading at or after 60 s of violation** (the engine's invariant; the event-time delta is printed,
not used as a band — spec 05 F8), and an email row within 60 s. t0 comes from the first reading's own
timestamp, not from the shell's clock before `dotnet run`. Exit 0 is green; 1 no alert or a mis-timed one
(it did not open on the first eligible reading); 2 usage, a failed login or a wrong alert shape; 3 no
`sent` email row (the SMTP error is printed); 4 the template or seeded rule changed.

A **fresh asset every run is deliberate**: the seeded cooldown is 60 minutes, and a resolved alert inside
it suppresses the next crossing, so the same rule cannot fire twice in an hour. The tenant therefore
accumulates one `Cold room` per rehearsal; the live demo should start from a reset (`erase-tenant.sh`) or
from the run it is about to narrate.


## `launch-funnel.sh` — the launch gate's database signals (P7 spec 06 S6)

Owner's hand, dev rig only. Read-only: four `SELECT`s, no write.

```bash
bash scripts/launch-funnel.sh <demo-tenant-uuid>
```

- Runs `launch-funnel.sql` as the DB **owner** (`nabd`); through RLS the app role would count
  one workspace and the funnel would look confident about it.
- Four result sets: signups per ISO week (real / demo), activation and the 60-minute bar per
  scope, first-alert latency (n, p50, p95, max), and the demo uuid's state (`unset` /
  `found` / **stale** — the reset trap).
- Counts only: it names `identity.tenants` and `alerting.alerts`, selects no email or name,
  and that is asserted in `tests/Nabd.IsolationSuite/LaunchFunnelTests.cs`.
- Intent and paying are not here: they come from the local outreach log
  (`docs/launch/outreach-log.md`).
