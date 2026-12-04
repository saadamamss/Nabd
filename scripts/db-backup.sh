#!/usr/bin/env bash
# scripts/db-backup.sh — P6 spec 06 S1: one full logical backup, a PASSWORD-LESS
# roles manifest, and the manifest a restore must reproduce.
#
# Why the roles manifest: pg_dump does not carry cluster roles. Restoring into a
# fresh cluster fails at the first GRANT unless the roles exist first. Passwords
# are NOT stored here (owner's ruling 2026-12-04): the manifest creates the
# roles, and scripts/db-roles.sh sets their secrets from .env afterwards.
#
# usage: bash scripts/db-backup.sh [--allow-writes]
# env (from .env, never committed): POSTGRES_USER, POSTGRES_DB
#      NABD_PG_CONTAINER  default nabd-postgres
#      NABD_PG_DB         default POSTGRES_DB
#      NABD_BACKUP_DIR    default backups
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; source .env; set +a

ALLOW_WRITES=0
[ "${1:-}" = "--allow-writes" ] && ALLOW_WRITES=1

CONTAINER=${NABD_PG_CONTAINER:-nabd-postgres}
DB=${NABD_PG_DB:-${POSTGRES_DB:-nabd}}
OWNER=${POSTGRES_USER:-nabd}
OUT=${NABD_BACKUP_DIR:-backups}
TS=$(date -u +%Y%m%dT%H%M%SZ)
BASE="$OUT/nabd-$TS"
MANIFEST="$BASE.manifest.txt"
FAIL=0

say() { printf '\n=== %s ===\n' "$*"; }
PSQL() { docker exec "$CONTAINER" psql -U "$OWNER" -d "$DB" -tA -v ON_ERROR_STOP=1 -c "$1"; }
KV()   { printf '%s=%s\n' "$1" "$(PSQL "$2")" >> "$MANIFEST"; }

[ "$(docker inspect -f '{{.State.Running}}' "$CONTAINER" 2>/dev/null || true)" = "true" ] \
  || { echo "FAIL: container $CONTAINER is not running (docstart?)" >&2; exit 1; }

WRITERS=$(pgrep -fc 'Nabd[.]ProcessingHost$' || true)
if [ "$WRITERS" != "0" ] && [ "$ALLOW_WRITES" != "1" ]; then
  echo "FAIL: $WRITERS ProcessingHost writer(s) alive — stop the fleet (a quiet dump is the nightly shape), or pass --allow-writes" >&2
  exit 2
fi

mkdir -p "$OUT"
chmod 700 "$OUT"

say "preflight"
df -h "$OUT" | sed -n '1,2p'
PG_DUMP_VERSION=$(docker exec "$CONTAINER" pg_dump --version | sed 's/^pg_dump (PostgreSQL) //')
SERVER_VERSION=$(PSQL "show server_version")
echo "pg_dump=${PG_DUMP_VERSION} server=${SERVER_VERSION} writers=${WRITERS}"

: > "$MANIFEST"
{
  echo "# nabd backup manifest — generated $(date -u +%FT%TZ) by scripts/db-backup.sh"
  echo "# env: dev rig (never staging)"
  echo "container=$CONTAINER"
  echo "database=$DB"
  echo "owner=$OWNER"
  echo "pg_dump=$PG_DUMP_VERSION"
  echo "server_version=$SERVER_VERSION"
  echo "writers_running=$WRITERS"
  echo "loadavg=$(cut -d' ' -f1-3 /proc/loadavg)"
  echo "dump_file=$(basename "$BASE.dump")"
} >> "$MANIFEST"
KV db_size            "select pg_size_pretty(pg_database_size(current_database()))"
KV timescaledb        "select extversion from pg_extension where extname='timescaledb'"
KV migrations_count   "select count(*) from platform.migrations_applied"
KV migrations_last    "select max(name) from platform.migrations_applied"
KV readings_count     "select count(*) from telemetry.readings"
KV readings_hourly    "select count(*) from telemetry.readings_hourly"
KV readings_daily     "select count(*) from telemetry.readings_daily"
KV watermark          "select to_timestamp(_timescaledb_functions.cagg_watermark(mat_hypertable_id)::double precision / 1e6) from _timescaledb_catalog.continuous_agg where user_view_name='readings_hourly'"
KV hypertables        "select count(*) from timescaledb_information.hypertables"
KV caggs              "select count(*) from timescaledb_information.continuous_aggregates"
KV refresh_jobs       "select count(*) from timescaledb_information.jobs where proc_name='policy_refresh_continuous_aggregate'"
KV hourly_policy      "select schedule_interval from timescaledb_information.jobs j where j.proc_name='policy_refresh_continuous_aggregate' and j.hypertable_name in (select materialization_hypertable_name from timescaledb_information.continuous_aggregates where view_name='readings_hourly')"
KV rls_tables         "select count(*) from pg_class c join pg_namespace n on n.oid=c.relnamespace where c.relrowsecurity and n.nspname not in ('pg_catalog','information_schema')"
KV policies           "select count(*) from pg_policies where schemaname not in ('pg_catalog','information_schema')"
KV tenants            "select count(*) from identity.tenants"
KV users              "select count(*) from identity.users"
KV assets             "select count(*) from assets.assets"
KV devices            "select count(*) from assets.devices"
KV view_0046          "select count(*) from pg_views where schemaname='telemetry' and viewname='readings_hourly_materialized'"
KV view_0046_source   "select string_agg(distinct n.nspname||'.'||c.relname, ',') from pg_depend d join pg_rewrite r on r.oid=d.objid join pg_class c on c.oid=d.refobjid join pg_namespace n on n.oid=c.relnamespace where r.ev_class='telemetry.readings_hourly_materialized'::regclass and d.refclassid='pg_class'::regclass and c.relkind in ('r','p')"
KV app_can_read_cagg  "select case when has_table_privilege('nabd_app','telemetry.readings_hourly','SELECT') then 't' else 'f' end"
KV app_can_read_view  "select case when has_table_privilege('nabd_app','telemetry.readings_hourly_materialized','SELECT') then 't' else 'f' end"
KV app_can_read_assets "select case when has_table_privilege('nabd_app','assets.assets','SELECT') then 't' else 'f' end"
KV owner_mismatches   "select count(*) from pg_class c join pg_namespace n on n.oid=c.relnamespace where n.nspname in ('identity','assets','telemetry','rules','alerting','notifications','feedback','platform') and c.relkind in ('r','p','v','m','S','f') and c.relowner <> (select oid from pg_roles where rolname='nabd')"
KV role_flags         "select string_agg(rolname || ':' || case when rolsuper then 'super' else 'nosuper' end || ',' || case when rolbypassrls then 'bypass' else 'nobypass' end, '; ' order by rolname) from pg_roles where rolname in ('nabd','nabd_admin','nabd_app')"

# the history payload the restore must reproduce — fixed absolute instants, never now()
RIG=spikes/load/p5-rig.env
if [ -f "$RIG" ]; then
  TENANT=$(grep -m1 '^TENANT=' "$RIG" | cut -d= -f2-)
  ASSET=$(grep -m1 '^HISTORY_ASSET=' "$RIG" | cut -d= -f2-)
else
  TENANT=""; ASSET=""
fi
HISTORY_FROM=${NABD_MANIFEST_FROM:-2026-11-04T00:00:00Z}
HISTORY_TO=${NABD_MANIFEST_TO:-2026-12-04T00:00:00Z}
{
  echo "history_tenant=$TENANT"
  echo "history_asset=$ASSET"
  echo "history_channel=temperature"
  echo "history_from=$HISTORY_FROM"
  echo "history_to=$HISTORY_TO"
} >> "$MANIFEST"
if [ -n "$TENANT" ] && [ -n "$ASSET" ]; then
  KV history_len_md5 "select length(points::text) || '|' || md5(points::text) from assets.asset_history('$TENANT','$ASSET','temperature','$HISTORY_FROM','$HISTORY_TO')"
else
  echo "history_len_md5=(no seed asset in $RIG)" >> "$MANIFEST"
fi

say "pg_dump -Fc"
START=$(date +%s)
docker exec "$CONTAINER" pg_dump -U "$OWNER" -d "$DB" -Fc > "$BASE.dump" 2> "$BASE.dump.stderr" || {
  echo "FAIL: pg_dump exited nonzero; stderr:" >&2; cat "$BASE.dump.stderr" >&2; exit 1; }
END=$(date +%s)
DUMP_SECONDS=$((END - START))
DUMP_BYTES=$(stat -c %s "$BASE.dump")
DUMP_SHA=$(sha256sum "$BASE.dump" | awk '{print $1}')
WARN_LINES=$(grep -c . "$BASE.dump.stderr" || true)
{
  echo "dump_seconds=$DUMP_SECONDS"
  echo "dump_bytes=$DUMP_BYTES"
  echo "dump_sha256=$DUMP_SHA"
  echo "dump_warnings=$WARN_LINES"
} >> "$MANIFEST"
echo "dump: $BASE.dump  ${DUMP_BYTES} B  ${DUMP_SECONDS} s  sha256 ${DUMP_SHA}  warnings ${WARN_LINES}"
if [ "$WARN_LINES" -gt 0 ]; then
  echo "-- pg_dump stderr (verbatim) --"
  cat "$BASE.dump.stderr"
fi

say "roles manifest (password-less — secrets come from scripts/db-roles.sh)"
{
  echo "-- generated by scripts/db-backup.sh at $(date -u +%FT%TZ)"
  echo "-- PASSWORD-LESS on purpose (NFR-08, owner ruling 2026-12-04)."
  echo "-- Apply before a restore, then set secrets:"
  echo "--   NABD_PG_CONTAINER=<target> bash scripts/db-roles.sh   (reads .env)"
  docker exec "$CONTAINER" psql -U "$OWNER" -d "$DB" -tA -v ON_ERROR_STOP=1 -c "
    SELECT format('CREATE ROLE %I %s %s %s %s %s;',
                  rolname,
                  CASE WHEN rolsuper      THEN 'SUPERUSER'      ELSE 'NOSUPERUSER'      END,
                  CASE WHEN rolcreaterole THEN 'CREATEROLE'     ELSE 'NOCREATEROLE'     END,
                  CASE WHEN rolcreatedb   THEN 'CREATEDB'       ELSE 'NOCREATEDB'       END,
                  CASE WHEN rolbypassrls  THEN 'BYPASSRLS'      ELSE 'NOBYPASSRLS'      END,
                  CASE WHEN rolcanlogin   THEN 'LOGIN'          ELSE 'NOLOGIN'          END)
      FROM pg_roles
     WHERE rolname NOT LIKE 'pg\_%' AND rolname <> 'postgres'
     ORDER BY rolname;"
} > "$BASE.roles.sql"
echo "roles: $(grep -c '^CREATE ROLE' "$BASE.roles.sql") — $(awk '/^CREATE ROLE/{print $3}' "$BASE.roles.sql" | tr '\n' ' ')"

say "pg_restore -l — the objects a restore needs"
LIST="$BASE.archive-list.txt"
pg_restore -l "$BASE.dump" > "$LIST"
for pat in 'asset_history' 'readings_hourly_materialized' 'readings_hourly[^_]' 'migrations_applied'; do
  if grep -qE "$pat" "$LIST"; then echo "present: $pat"; else echo "MISSING: $pat"; FAIL=1; fi
done
echo "archive entries: $(wc -l < "$LIST")"

say "backup set"
ls -l "$BASE".* | sed 's/  */ /g'
echo "manifest: $MANIFEST"
[ "$FAIL" = "0" ] || { echo "S1 FAIL: an expected object is missing from the archive" >&2; exit 3; }
echo "S1 BACKUP SET READY"
