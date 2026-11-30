-- 0034__platform_identity.sql — P5 spec 09b S1 (FR-60/61, plan/04 §4 + §10, plan/07 §3)
-- Staff = an identity.users row with tenant_id NULL. One table, two realms.
--
-- Four facts land here, so every later slice writes code against a wall that already bites:
--   (a) tenant_id is nullable (a staff row is legal at all);
--   (b) email is unique PER REALM, not globally (one human may hold both accounts);
--   (c) one account holds exactly ONE role, database-enforced (the first-match bug cannot move house);
--   (d) the pre-auth lookup is realm-keyed, and a user can always read its own row.
--
-- The CHECK that forbids role_code='platform_admin' is deliberately NOT here. Three tests still
-- mint a tenant platform_admin by UPDATE (FeedbackDoorTests:176, FeedbackReadDoorTests:97,
-- PlatformFleetDoorTests:89); the CHECK would make S1 red. It lands in S3's 0036, the same commit
-- that moves those three files to real staff tokens. Until then (c) is the structural wall.
--
-- Planned outage, declared: (c) deletes the only live platform_admin role row (the fake-tenant
-- workaround), so /platform answers 403 for the demo account from S1 until S6 bootstraps the first
-- staff row. Not a regression; owner rulings 2026-11-29 #8/#9.
BEGIN;

-- (a) the realm column
ALTER TABLE identity.users ALTER COLUMN tenant_id DROP NOT NULL;

COMMENT ON COLUMN identity.users.tenant_id IS
  'NULL = platform staff (no tenant). Set = customer of that tenant. One account, one realm (spec 09b).';

-- (b) email is unique PER REALM, not globally: one human may hold both accounts.
ALTER TABLE identity.users DROP CONSTRAINT IF EXISTS users_email_key;
CREATE UNIQUE INDEX IF NOT EXISTS uq_users_email_tenant
    ON identity.users (email) WHERE tenant_id IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS uq_users_email_platform
    ON identity.users (email) WHERE tenant_id IS NULL;

-- (c) the workaround rows go (see the outage note above).
DELETE FROM identity.user_roles WHERE role_code = 'platform_admin';

-- (c2) one account, ONE role — for tenant roles too. The PK is (user_id, role_code, tenant_id),
--      so without this a user could hold viewer + tenant_admin and the old first-match bug
--      would simply move house. One index makes the invariant a database fact.
CREATE UNIQUE INDEX IF NOT EXISTS uq_user_roles_one_per_user
    ON identity.user_roles (user_id, tenant_id);

-- (d) self-read: a user always sees its own row. Staff has no tenant to scope by.
--     The second branch is SELF ONLY — it widens nothing else.
--     NULLIF is not decoration: a transaction-local set_config on a custom GUC resets to ''
--     (measured), and a pooled connection that ran a self query then a tenant query would cast
--     ''::uuid and die with 22P02. Every tenant policy in the house already guards this.
DROP POLICY IF EXISTS tenant_isolation_users ON identity.users;
CREATE POLICY tenant_isolation_users ON identity.users
    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid
           OR id = NULLIF(current_setting('app.current_user', true), '')::uuid);

-- (d2) NOTE: the refresh_tokens / password_reset_tokens policies are NOT rewritten here.
--      They move to 0035 (S2b) with the code that starts setting app.current_user. Rewriting
--      them in S1 would leave tenant login/refresh/reset red between S1 and S2b.

-- (e) the pre-auth door learns the realm. Still one row, still one fixed surface.
--     The one-arg overload stays until 0035 drops it with its last caller (S2b).
CREATE OR REPLACE FUNCTION identity.find_login_user(p_email text, p_realm text)
RETURNS TABLE (user_id uuid, tenant_id uuid, password_hash text, locale text)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
    SELECT u.id, u.tenant_id, u.password_hash::text, u.locale
    FROM identity.users u
    WHERE u.email = p_email
      AND (u.tenant_id IS NULL) = (p_realm = 'platform')
    LIMIT 1;
$$;

COMMENT ON FUNCTION identity.find_login_user(text, text) IS
  'P1 spec 03 + P5 spec 09b audited exception: the sole pre-auth path into identity.users, now realm-keyed. p_realm is ''tenant'' or ''platform'', hard-coded by the controller; any other value means the tenant realm. Login/reset only. Never widen.';

REVOKE ALL ON FUNCTION identity.find_login_user(text, text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.find_login_user(text, text) TO nabd_app;

COMMIT;
