#!/usr/bin/env bash
# scripts/db-restore-rehearsal.sh — P6 spec 06 S2/S3: restore a backup into a
# FRESH cluster, prove the manifest, then (S3, --with-api) boot the ApiHost
# against it and compare the real doors with the live host.
#
# Why a fresh container: restoring into the live one keeps the roles and the
# Timescale catalog that a real rebuild has to recreate — it would hide exactly
# the failures this rehearsal exists to find.
#
# usage: bash scripts/db-restore-rehearsal.sh [--dump FILE] [--keep] [--with-api]
#        --dump      default: the newest backups/*.dump
#        --keep      leave the container running (teardown is printed)
#        --with-api  after the smoke, boot a host on :5110 against the restored
#                    DB and compare the status/history doors with the live :5109
# env: from .env (NABD_APP_DB_*, NABD_ADMIN_DB_*, NABD_JWT_SECRET) — never committed.
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; source .env; set +a
export PATH="$HOME/.dotnet:$PATH"

DUMP=""; KEEP=0; WITH_API=0
while [ $# -gt 0 ]; do
  case "$1" in
    --dump)     DUMP=${2:?--dump needs a file}; shift 2 ;;
    --dump=*)   DUMP=${1#--dump=}; shift ;;
    --keep)     KEEP=1; shift ;;
    --with-api) WITH_API=1; shift ;;
    -h|--help)  sed -n '2,20p' "$0"; exit 0 ;;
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
API_PORT=5110
LIVE_URL=http://127.0.0.1:5109
REST_URL=http://127.0.0.1:$API_PORT
LIVE_LOG=spikes/load/api-s3-live.log
REST_LOG=spikes/load/api-s3-restored.log
TMP=$(mktemp -d)

say() { printf '\n=== %s ===\n' "$*"; }
mval() { grep -m1 "^$1=" "$MANIFEST" | cut -d= -f2-; }
pid_on_port() { ss -lptnH "sport = :$1" 2>/dev/null | grep -o 'pid=[0-9]*' | head -1 | cut -d= -f2; }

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

# ── S3: the application against the restored database ─────────────────────────
LIVE_STARTED=0
if [ "$WITH_API" = 1 ]; then
  say "ApiHost against the restored DB on :$API_PORT (live host on :5109 for comparison)"
  if ! curl -fsS "$LIVE_URL/health/live" >/dev/null 2>&1; then
    setsid nohup dotnet run --project src/Hosts/Nabd.ApiHost --no-build > "$LIVE_LOG" 2>&1 &
    LIVE_STARTED=1
  fi
  NABD_DB_HOST=127.0.0.1 NABD_DB_PORT="$PORT" ASPNETCORE_URLS="$REST_URL" ASPNETCORE_ENVIRONMENT=Development \
    setsid nohup dotnet run --project src/Hosts/Nabd.ApiHost --no-build --no-launch-profile > "$REST_LOG" 2>&1 &

  for u in "$REST_URL" "$LIVE_URL"; do
    for i in $(seq 1 60); do
      curl -fsS "$u/health/live" >/dev/null 2>&1 && break
      [ "$i" = 60 ] && { echo "FAIL: ApiHost at $u did not start" >&2; tail -20 "$REST_LOG" "$LIVE_LOG" >&2; exit 3; }
      sleep 1
    done
  done
  # /health/ready is the recorded P0 stub: 200 on both proves the process started and
  # nothing about the restored copy. Its body is printed verbatim for the record.
  for u in "$REST_URL" "$LIVE_URL"; do
    printf '%s /health/live=%s /health/ready=%s ready-body=%s\n' "$u" \
      "$(curl -s -o /dev/null -w '%{http_code}' "$u/health/live")" \
      "$(curl -s -o /dev/null -w '%{http_code}' "$u/health/ready")" \
      "$(curl -s "$u/health/ready")"
  done

  FROM=$(mval history_from); TO=$(mval history_to)
  TENANT=$(mval history_tenant); ASSET=$(mval history_asset)
  # Same mint as scripts/read-storm.sh (HS256, sub/tid/roles/scope): needed for the
  # exact asset count and a byte-level history comparison. The storm itself runs
  # through read-storm.sh below, as the spec asks.
  mint() {
    python3 - "$NABD_JWT_SECRET" "$TENANT" <<'PY'
import sys, json, time, hmac, hashlib, base64, uuid
secret_hex, tenant = sys.argv[1:3]
b64 = lambda b: base64.urlsafe_b64encode(b).rstrip(b'=').decode()
head = b64(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
now = int(time.time())
body = b64(json.dumps({"sub": str(uuid.uuid4()), "tid": tenant, "roles": ["tenant_admin"],
                       "scope": "tenant", "iss": "nabd-identity", "aud": "nabd-api",
                       "iat": now, "exp": now + 1800}, separators=(",", ":")).encode())
print(f"{head}.{body}." + b64(hmac.new(bytes.fromhex(secret_hex), f"{head}.{body}".encode(), hashlib.sha256).digest()))
PY
  }
  run_door() { # url out door
    if [ "$3" = "status" ]; then
      NABD_STORM_TENANT=$TENANT API=$1 bash scripts/read-storm.sh --door=status --requests 20 --concurrency 5 > "$2" 2>&1 || true
    else
      NABD_STORM_TENANT=$TENANT NABD_STORM_FROM=$FROM NABD_STORM_TO=$TO API=$1 \
        bash scripts/read-storm.sh "$ASSET" temperature 20 5 --door=history > "$2" 2>&1 || true
    fi
  }
  for door in status history; do
    run_door "$LIVE_URL" "$TMP/live-$door.txt" "$door"
    run_door "$REST_URL" "$TMP/rest-$door.txt" "$door"
    L=$(grep -o 'body [0-9]* B' "$TMP/live-$door.txt" | tail -1)
    R=$(grep -o 'body [0-9]* B' "$TMP/rest-$door.txt" | tail -1)
    LF=$(grep -o 'failures [0-9]*' "$TMP/live-$door.txt" | tail -1 | awk '{print $2}')
    RF=$(grep -o 'failures [0-9]*' "$TMP/rest-$door.txt" | tail -1 | awk '{print $2}')
    printf '%-8s live [%s] failures %s · restored [%s] failures %s\n' "$door" "$L" "$LF" "$R" "$RF"
    if [ "$L" != "$R" ] || [ "$LF" != "0" ] || [ "$RF" != "0" ]; then
      echo "FAIL: $door does not match (lengths must be equal, failures 0)" >&2
      FAIL=1
    fi
  done

  # Once per host: the status asset count the spec names, and a sha256 of the history
  # body (length equality alone would hide reordered rows).
  TOKEN=$(mint)
  count_json() { python3 -c 'import json,sys; print(len(json.load(open(sys.argv[1]))))' "$1" 2>/dev/null || echo "?"; }
  for u in "$LIVE_URL" "$REST_URL"; do
    tag=$([ "$u" = "$LIVE_URL" ] && echo live || echo rest)
    code=$(curl -s -o "$TMP/$tag-status.json" -w '%{http_code}' -H "Authorization: Bearer $TOKEN" "$u/api/v1/assets/status")
    hcode=$(curl -s -o "$TMP/$tag-history.json" -w '%{http_code}' -H "Authorization: Bearer $TOKEN" \
      "$u/api/v1/assets/$ASSET/history?channel=temperature&from=$FROM&to=$TO")
    printf '%s status HTTP %s assets %s · history HTTP %s %s B sha256 %s\n' "$tag" "$code" \
      "$(count_json "$TMP/$tag-status.json")" "$hcode" "$(wc -c < "$TMP/$tag-history.json")" \
      "$(sha256sum "$TMP/$tag-history.json" | cut -d' ' -f1)"
    if [ "$code" != "200" ] || [ "$hcode" != "200" ]; then
      echo "FAIL: $tag door did not answer 200 (status $code, history $hcode)" >&2
      FAIL=1
    fi
  done
  L_ASSETS=$(count_json "$TMP/live-status.json"); R_ASSETS=$(count_json "$TMP/rest-status.json")
  L_SHA=$(sha256sum "$TMP/live-history.json" | cut -d' ' -f1)
  R_SHA=$(sha256sum "$TMP/rest-history.json" | cut -d' ' -f1)
  [ "$L_ASSETS" = "$R_ASSETS" ] || { echo "FAIL: status asset count differs ($L_ASSETS vs $R_ASSETS)" >&2; FAIL=1; }
  [ "$L_SHA" = "$R_SHA" ] || { echo "FAIL: history body sha256 differs" >&2; FAIL=1; }

  REST_PID=$(pid_on_port "$API_PORT" || true)
  [ -n "${REST_PID:-}" ] && kill "$REST_PID" 2>/dev/null || true
  if [ "$LIVE_STARTED" = 1 ]; then
    LIVE_PID=$(pid_on_port 5109 || true)
    [ -n "${LIVE_PID:-}" ] && kill "$LIVE_PID" 2>/dev/null || true
  fi
  echo "stopped the ApiHost(s) started for this slice"
fi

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
