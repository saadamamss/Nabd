# P6 spec 02 S1 — the connection baseline (P5 finding 2)

**Measured:** 2026-12-03 23:48–00:04 UTC (2026-12-04 local, +02) · tree `58049e5` (test-only diff vs `main` = `c98594f`)
· rig: `docker-compose.dev.yml` services up 4 h; Sustained rider + 15-reader storm on the dev laptop.
**Slices:** S1 only (read-only; no repo change, no commit). Numbers below are measured, never estimated.

## 1. Where the 25 comes from — not the repository

`docs/gate/2026-12-04-p6-s2-source.log` (19 lines, commands + output verbatim):

| Query | Result |
|---|---|
| `pg_settings` | `max_connections = 25`, **`source = configuration file`**, `sourcefile = /var/lib/postgresql/data/postgresql.conf` |
| `pg_settings` | `superuser_reserved_connections = 3` (`source = default`) · `shared_buffers = 32768` (= 256 MB, `configuration file`) |
| `docker inspect nabd-postgres .Config.Cmd` | `["postgres"]` — no `-c` |
| `grep -n "command:" docker-compose.dev.yml` | **no match** — the repo declares no ceiling anywhere |
| `show config_file` | `/var/lib/postgresql/data/postgresql.conf` — a path **inside the volume** |

The ceiling is a property of that one Docker volume. Proof of what a fresh volume carries: a scratch
container from the same image (`timescale/timescaledb:2.17.2-pg16`, no volume, no `command:`) answered

```
max_connections|100|configuration file
shared_buffers|379264|configuration file
superuser_reserved_connections|3|default
```

So `docker compose down -v` silently moves the ceiling **25 → 100** (and shared_buffers 256 MB → ~3 GB,
the image's init-time auto-tune for the host's RAM). The S6 number is not reproducible from the repository.

## 2. Demand at rest while the fleet writes (~2,000 rows/s)

`docs/gate/2026-12-04-p6-s2-pg_stat_activity.tsv` — one row per second, `pg_stat_activity`,
`backend_type = 'client backend'`, sampler's own backend excluded:

```
2026-12-03T23:51:56Z   total 15   active 1   idle 14
2026-12-03T23:51:57Z   total 15   active 1   idle 14
```

15 client backends at rest (8 room pools in ApiHost, the ingest door, 4 ProcessingHost shards and the
realtime `LISTEN`). Post-run, with the fleet stopped: **6** client backends (5 `nabd_app` + the sampler).

## 3. The storm — 500 requests × 15 concurrent, writing tenant

`docs/gate/2026-12-04-p6-s2-storm.log` (verbatim) + `spikes/load/api-official.log`:

| Fact | Measured |
|---|---|
| window | started `23:51:56Z` = fleet up + 60 s; ended `23:52:24Z` |
| request | `GET /api/v1/assets/54b8922b-…/history?channel=temperature`, last 30 d (writing tenant `2c42490f-…`) |
| workload written during it | **36,763** `load-%` rows in `[23:51:56, 23:52:24)` (≈1,313 rows/s — the fleet's own window average is diluted by the drain) |
| requests | 500 in 26.87 s (19 req/s) · **363 failures**, all HTTP 500 · 137 × 200 |
| latency (all 500) | p50 **115 ms** · p95 **3,179 ms** · p99 **4,341 ms** · max **6,177 ms** |
| refusals | **726** log lines contain `53300` = 363 exceptions × 2 lines (`SqlState` echoed); 0 pool timeouts, 0 other exception types |
| first refusal | **`23:51:58.009Z`** — 2.0 s after the storm started |
| last refusal | `23:52:22.566Z` |
| peak client backends | **21** (sampler max; 14 active, 12–13 of them executing `assets.asset_history(...)`, 7 idle) |
| peak `asset_history` queries executing | **13** |

The sampler's 1-second cadence missed the second of the first refusal (`:58`); at `:59` it saw 21 client
backends / 14 active / 12 history queries. The 15 storm workers were all issued from `23:51:56`; 12–13
held server connections and the rest churned through refusals.

## 4. The arithmetic the refusal confirms

`max_connections = 25` with `superuser_reserved_connections = 3` leaves **22 slots for non-superuser
roles** (`nabd_app` is not a superuser). During the storm the API held 21–22 `nabd_app` connections
(observed max 21 between samples) while the sampler's own **superuser** connection occupied one more slot;
the next `nabd_app` attempt was refused with

```
53300: remaining connection slots are reserved for roles with the SUPERUSER attribute
```

Every one of the 363 failures is that message — a server-side refusal, not an API pool wait
(`grep -c pool` = 0). This is the S6 failure reproduced at 15 readers, with the ceiling's provenance
pinned to the volume.

## 5. Limits of this measurement (stated, not hidden)

- **Sampling resolution:** 1 s; the exact instant of the first refusal falls between two samples.
- **The sampler's own connection** is a superuser connection inside the 25-slot budget; it reduces the
  non-superuser headroom by one while connected (matters at a 22-slot budget, will not matter at 100).
- **The storm disturbed ingestion.** The Sustained run it rode inside reported **1,986.8 rows/s**
  (1,190,648 window + 1,420 tail / 600 s) with **21,472 lost unique** publishes — below the 2,000 rows/s
  NFR-01 bar (the clean 2026-12-02 run was 2,010.6 rows/s / 7,416 lost). The 15 × 30-day history reads on
  the writing tenant cost the fleet throughput. This spec's number is the refusal count and the demand
  ceiling; NFR-01 was **not** re-measured cleanly here and must not be quoted from this run. Because the
  script exits 3 on a missed rate, the **EMQX deny-ledger check never ran** for this run — no deny claim
  is made either way.
- **Apparatus:** two gitignored rig scripts were added (`spikes/load/p6-s2-sampler.sh`,
  `spikes/load/p6-s2-baseline.sh`). No repository file changed.
- **15 readers on one door** (history, writing tenant) — the worst door for connection hold time. S3
  additionally storms `--door=status`; the peak is what S2's 10-per-pool cap must absorb.

## 6. What S2 must therefore declare

Postgres accepts 100 — a number the compose file writes (`command: -c max_connections=100 -c
superuser_reserved_connections=3 -c shared_buffers=256MB`), so `down -v` can no longer change it. The
eight API room pools carry `Maximum Pool Size=10` from `NABD_DB_MAX_POOL` (default 10) → 80 worst case,
leaving 20 for ingest, workers, `psql` and the sampler. At 15 concurrent readers one room can open at
most 10 connections and the other 5 wait **in the pool** — a queue, not a `53300`.
