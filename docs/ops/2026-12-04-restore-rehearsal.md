# P6 spec 06 S2 — the restore rehearsal (2026-12-04, dev rig)

**Environment:** dev rig. Source `nabd-postgres` (`timescale/timescaledb:2.17.2-pg16`), target a **fresh**
container `nabd-restore` on `127.0.0.1:5433` with a new volume — not the live one.
**Scripts:** `scripts/db-restore-rehearsal.sh`, `scripts/restore-smoke.sql`, `scripts/db-roles.sh` (container
override added). **Dump:** `backups/nabd-20261204T103721Z.dump` (100,124,660 B, 46 migrations, 9,705,538
readings). **Restore log:** `backups/nabd-20261204T103721Z.restore.log` — **0 lines**.

## Result: PASS — all 24 manifest keys reproduced

```
cluster ready 4 s · restore 70 s · total 85 s
RESTORE REHEARSAL PASS
```

| key | value |
|---|---|
| migrations_count / last | 46 / `0046__history_materialized_prefix.sql` |
| readings_count | 9,705,538 |
| readings_hourly / readings_daily | 2,165 / 425 |
| watermark | `2026-12-04 03:00:00+00` |
| hypertables / caggs / refresh_jobs | 1 / 2 / 2 |
| hourly policy | `00:30:00` |
| rls_tables / policies | 17 / 17 |
| tenants / users / assets / devices | 5 / 5 / 125 / 125 |
| view_0046 / source | present / `_timescaledb_internal._materialized_hypertable_2` |
| app_can_read cagg / view / assets | f / f / t |
| owner_mismatches | 0 |
| role_flags | `nabd:super,bypass; nabd_admin:nosuper,bypass; nabd_app:nosuper,nobypass` |
| history payload (as `nabd_app`) | `85890\|347cf79d8ce476e31b32692a90afdecb` |

The history payload is called **as `nabd_app`** (`SET ROLE`), so the `EXECUTE` grant is proven, not the
owner's rights. Ownership landed on `nabd` for every relation in the eight schemas, and `nabd_app` is
neither superuser nor `BYPASSRLS` — the RLS wall survives the restore.

## Finding 1 — a bare `pg_restore` fails; the documented pair is mandatory

The first attempt (`pg_restore --exit-on-error`, no pre-restore step) died at the first chunk FK:

```
pg_restore: error: could not execute query: ERROR:  table "readings" is not a hypertable
CONTEXT:  SQL statement "SELECT fk."device_id" FROM ONLY "_timescaledb_internal"."_hyper_1_10_chunk" fk …"
Command was: ALTER TABLE ONLY _timescaledb_internal._hyper_1_10_chunk
    ADD CONSTRAINT "10_19_readings_device_id_fkey" FOREIGN KEY (device_id) REFERENCES assets.devices(id);
```

It is **not** missing data: after the failure the catalog already held `hypertable` id 1 = `telemetry.readings`,
42 chunks and 2 caggs. The restore session's Timescale cache is stale — the catalog rows are inserted by
`COPY`, which does not go through the cache-invalidating path, and the event trigger on the chunk FK still
consults the cache. The dump carries no `timescaledb.restoring` setting (checked in the SQL emitted by
`pg_restore -f -`), so the trigger was active.

The fix is the documented pair, and the mechanism is worth writing down: **`timescaledb_pre_restore()` sets a
database-level GUC**, so every later session inherits it. Measured:

```
pg_db_role_setting → nabd | - | timescaledb.restoring=on
new session       → show timescaledb.restoring = on
```

Sequence now in the script: create DB + extension → roles → `timescaledb_pre_restore()` → `pg_restore
--single-transaction --exit-on-error` → `timescaledb_post_restore()` (verified: GUC back to `off`).

This is the class of failure the rehearsal exists to catch: a dump that looks fine, a restore that "starts
fine", and a history path that would be broken on the rebuilt host.

## Finding 2 — `pg_isready` answers during the image's temporary init server

The second run died with `FATAL: terminating connection due to administrator command` at `CREATE DATABASE`.
The image entrypoint starts a temporary server, runs init scripts, then restarts the real one; `pg_isready`
answers during the temporary phase and the restart kills the connection. The script now waits for the
**second** `database system is ready to accept connections` log line (and `pg_isready`), which is why the
final run reports `ready 4 s` and completes.

## What S2 proves, and what it does not

- Proven: the dump restores into a **fresh cluster** with 0 errors, the roles and ownership are recreated
  (passwords from `.env`, no verifier at rest), the Timescale catalog/jobs/watermark come back, the 0046
  view resolves to the same materialization hypertable, and the app's privileges and the history payload
  are identical to the pre-dump manifest.
- Not proven yet: the application has not been booted against this database. That is S3. The rehearsal
  duration (85 s total for a 3.2 GB DB on local NVMe) is a **laptop** figure, not a production RTO claim.
