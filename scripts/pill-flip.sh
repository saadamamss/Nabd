#!/usr/bin/env bash
# G6 — the pill flip (plan/09 §4.1): one crossing, one restore, both timed from
# the API's OWN openedAt/resolvedAt to the moment the alert door reports the
# flip. The simulator publishes (same MQTT door, same device-token law) — the
# harness never writes the database, so the number is the real pipeline's.
#
# S6 find (2026-12-02): the rule engine fires on the SECOND violating reading at
# least duration_seconds after the first (RulesEngine §3.2 — the first only sets
# violating_since), so a single published crossing can never raise an alert.
# The crossing is therefore re-published every second (up to 5 feeds) while the
# script waits, and stops the moment the alert is seen.
#
# usage: scripts/pill-flip.sh --asset <guid> --device <guid> --token <plain> \
#          --channel <key> --cross <value> --restore <value> \
#          [--tenant <guid>] [--rule <guid>] [--broker host:port] [--timeout 30]
#
# env: API (default http://127.0.0.1:5109), NABD_JWT_SECRET (.env),
#      NABD_PILL_TENANT (fallback for --tenant)
#
# The probe asset must have NO open alert when the script starts (a crossing is
# deduplicated into an open episode, so a flip would never be observed); the
# script says so and exits 3 rather than resolving someone's alert.
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; source .env; set +a

API=${API:-http://127.0.0.1:5109}
ASSET=""; DEVICE=""; TOKEN=""; CHANNEL=""; CROSS=""; RESTORE=""
TENANT=${NABD_PILL_TENANT:-}; RULE=""; BROKER="127.0.0.1:1883"; TIMEOUT=30
while [ $# -gt 0 ]; do
  case "$1" in
    --asset) ASSET=${2:-}; shift 2 ;;
    --device) DEVICE=${2:-}; shift 2 ;;
    --token) TOKEN=${2:-}; shift 2 ;;
    --tenant) TENANT=${2:-}; shift 2 ;;
    --channel) CHANNEL=${2:-}; shift 2 ;;
    --cross) CROSS=${2:-}; shift 2 ;;
    --restore) RESTORE=${2:-}; shift 2 ;;
    --rule) RULE=${2:-}; shift 2 ;;
    --broker) BROKER=${2:-}; shift 2 ;;
    --timeout) TIMEOUT=${2:-}; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 64 ;;
  esac
done

for v in ASSET DEVICE TOKEN CHANNEL CROSS RESTORE; do
  [ -n "${!v}" ] || { echo "missing --${v,,}" >&2; exit 64; }
done
[ -n "$TENANT" ] || { echo "--tenant (or NABD_PILL_TENANT) must be the device's tenant" >&2; exit 64; }
[ -n "${NABD_JWT_SECRET:-}" ] || { echo "NABD_JWT_SECRET must be set (.env)" >&2; exit 64; }

SIM=src/Tools/Nabd.Simulator/bin/Debug/net10.0/Nabd.Simulator
[ -x "$SIM" ] || SIM="dotnet run --project src/Tools/Nabd.Simulator --"

JWT=$(python3 - "$NABD_JWT_SECRET" "$TENANT" <<'PY'
import sys, json, time, hmac, hashlib, base64, uuid
secret_hex, tenant = sys.argv[1:3]
b64 = lambda b: base64.urlsafe_b64encode(b).rstrip(b'=').decode()
head = b64(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
now = int(time.time())
claims = {"sub": str(uuid.uuid4()), "tid": tenant, "roles": ["tenant_admin"],
          "scope": "tenant", "iss": "nabd-identity", "aud": "nabd-api",
          "iat": now, "exp": now + 1800}
body = b64(json.dumps(claims, separators=(",", ":")).encode())
sig = b64(hmac.new(bytes.fromhex(secret_hex), f"{head}.{body}".encode(), hashlib.sha256).digest())
print(f"{head}.{body}.{sig}")
PY
)
auth=(-H "Authorization: Bearer $JWT")

pull() { curl -sS "${auth[@]}" "$1"; }
ms() { date -d "$1" +%s%3N; }
stamp() { date -u -d "@$(( $1 / 1000 )).$(printf '%03d' $(( $1 % 1000 )))" +%Y-%m-%dT%H:%M:%S.%3NZ; }

# The probe asset must be quiet, or the crossing is a dedup and there is no flip.
open_now=$(pull "$API/api/v1/alerts?status=open&assetId=$ASSET&limit=20" | jq 'length')
if [ "$open_now" != "0" ]; then
  echo "asset $ASSET already has $open_now open alert(s) — resolve them first; a crossing into an open episode is deduplicated and cannot flip a pill" >&2
  exit 3
fi

publish() {
  # one reading, then the simulator's clean stop (--run-for 1 at rate 1)
  $SIM --broker "$BROKER" --device "$DEVICE" --token "$TOKEN" --tenant "$TENANT" \
       --scenario steady --rate 1 --channel "$CHANNEL=$1" --run-for 1 >/dev/null
}

sentinel=$(( $(date +%s%3N) - 2000 ))   # the reading's own ts may lead local wall slightly
publish "$CROSS"
deadline=$(( $(date +%s%3N) + TIMEOUT * 1000 ))
id=""; opened_ms=""; feeds=0; last_feed=$(date +%s%3N)
while :; do
  rows=$(pull "$API/api/v1/alerts?status=open&assetId=$ASSET&limit=20" \
         | jq -r '.[] | [.alertId, .openedAt, .ruleId] | @tsv')
  while IFS=$'\t' read -r aid opened rule; do
    [ -n "$aid" ] || continue
    [ -z "$RULE" ] || [ "$rule" = "$RULE" ] || continue
    at=$(ms "$opened")
    if [ "$at" -ge "$sentinel" ]; then id=$aid; opened_ms=$at; break; fi
  done <<< "$rows"
  [ -z "$id" ] || break
  now=$(date +%s%3N)
  [ "$now" -lt "$deadline" ] || {
    echo "no new open alert for asset $ASSET within ${TIMEOUT}s — is the rule on '$CHANNEL' enabled and above the restore level?" >&2
    exit 2
  }
  if [ "$feeds" -lt 5 ] && [ $(( now - last_feed )) -ge 1000 ]; then
    publish "$CROSS"; feeds=$((feeds + 1)); last_feed=$now
  fi
  sleep 0.1
done
[ "$feeds" = "0" ] || echo "fed        crossing ×$((feeds + 1)) (the rule fired on a later sample in the duration window)"
seen_open=$(date +%s%3N)

publish "$RESTORE"
deadline=$(( $(date +%s%3N) + TIMEOUT * 1000 ))
status=""; resolved_ms=""
while :; do
  row=$(pull "$API/api/v1/alerts/$id" | jq -r '[.status, (.resolvedAt // "")] | @tsv')
  IFS=$'\t' read -r status resolved <<< "$row"
  if [ "$status" = "resolved" ] && [ -n "$resolved" ]; then resolved_ms=$(ms "$resolved"); break; fi
  [ "$(date +%s%3N)" -lt "$deadline" ] || {
    echo "alert $id did not resolve within ${TIMEOUT}s of the restore reading (status '$status')" >&2
    exit 2
  }
  sleep 0.1
done
seen_resolved=$(date +%s%3N)

printf 'alert   %s (asset %s, channel %s)\n' "$id" "$ASSET" "$CHANNEL"
printf 'open    openedAt %s → seen %s   %5d ms\n' "$(stamp "$opened_ms")" "$(stamp "$seen_open")" "$(( seen_open - opened_ms ))"
printf 'resolve resolvedAt %s → seen %s   %5d ms\n' "$(stamp "$resolved_ms")" "$(stamp "$seen_resolved")" "$(( seen_resolved - resolved_ms ))"
