-- 0045__history_tail_by_device.sql — P6 spec 01 S3 (finding 1, plan/09 §9).
--
-- What S1/S2 measured (dev rig, 120-device fleet, 500x10 door storm):
--   * asset_history's hourly branch reads telemetry.readings_hourly, which is
--     materialized_only=false: TimecaleDB unions the materialized rows with the
--     raw rows after the watermark. The union has no device predicate, so every
--     read scanned the tenant's whole unmaterialized tail and then discarded all
--     of it (the read asset had one device; the tail belonged to its 120 peers).
--   * at a ~1.16M-row tail that was p95 30s with 243 failures; the channel index
--     measured 0 scans, and the 1-minute policy could not materialize a partial
--     hour.
--
-- S3 splits the union explicitly, the way the owner chose:
--   prefix = readings_hourly rows strictly before the hourly cagg watermark
--            (materialized by definition),
--   tail   = telemetry.readings rows from the watermark forward, filtered to the
--            asset's own devices AND channel.
-- The tail then rides readings_history_idx (tenant_id, device_id, time DESC),
-- which is the index the planner actually chose (657 scans) — one device's rows
-- instead of its tenant's million.
--
-- Correctness: the two sides are disjoint by construction (watermark boundary),
-- each is aggregated to one-hour rows with the same time_bucket expression the
-- cagg uses, and the outer query re-buckets them to v_width with the same
-- weighted mean and real counts. No assertion in AssetHistoryTests changed.
--
-- Boundary note: the watermark comes from
-- _timescaledb_functions.cagg_watermark + _timescaledb_catalog.continuous_agg,
-- which are TimescaleDB internals, not a public API. This function is
-- SECURITY DEFINER and runs as the migration owner, so the app never touches
-- them; the image is pinned (2.17.2-pg16, 0029). The S1 slice named this
-- function explicitly, and S3 must be able to show where the boundary is.
--
-- Scope note: the daily branch (>30 days) still uses the cagg's real-time union.
-- It has the same shape of problem with a 1-2 day tail, but it was not measured;
-- it is recorded as an open item in phases/P6/NOTES.md rather than rewritten
-- blind.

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
                    -- materialized prefix: strictly before the cagg watermark
                    SELECT h.bucket,
                           h.min_v, h.max_v, h.avg_v, h.total
                      FROM telemetry.readings_hourly h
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
