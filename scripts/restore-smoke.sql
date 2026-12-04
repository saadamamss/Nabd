-- scripts/restore-smoke.sql — P6 spec 06 S2
-- Emits exactly the manifest keys a restore must reproduce (one key=value per line).
-- Run with: psql -q -tA -v ON_ERROR_STOP=1 -v tenant=... -v asset=... -v hfrom=... -v hto=... -f -
-- Every value is compared against backups/<ts>.manifest.txt by scripts/db-restore-rehearsal.sh.
\pset tuples_only on
\pset format unaligned
\pset pager off
SET TIME ZONE 'UTC';

select 'migrations_count=' || count(*) from platform.migrations_applied;
select 'migrations_last=' || max(name) from platform.migrations_applied;
select 'readings_count=' || count(*) from telemetry.readings;
select 'readings_hourly=' || count(*) from telemetry.readings_hourly;
select 'readings_daily=' || count(*) from telemetry.readings_daily;
select 'watermark=' || to_timestamp(_timescaledb_functions.cagg_watermark(mat_hypertable_id)::double precision / 1e6)
  from _timescaledb_catalog.continuous_agg where user_view_name = 'readings_hourly';
select 'hypertables=' || count(*) from timescaledb_information.hypertables;
select 'caggs=' || count(*) from timescaledb_information.continuous_aggregates;
select 'refresh_jobs=' || count(*) from timescaledb_information.jobs
  where proc_name = 'policy_refresh_continuous_aggregate';
select 'hourly_policy=' || schedule_interval from timescaledb_information.jobs j
  where j.proc_name = 'policy_refresh_continuous_aggregate'
    and j.hypertable_name in (select materialization_hypertable_name
                                from timescaledb_information.continuous_aggregates
                               where view_name = 'readings_hourly');
select 'rls_tables=' || count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
  where c.relrowsecurity and n.nspname not in ('pg_catalog', 'information_schema');
select 'policies=' || count(*) from pg_policies
  where schemaname not in ('pg_catalog', 'information_schema');
select 'tenants=' || count(*) from identity.tenants;
select 'users=' || count(*) from identity.users;
select 'assets=' || count(*) from assets.assets;
select 'devices=' || count(*) from assets.devices;
select 'view_0046=' || count(*) from pg_views
  where schemaname = 'telemetry' and viewname = 'readings_hourly_materialized';
select 'view_0046_source=' || (select string_agg(distinct n.nspname || '.' || c.relname, ',')
  from pg_depend d
  join pg_rewrite r on r.oid = d.objid
  join pg_class c on c.oid = d.refobjid
  join pg_namespace n on n.oid = c.relnamespace
 where r.ev_class = 'telemetry.readings_hourly_materialized'::regclass
   and d.refclassid = 'pg_class'::regclass
   and c.relkind in ('r', 'p'));
select 'app_can_read_cagg=' || case when has_table_privilege('nabd_app', 'telemetry.readings_hourly', 'SELECT') then 't' else 'f' end;
select 'app_can_read_view=' || case when has_table_privilege('nabd_app', 'telemetry.readings_hourly_materialized', 'SELECT') then 't' else 'f' end;
select 'app_can_read_assets=' || case when has_table_privilege('nabd_app', 'assets.assets', 'SELECT') then 't' else 'f' end;
select 'owner_mismatches=' || count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
  where n.nspname in ('identity', 'assets', 'telemetry', 'rules', 'alerting', 'notifications', 'feedback', 'platform')
    and c.relkind in ('r', 'p', 'v', 'm', 'S', 'f')
    and c.relowner <> (select oid from pg_roles where rolname = 'nabd');
select 'role_flags=' || string_agg(rolname || ':' ||
       case when rolsuper then 'super' else 'nosuper' end || ',' ||
       case when rolbypassrls then 'bypass' else 'nobypass' end, '; ' order by rolname)
  from pg_roles where rolname in ('nabd', 'nabd_admin', 'nabd_app');

-- The history payload, called as the APP role: the EXECUTE grant is what is proven here.
set role nabd_app;
select 'history_len_md5=' || length(points::text) || '|' || md5(points::text)
  from assets.asset_history(:'tenant', :'asset', 'temperature', :'hfrom', :'hto');
reset role;
