-- 0043__history_tail.sql — P6 spec 01 S2: the read path for a tenant that is writing.
--
-- The finding (P6 spec 01 S1, dev rig): a 30-day history read unions the
-- materialized hourly cagg with every raw row written since the cagg watermark.
-- With the 30-minute policy and end_offset 1 hour, that tail reached 609k-1.03M
-- rows under the Sustained rider, the read scanned all of it and discarded 100 %
-- of it (the read asset had 1 device; the tail belonged to the same tenant's
-- other 120 devices), and the door measured p95 28,629 ms with 8 client timeouts.
--
-- Two changes, both additive and reversible:
--   1) an index shaped for the tail scan (tenant + channel + time). The existing
--      readings_history_idx is (tenant_id, device_id, time DESC) and the planner
--      cannot use it for a channel-scoped range.
--   2) the tail shrinks: materialize every minute, including the current bucket
--      (end_offset 0), instead of every 30 minutes up to one hour ago.
--
-- Reversal (if ever needed): drop readings_history_channel_idx, then re-run
-- 0029's policy statements (remove + add with end_offset '1 hour',
-- schedule_interval '30 minutes'). This file is guarded, so re-applying is safe.
--
-- The index build is blocking inside _apply.sh's single transaction (psql -1) —
-- the migration law forbids CONCURRENTLY. At 5.4M rows it is a few seconds.

CREATE INDEX IF NOT EXISTS readings_history_channel_idx
    ON telemetry.readings (tenant_id, channel_key, time DESC);

SELECT remove_continuous_aggregate_policy('telemetry.readings_hourly', if_not_exists => true);

SELECT add_continuous_aggregate_policy('telemetry.readings_hourly',
    start_offset      => interval '30 days',
    end_offset        => interval '0 minutes',
    schedule_interval => interval '1 minute',
    if_not_exists     => true);
