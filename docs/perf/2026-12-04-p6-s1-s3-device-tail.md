# P6 spec 01 S3 — the tail bounded by device, re-measured

**Environment: dev rig** (same rig as `2026-12-04-p6-s1-history-baseline.md` and
`2026-12-04-p6-s1-s2-history-tail.md`). **Never staging.**
**Changes:** `0044__history_cleanup.sql` (drop the unused channel index, restore the 30-minute
policy) + `0045__history_tail_by_device.sql` (`asset_history`'s hourly branch: materialized prefix
before the cagg watermark, raw tail from the watermark forward **filtered to the asset's devices**).

## What changed, and why the shape is what it is

S1/S2 measured both of 0043's levers dead: the channel index had **0 scans** across 33 chunks
(141 MB) because every tail row already belonged to that tenant and that channel, and the
one-minute policy **never moved the watermark** because `readings_hourly` materializes whole
one-hour buckets. The read paid for its tenant's whole tail (1.03–2.03 M rows) and discarded
100 % of it; `gate-history` has one device.

S3 splits the real-time union by hand:

| side | rows read | index |
|---|---|---|
| prefix | `readings_hourly` strictly before the hourly cagg watermark (materialized by definition) | cagg's `(tenant_id, bucket)` |
| tail | `telemetry.readings` from the watermark forward, **only the asset's devices** and the channel | `readings_history_idx (tenant_id, device_id, time DESC)` |

The two sides are disjoint at the watermark, aggregated to one-hour rows with the same
`time_bucket` expression the cagg uses, then re-bucketed with the same weighted mean and real
counts. `AssetHistoryTests` keeps its assertions and gains one fact that pins the union
(materialized prefix + raw tail in one read, the other asset's tail rows excluded).

## First attempt — 0044 + 0045 (device-scoped tail only)

Log `docs/gate/2026-12-04-p6-s1-s3-storm.log`; driver `spikes/load/p6-s1-s3.sh`; rider
`spikes/load/s3-sustained.log`. Fleet up `02:14:33Z`, fleet+300 s tail **608,640**, watermark
`02:00:00Z`.

| measurement | S1 (before) | S2 (0043) | S3a (0044+0045) |
|---|---|---|---|
| function, 3 calls | 377 / 322 / 325 ms | 995 / 969 / 981 ms | **251 / 247 / 208 ms** |
| EXPLAIN of the hourly read | 646 ms | 1,187 ms | **120 ms** |
| door 500 × 10 | 600.6 s, 8 failures, p95 28,629 ms | 1,092 s, 243 failures, p95 30,032 ms | **139.3 s, 0 failures, p50 2,293 / p95 5,315 / p99 6,424 ms** |

**0 failures and 5.4× better than S1 — but NOT MET (p95 5,315 ms vs < 2,000).** The plan says why:
the tail side rides `readings_history_idx` and returns 0 rows in 0.06 ms (the asset has one device
and it is not the writing fleet), but the **prefix** still read `readings_hourly`, whose
`materialized_only=false` real-time union scanned the tenant's whole 608 k tail
(`Parallel Index Scan using readings_time_idx`, **93 ms for 0 rows**) before discarding it. The
device-scoped tail was fixed; the prefix was not. At 10 concurrent that residual 93 ms × parallel
workers became seconds.

## The completed shape — 0046 (materialized prefix)

`0046__history_materialized_prefix.sql` creates `telemetry.readings_hourly_materialized`, a stable
view over the cagg's materialization hypertable (schema/name resolved from the documented
`timescaledb_information.continuous_aggregates`), and points the hourly prefix at it. The cagg stays
`materialized_only=false` on purpose — the platform console's 24 h total needs the live hour; only this
read path opts out. Same 686 rows: **2.0 ms** direct (vs 93 ms through the real-time union), and the
function alone measured **12.9 ms** warm on the 788 k tail with the fleet stopped.

## Re-measure (500 × 10, writing tenant, under Sustained) — 0046

Log `docs/gate/2026-12-04-p6-s1-s3b-storm.log`; driver `spikes/load/p6-s1-s3.sh`; rider
`spikes/load/s3b-sustained.log`. Fleet up `02:28:04Z`, fleet+301 s tail **1,716,640** (2.8× S1's
609 k), watermark `02:00:00Z`.

| measurement | S1 | S2 (0043) | S3a (0045) | **S3b (0046)** |
|---|---|---|---|---|
| tail at the sample | 609,147 | 1,156,074 | 608,640 | **1,716,640** |
| function, 3 calls | 322–377 ms | 969–995 ms | 208–251 ms | **71 / 18 / 13 ms** |
| EXPLAIN of the hourly read | 646 ms | 1,187 ms | 120 ms | **2.843 ms** |
| door 500 × 10 | 600.6 s, 8 failures, p95 28,629 ms | 1,092 s, 243 failures, p95 30,032 ms | 139.3 s, 0 failures, p95 5,315 ms | **5.79 s, 0 failures, p50 106 / p95 164 / p99 453 / max 460 ms** |

**Verdict: MET.** p95 **164 ms** against the < 2,000 ms bar, 0 failures, at a tail 2.8× the one that
produced 28.6 s in S1. The tail scan uses `readings_history_idx` (the plan shows it; `idx_scan` rose
**+474** during the storm) and the real-time union is gone from the path: `readings_time_idx` rose only
**+50**, against **+13,932** in the S2 run. **0 × `53300` and 0 `fail:` entries in the API log.**

**What the number does and does not say.** The read asset (`gate-history`) has one device and that device
is not among the tenant's 120 writing fleet devices, so the device-scoped tail returned **0 rows**; the
686 points all come from the materialized prefix. The 1.72 M tail in the same tenant is exactly what the
read no longer pays for. A read of an asset that is itself writing still pays for that asset's own rows —
that is the data it is asked to aggregate, not the tenant-wide tail. This is the P5 gate's shape and the
S1 reframing's shape; it is not a claim about a single device writing at fleet rate.

## Control (non-writing tenant, 500 × 10)

`docs/gate/2026-12-04-p6-s1-s3b-control.log`, load 2.37 (rig rule: never measure within ~5 min of a
storm), `02:40:50Z`:

```
500 requests · 10 concurrent · 2.34 s · 214 req/s · failures 0
p50 40 ms · p95 65 ms · p99 270 ms · max 291 ms
```

Inside the 250 ms bar, and statistically the same as the 56 ms measured after S2. The migration did not
slow the quiet tenant.

**Side observation, not an NFR-01 measurement:** the Sustained rider under this storm reported
**2,020.2 rows/s, 620 lost, `sustained bar: MET`** — the first rider in this spec to meet the bar. In S1/S2
the storm occupied 139–600 s of the 600 s flight and starved ingest; here it lasted 5.8 s. Do not cite it
as the NFR-01 row; that belongs to P4 spec 13's dedicated run.

## Control (non-writing tenant, 500 × 10)

_To be filled._

## The cancellation 500

Recorded from S2's storm (44 of 243 failures were HTTP 500, `ObjectDisposedException:
NpgsqlTransaction`). Fixed in this slice: `AssetsDb.RollbackQuietlyAsync` + the reader's
cancellation branch, with `DbRollbackTests` proving a real command timeout no longer masks the
first failure. A caller-aborted request still rethrows `OperationCanceledException` to the
pipeline instead of touching the cancelled token again.
