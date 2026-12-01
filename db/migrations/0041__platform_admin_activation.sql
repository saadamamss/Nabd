-- 0041__platform_admin_activation.sql — P5 spec 09b S7c.
--
-- The admins page must offer "resend invitation" on a row that has never been
-- activated (an S5 invite creates the row with password_hash NULL). The app lane
-- cannot see a staff row at all, so the flag rides on the ONE staff read surface
-- (0037) rather than becoming a second door. `activated` is appended AFTER
-- `total`, so every existing ordinal read keeps its index — additive, not a
-- re-shape. A RETURNS TABLE change cannot be CREATE OR REPLACE'd; the function is
-- recreated with the same body plus the one column, and its grant is restored.
BEGIN;

DROP FUNCTION IF EXISTS identity.platform_list_users(uuid, text, int, int);

CREATE FUNCTION identity.platform_list_users(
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
    total        bigint,
    activated    boolean)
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
               u.created_at    AS created,
               (u.password_hash IS NOT NULL)   AS activated
          FROM identity.users u
          LEFT JOIN identity.tenants t    ON t.id = u.tenant_id
          LEFT JOIN identity.user_roles r ON r.user_id = u.id AND r.tenant_id = u.tenant_id
         WHERE (u.tenant_id IS NULL) = (p_realm = 'platform')
    ), counted AS (
        SELECT count(*)::bigint AS total FROM filtered
    )
    -- Same contract as 0037: the count rides OUTSIDE the page, so an OFFSET past
    -- the last row still reports the true total; a NULL user_id is the empty-page
    -- sentinel, never "no fleet" (T4.10). `staff` is the gate (T4.2).
    SELECT p.id, p.tid, p.tname, p.mail, p.dname, p.loc, p.role, p.created, c.total, p.activated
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
