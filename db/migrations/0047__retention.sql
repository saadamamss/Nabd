-- 0047__retention.sql — P7 spec 04 S2: the retention the privacy page promises.
--
-- NFR-11: raw readings live 180 days; aggregates live longer. Three tables hold
-- short-lived data, but only one of them is a hypertable, so the job arrives in
-- two shapes and the reason is measured, not stylistic:
--
--   telemetry.readings     hypertable (0003)              → Timescale's own drop
--                                                           policy, 180 days
--   telemetry.raw_rejects  plain table (0019: "forensics,
--                          not a time series")             → house prune, 30 days
--   telemetry.rules_outbox plain table (0033: a transport
--                          queue, not history)             → house prune, 7 days
--
-- add_retention_policy() refuses the plain two — "is not a hypertable or a
-- continuous aggregate", measured on 2.17.2-pg16 on 2026-12-07 — so they get
-- one daily job over one function with the same two windows. The deviation from
-- D5 is recorded in phases/P7/04-terms-privacy-and-data-rights.md.
--
-- What is NOT dropped, on purpose:
--   • telemetry.device_status — current state, one row per device; it is removed
--     with its tenant (S3), not by age.
--   • the aggregates — readings_hourly / readings_daily keep their materialized
--     buckets; a raw drop policy on the hypertable never reaches them (fact 5).
--
-- Idempotent by construction: add_retention_policy(if_not_exists), a guard on the
-- job lookup (add_job has no if_not_exists in 2.17.2), CREATE OR REPLACE.
-- Re-applying the file changes nothing (fact 6).
--
-- No BEGIN/COMMIT: the runner's `psql -1` and the suite's fixture already wrap the
-- file in one transaction; a nested BEGIN only warns. The numbers are the promise,
-- so changing one is a new file — never an edit here.

SELECT public.add_retention_policy(
    'telemetry.readings',
    drop_after    => interval '180 days',
    if_not_exists => true);

-- The two plain tables' prune. Runs as the job owner (nabd), explicitly definer so
-- the delete does not depend on whoever the job ends up owned by.
CREATE OR REPLACE FUNCTION telemetry.prune_short_lived()
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = telemetry, pg_temp
AS $$
DECLARE
    v_rejects bigint;
    v_outbox  bigint;
BEGIN
    -- forensics can hold a device's verbatim payload bytes (0019)
    DELETE FROM telemetry.raw_rejects WHERE time < now() - interval '30 days';
    GET DIAGNOSTICS v_rejects = ROW_COUNT;

    -- a ticket that sat a week was never drained; keeping it only misleads
    DELETE FROM telemetry.rules_outbox WHERE created_at < now() - interval '7 days';
    GET DIAGNOSTICS v_outbox = ROW_COUNT;

    RAISE NOTICE 'retention: raw_rejects %, rules_outbox %',
        v_rejects, v_outbox;
END;
$$;

REVOKE ALL ON FUNCTION telemetry.prune_short_lived() FROM PUBLIC;
REVOKE ALL ON FUNCTION telemetry.prune_short_lived() FROM nabd_app;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
          FROM timescaledb_information.jobs
         WHERE proc_schema = 'telemetry'
           AND proc_name   = 'prune_short_lived')
    THEN
        PERFORM public.add_job(
            'telemetry.prune_short_lived',
            schedule_interval => interval '1 day');
    END IF;
END $$;
