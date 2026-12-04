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

## S3 — the application against the restored database

**Same environment, one end-to-end run.** `bash scripts/db-restore-rehearsal.sh --with-api --keep` created the
fresh container, restored, ran the smoke, then booted two ApiHosts from the **same build**
(`src/Hosts/Nabd.ApiHost/bin/Debug/net10.0/Nabd.ApiHost.dll`, built 04:50Z) side by side:

| host | database | address |
|---|---|---|
| live | `nabd-postgres` (5432) | `http://127.0.0.1:5109` |
| restored | `nabd-restore` (5433) | `http://127.0.0.1:5110` |

The restored host ran with `NABD_DB_HOST=127.0.0.1 NABD_DB_PORT=5433 ASPNETCORE_URLS=http://127.0.0.1:5110
--no-launch-profile`, the same `.env` user/password and `NABD_JWT_SECRET`. The live host was untouched.

**Whole rehearsal, measured:** cluster ready **4 s** · restore **88 s** · total **116 s** (restore + smoke +
doors; the dump is a separate 16 s step in S1). The earlier S2-only run restored in 70 s, so the same archive
took 70–88 s across runs on this laptop — recorded as a range, not a single cherry-picked number.

### Health — 200/200 on both, and the ready body is the stub on both

```
http://127.0.0.1:5110 /health/live=200 /health/ready=200
  ready-body={"status":"degraded","note":"P0 skeleton — readiness checks (db/queue/broker) arrive with the
              compose services (08 §6)","version":"0.1.0-p0","rejected":{}}
http://127.0.0.1:5109 /health/live=200 /health/ready=200   (byte-identical body)
```

`/health/ready` touches no database on this tree (P0 stub), so this line proves the process started and
**nothing** about the restored copy. It is recorded verbatim for exactly that reason; the doors below are
the proof.

### The real doors — identical payloads

`scripts/read-storm.sh` (20 requests, 5 concurrent, fixed range `2026-11-04T00:00Z → 2026-12-04T00:00Z`):

```
status   live [body 16287 B] failures 0 · restored [body 16287 B] failures 0
history  live [body 79153 B] failures 0 · restored [body 79153 B] failures 0
```

And the same two doors fetched once per host with the same minted token, for the exact numbers the spec
names — the status snapshot's asset count and a byte-level history comparison:

```
live     status HTTP 200 assets 122 · history HTTP 200 79153 B
         sha256 c5746799f129810d47c3e77992d7a73a477faf0b4cafb745ac7e7a874b950aa3
restored status HTTP 200 assets 122 · history HTTP 200 79153 B
         sha256 c5746799f129810d47c3e77992d7a73a477faf0b4cafb745ac7e7a874b950aa3
```

`122` is not a mismatch with the manifest's `assets=125`: the status door is **tenant-scoped** to the
token's `tid`, and that tenant owns 122 of the 125 assets across 5 tenants (verified directly:
`select count(*) from assets.assets where tenant_id = …` = 122). Both hosts returned the same count, so the
RLS path and the restored data agree. Two consecutive runs produced the same three numbers (16,287 / 79,153 /
122) and the same sha256.

The history body is called **through the door** as `nabd_app` over TCP, so this is the first proof that the
restored cluster is usable by the product, not just readable by the owner — the `EXECUTE` grant on
`assets.asset_history`, the RLS tenant filter and the 0046 view all resolve on the restored copy.

### The one warning, identical on both hosts

Each host logged exactly one warning, at shutdown, after `Application is shutting down...`:

```
warn: Nabd.ApiHost.Realtime.NabdEventsListener[0]
      nabd_events listener lost the database; retrying in 00:00:01
      Npgsql.NpgsqlOperationInProgressException: The connection is already in state 'Waiting'
```

It is the `LISTEN` connection being closed under the listener during teardown — present on the **live** host
too, so it is a pre-existing shutdown behaviour, not a restore finding. No other warn/fail/crit line appeared
on either host.

## What S3 proves, and what it does not

- Proven: a host built from the current tree boots against the **restored** database, `/health/live` and
  `/health/ready` answer 200, and the two data doors return **byte-identical** payloads to the live host for
  the same fixed range — status 122 assets / 16,287 B, history 79,153 B, sha256 `c5746799…0aa3`.
- Not proven: write doors (ingest, commands) against the restored copy, the EMQX/RabbitMQ legs, and
  `/health/ready` as a DB check. `/health/ready` stays the P0 stub; real readiness is spec 09's subject.
- The end-to-end rehearsal is **116 s** (plus 16 s to dump) for the 3.27 GB database on this laptop over local
  NVMe. It is a dev-rig rehearsal duration, **not** the plan/08 §5 "production RTO ≤ 2 h" claim.

