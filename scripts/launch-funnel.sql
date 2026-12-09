-- scripts/launch-funnel.sql — P7 spec 06 S6: the launch gate's two database signals.
--
-- The owner runs it through the wrapper:
--     bash scripts/launch-funnel.sh <demo-tenant-uuid>
--
-- or by hand, which is what the wrapper does:
--     docker exec -e PGOPTIONS="-c nabd.demo_tenant=<uuid>" \
--       nabd-postgres psql -U nabd -d nabd -v ON_ERROR_STOP=1 -f - < scripts/launch-funnel.sql
--
-- WHY THE OWNER LANE: RLS hides every other tenant from the app role, so a funnel run as
-- `nabd_app` would count one workspace and look confident. This is a cross-tenant read by
-- the owner, like the erasure and export scripts.
--
-- WHY A SESSION SETTING AND NOT `psql -v` (F1): the isolation suite runs THIS file byte for
-- byte from Npgsql, so a psql-only `:'var'` would force the test to rewrite the shipped
-- text — proving a copy. The demo uuid arrives in `nabd.demo_tenant`, or not at all.
--
-- WHAT IT ANSWERS: signups per ISO week (real / demo), activation and the 60-minute bar per
-- scope, first-alert latency, and the demo uuid's state. Intent and paying are NOT here:
-- they come from the local outreach log (docs/launch/outreach-log.md).
--
-- PRIVACY (F5): counts only. Two tables are named, and no email, name or tenant name is
-- selected. Signups are identity.tenants rows, so an erased tenant disappears: this is a
-- snapshot of existing workspaces, not an all-time count (F6).

-- 1) signups per ISO week, split real / demo
WITH params AS (
    SELECT NULLIF(current_setting('nabd.demo_tenant', true), '')::uuid AS demo
),
scoped AS (
    SELECT t.id, t.created_at, (p.demo IS NOT NULL AND t.id = p.demo) AS is_demo
      FROM identity.tenants t
     CROSS JOIN params p
)
SELECT date_trunc('week', created_at AT TIME ZONE 'UTC')::date AS week_start,
       count(*) FILTER (WHERE NOT is_demo) AS real,
       count(*) FILTER (WHERE is_demo) AS demo
  FROM scoped
 GROUP BY 1
 ORDER BY 1;

-- 2) activation per scope: signups, activated, %, within 60 min, within-60 %
WITH params AS (
    SELECT NULLIF(current_setting('nabd.demo_tenant', true), '')::uuid AS demo
),
scoped AS (
    SELECT t.id, t.created_at, (p.demo IS NOT NULL AND t.id = p.demo) AS is_demo
      FROM identity.tenants t
     CROSS JOIN params p
),
activation AS (
    SELECT s.id, s.created_at, s.is_demo, min(a.opened_at) AS activated_at
      FROM scoped s
      LEFT JOIN alerting.alerts a ON a.tenant_id = s.id
     GROUP BY s.id, s.created_at, s.is_demo
),
scopes(scope, ord) AS (
    VALUES ('real', 1), ('demo', 2), ('all', 3)
)
SELECT sc.scope,
       count(a.id) AS signups,
       count(a.activated_at) AS activated,
       COALESCE(round(100.0 * count(a.activated_at) / NULLIF(count(a.id), 0), 1), 0)::float8
           AS activated_pct,
       count(a.activated_at) FILTER (
           WHERE a.activated_at <= a.created_at + interval '60 minutes') AS within_60,
       COALESCE(round(100.0 * count(a.activated_at) FILTER (
           WHERE a.activated_at <= a.created_at + interval '60 minutes')
           / NULLIF(count(a.id), 0), 1), 0)::float8 AS within_60_pct
  FROM scopes sc
  LEFT JOIN activation a
    ON sc.scope = 'all'
    OR (sc.scope = 'real' AND NOT a.is_demo)
    OR (sc.scope = 'demo' AND a.is_demo)
 GROUP BY sc.scope, sc.ord
 ORDER BY sc.ord;

-- 3) first-alert latency in minutes: n, p50, p95, max — per scope
WITH params AS (
    SELECT NULLIF(current_setting('nabd.demo_tenant', true), '')::uuid AS demo
),
scoped AS (
    SELECT t.id, t.created_at, (p.demo IS NOT NULL AND t.id = p.demo) AS is_demo
      FROM identity.tenants t
     CROSS JOIN params p
),
activation AS (
    SELECT s.id, s.created_at, s.is_demo, min(a.opened_at) AS activated_at
      FROM scoped s
      LEFT JOIN alerting.alerts a ON a.tenant_id = s.id
     GROUP BY s.id, s.created_at, s.is_demo
),
scopes(scope, ord) AS (
    VALUES ('real', 1), ('demo', 2), ('all', 3)
)
SELECT sc.scope,
       count(a.activated_at) AS n,
       COALESCE(round(percentile_cont(0.5) WITHIN GROUP (
           ORDER BY EXTRACT(EPOCH FROM a.activated_at - a.created_at) / 60.0)::numeric, 1), 0)::float8
           AS p50,
       COALESCE(round(percentile_cont(0.95) WITHIN GROUP (
           ORDER BY EXTRACT(EPOCH FROM a.activated_at - a.created_at) / 60.0)::numeric, 1), 0)::float8
           AS p95,
       COALESCE(round(max(EXTRACT(EPOCH FROM a.activated_at - a.created_at) / 60.0)::numeric, 1), 0)::float8
           AS max
  FROM scopes sc
  LEFT JOIN activation a
    ON sc.scope = 'all'
    OR (sc.scope = 'real' AND NOT a.is_demo)
    OR (sc.scope = 'demo' AND a.is_demo)
 GROUP BY sc.scope, sc.ord
 ORDER BY sc.ord;

-- 4) notes: the demo uuid's state, and where the other two gate signals live
WITH params AS (
    SELECT NULLIF(current_setting('nabd.demo_tenant', true), '')::uuid AS demo
)
SELECT COALESCE(p.demo::text, 'unset') AS demo_tenant,
       CASE
           WHEN p.demo IS NULL THEN 'unset — no demo tenant configured'
           WHEN EXISTS (SELECT 1 FROM identity.tenants t WHERE t.id = p.demo) THEN 'found'
           ELSE 'stale — not in identity.tenants (the demo was reset; use the new uuid)'
       END AS demo_state,
       'intent and paying come from the local outreach log, not this query' AS note
  FROM params p;
