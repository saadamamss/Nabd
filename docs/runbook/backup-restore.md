# Runbook — backup and restore (dev rig)

**Status:** rehearsal scripts, proven on the dev rig **2026-12-04** (P6 spec 06). This is **not** the
automated weekly job: there is no schedule, no off-VM copy, no encryption, no retention and no staging host
yet. See "What is still missing" at the end before anyone treats this as disaster recovery.

**Authority:** plan/08 §5 (backups & DR), acceptance #6.

## What the two scripts do

| script | what it does | output |
|---|---|---|
| `scripts/db-backup.sh` | `pg_dump -Fc` of `nabd` + a **password-less** roles manifest + a data manifest (46 migrations, counts, cagg watermark, jobs, policies, the 0046 view and its source, role flags, and a fixed-range `asset_history` length+md5) + `pg_restore -l` proof | `backups/nabd-<UTC>.{dump,roles.sql,manifest.txt,archive-list.txt,dump.stderr}` |
| `scripts/db-restore-rehearsal.sh` | restores the newest dump into a **fresh** `nabd-restore` container on `127.0.0.1:5433`, applies roles, `timescaledb_pre_restore()` → `pg_restore` → `timescaledb_post_restore()`, sets role passwords from `.env`, runs `scripts/restore-smoke.sql` against the manifest; `--with-api` also boots an ApiHost on `:5110` and compares the status/history doors with the live `:5109` | `backups/<ts>.restore.log` (expected **0 bytes**), `spikes/load/api-s3-{live,restored}.log`, PASS/FAIL per manifest key |

`backups/` is gitignored: a dump and its manifest are secrets at rest. `.env` supplies the role passwords;
no password verifier is ever written to disk.

## Running it

```bash
# 0) quiet rig: fleet stopped, load < 2, docker up
cut -d' ' -f1-3 /proc/loadavg
docker ps --format '{{.Names}} {{.Status}}' | grep nabd-postgres

# 1) take the backup set (refuses while a ProcessingHost writer is alive)
bash scripts/db-backup.sh

# 2) rehearse the restore end to end, app included
bash scripts/db-restore-rehearsal.sh --with-api --keep

# 3) always tear down, even after a failure
docker rm -f nabd-restore && docker volume rm nabd-restore-data
```

Flags: `--dump FILE` (default: newest `backups/*.dump`), `--keep` (leave the container for inspection),
`--with-api` (boot the comparison host). Exit code 0 = every manifest key matched and both doors matched.

## What a green run looks like (2026-12-04, dev rig)

```
cluster ready 4 s · restore 88 s · total 116 s        (dump itself: 16 s, 100,124,660 B)
PASS  migrations_count 46 · readings_count 9705538 · watermark 2026-12-04 03:00:00+00
PASS  view_0046_source _timescaledb_internal._materialized_hypertable_2
PASS  app_can_read_cagg f · app_can_read_view f · app_can_read_assets t
PASS  owner_mismatches 0 · history_len_md5 85890|347cf79d8ce476e31b32692a90afdecb
status  live 16287 B / restored 16287 B, 122 assets each, 0 failures
history live 79153 B / restored 79153 B, sha256 c5746799…0aa3 on both
```

The dump restores into a **fresh** cluster with ownership on `nabd`, both cagg jobs at 30 min, and the
`nabd_app` privileges unchanged — i.e. RLS is still on and the app still cannot read the cagg or the 0046
view. These are dev-laptop numbers on a 3.27 GB database over local NVMe; they are **not** a production RTO.

## Two traps, measured (do not remove the fixes)

1. **A bare `pg_restore` fails** at the first chunk FK with `table "readings" is not a hypertable`. The
   restore session's Timescale cache is stale after `COPY`ing the extension catalog. Run
   `timescaledb_pre_restore()` first (it sets a **database-level** `timescaledb.restoring=on`, inherited by
   later sessions) and `timescaledb_post_restore()` after. Both are in the script.
2. **`pg_isready` answers during the image's temporary init server**, and the entrypoint's restart then
   kills the connection (`terminating connection due to administrator command`). Wait for the **second**
   `database system is ready to accept connections` log line — the script does.

## What is still missing (acceptance #6 stays open)

- a **schedule** (weekly) and a place to run it that is not this laptop;
- **off-VM storage** and **encryption at rest** for the dump and manifest;
- **retention** (14 daily + 8 weekly);
- **WAL/PITR** (`pgBackRest`/WAL-G) — a dump only recovers to the dump's instant;
- a **failure alert** when the rehearsal fails;
- **staging**: plan/08 §5 wants this rehearsal automated on staging. Until then, every number above is a
  dev-rig rehearsal figure.
