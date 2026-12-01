-- 0040__one_email_one_door.sql — P5 spec 09b (owner ruling: one address, one account)
-- 0034/0035 shipped per-realm email uniqueness and a realm-keyed pre-auth lookup, so a
-- platform admin could have held a duplicate customer row under the same address. The
-- owner's requirement is the opposite: email is unique across the whole system.
--
-- 0034 and 0035 are corrected in place, but a database that already ran them never re-runs
-- an edited file (platform.migrations_applied), so this migration carries the same correction
-- forward. Every statement is idempotent: on a database built from the corrected files this
-- is a no-op, and on an existing one it converges to the same schema.
BEGIN;

-- (a) one global namespace for addresses
ALTER TABLE identity.users DROP CONSTRAINT IF EXISTS users_email_key;
DROP INDEX IF EXISTS identity.uq_users_email_tenant;
DROP INDEX IF EXISTS identity.uq_users_email_platform;
CREATE UNIQUE INDEX IF NOT EXISTS uq_users_email ON identity.users (email);

-- (b) the pre-auth lookup takes the email alone; the row names its realm
CREATE OR REPLACE FUNCTION identity.find_login_user(p_email text)
RETURNS TABLE (user_id uuid, tenant_id uuid, password_hash text, locale text)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
    SELECT u.id, u.tenant_id, u.password_hash::text, u.locale
    FROM identity.users u
    WHERE u.email = p_email
    LIMIT 1;
$$;

COMMENT ON FUNCTION identity.find_login_user(text) IS
  'P1 spec 03 + P5 spec 09b audited exception: the sole pre-auth path into identity.users. Email is globally unique, so the returned row names its own realm (tenant_id NULL = platform staff). Login/reset only. Never widen.';

REVOKE ALL ON FUNCTION identity.find_login_user(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.find_login_user(text) TO nabd_app;

DROP FUNCTION IF EXISTS identity.find_login_user(text, text);

COMMIT;
