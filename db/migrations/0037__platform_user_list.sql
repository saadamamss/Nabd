-- 0037__platform_user_list.sql — P5 spec 09b S4a (FR-04 across the fleet, plan/04 §10).
--
-- The ONLY cross-tenant read of identity.users. A staff read cannot ride the app lane:
-- RLS confines identity.users to app.current_tenant (or the caller's own row), and the
-- alternative — a BYPASSRLS app session — is the escape hatch this house forbids (0011).
-- So the read is a SECURITY DEFINER function with a FIXED surface, no dynamic SQL, and
-- the actor's authority re-derived INSIDE it: pass a customer id and it returns 0 rows,
-- even if a future C# assert is forgotten (I5: fail shut at the data).
--
-- Writes do NOT need this door: a staff write to tenant X runs on the ordinary app lane
-- with app.current_tenant = X, and RLS then confines it to X. "May this caller pick X?"
-- is answered twice above the database ([PlatformAdmin] + AssertPlatform), never by
-- disarming the wall.
BEGIN;

CREATE OR REPLACE FUNCTION identity.platform_list_users(
    p_actor uuid, p_realm text, p_limit int, p_offset int)
RETURNS TABLE (
    user_id      uuid,
    tenant_id    uuid,
    tenant_name  text,
    email        text,
    display_name text,
    locale       text,
    role_code    text,
    created_at   timestamptz,
    total        bigint)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
    WITH staff AS (
        SELECT 1 AS ok
          FROM identity.users a
         WHERE a.id = p_actor AND a.tenant_id IS NULL   -- I5: fail shut, ONE definition
    ), filtered AS (
        SELECT u.id            AS id,
               u.tenant_id     AS tid,
               t.name          AS tname,
               u.email::text   AS mail,
               u.display_name  AS dname,
               u.locale        AS loc,
               COALESCE(r.role_code, '')::text AS role,
               u.created_at    AS created
          FROM identity.users u
          LEFT JOIN identity.tenants t    ON t.id = u.tenant_id
          LEFT JOIN identity.user_roles r ON r.user_id = u.id AND r.tenant_id = u.tenant_id
         WHERE (u.tenant_id IS NULL) = (p_realm = 'platform')
    ), counted AS (
        SELECT count(*)::bigint AS total FROM filtered
    )
    -- The count rides OUTSIDE the page on purpose: a window count vanishes with an empty
    -- page, so an OFFSET past the last row used to report total = 0 — "the fleet is empty"
    -- when the truth was "this page is past the end". One row always comes back for a
    -- STAFF actor; a NULL user_id means "no rows on this page", never "no fleet" (T4.10).
    -- `staff` is the gate: a customer id makes it empty, so CROSS JOIN yields ZERO rows —
    -- the sentinel must never be the thing that breaks the I5 fail-shut (T4.2).
    SELECT p.id, p.tid, p.tname, p.mail, p.dname, p.loc, p.role, p.created, c.total
      FROM staff s
      CROSS JOIN counted c
      LEFT JOIN LATERAL (
          SELECT * FROM filtered
           ORDER BY created, id
           LIMIT  LEAST(GREATEST(p_limit, 1), 200)
           OFFSET GREATEST(p_offset, 0)
      ) p ON true;
$$;

COMMENT ON FUNCTION identity.platform_list_users(uuid, text, int, int) IS
  'P5 spec 09b S4 audited exception: the only cross-tenant read of identity.users. Self-guarding on p_actor. Never widen its surface.';

REVOKE ALL ON FUNCTION identity.platform_list_users(uuid, text, int, int) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.platform_list_users(uuid, text, int, int) TO nabd_app;

COMMIT;
