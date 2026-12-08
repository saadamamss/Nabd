-- scripts/export-tenant.sql — P7 spec 04 S4: export ONE tenant as CSV files.
--
-- The owner runs it through the wrapper:
--     bash scripts/export-tenant.sh <tenant-uuid> [outdir]
--
-- or by hand, which is what the wrapper does:
--     docker exec -e PGOPTIONS="-c nabd.tenant=<uuid> -c nabd.export_dir=/tmp/nabd-export" \
--       nabd-postgres psql -U nabd -d nabd -1 -v ON_ERROR_STOP=1 -f - < scripts/export-tenant.sql
--
-- WHY SESSION SETTINGS AND NOT `psql -v`: same reason as the erasure script (D12) — the suite must run
-- THIS file, byte for byte, from Npgsql. A psql-only `:'tenant'` is not SQL, so a test would have to
-- rewrite the shipped text and would prove a copy.
--
-- WHY SERVER-SIDE COPY AND NOT `\copy` (D13): `\copy` is a psql meta-command, so the suite could not run
-- this file at all, and `COPY … TO STDOUT` cannot live inside a script whose result is a statement. So each
-- module is written by the database process into `nabd.export_dir`, which therefore MUST already exist —
-- SQL cannot mkdir; the wrapper creates it and copies the files out. FILES ARE NOT TRANSACTIONAL: a failed
-- run can leave partial CSVs, which is why the manifest is written LAST (its absence means "incomplete")
-- and the wrapper deletes the directory on any exit.
--
-- WHAT IT WRITES (his 8-module list, 2026-12-08):
--   01 tenant + users (roles joined into one column, one row per user)   -- no password_hash
--   02 assets
--   03 devices (+ their current device_status)                            -- no token_hash
--   04 rules (+ their mute windows as one column)
--   05 readings, ONE FILE PER UTC MONTH that has data
--   06 alerts (+ their events and notification rows as two JSON columns)
--   07 feedback
--   08 notification channels                                              -- no link_code_hash
--   +  manifest.csv — every file with its row count, the tenant check, and the exclusions WITH REASONS
--
-- THE WALL (D14): every BASE TABLE carrying a tenant_id column must be either exported or excluded with a
-- reason recorded in the manifest. Anything else aborts the run and is named — "full export" means
-- classified, not whatever we remembered.
--
-- WHAT IT DOES NOT DO: no delivery, no encryption, no PDF, no schedule, no in-product button (UC-10 is V1).
-- Run as the owner (`nabd`): the app role would see zero rows through RLS.

DO $export$
DECLARE
    raw_tenant  text := NULLIF(current_setting('nabd.tenant', true), '');
    dir         text := NULLIF(current_setting('nabd.export_dir', true), '');
    tenant      uuid;
    found       int;
    stamp       text;
    prefix      text;

    -- the modules the tenant receives; {tenant} is replaced with a quoted uuid literal
    modules     text[][] := ARRAY[
        ARRAY['01-tenant-users', $q$
            SELECT 'tenant' AS record_type, t.id, t.name, t.slug, NULL::text AS email,
                   NULL::text AS display_name, t.locale,
                   NULL::text AS roles, t.created_at
              FROM identity.tenants t
             WHERE t.id = {tenant}
            UNION ALL
            SELECT 'user', u.id, NULL, NULL, u.email::text, u.display_name, u.locale,
                   (SELECT string_agg(ur.role_code, ' ' ORDER BY ur.role_code)
                      FROM identity.user_roles ur WHERE ur.user_id = u.id),
                   u.created_at
              FROM identity.users u
             WHERE u.tenant_id = {tenant}
             ORDER BY record_type, created_at
        $q$],
        ARRAY['02-assets', $q$
            SELECT a.id, a.name, t.key AS template_key, a.location, a.notes,
                   a.is_active, a.created_at
              FROM assets.assets a
              LEFT JOIN assets.asset_type_templates t ON t.id = a.template_id
             WHERE a.tenant_id = {tenant}
             ORDER BY a.name, a.id
        $q$],
        ARRAY['03-devices', $q$
            SELECT d.id, d.asset_id, a.name AS asset_name, t.key AS template_key, d.name,
                   d.is_active, d.token_issued_at, d.token_revoked_at,
                   s.last_seen_at, s.last_event_time
              FROM assets.devices d
              LEFT JOIN assets.assets a ON a.id = d.asset_id
              LEFT JOIN assets.asset_type_templates t ON t.id = d.template_id
              LEFT JOIN telemetry.device_status s ON s.device_id = d.id
             WHERE d.tenant_id = {tenant}
             ORDER BY a.name, d.name, d.id
        $q$],
        ARRAY['04-rules', $q$
            SELECT r.id, r.device_id, d.name AS device_name, r.rule_type, r.channel_key,
                   r.threshold_low, r.threshold_high, r.severity, r.duration_seconds,
                   r.cooldown_minutes, r.offline_after_minutes, r.enabled,
                   (SELECT string_agg(m.day_of_week || ':' || m.start_minute || '-' || m.end_minute,
                                      ' ' ORDER BY m.day_of_week, m.start_minute)
                      FROM rules.mute_windows m WHERE m.rule_id = r.id) AS mute_windows
              FROM rules.rules r
              LEFT JOIN assets.devices d ON d.id = r.device_id
             WHERE r.tenant_id = {tenant}
             ORDER BY d.name, r.rule_type, r.id
        $q$],
        ARRAY['06-alerts', $q$
            SELECT al.id, al.asset_id, a.name AS asset_name, al.rule_id, al.type, al.severity,
                   al.status, al.opened_at, al.acknowledged_at, al.resolved_at,
                   al.title::text AS title, al.detail::text AS detail,
                   (SELECT jsonb_agg(jsonb_build_object(
                               'at', e.at, 'event', e.event, 'actor', e.actor_user_id,
                               'reason', e.reason, 'detail', e.detail) ORDER BY e.at)
                      FROM alerting.alert_events e WHERE e.alert_id = al.id)::text AS events,
                   (SELECT jsonb_agg(jsonb_build_object(
                               'channel', l.channel, 'recipient', l.recipient, 'status', l.status,
                               'sent_at', l.sent_at, 'attempts', l.attempts, 'error', l.error,
                               'locale', l.locale, 'template', l.template_key) ORDER BY l.sent_at)
                      FROM alerting.notification_log l WHERE l.alert_id = al.id)::text AS notifications
              FROM alerting.alerts al
              LEFT JOIN assets.assets a ON a.id = al.asset_id
             WHERE al.tenant_id = {tenant}
             ORDER BY al.opened_at DESC, al.id
        $q$],
        ARRAY['07-feedback', $q$
            SELECT f.id, f.author_email, f.author_display_name, f.page, f.locale, f.message,
                   f.contact_email, f.created_at, f.user_id
              FROM feedback.messages f
             WHERE f.tenant_id = {tenant}
             ORDER BY f.created_at, f.id
        $q$],
        ARRAY['08-channels', $q$
            SELECT c.user_id, u.email::text AS user_email, c.channel, c.external_id,
                   c.verified_at, c.severities::text AS severities, c.created_at, c.updated_at
              FROM notifications.user_channels c
              LEFT JOIN identity.users u ON u.id = c.user_id
             WHERE c.tenant_id = {tenant}
             ORDER BY c.created_at, c.channel
        $q$]
    ];

    -- every tenant-bearing table must appear in the 8 modules above, or here WITH its reason
    excluded_reasons text[][] := ARRAY[
        ARRAY['telemetry.raw_rejects',
              'input the platform refused - never part of the tenant''s history'],
        ARRAY['telemetry.rules_outbox',
              'internal queue between ingestion and rules, emptied as it is processed'],
        ARRAY['assets.device_credentials_log',
              'security record of credential issue and revoke, including the operator']
    ];

    -- Timescale's own schemas are not the tenant's tables
    ignored_schemas text[] := ARRAY[
        'pg_catalog', 'information_schema',
        '_timescaledb_internal', '_timescaledb_catalog', '_timescaledb_config',
        'timescaledb_information'
    ];

    exported    text[] := ARRAY[
        'identity.tenants', 'identity.users', 'identity.user_roles',
        'assets.assets', 'assets.devices', 'telemetry.device_status',
        'rules.rules', 'rules.mute_windows',
        'telemetry.readings',
        'alerting.alerts', 'alerting.alert_events', 'alerting.notification_log',
        'feedback.messages', 'notifications.user_channels'
    ];

    excluded    text[];
    unlisted    text[];
    missing     text[];
    m           text[];
    q           text;
    p           text;
    n           bigint;
    total       bigint := 0;
    written     int := 0;
    month       timestamp;
    lo          timestamptz;
    hi          timestamptz;
    months      int := 0;
    mods        text[] := '{}';
    files       text[] := '{}';
    counts      bigint[] := '{}';
    notes       text[] := '{}';
BEGIN
    -- 0) parameters
    IF raw_tenant IS NULL THEN
        RAISE EXCEPTION
            'export-tenant: nabd.tenant is not set — run scripts/export-tenant.sh <uuid> [outdir]';
    END IF;

    IF raw_tenant !~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$' THEN
        RAISE EXCEPTION 'export-tenant: "%" is not a tenant uuid', raw_tenant;
    END IF;

    tenant := raw_tenant::uuid;

    IF dir IS NULL THEN
        RAISE EXCEPTION
            'export-tenant: nabd.export_dir is not set — the wrapper creates the directory and sets it';
    END IF;

    IF right(dir, 1) = '/' THEN
        dir := left(dir, length(dir) - 1);
    END IF;

    -- a clear error beats COPY's "could not open file"
    BEGIN
        PERFORM pg_stat_file(dir);
    EXCEPTION WHEN OTHERS THEN
        RAISE EXCEPTION
            'export-tenant: directory % is missing or unreadable — create it first (the wrapper does)', dir;
    END;

    -- 1) the wall: every tenant-bearing base table must be exported or excluded with a reason
    SELECT array_agg(excluded_reasons[s.i][1] ORDER BY s.i) INTO excluded
      FROM generate_subscripts(excluded_reasons, 1) AS s(i);

    SELECT array_agg(c.table_schema || '.' || c.table_name ORDER BY 1)
      INTO unlisted
      FROM information_schema.columns c
      JOIN information_schema.tables tb
        ON tb.table_schema = c.table_schema
       AND tb.table_name   = c.table_name
     WHERE c.column_name = 'tenant_id'
       AND tb.table_type = 'BASE TABLE'
       AND NOT (c.table_schema = ANY (ignored_schemas))
       AND NOT ((c.table_schema || '.' || c.table_name) = ANY (exported))
       AND NOT ((c.table_schema || '.' || c.table_name) = ANY (excluded));

    IF unlisted IS NOT NULL THEN
        RAISE EXCEPTION
            'export-tenant: % tenant-bearing table(s) are neither exported nor excluded: % — add each to the export or to excluded_reasons, re-run',
            cardinality(unlisted), array_to_string(unlisted, ', ');
    END IF;

    -- 2) the list must still describe the schema in front of us
    SELECT array_agg(x ORDER BY 1)
      INTO missing
      FROM unnest(exported) AS x
     WHERE NOT EXISTS (
        SELECT 1
          FROM information_schema.tables tb
         WHERE tb.table_type = 'BASE TABLE'
           AND tb.table_schema || '.' || tb.table_name = x);

    IF missing IS NOT NULL THEN
        RAISE EXCEPTION
            'export-tenant: exported table(s) no longer exist: % — fix the list before exporting',
            array_to_string(missing, ', ');
    END IF;

    -- 3) an unknown tenant is not an error here (an empty export damages nothing), but it must be LOUD:
    --    a typo'd uuid must never look like a finished export
    SELECT count(*) INTO found FROM identity.tenants WHERE id = tenant;

    IF found = 0 THEN
        RAISE WARNING
            'export-tenant: no tenant % — writing headers with zero rows; check the id', tenant;
    END IF;

    stamp  := to_char(now() AT TIME ZONE 'utc', 'YYYY-MM-DD');
    prefix := format('nabd-%s-%s-', tenant, stamp);

    RAISE NOTICE 'export-tenant % → % (tenant row: %)',
        tenant, dir, CASE WHEN found = 1 THEN 'found' ELSE 'NOT FOUND' END;

    -- 4) the seven fixed modules
    FOREACH m SLICE 1 IN ARRAY modules LOOP
        q := replace(m[2], '{tenant}', quote_literal(tenant));

        EXECUTE 'SELECT count(*) FROM (' || q || ') counted' INTO n;

        p := dir || '/' || prefix || m[1] || '.csv';
        EXECUTE format('COPY (%s) TO %L WITH CSV HEADER', q, p);

        RAISE NOTICE '  %: % row(s)', m[1], n;

        mods   := mods   || m[1];
        files  := files  || (prefix || m[1] || '.csv');
        counts := counts || n;
        notes  := notes  || ''::text;
        total  := total + n;
        written := written + 1;
    END LOOP;

    -- 5) readings, one file per UTC month that has data
    FOR month IN
        SELECT DISTINCT date_trunc('month', r.time AT TIME ZONE 'utc')
          FROM telemetry.readings r
         WHERE r.tenant_id = tenant
         ORDER BY 1
    LOOP
        lo := month AT TIME ZONE 'utc';
        hi := (month + interval '1 month') AT TIME ZONE 'utc';

        q := format($q$
            SELECT r.time, r.device_id, r.channel_key, r.value, r.seq, r.received_at
              FROM telemetry.readings r
             WHERE r.tenant_id = %L
               AND r.time >= %L
               AND r.time <  %L
             ORDER BY r.time, r.device_id, r.channel_key
        $q$, tenant, lo, hi);

        EXECUTE 'SELECT count(*) FROM (' || q || ') counted' INTO n;

        p := dir || '/' || prefix || '05-readings-' || to_char(month, 'YYYY-MM') || '.csv';
        EXECUTE format('COPY (%s) TO %L WITH CSV HEADER', q, p);

        RAISE NOTICE '  05-readings-%: % row(s)', to_char(month, 'YYYY-MM'), n;

        mods   := mods   || ('05-readings-' || to_char(month, 'YYYY-MM'));
        files  := files  || (prefix || '05-readings-' || to_char(month, 'YYYY-MM') || '.csv');
        counts := counts || n;
        notes  := notes  || ''::text;
        total  := total + n;
        written := written + 1;
        months := months + 1;
    END LOOP;

    -- a tenant with no readings still gets the file (headers only), so the shape never surprises
    IF months = 0 THEN
        q := format($q$
            SELECT r.time, r.device_id, r.channel_key, r.value, r.seq, r.received_at
              FROM telemetry.readings r
             WHERE r.tenant_id = %L AND false
        $q$, tenant);

        p := dir || '/' || prefix || '05-readings.csv';
        EXECUTE format('COPY (%s) TO %L WITH CSV HEADER', q, p);

        RAISE NOTICE '  05-readings: 0 row(s) (headers only)';

        mods   := mods   || '05-readings'::text;
        files  := files  || (prefix || '05-readings.csv');
        counts := counts || 0::bigint;
        notes  := notes  || 'no readings for this tenant'::text;
        written := written + 1;
    END IF;

    -- 6) the manifest, last: its absence means the run did not finish
    mods   := mods   || 'tenant-found'::text;
    files  := files  || ''::text;
    counts := counts || found::bigint;
    notes  := notes  || CASE WHEN found = 1 THEN 'tenant exists' ELSE 'tenant NOT found' END;

    FOREACH m SLICE 1 IN ARRAY excluded_reasons LOOP
        mods   := mods   || ('excluded:' || m[1]);
        files  := files  || ''::text;
        counts := counts || NULL::bigint;
        notes  := notes  || m[2];
    END LOOP;

    p := dir || '/' || prefix || 'manifest.csv';

    EXECUTE format(
        'COPY (SELECT u.module, u.file, u."rows", u.note FROM unnest(%L::text[], %L::text[], %L::bigint[], %L::text[]) AS u(module, file, "rows", note)) TO %L WITH CSV HEADER',
        mods, files, counts, notes, p);

    RAISE NOTICE 'export-tenant %: % data file(s), % row(s) — manifest: %',
        tenant, written, total, p;
END
$export$;
