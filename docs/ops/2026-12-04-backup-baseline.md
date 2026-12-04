# P6 spec 06 S1 — the backup set (2026-12-04, dev rig)

**Environment:** dev rig (`nabd-postgres`, `timescale/timescaledb:2.17.2-pg16`). Never staging.
**Script:** `scripts/db-backup.sh` (tracked) · **evidence:** `backups/nabd-20261204T103721Z.*`
(gitignored — a dump and its manifest are secrets at rest).
**Rig state:** 46 migrations (through `0046`), **9,705,538** readings, DB **3,267 MB**, load **0.99**,
**0** ProcessingHost writers, `pg_dump`/server **16.6**, TimescaleDB **2.17.2**.

## The dump

```
pg_dump -Fc → backups/nabd-20261204T103721Z.dump
100,124,660 B (95.5 MiB) · 16 s · sha256 cbc66bf2af9edae1c8cd1fcb58b36354f296111555f403a69fefcd4dca5efee5
archive entries: 709 · stderr: 12 lines (below)
```

The dump is **2.9 % of the 3,267 MB database** — measured, not assumed; the ratio is what a logical dump
of mostly repeating float rows does, not a compression setting.

**Three runs across three minutes are not byte-identical.** 17 s / `9dd57c5e…`, 16 s / `aeb1a873…`,
16 s / `cbc66bf2…`, same byte count each time. The custom archive header carries the dump time, so the
*archive* hash moves; the **manifest content was identical** (diff: only the file name), including the
history payload `85890|347cf79d8ce476e31b32692a90afdecb`. That is the property a restore comparison relies
on: the data manifest is reproducible even though the archive bytes are not.

## The pg_dump warnings — verbatim, not filtered

```
pg_dump: warning: there are circular foreign-key constraints on this table:
pg_dump: detail: hypertable
pg_dump: hint: You might not be able to restore the dump without using --disable-triggers or temporarily dropping the constraints.
pg_dump: hint: Consider using a full dump instead of a --data-only dump to avoid this problem.
pg_dump: warning: there are circular foreign-key constraints on this table:
pg_dump: detail: chunk
… (same three-line block for `chunk` and for `continuous_agg`)
```

These are Timescale's **internal catalog tables**, not application tables. The hint about "a full dump
instead of a --data-only dump" does not apply — this **is** a full dump. Whether the circular FK actually
blocks a restore is exactly what S2 measures; it is recorded here so a later failure cannot be called
unexpected.

## The roles manifest — password-less by the owner's ruling

`backups/nabd-20261204T103721Z.roles.sql`:

```sql
CREATE ROLE nabd SUPERUSER CREATEROLE CREATEDB BYPASSRLS LOGIN;
CREATE ROLE nabd_admin NOSUPERUSER NOCREATEROLE NOCREATEDB BYPASSRLS LOGIN;
CREATE ROLE nabd_app NOSUPERUSER NOCREATEROLE NOCREATEDB NOBYPASSRLS LOGIN;
```

No verifier is stored anywhere (owner's ruling 2026-12-04). The restore applies this file, then
`scripts/db-roles.sh` sets the passwords from `.env` — S2 adds the `NABD_PG_CONTAINER` override so the
same script can target the scratch cluster.

## The manifest a restore must reproduce

| key | value |
|---|---|
| db_size | 3,267 MB |
| timescaledb | 2.17.2 |
| migrations_count / last | **46** / `0046__history_materialized_prefix.sql` |
| readings_count | **9,705,538** |
| readings_hourly / readings_daily | 2,165 / 425 |
| watermark | `2026-12-04 03:00:00+00` |
| hypertables / caggs / refresh_jobs | 1 / 2 / 2 |
| hourly policy | `00:30:00` |
| rls_tables / policies | 17 / 17 |
| tenants / users / assets / devices | 5 / 5 / 125 / 125 |
| view_0046 / source | present / `_timescaledb_internal._materialized_hypertable_2` |
| app_can_read_cagg / view / assets | **f / f / t** |
| owner_mismatches | **0** (every relation in the eight schemas owned by `nabd`) |
| role_flags | `nabd:super,bypass; nabd_admin:nosuper,bypass; nabd_app:nosuper,nobypass` |
| history (fixed `2026-11-04T00:00Z → 2026-12-04T00:00Z`) | `85890\|347cf79d8ce476e31b32692a90afdecb` |

The history range is **absolute**, never `now()`, so the comparison stays valid days later.

## The archive contains the four objects the restore needs

`pg_restore -l` (709 entries) lists `assets.asset_history(...)`, `telemetry.readings_hourly`,
`telemetry.readings_hourly_materialized` and `platform.migrations_applied`.

## What S1 does not prove

Nothing has been restored. `pg_restore -l` proves the objects are *in* the archive, not that they come back
usable. Roles, ownership, cagg jobs, the watermark and the 0046 view are still unproven until S2 runs.
