#!/usr/bin/env bash
# scripts/gate-rebuild.sh — P5 spec 10 S2: the G1 "rebuild from zero", timed.
#
# WHAT THIS PROVES (plan/10 §P5, gate G1): a machine with no volumes, no role
# passwords and no broker configuration reaches a working dev rig using only
# the repo's own scripts, and the result is the schema and privileges the app
# expects — migrations 42/42, the admin/app grants exactly as designed, both
# hosts healthy, the tenant and staff logins working, and the staff door closed
# to a tenant token.
#
# WHAT IT DESTROYS: `docker compose down -v` deletes the dev database, EMQX's
# config volume and RabbitMQ's — every tenant, user, reading, alert and the
# staff row. That is the point of G1. Do not run it on a database you want.
#
# RUN IT TWICE, on the same tree, and keep both logs:
#     bash scripts/gate-rebuild.sh a
#     bash scripts/gate-rebuild.sh b
#
# The staff bootstrap is interactive (the password is typed, never written);
# it runs through scripts/bootstrap-platform-admin.sh, the real ops path, with
# the values piped in — not on argv, not in a file, not in this log.
#
# Evidence: docs/gate/<date>-g1-<label>.log (the transcript, committed) and
#           spikes/gate/ (raw build/host logs, local only).
set -euo pipefail
cd "$(dirname "$0")/.."

LABEL="${1:-a}"
API="http://localhost:5109"
export PATH="$HOME/.dotnet:$PATH"

LOG_DIR=docs/gate
RAW_DIR=spikes/gate
mkdir -p "$LOG_DIR" "$RAW_DIR"
# Absolute paths: stages `cd` (web), and a relative redirect would land in the
# wrong directory — the 2026-12-02 first run died exactly there.
LOG="$PWD/$LOG_DIR/$(date +%F)-g1-$LABEL.log"
RAW="$PWD/$RAW_DIR/$(date +%F)-g1-$LABEL"

fail() { echo; echo "G1 RED — $*"; echo; exit 1; }

# The freeze proof runs BEFORE the log exists; docs/gate is this script's own
# output, so it is the one path allowed to be untracked.
dirty=$(git status --porcelain | grep -v '^?? docs/gate/' || true)
[ -z "$dirty" ] || { echo "FATAL: tree not clean — G1 must run on a frozen tree:"; echo "$dirty"; exit 1; }

: > "$LOG"
exec > >(tee -a "$LOG") 2>&1

TOTAL0=$SECONDS
stage() {
    local name="$1"; shift
    local t0=$SECONDS
    printf '\n=== %s ===\n' "$name"
    # No stage needs the caller's stdin (credentials are read before the stages),
    # and a long-running child that reads stdin (ng serve's keypress console)
    # would drain a piped one — the 2026-12-02 failure. Hand them /dev/null.
    "$@" </dev/null
    printf '=== %s: %ss ===\n' "$name" "$((SECONDS - t0))"
}

# ── stages ───────────────────────────────────────────────────────────────────

st_preflight() {
    local missing=()
    for t in docker dotnet npm jq curl psql; do
        command -v "$t" >/dev/null 2>&1 || missing+=("$t")
    done
    [ ${#missing[@]} -eq 0 ] || fail "missing tools: ${missing[*]}"
    [ -f .env ] || fail ".env missing"
    docker info >/dev/null 2>&1 || fail "docker daemon not reachable"

    # shellcheck disable=SC1091
    set -a; source .env; set +a
    local k
    for k in POSTGRES_USER POSTGRES_PASSWORD POSTGRES_DB \
             NABD_APP_DB_USER NABD_APP_DB_PASSWORD \
             NABD_ADMIN_DB_USER NABD_ADMIN_DB_PASSWORD \
             NABD_JWT_SECRET NABD_INTERNAL_SHARED_SECRET NABD_TOKEN_PEPPER \
             NABD_DEVICE_TOKEN_PEPPER EMQX_DASHBOARD_USER EMQX_DASHBOARD_PASSWORD; do
        [ -n "${!k:-}" ] || fail ".env: $k is empty"
    done
    # NOTE (2026-12-02, found by the owner's first run): `.env` carries
    # NABD_DEV_FAKE_AUTH=true, but NO code reads it (grep: zero hits) — it is a
    # P0 leftover. The gate proves real auth by logging in with real passwords,
    # so the key is not a blocker; do not fail on it.
    docker compose -f docker-compose.dev.yml --env-file .env \
        --profile mqtt --profile queue config -q || fail "compose config invalid"
    echo "compose : docker-compose.dev.yml parses (postgres + mqtt + queue)"
    echo "branch : $(git rev-parse --abbrev-ref HEAD) @ $(git rev-parse --short HEAD)"
    echo "date   : $(date -Is)"
    echo "host   : $(uname -sr) / $(nproc) cores / $(free -g | awk '/^Mem:/{print $2}') GiB"
}

# Read the staff credentials BEFORE any stage. WHY (2026-12-02, the second run
# died here): the bootstrap prompt sat after `ng serve`, and a stage had already
# drained the piped stdin, so `read` hit EOF. Stages now run with stdin from
# /dev/null; this one runs before that rule and reads the real stdin once.
read_credentials() {
    if [ -z "${GATE_STAFF_EMAIL:-}" ]; then
        echo
        echo "The first platform admin (0039 is a one-shot; down -v erases the only staff row):"
        read -r -p "staff email: " GATE_STAFF_EMAIL
        read -r -p "staff name : " GATE_STAFF_NAME
        read -r -s -p "staff password (min 8): " GATE_STAFF_PASSWORD; echo
    fi
    [ -n "${GATE_STAFF_EMAIL:-}" ] || fail "no staff email (stdin EOF?)"
    [ -n "${GATE_STAFF_PASSWORD:-}" ] || fail "no staff password (stdin EOF?)"
    GATE_STAFF_LOCALE="${GATE_STAFF_LOCALE:-${NABD_BOOTSTRAP_LOCALE:-en}}"
}

st_wipe() {
    pkill -9 -f 'Nabd[.]ApiHost' || true
    pkill -9 -f 'Nabd[.]ProcessingHost' || true
    pkill -9 -f 'ng serve' || true
    sleep 1
    docker compose -f docker-compose.dev.yml --env-file .env --profile mqtt --profile queue down -v --remove-orphans
    echo "volumes gone: $(docker volume ls --filter name=nabd -q | wc -l | tr -d ' ') nabd volumes remain"
}

st_up() {
    docker compose -f docker-compose.dev.yml --env-file .env --profile mqtt --profile queue up -d
    local i
    for i in $(seq 1 90); do
        docker exec nabd-postgres pg_isready -U "$POSTGRES_USER" -d "$POSTGRES_DB" >/dev/null 2>&1 && break
        sleep 1
    done
    docker exec nabd-postgres pg_isready -U "$POSTGRES_USER" -d "$POSTGRES_DB" || fail "postgres not ready"
    for i in $(seq 1 60); do
        curl -fsS -o /dev/null http://127.0.0.1:18083/status 2>/dev/null && break
        sleep 1
    done
    curl -fsS -o /dev/null http://127.0.0.1:18083/status || fail "EMQX dashboard not up"
    docker ps --format '{{.Names}}\t{{.Status}}' | sort
}

st_migrate() {
    bash db/migrations/_apply.sh
    local applied files last
    applied=$(docker exec nabd-postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc \
        "SELECT count(*) FROM platform.migrations_applied")
    files=$(ls db/migrations/[0-9]*.sql | wc -l | tr -d ' ')
    last=$(docker exec nabd-postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc \
        "SELECT name FROM platform.migrations_applied ORDER BY name DESC LIMIT 1")
    echo "migrations: $applied/$files applied, last = $last"
    [ "$applied" = "$files" ] || fail "migrations applied $applied of $files"
    case "$last" in
        0042__*) echo "the global email migration is the newest — good" ;;
        *) echo "NOTE: newest migration is $last (expected 0042__…) — a newer file landed; update the spec" ;;
    esac
}

st_roles() {
    bash scripts/db-roles.sh
}

st_dotnet() {
    dotnet build Nabd.slnx > "$RAW-build.log" 2>&1 || { tail -30 "$RAW-build.log"; fail "dotnet build"; }
    tail -5 "$RAW-build.log"
    grep -q '0 Warning(s)' "$RAW-build.log" || fail "dotnet build reported warnings"
    grep -q '0 Error(s)' "$RAW-build.log" || fail "dotnet build reported errors"
}

st_web() {
    (
        cd src/Web/Nabd.Web
        npm ci
        npm run lint
        npm test -- --watch=false
        npm run build
    ) > "$RAW-web.log" 2>&1 || { tail -40 "$RAW-web.log"; fail "web pipeline"; }
    { grep -E 'Tests? +[0-9]+ passed|Test Files' "$RAW-web.log" || true; } | tail -3
    { grep -E 'Initial total|Application bundle generation complete' "$RAW-web.log" || true; } | tail -2
    echo "web pipeline green (full log: $RAW-web.log)"
}

st_webapp() {
    ( cd src/Web/Nabd.Web && setsid nohup npm start > "$RAW-webapp.log" 2>&1 & )
    local i code
    for i in $(seq 1 120); do
        curl -fsS -o /dev/null http://localhost:4200/ 2>/dev/null && break
        sleep 1
    done
    curl -fsS -o /dev/null http://localhost:4200/ || { tail -20 "$RAW-webapp.log"; fail "ng serve on :4200"; }
    # the proxy proof: the app's /api goes to the API host, not to a 404
    code=$(curl -sS -o /dev/null -w '%{http_code}' -X POST http://localhost:4200/api/v1/auth/login \
        -H 'Content-Type: application/json' -d '{}')
    echo "proxy /api/v1/auth/login → HTTP $code (want 4xx from the API)"
    case "$code" in
        4*) : ;;
        *) fail "the web proxy did not reach the API (HTTP $code)" ;;
    esac
    echo "web app on http://localhost:4200 (proxying /api → $API; log: $RAW-webapp.log)"
}

st_apihost() {
    setsid nohup dotnet run --project src/Hosts/Nabd.ApiHost --no-build > "$RAW-api.log" 2>&1 &
    local i
    for i in $(seq 1 60); do
        curl -fsS "$API/health/ready" >/dev/null 2>&1 && break
        sleep 1
    done
    curl -fsS "$API/health/live" >/dev/null || { tail -20 "$RAW-api.log"; fail "ApiHost /health/live"; }
    curl -fsS "$API/health/ready" >/dev/null || { tail -20 "$RAW-api.log"; fail "ApiHost /health/ready"; }
    echo "ApiHost ready on $API (log: $RAW-api.log)"
}

st_emqx() {
    # L1 boot order: the API door is up BEFORE the broker's authn/authz is
    # configured/restarted, or the first check is cached as deny (P4 lesson).
    bash scripts/emqx-configure.sh
}

st_processing() {
    setsid nohup dotnet run --project src/Hosts/Nabd.ProcessingHost --no-build > "$RAW-ph.log" 2>&1 &
    local shards n i
    shards="${INGESTION__CONSUMERSHARDS:-4}"
    n=0
    for i in $(seq 1 60); do
        n=$(grep -cF 'subscribed to $share/consumers/t/+/dev/+/v1' "$RAW-ph.log" 2>/dev/null || true)
        [ "${n:-0}" -ge "$shards" ] && break
        sleep 1
    done
    n=$(grep -cF 'subscribed to $share/consumers/t/+/dev/+/v1' "$RAW-ph.log" 2>/dev/null || true)
    echo "consumer shards subscribed: ${n:-0}/$shards"
    [ "${n:-0}" -ge "$shards" ] || { tail -20 "$RAW-ph.log"; fail "consumer shards ${n:-0}/$shards"; }
}

st_bootstrap() {
    local staff
    # The real ops path, fed on stdin — never argv, never a file, never this log.
    printf '%s\n%s\n%s\n' "$GATE_STAFF_EMAIL" "$GATE_STAFF_NAME" "$GATE_STAFF_PASSWORD" | \
        NABD_BOOTSTRAP_LOCALE="$GATE_STAFF_LOCALE" bash scripts/bootstrap-platform-admin.sh
    STAFF_EMAIL="$GATE_STAFF_EMAIL"
    STAFF_PASSWORD="$GATE_STAFF_PASSWORD"
    STAFF_LOCALE="$GATE_STAFF_LOCALE"
    staff=$(docker exec nabd-postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc \
        "SELECT count(*) FROM identity.users WHERE tenant_id IS NULL")
    echo "tenant-less staff rows: $staff"
    [ "$staff" = "1" ] || fail "expected exactly one staff row, found $staff"
}

st_login() {
    local tmp code slug email pass role loc
    tmp="$RAW-login.json"

    slug="gate-$LABEL-$(date +%s)"
    email="gate-$LABEL-$(date +%s)@gate.test"
    pass="Gate-$LABEL-$(date +%s)-$RANDOM"

    echo "-- tenant registration (the public door, Arabic locale) --"
    code=$(curl -sS -o "$tmp" -w '%{http_code}' -X POST "$API/api/v1/tenants" \
        -H 'Content-Type: application/json' \
        -d "{\"name\":\"Gate $LABEL\",\"slug\":\"$slug\",\"adminEmail\":\"$email\",\"adminDisplayName\":\"Gate Admin\",\"adminPassword\":\"$pass\",\"adminLocale\":\"ar\"}")
    echo "register: HTTP $code"
    [ "$code" = "200" ] || { head -c 400 "$tmp"; echo; fail "tenant registration $code"; }

    echo "-- tenant login (expect tenant_admin, locale ar) --"
    code=$(curl -sS -o "$tmp" -w '%{http_code}' -X POST "$API/api/v1/auth/login" \
        -H 'Content-Type: application/json' -d "{\"email\":\"$email\",\"password\":\"$pass\"}")
    role=$(jq -r '.user.role' "$tmp" 2>/dev/null || true)
    loc=$(jq -r '.user.locale' "$tmp" 2>/dev/null || true)
    echo "login: HTTP $code, role=$role, locale=$loc"
    [ "$code" = "200" ] || { head -c 400 "$tmp"; echo; fail "tenant login $code"; }
    [ "$role" = "tenant_admin" ] || fail "tenant role $role"
    [ "$loc" = "ar" ] || fail "tenant locale $loc"
    TENANT_TOKEN=$(jq -r '.accessToken' "$tmp")

    echo "-- staff login (expect platform_admin, locale ${STAFF_LOCALE:-en}) --"
    code=$(curl -sS -o "$tmp" -w '%{http_code}' -X POST "$API/api/v1/auth/login" \
        -H 'Content-Type: application/json' \
        -d "{\"email\":\"$STAFF_EMAIL\",\"password\":\"$STAFF_PASSWORD\"}")
    role=$(jq -r '.user.role' "$tmp" 2>/dev/null || true)
    loc=$(jq -r '.user.locale' "$tmp" 2>/dev/null || true)
    echo "login: HTTP $code, role=$role, locale=$loc"
    [ "$code" = "200" ] || { head -c 400 "$tmp"; echo; fail "staff login $code"; }
    [ "$role" = "platform_admin" ] || fail "staff role $role"
    [ "$loc" = "${STAFF_LOCALE:-en}" ] || fail "staff locale $loc (want ${STAFF_LOCALE:-en})"
    STAFF_TOKEN=$(jq -r '.accessToken' "$tmp")

    echo "-- the door walls (same door, two realms) --"
    code=$(curl -sS -o /dev/null -w '%{http_code}' "$API/api/v1/platform/tenants" \
        -H "Authorization: Bearer $STAFF_TOKEN")
    echo "staff  → /platform/tenants: HTTP $code (want 200)"
    [ "$code" = "200" ] || fail "staff platform door $code"
    code=$(curl -sS -o /dev/null -w '%{http_code}' "$API/api/v1/platform/tenants" \
        -H "Authorization: Bearer $TENANT_TOKEN")
    echo "tenant → /platform/tenants: HTTP $code (want 403)"
    [ "$code" = "403" ] || fail "tenant reached the platform door ($code)"

    echo "gate tenant: $email (throwaway; the password is not recorded)"
}

st_privileges() {
    local proof email_index bad_roles
    proof=$(docker exec nabd-postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc "
        SELECT has_schema_privilege('nabd_admin','assets','USAGE'),
               has_schema_privilege('nabd_admin','telemetry','USAGE'),
               has_schema_privilege('nabd_admin','feedback','USAGE'),
               has_table_privilege('nabd_admin','telemetry.readings_hourly','SELECT'),
               has_table_privilege('nabd_admin','feedback.messages','SELECT'),
               has_table_privilege('nabd_app','telemetry.readings_hourly','SELECT'),
               has_table_privilege('nabd_app','feedback.messages','SELECT');")
    echo "privilege proof: $proof   (want t|t|t|t|t|f|f)"
    [ "$proof" = "t|t|t|t|t|f|f" ] || fail "privilege proof $proof"

    email_index=$(docker exec nabd-postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc \
        "SELECT count(*) FROM pg_indexes WHERE schemaname='identity' AND indexname='uq_users_email'")
    bad_roles=$(docker exec nabd-postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc \
        "SELECT count(*) FROM identity.user_roles WHERE role_code='platform_admin'")
    echo "uq_users_email: $email_index (want 1) · platform_admin role rows: $bad_roles (want 0)"
    [ "$email_index" = "1" ] || fail "uq_users_email missing or duplicated"
    [ "$bad_roles" = "0" ] || fail "platform_admin role rows exist"
}

# ── run ──────────────────────────────────────────────────────────────────────

read_credentials
stage "preflight"          st_preflight
stage "wipe (down -v)"     st_wipe
stage "compose up"         st_up
stage "migrations"         st_migrate
stage "db roles"           st_roles
stage "dotnet build"       st_dotnet
stage "web pipeline"       st_web
stage "ApiHost"            st_apihost
stage "EMQX configure"     st_emqx
stage "ProcessingHost"     st_processing
stage "web app (:4200)"    st_webapp
stage "staff bootstrap"    st_bootstrap
stage "logins + walls"     st_login
stage "privilege proofs"   st_privileges

printf '\nG1 GREEN — run %s on %s (%ss)\n' "$LABEL" "$(git rev-parse --short HEAD)" "$((SECONDS - TOTAL0))"
printf 'transcript: %s\nraw logs  : %s-*.log\n' "$LOG" "$RAW"
printf 'hosts left running: ApiHost %s, ProcessingHost %s, web :4200\n' \
    "$(pgrep -f 'Nabd[.]ApiHost$' | tail -1 || true)" \
    "$(pgrep -f 'Nabd[.]ProcessingHost$' | tail -1 || true)"
