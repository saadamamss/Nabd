# P6 spec 01 S1 — the history read-path baseline

**Environment: dev rig** (`dev-laptop`, 8 cores, 11 GB; Postgres in Docker with a 1 GiB cap,
`max_connections=100` declared by compose, every pool capped at 10). **Never staging.** Tree: `main` =
`c98594f` + P6 spec 02 (`fe4cd3b`, pool caps) — the read path is identical to `main`.

**Subject:** `GET /api/v1/assets/{id}/history?channel=temperature&from=…&to=…` on the tenant that is
**writing** — tenant `2c42490f-…` ("Gate b"), asset `54b8922b-…` (`gate-history`), 30-day window.
**Control:** tenant `cd0bc3a7-…` ("Gate read"), asset `2a081cee-…` (`gate-read`), last write 2026-12-02.

## Capture 0 — quiet, tail large (before any refresh)

Watermark `2026-12-03 04:00:00Z`; **tail = 2,171,414 raw rows**; total `telemetry.readings` 5,357,364.

| measurement | result |
|---|---|
| `assets.asset_history(...)`, 3 calls | **567 / 564 / 574 ms** |
| `EXPLAIN (ANALYZE, BUFFERS)`, hourly branch | **866.7 ms**, 29,593 buffers (4,950 hit / 24,643 read) |

**The plan is the finding:** `readings_history_idx` appears **0** times. The materialized side is index
scans on the cagg hypertable; the **real-time tail is two `Parallel Seq Scan`s** on the raw chunks —
`_hyper_1_42_chunk` (545,933 rows per worker) and `_hyper_1_40_chunk` (269,887 rows per worker) — filtered
by `tenant_id`, `channel_key` and `time_bucket(...)`. `readings_history_idx` is
`(tenant_id, device_id, time DESC)`: a channel-scoped range on a writing tenant cannot use it, so the
planner scans and filters. The tail is the cost, and it has no index of its own.

Evidence: `docs/gate/2026-12-04-p6-s1-quiet-prerefresh.log`.

## Capture 1 — quiet, tail empty (after `refresh_continuous_aggregate(NULL, NULL)`)

`CALL` took **2.2 s**; watermark moved to `2026-12-04 01:00:00Z`; **tail = 0**.

| measurement | result |
|---|---|
| `assets.asset_history(...)`, 3 calls | **10.6 ms** (one call shown; all three sub-20 ms) |
| door, 500 × 10 | 2.19 s wall, 229 req/s, **0 failures**, p50 **39 ms** / p95 **55 ms** / p99 **247 ms** |

Evidence: `docs/gate/2026-12-04-p6-s1-quiet-postrefresh.log`.

## Capture 2 — the non-writing control (quiet)

| measurement | result |
|---|---|
| door, 500 × 10, `gate-read` tenant | 2.13 s wall, 234 req/s, **0 failures**, p50 **39 ms** / p95 **53 ms** / p99 **190 ms** |

The control is fast because that tenant has written nothing since 2026-12-02: its tail is empty. This is
exactly why the 2026-11-25 gate run looked green.

Evidence: `docs/gate/2026-12-04-p6-s1-quiet-control.log`.

## Capture 3 — under the Sustained rider (the 28.8 s shape) — **reproduced**

Fleet up `01:00:45Z`, 120 devices, watermark `2026-12-04 01:00:00Z`. Driver
`spikes/load/p6-s1-s1.sh`; log `docs/gate/2026-12-04-p6-s1-storm.log`.

| at | tail | measurement |
|---|---|---|
| fleet+60 s | **121,407** | `asset_history` 3 calls: **377 / 322 / 325 ms** |
| fleet+301 s | **609,147** | `EXPLAIN (ANALYZE, BUFFERS)`: **646 ms**, temp 12,742/12,793 buffers, external sorts 10.6–12.3 MB per worker |
| door 500 × 10, fleet+302 s | 609k → 1.03 M | **600.57 s**, **8 failures** (HTTP code 0 = the client's 30 s timeout), p50 **7,818 ms**, **p95 28,629 ms**, p99 **30,031 ms**, max 30,034 ms |

**Against the P5 gate: p95 28,841 ms / 20 failures → p95 28,629 ms / 8 failures.** The finding reproduces
within 1 %.

**The plan under load changes shape but not cost.** At 609k the planner picks
`Parallel Index Scan using _hyper_1_42_chunk_readings_time_idx` with `Index Cond: time >= '2026-12-04
01:00:00'` — the **time-only** index — then filters by `tenant_id` and `channel_key` and discards almost
everything: 152,362 rows per worker × 4 workers = the whole tail, external-sorted into 12 MB of temp per
worker. At 2.17 M (Capture 0) it chose parallel seq scans on two chunks instead. Either way the tail is
read in full.

**The sharpest fact, and it reframes the finding:** `gate-history` has **one device**, and **0** of the
1,033,854 tail rows belong to it. The tail is the same tenant's *other* 120 devices, all on
`temperature`. So a dashboard read of an asset that is not itself writing pays for the entire unmaterialized
tail of its tenant — the rows it discards are 100 % of what it scans. This also means the proposed
`(tenant_id, channel_key, time)` index cannot narrow this tail: every row is already that tenant and that
channel. The **one-minute materialization is the lever**; the index is correct for the general case but
does nothing here. S2's decision rule still decides, and S3 stays the owner's gate if it misses.

**Limitation, not NFR-01:** the Sustained rider measured **1,723.1 rows/s / 179,486 lost**
(`REFEREE FAIL`) while the storm ran. Not a throughput measurement.

**0 × `53300`, 0 HTTP 500** in the API log for the whole window: the 8 failures are client-side 30 s
timeouts, not refusals — the connection budget from spec 02 held.
