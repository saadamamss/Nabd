-- 0044__history_cleanup.sql — P6 spec 01 S3 prelude: undo 0043's two dead levers.
--
-- Measured before this file (docs/perf/2026-12-04-p6-s1-s2-history-tail.md):
--   * readings_history_channel_idx (tenant, channel, time) was never chosen:
--     0 scans / 0 tuples across all 33 chunks, 141 MB on disk. Every tail row is
--     already that tenant and that channel, so the index narrows nothing.
--   * the 1-minute refresh policy never moved the watermark: a continuous
--     aggregate materializes whole buckets, and readings_hourly's bucket is one
--     hour, so the tail cannot shrink below "writes since the last hour
--     boundary". The schedule only changes how promptly a completed hour lands.
--
-- S3 bounds the tail by DEVICE instead (readings_history_idx already exists:
-- tenant_id, device_id, time DESC — the index the planner used, 657 scans), so
-- the channel index goes and the policy returns to the 0029 cadence.
--
-- Reversal: re-create the index and re-run 0043's policy statement.

DROP INDEX IF EXISTS telemetry.readings_history_channel_idx;

SELECT remove_continuous_aggregate_policy('telemetry.readings_hourly', if_exists => true);

SELECT add_continuous_aggregate_policy('telemetry.readings_hourly',
    start_offset      => interval '30 days',
    end_offset        => interval '1 hour',
    schedule_interval => interval '30 minutes',
    if_not_exists     => true);
