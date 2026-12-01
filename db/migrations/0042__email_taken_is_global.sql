-- 0042__email_taken_is_global.sql — P5 spec 09b (one address, one account).
--
-- 0038's platform_create_admin asked "does a STAFF row already use this address?" and left a
-- customer-held address to the unique index. The refusal was correct but the question named a
-- realm that no longer decides anything. 0040 made email one global namespace; this carries
-- that rule into the function so a customer-held address gets `identity:email_taken` from the
-- check itself, with uq_users_email still the wall under a race.
--
-- 0038 is corrected in place too (rebuild-from-zero), but an applied file never re-runs, so
-- this migration converges an existing database. Idempotent: CREATE OR REPLACE only.
BEGIN;

CREATE OR REPLACE FUNCTION identity.platform_create_admin(
    p_actor uuid, p_user uuid, p_email text, p_display_name text, p_locale text, p_hash text)
RETURNS text
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM identity.users a WHERE a.id = p_actor AND a.tenant_id IS NULL) THEN
        RETURN 'identity:forbidden';
    END IF;
    -- Email is one global namespace (spec 09b: one address, one account), so a customer-held
    -- address is refused here too; uq_users_email remains the final wall under the race.
    IF EXISTS (SELECT 1 FROM identity.users WHERE email = p_email) THEN
        RETURN 'identity:email_taken';
    END IF;
    INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
    VALUES (p_user, NULL, p_email, p_display_name, p_locale, p_hash);
    RETURN NULL;
END $$;

REVOKE ALL ON FUNCTION identity.platform_create_admin(uuid, uuid, text, text, text, text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.platform_create_admin(uuid, uuid, text, text, text, text) TO nabd_app;

COMMIT;
