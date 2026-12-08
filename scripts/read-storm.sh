#!/usr/bin/env bash
# G6 — the read storm (plan/09 §4.1): N concurrent readers × M requests through
# the REAL door while the Sustained fleet writes. p50/p95/p99 are computed from
# the per-request latencies (nearest-rank), never estimated.
#
# The token is minted HERE for 30 minutes with the same claims the identity
# lane mints (HS256, sub/tid/roles/scope) from NABD_JWT_SECRET — no password is
# used and neither the secret nor the token is ever printed.
#
# usage: scripts/read-storm.sh <asset-id> [channel] [requests] [concurrency] [--door=history]
#        scripts/read-storm.sh --door=status [--requests N] [--concurrency N]
#   history (default): GET /api/v1/assets/{id}/history?channel=…&from=…&to=…
#   status:            GET /api/v1/assets/status      (the dashboard snapshot; no asset needed)
#
# env: API                 default http://127.0.0.1:5109
#      NABD_STORM_TENANT   required for BOTH doors — the token's tid. For
#                          history it is the asset's tenant; for status it is
#                          the tenant whose snapshot is read.
#      NABD_STORM_USER     optional — the minted sub (default: random uuid)
#      NABD_STORM_FROM/TO  optional — ISO instants (default: last 30 days → now)
#      NABD_JWT_SECRET     required — from .env (never a config file)
set -euo pipefail
cd "$(dirname "$0")/.."
set -a; source .env; set +a

API=${API:-http://127.0.0.1:5109}
DOOR=history
REQUESTS=500
CONCURRENCY=10
pos=()
while [ $# -gt 0 ]; do
  case "$1" in
    --door) DOOR=${2:-}; shift 2 ;;
    --door=*) DOOR=${1#--door=}; shift ;;
    --requests) REQUESTS=${2:-}; shift 2 ;;
    --requests=*) REQUESTS=${1#--requests=}; shift ;;
    --concurrency) CONCURRENCY=${2:-}; shift 2 ;;
    --concurrency=*) CONCURRENCY=${1#--concurrency=}; shift ;;
    *) pos+=("$1"); shift ;;
  esac
done
ASSET=${pos[0]:-}
CHANNEL=${pos[1]:-temperature}
if [ ${#pos[@]} -ge 3 ]; then REQUESTS=${pos[2]}; fi
if [ ${#pos[@]} -ge 4 ]; then CONCURRENCY=${pos[3]}; fi

[ "$DOOR" = "status" ] || [ -n "$ASSET" ] || { echo "usage: scripts/read-storm.sh <asset-id> [channel] [requests] [concurrency] [--door=history|status]" >&2; exit 64; }
[ -n "${NABD_STORM_TENANT:-}" ] || { echo "NABD_STORM_TENANT must be set (the asset's tenant)" >&2; exit 64; }
[ -n "${NABD_JWT_SECRET:-}" ] || { echo "NABD_JWT_SECRET must be set (.env)" >&2; exit 64; }
case "$DOOR" in history|status) ;; *) echo "--door must be history or status" >&2; exit 64 ;; esac
case "$REQUESTS$CONCURRENCY" in *[!0-9]*) echo "requests and concurrency must be positive integers" >&2; exit 64 ;; esac

TOKEN=$(python3 - "$NABD_JWT_SECRET" "$NABD_STORM_TENANT" "${NABD_STORM_USER:-}" <<'PY'
import sys, json, time, hmac, hashlib, base64, uuid
secret_hex, tenant, user = sys.argv[1:4]
b64 = lambda b: base64.urlsafe_b64encode(b).rstrip(b'=').decode()
head = b64(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
now = int(time.time())
claims = {"sub": user or str(uuid.uuid4()), "tid": tenant, "roles": ["tenant_admin"],
          "scope": "tenant", "iss": "nabd-identity", "aud": "nabd-api",
          "iat": now, "exp": now + 1800}
body = b64(json.dumps(claims, separators=(",", ":")).encode())
sig = b64(hmac.new(bytes.fromhex(secret_hex), f"{head}.{body}".encode(), hashlib.sha256).digest())
print(f"{head}.{body}.{sig}")
PY
)

# The whole storm runs in one python process: one thread per in-flight request,
# timed from send to the last body byte. curl-per-request would put process
# spawn (~10 ms) inside every sample and flatter fast doors.
NABD_STORM_TOKEN="$TOKEN" API="$API" ASSET="$ASSET" CHANNEL="$CHANNEL" \
DOOR="$DOOR" REQUESTS="$REQUESTS" CONCURRENCY="$CONCURRENCY" \
NABD_STORM_FROM="${NABD_STORM_FROM:-}" NABD_STORM_TO="${NABD_STORM_TO:-}" \
python3 - <<'PY'
import os, sys, math, time, urllib.parse, urllib.request, urllib.error
from datetime import datetime
from concurrent.futures import ThreadPoolExecutor

api, asset, channel = os.environ["API"], os.environ["ASSET"], os.environ["CHANNEL"]
door, n, c = os.environ["DOOR"], int(os.environ["REQUESTS"]), int(os.environ["CONCURRENCY"])
token = os.environ["NABD_STORM_TOKEN"]

def iso(epoch):
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(epoch))

def epoch(text, fallback):
    if not text:
        return fallback
    try:
        return float(text)
    except ValueError:
        return datetime.fromisoformat(text.replace("Z", "+00:00")).timestamp()

to_e = epoch(os.environ["NABD_STORM_TO"], time.time())
from_e = epoch(os.environ["NABD_STORM_FROM"], to_e - 30 * 86400)

if door == "status":
    url = f"{api}/api/v1/assets/status"
    label = "GET /api/v1/assets/status"
else:
    q = urllib.parse.urlencode({"channel": channel, "from": iso(from_e), "to": iso(to_e)})
    url = f"{api}/api/v1/assets/{asset}/history?{q}"
    label = f"GET /api/v1/assets/{asset}/history?channel={channel}"

def one(_):
    req = urllib.request.Request(url, headers={"Authorization": f"Bearer {token}"})
    t0 = time.perf_counter()
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            body = r.read()
            return time.perf_counter() - t0, r.status, len(body)
    except urllib.error.HTTPError as e:
        return time.perf_counter() - t0, e.code, 0
    except Exception:
        return time.perf_counter() - t0, 0, 0

start = time.perf_counter()
with ThreadPoolExecutor(max_workers=c) as pool:
    results = list(pool.map(one, range(n)))
elapsed = time.perf_counter() - start

lat = sorted(ms for ms, _, _ in results)
fail = [code for _, code, _ in results if code != 200]
def pct(p):
    return lat[max(0, math.ceil(p / 100 * len(lat)) - 1)] * 1000

print(f"door    {label}")
if door == "history":
    print(f"range   {iso(from_e)} → {iso(to_e)}  ({(to_e - from_e) / 86400:.1f} d)")
print(f"sample  {n} requests · {c} concurrent · {elapsed:.2f} s · "
      f"{n / elapsed:.0f} req/s · failures {len(fail)}")
if fail:
    print(f"failed  HTTP codes: {sorted(set(fail))}")
print(f"p50 {pct(50):.0f} ms · p95 {pct(95):.0f} ms · p99 {pct(99):.0f} ms · "
      f"max {lat[-1] * 1000:.0f} ms · body {results[0][2]} B")
sys.exit(1 if fail else 0)
PY
