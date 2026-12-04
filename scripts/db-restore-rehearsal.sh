#!/usr/bin/env bash
# scripts/db-restore-rehearsal.sh — P6 spec 06 S2: restore a backup into a FRESH
# cluster and prove the four properties (schema, roles/ownership, data, and the
# manifest the backup declared).
#
# Why a fresh container: restoring into the live one keeps the roles and the
# Timescale catalog that a real rebuild has to recreate — it would hide exactly
# the failures this rehearsal exists to find.
#
# usage: bash scripts/db-restore-rehearsal.sh [--dump FILE] [--keep]
#        --dump   default: the newest backups/*.dump
#        --keep   leave the container running (S3 boots the app against it)
# env: from .env (NABD_APP_DB_*, NABD_ADMIN_DB_*) — never committed.
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; source .env; set +a

DUMP=""; KEEP=0
while [ $# -gt 0 ]; do
  case "$1" in
    --dump)    DUMP=${2:?--dump needs a file}; shift 2 ;;
    --dump=*)  DUMP=${1#--dump=}; shift ;;
    --keep)    KEEP=1; shift ;;
    -h|--help) sed -n '2,16p' "$0"; exit 0 ;;
    *) echo "unknown argument: $1" >&2; exit 64 ;;
  esac
done
[ -n "$DUMP" ] || DUMP=$(ls -1t backups/*.dump 2>/dev/null | head -1 || true)
[ -n "$DUMP" ] && [ -f "$DUMP" ] || { echo "FAIL: no dump found — run scripts/db-backup.sh first" >&2; exit 1; }
ROLES="${DUMP%.dump}.roles.sql"
MANIFEST="${DUMP%.dump}.manifest.txt"
LOG="${DUMP%.dump}.restore.log"
[ -f "$ROLES" ]    || { echo "FAIL: missing roles manifest $ROLES" >&2; exit 1; }
[ -f "$MANIFEST" ] || { echo "FAIL: missing manifest $MANIFEST" >&2; exit 1; }

CT=nabd-restore
VOL=nabd-restore-data
IMAGE=timescale/timescaledb:2.17.2-pg16
PORT=5433

say() { printf '\n=== %s ===\n' "$*"; }
mval() { grep -m1 "^$1=" "$MANIFEST" | cut -d= -f2-; }

say "fresh cluster"
docker rm -f "$CT" >/dev/null 2>&1 || true
docker volume rm "$VOL" >/dev/null 2>&1 || true
START=$(date +%s)
docker run -d --name "$CT" --memory 1g -p "127.0.0.1:$PORT:5432" \
  -e POSTGRES_PASSWORD=rehearsal-only -e POSTGRES_USER=postgres -e POSTGRES_DB=postgres \
  -v "$VOL":/var/lib/postgresql/data "$IMAGE" >/dev/null
# The image's entrypoint starts a temporary server, runs init scripts, then restarts
# the real one. `pg_isready` can answer during the temporary phase and the restart
# kills the connection (seen 2026-12-04: "terminating connection due to administrator
# command"). Wait for the SECOND "ready to accept connections" log line.
for i in $(seq 1 90); do
  READY_LINES=$(docker logs "$CT" 2>&1 | grep -c "database system is ready to accept connections" || true)
  if [ "$READY_LINES" -ge 2 ] && docker exec "$CT" pg_isready -U postgres -d postgres >/dev/null 2>&1; then
    break
  fi
  [ "$i" = 90 ] && { echo "FAIL: scratch cluster did not become ready" >&2; docker logs --tail 20 "$CT" >&2; exit 1; }
  sleep 1
done
READY=$(date +%s)
echo "ready in $((READY - START)) s on 127.0.0.1:$PORT"

docker exec "$CT" psql -U postgres -d postgres -q -v ON_ERROR_STOP=1 -c "CREATE DATABASE nabd;"
docker exec "$CT" psql -U postgres -d nabd -q -v ON_ERROR_STOP=1 -c "CREATE EXTENSION IF NOT EXISTS timescaledb;"

say "roles manifest (password-less) before the restore"
docker exec -i "$CT" psql -U postgres -d nabd -q -v ON_ERROR_STOP=1 -f - < "$ROLES"
echo "applied $(grep -c '^CREATE ROLE' "$ROLES") roles"

# Required, not optional: a bare pg_restore into a fresh cluster fails at the first
# chunk FK with `table "readings" is not a hypertable`. The cause is a stale
# Timescale hypertable cache in the restore session; the documented pair fixes it
# because timescaledb_pre_restore() sets a DATABASE-level GUC that every later
# session inherits (verified: pg_db_role_setting = timescaledb.restoring=on).
# This was found by this rehearsal on 2026-12-04 — see the S2 evidence doc.
say "timescaledb_pre_restore() — sets the database-level restoring GUC"
docker exec "$CT" psql -U nabd -d nabd -q -v ON_ERROR_STOP=1 -c "SELECT timescaledb_pre_restore();"
GUC=$(docker exec "$CT" psql -U nabd -d nabd -tAc "show timescaledb.restoring")
echo "timescaledb.restoring=$GUC (expected on)"

say "pg_restore — as the owner the dump was taken by, ownership preserved"
docker cp "$DUMP" "$CT":/tmp/rehearsal.dump >/dev/null
R0=$(date +%s)
if ! docker exec "$CT" pg_restore -U nabd -d nabd --exit-on-error --single-transaction \
       /tmp/rehearsal.dump > "$LOG" 2>&1; then
  echo "FAIL: pg_restore exited nonzero — last 40 lines:" >&2
  tail -40 "$LOG" >&2
  exit 2
fi
R1=$(date +%s)
echo "restore: $((R1 - R0)) s (log $LOG)"

say "timescaledb_post_restore()"
docker exec "$CT" psql -U nabd -d nabd -q -v ON_ERROR_STOP=1 -c "SELECT timescaledb_post_restore();"
GUC=$(docker exec "$CT" psql -U nabd -d nabd -tAc "show timescaledb.restoring")
echo "timescaledb.restoring=$GUC (expected off)"
[ "$GUC" = "off" ] || { echo "FAIL: post_restore left timescaledb.restoring=$GUC" >&2; exit 2; }

say "role secrets from .env (the same ops path as the dev box)"
NABD_PG_CONTAINER="$CT" NABD_PG_DB=nabd bash scripts/db-roles.sh

say "smoke — every line compared against the manifest"
SMOKE=$(mktemp)
docker exec -i "$CT" psql -U nabd -d nabd -q -tA -v ON_ERROR_STOP=1 \
  -v tenant="$(mval history_tenant)" \
  -v asset="$(mval history_asset)" \
  -v hfrom="$(mval history_from)" \
  -v hto="$(mval history_to)" \
  -f - < scripts/restore-smoke.sql > "$SMOKE"

FAIL=0
cmp_key() {
  local k="$1" exp act
  exp=$(mval "$k")
  act=$(grep -m1 "^$k=" "$SMOKE" | cut -d= -f2-)
  if [ "$exp" = "$act" ]; then
    printf 'PASS  %-18s %s\n' "$k" "$act"
  else
    printf 'FAIL  %-18s manifest=%s restored=%s\n' "$k" "$exp" "$act"
    FAIL=1
  fi
}
for k in migrations_count migrations_last readings_count readings_hourly readings_daily \
         watermark hypertables caggs refresh_jobs hourly_policy rls_tables policies \
         tenants users assets devices view_0046 view_0046_source app_can_read_cagg \
         app_can_read_view app_can_read_assets owner_mismatches role_flags history_len_md5; do
  cmp_key "$k"
done

END=$(date +%s)
say "verdict"
echo "cluster ready $((READY - START)) s · restore $((R1 - R0)) s · total $((END - START)) s"
if [ "$FAIL" = "0" ]; then
  echo "RESTORE REHEARSAL PASS"
else
  echo "RESTORE REHEARSAL FAIL"
fi

if [ "$KEEP" = "1" ]; then
  echo "kept: container $CT on 127.0.0.1:$PORT (teardown: docker rm -f $CT && docker volume rm $VOL)"
else
  docker rm -f "$CT" >/dev/null
  docker volume rm "$VOL" >/dev/null 2>&1 || true
  echo "torn down"
fi
[ "$FAIL" = "0" ] || exit 3
