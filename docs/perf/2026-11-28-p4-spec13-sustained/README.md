# P4 spec 13 — NFR-01 referee with the drainer running (2026-11-28)

**GREEN — 2,000.2 rows/s sustained × 600 s, 100.0000% delivery, zero loss, drainer idle and healthy.**
This is spec 13's step 6 / DoD box 5: the official harness, unchanged, against the tree that
carries S1 + S2 + S3 (`9fd9904`, branch `ferry-p4-spec13-alert-lifecycle-closure`).

## What changed since the 2026-11-17 green run

| Thing | 2026-11-17 | Today |
|---|---|---|
| Tree | P4 spec 01 (batching sink) | spec 13 S3 — the same sink **plus** the full P4 vertical (rules engine, alerting, notifications, offline watchdog) and the `RulesOutboxWorker` (250 ms poll, batch 100, prune 24 h) |
| Fleet | seeded 119 devices, tenant `2a667237…` | **the dev DB was rebuilt after 2026-11-17 and that tenant was gone**; the fleet was re-seeded from the surviving `spikes/load/devices.tsv` (same 119 device ids + tokens, same `fridge` template) |
| Harness | `spikes/load/run-sustained.sh` | **the same script, not edited** |

The re-seed was proven before the run: a single seeded device published 3 s at 20/s → **59/59
readings stored, 0 `raw_rejects`**, on 4/4 subscribed consumer shards with the authz door
answering `allow`. (`devices.tsv` is gitignored; nothing secret entered this directory.)

## The run

- Command: `bash spikes/load/run-sustained.sh` (script stdout: `referee-run-GREEN.log`)
- Hosts: ApiHost then EMQX restart then ProcessingHost (the L1 boot-order law), both Debug, `--no-build`
- Broker: EMQX 5.8.6 at its container IP `172.18.0.3:1883` (docker-proxy bypassed)
- DB: `timescale/timescaledb:2.17.2-pg16`, container `nabd-postgres` (1 GiB cap)
- Profile: 12 processes × 10 devices = 119 devices (99 × 20/s + 20 × 1/s), `steady`, grid anchored,
  `--dup 1` (no rider)
- Window: `2026-11-28T12:43:50+02:00 → 12:53:50+02:00` (600 s)

| Measure | Value |
|---|---|
| published copies (PUBACKed ledger lines) | 1,200,118 |
| published unique | 1,200,118 |
| stored in window | 1,198,218 |
| drain tail `[END, END+31)` | 1,901 |
| **stored total** | **1,200,119** |
| dup rows | **0** |
| lost unique | 0 (stored total − unique = **−1**, the boundary straggler) |
| **sustained rate** | **2,000.2 rows/s** ((window + tail) ÷ 600) |
| latency p50 / p95 / p99 | 0.008 / 0.024 / 0.045 s |
| raw_rejects | 0 |
| EMQX delivered (4 shards) | 300,026 / 300,027 / 300,033 / 300,033 — dropped 0 |
| EMQX deny ledger | `publish.auth_error=0`, `authorization.deny=0` |
| PH RSS | 63,532 → 119,956 kB |
| outbox after the run | **0 rows** |

The drainer's own boot line is in `ph-boot.log`:
`rules outbox drain: every 250ms, batch 100, prune 24h`. It logged no drain and no prune —
correct: MQTT writes no tickets (`StoreFlushAsync` untouched, fact 18), so the outbox stayed
empty and the detector only paid its 250 ms `SELECT` (4/s) during the flight.

## Honesty notes

- The totals are bit-for-bit close to the 2026-11-17 run **by construction**: the anchored grid
  publishes a fixed 1,200,000 points and the kill lands on the grid, so the window/tail split is
  deterministic to a row or two. This is a rerun, not a re-derivation.
- The harness does **not** measure the outbox under HTTP load, and no pidstat was taken this run.
- The identical 2,000.2 is knife-edge by the harness's own law (stored == delivered); a real loss
  of 1,200 rows would fail it.
- PH RSS grew by ~56 MB (vs ~36 MB on 2026-11-17): the full P4 vertical plus the drainer now run
  in the process. Still ~120 MB, no leak signal over 600 s.
