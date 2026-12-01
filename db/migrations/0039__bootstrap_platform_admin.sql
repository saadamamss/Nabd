-- 0039__bootstrap_platform_admin.sql — P5 spec 09b S6 (owner ruling #5).
--
-- The FIRST platform admin, once. A migration cannot hash an argon2id password (the hasher
-- lives in C#), and a public door that creates staff would be the hole this whole spec
-- exists to close — so the door is a one-shot that closes itself: once ANY staff row exists,
-- every call returns a code and writes nothing.
--
-- The password is hashed by the tool (src/Tools/Nabd.BootstrapPlatformAdmin) and arrives here
-- as p_hash. This function never sees plaintext, and no hash is ever stored in a migration.
BEGIN;

CREATE OR REPLACE FUNCTION identity.bootstrap_platform_admin(
    p_user uuid, p_email text, p_display_name text, p_locale text, p_hash text)
RETURNS text
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM identity.users WHERE tenant_id IS NULL) THEN
        RETURN 'identity:platform_exists';   -- the door is dead forever
    END IF;
    INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
    VALUES (p_user, NULL, p_email, p_display_name, p_locale, p_hash);
    RETURN NULL;
END $$;

COMMENT ON FUNCTION identity.bootstrap_platform_admin(uuid, text, text, text, text) IS
  'P5 spec 09b S6: the ONLY unauthenticated write of a staff row, and only while none exists. Never widen.';

REVOKE ALL ON FUNCTION identity.bootstrap_platform_admin(uuid, text, text, text, text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.bootstrap_platform_admin(uuid, text, text, text, text) TO nabd_app;

COMMIT;
