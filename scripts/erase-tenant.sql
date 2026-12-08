-- scripts/erase-tenant.sql — P7 spec 04 S3: erase ONE tenant, atomically.
--
-- The owner runs it through the wrapper (dry run by default):
--     bash scripts/erase-tenant.sh <tenant-uuid>              # counts only
--     bash scripts/erase-tenant.sh <tenant-uuid> execute      # deletes
--
-- or by hand, which is what the wrapper does:
--     cat scripts/erase-tenant.sql | docker exec -i \
--       -e PGOPTIONS="-c nabd.tenant=<uuid> -c nabd.mode=dry-run" \
--       nabd-postgres psql -U nabd -d nabd -1 -v ON_ERROR_STOP=1 -f -
--
-- WHY SESSION SETTINGS AND NOT `psql -v`: the suite must run THIS file, byte for byte,
-- from Npgsql. A psql-only `:'tenant'` would force the test to rewrite the shipped text
-- before running it, so the test would prove a copy. Session settings work from psql,
-- Npgsql or any client, and the wrapper sets them for the owner.
--
-- One DO block, one transaction (`-1`): all or nothing. A failure anywhere — including
-- the verification at the end — rolls the whole erase back, so a half-erased tenant is
-- impossible by construction.
--
-- WHAT IT DOES (plan/07 §12, NFR-13):
--   1. discovers every BASE TABLE that carries a tenant_id column and ABORTS, naming
--      them, if any is not in the list below — a new feature cannot silently leak a
--      person's rows past erasure;
--   2. refuses if a listed table no longer exists (a rename must be a decision);
--   3. dry-run: prints a count per table and changes nothing;
--   4. execute: deletes children before parents in FK-safe order, then the tenant's
--      sessions/reset tokens (they hang off the user, not the tenant), then the cagg
--      stores (looked up from timescaledb_information, never hard-coded — deleting raw
--      readings does NOT delete the hourly/daily buckets), then the user rows, then the
--      tenant row last; and finally re-counts every table inside the same transaction
--      and rolls back if anything survived.
--
-- WHAT IT DOES NOT DO: no backups (a deleted row may live in a backup until the backup
-- ages out — there is no backup job yet, so no page may promise otherwise), no UI, no
-- schedule. RLS: run as the owner (`nabd`); the app role would see zero rows.

DO $erase$
DECLARE
    raw_tenant      text   := NULLIF(current_setting('nabd.tenant', true), '');
    mode            text   := COALESCE(NULLIF(current_setting('nabd.mode', true), ''), 'dry-run');
    tenant          uuid;
    order_list      text[] := ARRAY[
        -- children first; identity.tenants is deliberately absent (it goes last)
        'telemetry.readings',
        'telemetry.device_status',
        'telemetry.raw_rejects',
        'telemetry.rules_outbox',
        'alerting.notification_log',
        'alerting.alert_events',
        'alerting.alerts',
        'rules.mute_windows',
        'rules.rules',
        'assets.device_credentials_log',
        'assets.devices',
        'assets.assets',
        'feedback.messages',
        'notifications.user_channels',
        'identity.user_roles',
        'identity.users'
    ];
    -- Timescale's own schemas: chunks and cagg storage are handled explicitly below.
    ignored_schemas text[] := ARRAY[
        'pg_catalog', 'information_schema',
        '_timescaledb_internal', '_timescaledb_catalog', '_timescaledb_config',
        'timescaledb_information'
    ];
    unlisted        text[];
    missing         text[];
    users           uuid[];
    caggs           text[];
    t               text;
    n               bigint;
    gone            bigint;
    total           bigint := 0;
    kept            bigint;
BEGIN
    -- 1) the wall: every base table with a tenant_id column must be listed here
    SELECT array_agg(c.table_schema || '.' || c.table_name ORDER BY 1)
      INTO unlisted
      FROM information_schema.columns c
      JOIN information_schema.tables tb
        ON tb.table_schema = c.table_schema
       AND tb.table_name   = c.table_name
     WHERE c.column_name = 'tenant_id'
       AND tb.table_type = 'BASE TABLE'
       AND NOT (c.table_schema = ANY (ignored_schemas))
       AND NOT ((c.table_schema || '.' || c.table_name) = ANY (order_list));

    IF unlisted IS NOT NULL THEN
        RAISE EXCEPTION
            'erase-tenant: % tenant-bearing table(s) are not in this script: % — decide how their rows go, add them to order_list, re-run',
            cardinality(unlisted), array_to_string(unlisted, ', ');
    END IF;

    -- 2) the list must still describe the schema in front of us
    SELECT array_agg(x ORDER BY 1)
      INTO missing
      FROM unnest(order_list) AS x
     WHERE NOT EXISTS (
        SELECT 1
          FROM information_schema.tables tb
         WHERE tb.table_type = 'BASE TABLE'
           AND tb.table_schema || '.' || tb.table_name = x);

    IF missing IS NOT NULL THEN
        RAISE EXCEPTION
            'erase-tenant: listed table(s) no longer exist: % — fix the list before erasing',
            array_to_string(missing, ', ');
    END IF;

    -- 3) parameters
    IF raw_tenant IS NULL THEN
        RAISE EXCEPTION
            'erase-tenant: nabd.tenant is not set — run scripts/erase-tenant.sh <uuid> [dry-run|execute]';
    END IF;

    IF raw_tenant !~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$' THEN
        RAISE EXCEPTION 'erase-tenant: "%" is not a tenant uuid', raw_tenant;
    END IF;

    tenant := raw_tenant::uuid;

    IF mode NOT IN ('dry-run', 'execute') THEN
        RAISE EXCEPTION 'erase-tenant: mode must be dry-run or execute, not "%"', mode;
    END IF;

    -- 4) the tenant must exist. Refusal, not a silent success: a wrong id must never
    --    look like a finished erase. A second run has nothing to do and says so.
    IF NOT EXISTS (SELECT 1 FROM identity.tenants WHERE id = tenant) THEN
        RAISE EXCEPTION
            'erase-tenant: no tenant % — already erased, or a wrong id; nothing was deleted', tenant;
    END IF;

    SELECT coalesce(array_agg(id), '{}') INTO users
      FROM identity.users WHERE tenant_id = tenant;

    RAISE NOTICE 'erase-tenant % mode=% (% user(s))', tenant, mode, cardinality(users);

    -- 5) sessions hang off the user, not the tenant: count/delete them first
    SELECT (SELECT count(*) FROM identity.refresh_tokens       WHERE user_id = ANY (users))
         + (SELECT count(*) FROM identity.password_reset_tokens WHERE user_id = ANY (users))
      INTO n;

    IF mode = 'dry-run' THEN
        RAISE NOTICE '  identity.refresh_tokens + password_reset_tokens: % row(s)', n;
        total := total + n;
    ELSIF n > 0 THEN
        DELETE FROM identity.refresh_tokens       WHERE user_id = ANY (users);
        GET DIAGNOSTICS gone = ROW_COUNT;
        DELETE FROM identity.password_reset_tokens WHERE user_id = ANY (users);
        GET DIAGNOSTICS n = ROW_COUNT;
        gone := gone + n;
        RAISE NOTICE '  identity.refresh_tokens + password_reset_tokens: % deleted', gone;
        total := total + gone;
    END IF;

    -- 6) per table, in FK-safe order: count (dry run) or delete (execute)
    FOREACH t IN ARRAY order_list LOOP
        EXECUTE format('SELECT count(*) FROM %s WHERE tenant_id = $1', t)
           INTO n USING tenant;

        IF mode = 'dry-run' THEN
            RAISE NOTICE '  %: % row(s)', t, n;
            total := total + n;
        ELSIF n > 0 THEN
            EXECUTE format('DELETE FROM %s WHERE tenant_id = $1', t) USING tenant;
            GET DIAGNOSTICS gone = ROW_COUNT;
            RAISE NOTICE '  %: % deleted', t, gone;
            total := total + gone;
        END IF;
    END LOOP;

    -- 7) both continuous aggregates' materialized storage (never hard-coded names)
    SELECT coalesce(array_agg(materialization_hypertable_schema || '.' ||
                               materialization_hypertable_name ORDER BY 1), '{}')
      INTO caggs
      FROM timescaledb_information.continuous_aggregates;

    IF cardinality(caggs) = 0 THEN
        RAISE EXCEPTION
            'erase-tenant: no continuous aggregates found — the history caggs must exist; stop and look';
    END IF;

    FOREACH t IN ARRAY caggs LOOP
        -- a cagg whose storage has no tenant_id is a decision, not a skip
        IF NOT EXISTS (
            SELECT 1
              FROM pg_attribute a
              JOIN pg_class c     ON c.oid = a.attrelid
              JOIN pg_namespace s ON s.oid = c.relnamespace
             WHERE s.nspname || '.' || c.relname = t
               AND a.attname = 'tenant_id'
               AND NOT a.attisdropped) THEN
            RAISE EXCEPTION
                'erase-tenant: continuous aggregate storage % has no tenant_id — decide how its rows go', t;
        END IF;

        EXECUTE format('SELECT count(*) FROM %s WHERE tenant_id = $1', t)
           INTO n USING tenant;

        IF mode = 'dry-run' THEN
            RAISE NOTICE '  %: % row(s) [cagg]', t, n;
            total := total + n;
        ELSIF n > 0 THEN
            EXECUTE format('DELETE FROM %s WHERE tenant_id = $1', t) USING tenant;
            GET DIAGNOSTICS gone = ROW_COUNT;
            RAISE NOTICE '  %: % deleted [cagg]', t, gone;
            total := total + gone;
        END IF;
    END LOOP;

    -- 8) the tenant row last
    IF mode = 'dry-run' THEN
        RAISE NOTICE '  identity.tenants: 1 row';
        RAISE NOTICE 'erase-tenant %: DRY RUN — % row(s) would be deleted; nothing was changed', tenant, total;
    ELSE
        DELETE FROM identity.tenants WHERE id = tenant;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'erase-tenant: tenant % disappeared mid-run — rolled back', tenant;
        END IF;

        -- 9) verify INSIDE the transaction: a blocked or partial delete must roll back
        kept := 0;
        FOREACH t IN ARRAY order_list LOOP
            EXECUTE format('SELECT count(*) FROM %s WHERE tenant_id = $1', t)
               INTO n USING tenant;
            kept := kept + n;
        END LOOP;
        FOREACH t IN ARRAY caggs LOOP
            EXECUTE format('SELECT count(*) FROM %s WHERE tenant_id = $1', t)
               INTO n USING tenant;
            kept := kept + n;
        END LOOP;

        IF kept > 0 THEN
            RAISE EXCEPTION
                'erase-tenant: % row(s) survived the delete — rolled back, nothing was erased', kept;
        END IF;

        IF EXISTS (SELECT 1 FROM identity.refresh_tokens       WHERE user_id = ANY (users))
        OR EXISTS (SELECT 1 FROM identity.password_reset_tokens WHERE user_id = ANY (users)) THEN
            RAISE EXCEPTION 'erase-tenant: a session row survived — rolled back, nothing was erased';
        END IF;

        RAISE NOTICE
            'erase-tenant %: ERASED — % row(s) deleted; every listed table and both cagg stores verified at 0',
            tenant, total;
    END IF;
END
$erase$;
