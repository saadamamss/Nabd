#!/usr/bin/env bash
# scripts/demo-rehearsal.sh — prove the launch demo still happens, or fail loudly.
#
#   ./scripts/demo-rehearsal.sh --email <demo-admin> --password <pw> \
#       [--base http://127.0.0.1:5109] [--broker 127.0.0.1:1883] [--run-for 310]
#
# It creates a fresh asset + device in the demo tenant (a fresh rule row every run,
# because a resolved alert inside the 60-minute cooldown is suppressed — the same
# rule cannot fire twice in an hour), feeds it the `warmup-demo` profile, and checks
# the three acceptance facts:
#
#   * no alert exists before t0+120 (the door's silence),
#   * the alert opened on the FIRST reading at or after `violating_since + 60 s`
#     — the invariant the engine promises. A 1 Hz feed can only fire on a sample,
#     so the event-time delta is a grid artefact: a millisecond or so either side
#     of the marker, up to one sample late. It is printed, not used as a band
#     (spec 05 F8: a ±1 s band measured the publisher's jitter),
#   * an email row for that alert lands within 60 s (status `sent`).
#
# t0 is the FIRST READING's own timestamp in the database, never the shell's clock
# before `dotnet run`: build, process start and MQTT connect would otherwise eat the
# ±1 s band (measured 2026-12-09, this is finding A of spec 05).
#
# Exit codes (the spec's contract):
#   0  green — every acceptance number held
#   1  no alert before the simulator stopped, a mis-timed alert (it did not open on
#      the first eligible reading), or the simulator did not stop cleanly
#   2  usage, a credential failure, or an alert with the wrong type/severity/status
#      (a usage error prints `usage:` and exits before any network call)
#   3  no email row / the row is not `sent` (the failure names the SMTP error)
#   4  the fridge template or its seeded temperature rule is missing or wrong
#
# The token and the password are never echoed and never written to disk. The device
# token must travel on the simulator's command line — that is its CLI contract — but
# this script never prints the command. DB reads use the OWNER role, like
# scripts/erase-tenant.sh: the evidence queries must see rows RLS would hide.
set -euo pipefail

cd "$(dirname "$0")/.."

BASE=http://127.0.0.1:5109
BROKER=127.0.0.1:1883
RUN_FOR=310
EMAIL=""
PASSWORD=""
CONTAINER=${NABD_PG_CONTAINER:-nabd-postgres}
DB=${NABD_PG_DB:-nabd}

usage() {
    cat >&2 <<'EOF'
usage: ./scripts/demo-rehearsal.sh --email <demo-admin> --password <pw>
                                  [--base http://127.0.0.1:5109]
                                  [--broker 127.0.0.1:1883] [--run-for 310]
EOF
    exit 2
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --email)    [[ $# -ge 2 ]] || usage; EMAIL=$2; shift 2 ;;
        --password) [[ $# -ge 2 ]] || usage; PASSWORD=$2; shift 2 ;;
        --base)     [[ $# -ge 2 ]] || usage; BASE=$2; shift 2 ;;
        --broker)   [[ $# -ge 2 ]] || usage; BROKER=$2; shift 2 ;;
        --run-for)  [[ $# -ge 2 ]] || usage; RUN_FOR=$2; shift 2 ;;
        -h|--help)  usage ;;
        *)          echo "unknown argument: $1" >&2; usage ;;
    esac
done
[[ -n $EMAIL && -n $PASSWORD ]] || usage
[[ $RUN_FOR =~ ^[0-9]+$ ]] || { echo "--run-for must be whole seconds" >&2; exit 2; }
[[ $RUN_FOR -ge 170 ]] || { echo "--run-for must reach the alert (>= 170 s)" >&2; exit 2; }

command -v jq >/dev/null || { echo "jq is required" >&2; exit 2; }
docker ps --format '{{.Names}}' | grep -qx "$CONTAINER" \
    || { echo "container not running: $CONTAINER" >&2; exit 2; }

sql() { docker exec "$CONTAINER" psql -U nabd -d "$DB" -Atc "$1"; }
uuid() { [[ $1 =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || { echo "not a uuid: $1" >&2; exit 2; }; }

TOKEN=""
api() {
    # Authorization is the only header every call shares; bodies are passed by the
    # caller. Never print $TOKEN.
    curl -sS -H "authorization: Bearer $TOKEN" -H 'content-type: application/json' "$@"
}

# ---- 1. log in (password travels on stdin, never on argv) -------------------
LOGIN_BODY=$(EMAIL="$EMAIL" PASSWORD="$PASSWORD" jq -n '{email: env.EMAIL, password: env.PASSWORD}')
LOGIN=$(curl -sS -X POST "$BASE/api/v1/auth/login" -H 'content-type: application/json' \
    --data-binary @- <<<"$LOGIN_BODY")
TOKEN=$(jq -r '.accessToken // empty' <<<"$LOGIN")
if [[ -z $TOKEN ]]; then
    echo "login failed for $EMAIL: $(jq -c '{code} // .' <<<"$LOGIN" 2>/dev/null || echo 'no JSON body')" >&2
    exit 2
fi

# ---- 2. the fridge template and a fresh asset ------------------------------
TEMPLATE=$(api "$BASE/api/v1/templates" | jq -r '[.[] | select(.key == "fridge")][0].templateId // empty')
if [[ -z $TEMPLATE ]]; then
    echo "finding 4: the 'fridge' template is missing from the catalog (the 0015 seed changed)" >&2
    exit 4
fi

ASSET=$(api -X POST "$BASE/api/v1/assets" -H 'content-type: application/json' \
    -d "$(jq -n --arg t "$TEMPLATE" '{templateId: $t, name: "Cold room", location: "Demo", notes: "demo rehearsal"}')" \
    | jq -r '.assetId // empty')
[[ -n $ASSET ]] || { echo "could not create the demo asset" >&2; exit 1; }
uuid "$ASSET"

# ---- 3. a fresh device (its own token, shown once) -------------------------
MINT=$(api -X POST "$BASE/api/v1/assets/$ASSET/devices" -H 'content-type: application/json' \
    -d '{"name":"demo-sensor"}')
DEVICE=$(jq -r '.device.deviceId // empty' <<<"$MINT")
DEVTOKEN=$(jq -r '.token // empty' <<<"$MINT")
[[ -n $DEVICE && -n $DEVTOKEN ]] || { echo "could not mint the demo device: $(jq -c . <<<"$MINT" 2>/dev/null || echo invalid)" >&2; exit 1; }
uuid "$DEVICE"

# ---- 4. the seeded rule, asserted BEFORE anything is published -------------
RULES=$(api "$BASE/api/v1/devices/$DEVICE/rules")
RULE=$(jq -c '[.[] | select(.channelKey == "temperature" and .ruleType == "outside_range")][0] // empty' <<<"$RULES")
if [[ -z $RULE ]]; then
    echo "finding 4: no outside_range rule on 'temperature' — the mint's seed changed" >&2
    exit 4
fi
RULE_ID=$(jq -r '.ruleId' <<<"$RULE")
if [[ $(jq -r '(.thresholdLow == 2) and (.thresholdHigh == 8) and (.durationSeconds == 60)' <<<"$RULE") != "true" ]]; then
    echo "finding 4: the seeded rule is not 2/8 °C over 60 s: $RULE" >&2
    exit 4
fi

# ---- 5. run the profile ----------------------------------------------------
SIMLOG=$(mktemp)
SIM_PID=""
cleanup() { [[ -n $SIM_PID ]] && kill "$SIM_PID" 2>/dev/null || true; }
trap cleanup EXIT

echo "run: asset=$ASSET device=$DEVICE base=$BASE broker=$BROKER run-for=${RUN_FOR}s"
dotnet run --project src/Tools/Nabd.Simulator -- \
    --broker "$BROKER" --tenant "$(sql "select tenant_id from assets.assets where id='$ASSET'")" \
    --device "$DEVICE" --token "$DEVTOKEN" \
    --scenario warmup-demo --rate 1 --run-for "$RUN_FOR" --channel temperature=4 \
    >"$SIMLOG" 2>&1 &
SIM_PID=$!

# ---- 6. poll for the first alert on THIS asset (it is new: any alert is ours)
ALERT_ID=""
while kill -0 "$SIM_PID" 2>/dev/null; do
    sleep 2
    ALERT_ID=$(api "$BASE/api/v1/alerts?status=open&assetId=$ASSET&limit=100" \
        | jq -r '[.[] | select(.assetId == "'"$ASSET"'")][0].alertId // empty')
    [[ -n $ALERT_ID ]] && break
done

SIM_RC=0
wait "$SIM_PID" || SIM_RC=$?
SIM_PID=""

if ! grep -q 'stopped after' "$SIMLOG"; then
    echo "the simulator did not print its 'stopped after' line (exit $SIM_RC):" >&2
    tail -20 "$SIMLOG" >&2
    exit 1
fi
[[ $SIM_RC -eq 0 ]] || { echo "the simulator exited $SIM_RC" >&2; exit 1; }

if [[ -z $ALERT_ID ]]; then
    echo "finding 1: no alert on $ASSET within ${RUN_FOR}s" >&2
    echo "alerts on the asset: $(api "$BASE/api/v1/alerts?assetId=$ASSET&limit=100" | jq -c '[.[] | {type, severity, status, openedAt}]')" >&2
    exit 1
fi
uuid "$ALERT_ID"

# ---- 7. t0 from the readings themselves, then every number in SQL ----------
T0=$(sql "select round(extract(epoch from min(time))::numeric, 3)
            from telemetry.readings where device_id='$DEVICE'")
[[ $T0 =~ ^[0-9]+\.[0-9]+$ ]] || { echo "could not read t0 from telemetry.readings" >&2; exit 1; }

SHAPE=$(api "$BASE/api/v1/alerts/$ALERT_ID" | jq -c '{type, severity, status, openedAt}')
TYPE=$(jq -r '.type' <<<"$SHAPE")
SEVERITY=$(jq -r '.severity' <<<"$SHAPE")
STATUS=$(jq -r '.status' <<<"$SHAPE")

EARLY=$(sql "select count(*) from alerting.alerts
              where asset_id='$ASSET' and opened_at < to_timestamp($T0) + interval '120 seconds'")
OPENED_DELTA=$(sql "select round(extract(epoch from (opened_at - to_timestamp($T0) - interval '157 seconds'))::numeric, 3)
                      from alerting.alerts where id='$ALERT_ID'")

# The invariant, not a band: the first reading at or after violating_since + 60 s.
# A 1 Hz feed can only fire on a sample, so `opened_at - (t0+157)` is a grid
# artefact: −1 ms to +one sample (156.999 and 158.001 were both correct). F8
# records the 1 ms miss that made a ±1 s band red.
VIOLATING_SINCE=$(sql "select to_char(violating_since at time zone 'UTC','YYYY-MM-DD HH24:MI:SS.MS')
                         from rules.rule_eval_state where rule_id='$RULE_ID'")
OPENED_AT_UTC=$(sql "select to_char(opened_at at time zone 'UTC','YYYY-MM-DD HH24:MI:SS.MS')
                       from alerting.alerts where id='$ALERT_ID'")
if [[ -z $VIOLATING_SINCE ]]; then
    echo "finding 1: rules.rule_eval_state has no violating_since for rule $RULE_ID" >&2
    exit 1
fi
EXPECTED_FIRE=$(sql "select to_char(min(time) at time zone 'UTC','YYYY-MM-DD HH24:MI:SS.MS')
                       from telemetry.readings
                      where device_id='$DEVICE'
                        and time >= (select violating_since from rules.rule_eval_state where rule_id='$RULE_ID')
                                    + interval '60 seconds'")
V_AT_60=$(sql "select round(value::numeric, 2) from telemetry.readings
                where device_id='$DEVICE'
                order by abs(extract(epoch from (time - to_timestamp($T0 + 60)))) limit 1")
V_AT_126=$(sql "select round(value::numeric, 2) from telemetry.readings
                 where device_id='$DEVICE'
                 order by abs(extract(epoch from (time - to_timestamp($T0 + 126)))) limit 1")
V_FIRST=$(sql "select round(value::numeric, 2) from telemetry.readings
                where device_id='$DEVICE' order by time limit 1")

EMAIL_ROW=""
for _ in $(seq 1 30); do
    EMAIL_ROW=$(sql "select nl.status,
                            coalesce(round(extract(epoch from (nl.sent_at - a.opened_at))::numeric, 2)::text, '-'),
                            coalesce(nl.error, '')
                       from alerting.notification_log nl
                       join alerting.alerts a on a.id = nl.alert_id
                      where nl.alert_id='$ALERT_ID' and nl.channel='email'
                      order by nl.id limit 1" | tr '|' '\t')
    [[ -n $EMAIL_ROW ]] && break
    sleep 2
done

EMAIL_STATUS=$(awk -F'\t' '{print $1}' <<<"$EMAIL_ROW")
EMAIL_GAP=$(awk -F'\t' '{print $2}' <<<"$EMAIL_ROW")
EMAIL_ERR=$(awk -F'\t' '{print $3}' <<<"$EMAIL_ROW")

# ---- 8. the timeline -------------------------------------------------------
printf '\n%-8s %-26s %-14s %-14s %s\n' "t (s)" "marker" "expected" "observed" "delta"
printf '%-8s %-26s %-14s %-14s %s\n' "0" "first reading" "4.0 °C" "${V_FIRST} °C" "—"
printf '%-8s %-26s %-14s %-14s %s\n' "60" "door beat" "9.5 °C" "${V_AT_60} °C" "—"
printf '%-8s %-26s %-14s %-14s %s\n' "126" "peak reached" "12.0 °C" "${V_AT_126} °C" "—"
printf '%-8s %-26s %-14s %-14s %s\n' "157" "alert opened" "first eligible" "t0+$(sql "select round((extract(epoch from opened_at) - $T0)::numeric, 3) from alerting.alerts where id='$ALERT_ID'")" "${OPENED_DELTA} s (info)"
printf '%-8s %-26s %-14s %-14s %s\n' "≤217" "email row" "≤60 s after" "${EMAIL_GAP} s (${EMAIL_STATUS:-none})" "—"
printf '\n'
printf 'invariant: opened_at %s = first reading >= violating_since+60s %s\n' "$OPENED_AT_UTC" "${EXPECTED_FIRE:-none}"
printf 'alert    %s  type=%s severity=%s status=%s\n' "$ALERT_ID" "$TYPE" "$SEVERITY" "$STATUS"
printf 'alerts before t0+120: %s (must be 0)\n' "$EARLY"
printf 'simulator: %s\n' "$(grep 'stopped after' "$SIMLOG")"
printf 'ids: asset=%s device=%s tenant=%s\n' "$ASSET" "$DEVICE" "$(sql "select tenant_id from assets.assets where id='$ASSET'")"

# ---- 9. the verdict -------------------------------------------------------
VERDICT=0
if [[ $EARLY != "0" ]]; then
    echo "RED: $EARLY alert(s) before t0+120 — the door beat fired" >&2
    VERDICT=1
fi
if [[ $TYPE != "threshold" || $SEVERITY != "warn" || $STATUS != "open" ]]; then
    echo "RED: alert shape is type=$TYPE severity=$SEVERITY status=$STATUS (want threshold/warn/open)" >&2
    VERDICT=2
fi
if [[ -z $EXPECTED_FIRE || $OPENED_AT_UTC != "$EXPECTED_FIRE" ]]; then
    echo "RED: opened_at=$OPENED_AT_UTC but the first eligible reading was ${EXPECTED_FIRE:-none} (violating_since=$VIOLATING_SINCE + 60 s)" >&2
    VERDICT=1
fi
if [[ -z $EMAIL_ROW ]]; then
    echo "RED: no email row for $ALERT_ID within 60 s" >&2
    VERDICT=3
elif [[ $EMAIL_STATUS != "sent" ]]; then
    echo "RED: email row status=$EMAIL_STATUS ${EMAIL_ERR:+(SMTP error: $EMAIL_ERR)}" >&2
    VERDICT=3
elif awk -v g="$EMAIL_GAP" 'BEGIN { exit !(g > 60) }'; then
    echo "RED: email landed ${EMAIL_GAP}s after the alert (bar is 60 s)" >&2
    VERDICT=3
fi

if [[ $VERDICT -eq 0 ]]; then
    echo "GREEN: 0 alerts before t0+120 · alert on the first eligible reading (delta ${OPENED_DELTA} s) · email ${EMAIL_GAP} s (sent)"
fi
exit "$VERDICT"
