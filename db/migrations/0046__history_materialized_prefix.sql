-- 0046__history_materialized_prefix.sql — P6 spec 01 S3, completed.
--
-- The first S3 measurement (0044 + 0045) brought the door to 0 failures and
-- p95 5,315 ms, but the plan showed the *prefix* read still paying for the
-- cagg view's real-time union: `readings_hourly` is materialized_only=false,
-- so `SELECT ... FROM readings_hourly WHERE bucket < watermark` still scans the
-- tenant's whole raw tail (Parallel Index Scan on readings_time_idx, 93 ms for
-- 0 rows) before discarding it. The device-scoped tail was fixed; the prefix
-- was not.
--
-- This file makes the prefix genuinely materialized:
--   1) a stable view over the cagg's materialization hypertable, whose
--      schema/name come from the documented
--      timescaledb_information.continuous_aggregates view;
--   2) asset_history's hourly prefix reads that view (2.0 ms for the same 686
--      rows, measured on the dev rig) instead of the real-time cagg view.
--
-- The cagg itself stays materialized_only=false on purpose: the platform
-- console's 24 h total needs the live hour. Only this read path opts out.
--
-- Internal dependency: the view wraps _timescaledb_internal._materialized_*,
-- an implementation object, resolved by name at migration time. The image is
-- pinned (2.17.2-pg16, 0029) and the name is re-resolved on every rebuild
-- because the migrations re-run from scratch.

DO $$
DECLARE
    s text;
    n text;
BEGIN
    SELECT ca.materialization_hypertable_schema, ca.materialization_hypertable_name
      INTO s, n
      FROM timescaledb_information.continuous_aggregates ca
     WHERE ca.view_name = 'readings_hourly';

    IF n IS NULL THEN
        RAISE EXCEPTION 'readings_hourly continuous aggregate not found';
    END IF;

    EXECUTE format(
        'CREATE OR REPLACE VIEW telemetry.readings_hourly_materialized AS SELECT * FROM %I.%I',
        s, n);
END $$;

REVOKE ALL ON telemetry.readings_hourly_materialized FROM PUBLIC;
REVOKE ALL ON telemetry.readings_hourly_materialized FROM nabd_app;

CREATE OR REPLACE FUNCTION assets.asset_history(
    p_tenant  uuid,
    p_asset   uuid,
    p_channel text,
    p_from    timestamptz,
    p_to      timestamptz)
RETURNS TABLE (state text, source text, bucket_seconds int, points jsonb)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = assets, telemetry, pg_temp
AS $$
DECLARE
    v_span     double precision;
    v_template uuid;
    v_channel  text := btrim(coalesce(p_channel, ''));
    v_base     int;
    v_source   text;
    v_width    int;
    v_wm       timestamptz;
BEGIN
    IF p_from IS NULL OR p_to IS NULL
       OR p_from >= p_to
       OR (p_to - p_from) > interval '366 days' THEN
        RETURN QUERY SELECT 'invalid_range'::text, NULL::text, NULL::int, NULL::jsonb;
        RETURN;
    END IF;

    SELECT a.template_id INTO v_template
      FROM assets.assets a
     WHERE a.id = p_asset AND a.tenant_id = p_tenant;

    IF v_template IS NULL THEN
        RETURN QUERY SELECT 'not_found'::text, NULL::text, NULL::int, NULL::jsonb;
        RETURN;
    END IF;

    IF v_channel = '' OR NOT EXISTS (
        SELECT 1
          FROM assets.channel_definitions cd
         WHERE cd.template_id = v_template
           AND cd.key = v_channel) THEN
        RETURN QUERY SELECT 'unknown_channel'::text, NULL::text, NULL::int, NULL::jsonb;
        RETURN;
    END IF;

    v_span := EXTRACT(EPOCH FROM (p_to - p_from));

    IF v_span <= 86400 THEN
        v_source := 'raw';    v_base := 1;
    ELSIF v_span <= 2592000 THEN
        v_source := 'hourly'; v_base := 3600;
    ELSE
        v_source := 'daily';  v_base := 86400;
    END IF;

    v_width := v_base * GREATEST(1, CEIL(v_span / (1500.0 * v_base)))::int;

    IF v_source = 'raw' THEN
        RETURN QUERY
        SELECT 'ok'::text, 'raw'::text, v_width,
               COALESCE(jsonb_agg(jsonb_build_object(
                   't', b.bucket, 'min', b.min_v, 'max', b.max_v,
                   'avg', b.avg_v, 'n', b.n) ORDER BY b.bucket), '[]'::jsonb)
          FROM (
            SELECT public.time_bucket(make_interval(secs => v_width), r.time, 'UTC'::text) AS bucket,
                   min(r.value) AS min_v,
                   max(r.value) AS max_v,
                   avg(r.value) AS avg_v,
                   count(*)    AS n
              FROM telemetry.readings r
              JOIN assets.devices d ON d.id = r.device_id AND d.tenant_id = p_tenant
             WHERE r.tenant_id = p_tenant
               AND d.asset_id = p_asset
               AND r.channel_key = v_channel
               AND r.time >= p_from AND r.time < p_to
             GROUP BY 1
          ) b;
    ELSIF v_source = 'hourly' THEN
        -- The materialized prefix ends at the watermark; everything from it
        -- forward is raw. The read asset's own devices bound both sides.
        SELECT to_timestamp(
                   _timescaledb_functions.cagg_watermark(ca.mat_hypertable_id)::double precision
                   / 1000000.0)
          INTO v_wm
          FROM _timescaledb_catalog.continuous_agg ca
         WHERE ca.user_view_name = 'readings_hourly';

        v_wm := COALESCE(v_wm, '-infinity'::timestamptz);

        RETURN QUERY
        SELECT 'ok'::text, 'hourly'::text, v_width,
               COALESCE(jsonb_agg(jsonb_build_object(
                   't', b.bucket, 'min', b.min_v, 'max', b.max_v,
                   'avg', b.avg_v, 'n', b.n) ORDER BY b.bucket), '[]'::jsonb)
          FROM (
            SELECT public.time_bucket(make_interval(secs => v_width), u.bucket, 'UTC'::text) AS bucket,
                   min(u.min_v) AS min_v,
                   max(u.max_v) AS max_v,
                   sum(u.avg_v * u.total) / NULLIF(sum(u.total), 0) AS avg_v,
                   sum(u.total) AS n
              FROM (
                    -- materialized prefix: strictly before the cagg watermark,
                    -- read from the materialization hypertable (no real-time union)
                    SELECT h.bucket,
                           h.min_v, h.max_v, h.avg_v, h.total
                      FROM telemetry.readings_hourly_materialized h
                     WHERE h.tenant_id = p_tenant
                       AND h.channel_key = v_channel
                       AND h.bucket >= public.time_bucket(make_interval(secs => v_width), p_from, 'UTC'::text)
                       AND h.bucket <  p_to
                       AND h.bucket <  v_wm
                       AND h.device_id IN (
                           SELECT d.id FROM assets.devices d
                            WHERE d.tenant_id = p_tenant AND d.asset_id = p_asset)
                    UNION ALL
                    -- raw tail: from the watermark forward, one hour per row group
                    SELECT public.time_bucket(make_interval(secs => 3600), r.time, 'UTC'::text) AS bucket,
                           min(r.value) AS min_v,
                           max(r.value) AS max_v,
                           avg(r.value) AS avg_v,
                           count(*)    AS total
                      FROM telemetry.readings r
                     WHERE r.tenant_id = p_tenant
                       AND r.channel_key = v_channel
                       AND r.time >= v_wm AND r.time < p_to
                       AND r.device_id IN (
                           SELECT d.id FROM assets.devices d
                            WHERE d.tenant_id = p_tenant AND d.asset_id = p_asset)
                     GROUP BY 1
              ) u
             GROUP BY 1
          ) b;
    ELSE
        RETURN QUERY
        SELECT 'ok'::text, 'daily'::text, v_width,
               COALESCE(jsonb_agg(jsonb_build_object(
                   't', b.bucket, 'min', b.min_v, 'max', b.max_v,
                   'avg', b.avg_v, 'n', b.n) ORDER BY b.bucket), '[]'::jsonb)
          FROM (
            SELECT public.time_bucket(make_interval(secs => v_width), g.bucket, 'UTC'::text) AS bucket,
                   min(g.min_v) AS min_v,
                   max(g.max_v) AS max_v,
                   sum(g.avg_v * g.total) / NULLIF(sum(g.total), 0) AS avg_v,
                   sum(g.total) AS n
              FROM telemetry.readings_daily g
              JOIN assets.devices d ON d.id = g.device_id AND d.tenant_id = p_tenant
             WHERE g.tenant_id = p_tenant
               AND d.asset_id = p_asset
               AND g.channel_key = v_channel
               AND g.bucket >= public.time_bucket(make_interval(secs => v_width), p_from, 'UTC'::text)
               AND g.bucket <  p_to
             GROUP BY 1
          ) b;
    END IF;
END;
$$;

REVOKE ALL ON FUNCTION assets.asset_history(uuid, uuid, text, timestamptz, timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION assets.asset_history(uuid, uuid, text, timestamptz, timestamptz) TO nabd_app;
