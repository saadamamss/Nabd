# P6 spec 01 S2 — the tail lever applied and re-measured

**Environment: dev rig** (same rig as `2026-12-04-p6-s1-history-baseline.md`). **Never staging.**
**Change:** `db/migrations/0043__history_tail.sql` (commit `d07dcaa`), 1 migration, 0 product code.

## What was applied

| item | value |
|---|---|
| index | `readings_history_channel_idx (tenant_id, channel_key, time DESC)` |
| policy | job `1002`, `schedule_interval 00:01:00`, `end_offset 00:00:00`, `start_offset 30 days` (job `1000`, 30 min, removed) |
| apply | `_apply.sh` → 13.4 s, `ALL MIGRATIONS GREEN` |

**Numbering:** the spec said `0033`; the tree is at `0042`, so the file is `0043`. Placeholder, content
unchanged.

## The structural limit found before the storm

Job 1002 ran at `01:25:36Z` in **45 ms** with `last_run_status = Success`, and neither the watermark
(`01:00:00Z`) nor the tail (1,033,854) moved. `readings_hourly` buckets are one hour; a refresh
materializes **whole buckets**, so the watermark can only sit on a completed bucket boundary. A
one-minute schedule therefore **cannot** shrink the tail below "writes since the last hour boundary" —
it only materializes completed hours promptly (1 min instead of up to 1.5 h). This is S2's structural
limit, measured before the re-measure rather than discovered after it.

## Re-measure (500 × 10, writing tenant, under Sustained) — **NOT MET**

Log `docs/gate/2026-12-04-p6-s1-s2-storm.log`; driver `spikes/load/p6-s1-s2.sh`; rider
`spikes/load/s2-sustained.log`.

| measurement | S1 (before) | S2 (after `0043`) |
|---|---|---|
| tail at fleet+60 s | 121,407 → 609,147 at +301 s | **1,156,074** at +61 s |
| function, 3 calls | 377 / 322 / 325 ms | **995 / 969 / 981 ms** |
| EXPLAIN, hourly branch | 646 ms | **1,187 ms** (5 workers × 232,567 rows) |
| door 500 × 10 | 600.57 s, **8** failures, p50 7,818 / p95 **28,629** ms | **1,092.38 s, 243 failures**, p50 **28,714** / p95 **30,032** / p99 30,153 ms |
| new index used | — | **0 scans** (141 MB built) |

**Verdict: NOT MET, and worse than the baseline — with a confound that must be stated.** The tail was
**1.9× larger** than S1's (1.16 M vs 609 k) because the hour bucket had been accumulating since `01:00Z`,
so the door was measured under a heavier condition, not an equal one. Per row the cost is unchanged
(995 ms / 1.16 M ≈ 0.86 µs vs 646 ms / 609 k ≈ 1.06 µs): **neither change moved the mechanism.** The
superlinear door latency (28.7 s p50 for a ~1 s query) is 10 concurrent readers × 5 parallel workers on
8 cores fighting over temp sorts.

**The two changes, judged on their own:**

1. **The index is unused.** `pg_stat_user_indexes` over all 33 chunks: `readings_history_channel_idx`
   **0 scans / 0 tuples**, 141 MB. `readings_time_idx` did the work: **13,932 scans, 1.44 B tuples**. The
   planner never picks the new index for this query — every tail row is already that tenant and that
   channel, so it narrows nothing, exactly as the S1 evidence predicted.
2. **The policy cannot shrink the tail.** Job 1002 ran successfully every minute and did nothing
   (watermark pinned at the hour boundary). A one-minute schedule on a one-hour bucket is a no-op until
   the bucket completes.

**A separate defect surfaced by the load, not fixed here:** **44 of the 243 failures were HTTP 500s** —
`System.ObjectDisposedException: NpgsqlTransaction` ← `OperationCanceledException: Query was cancelled`
← `TimeoutException: Timeout during reading attempt`. When a client abandons a slow history request, the
cancellation path throws instead of returning cleanly. The other 199 failures are the storm client's own
30 s timeout (code 0). **0 × `53300`** — the connection budget from spec 02 still holds; the 44 × 500 are
the cancellation path above, not refusals. (The API log records them as 44 `fail:` entries; it never logs
an HTTP status line, so `grep "HTTP/1.1 500"` is 0 and would be a wrong count.)

**The control, and a hypothesis I had to kill.** The non-writing control measured **p95 1,394 / 1,543 /
1,494 ms** on three consecutive runs — a 26× regression against the 53 ms it measured before the change. I
suspected the one-minute policy job and paused it (`alter_job(1002, scheduled => false)`): the control
returned to **p50 43 / p95 58 ms**. That looked decisive — and it was wrong. **Re-enabling the job and
re-measuring gave p50 40 / p95 56 ms.** The three slow runs were residual load from the storm the rig had
just finished (load average 4–12, decaying); the pause merely coincided with it settling. **The control is
not regressed by the migration** — 56 ms, inside the 250 ms bar. Recorded because the wrong conclusion was
one line away from being written as a finding.

**Limitation, not NFR-01:** the rider measured **1,655.8 rows/s / 247,594 lost** while the storm ran.

**What the numbers say S3 must be:** the tail has to be bounded by **device** — `readings_history_idx
(tenant_id, device_id, time DESC)` is the index the planner actually uses (657 scans) and the read asset
has one device — not by tenant+channel, which is what `0043` added and what measured 0 scans.
