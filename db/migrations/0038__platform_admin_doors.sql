-- 0038__platform_admin_doors.sql — P5 spec 09b S5 (FR-04 on the staff surface).
--
-- Staff rows (tenant_id IS NULL) are invisible to every app-lane scope: the identity.users
-- policy confines a connection to one tenant or to its own row. That wall is CORRECT and is
-- not widened here. The three functions below are the only WRITE path to a staff row, and
-- each re-derives the actor inside itself, so a customer id gets `identity:forbidden` even
-- if no C# assert runs (I5: fail shut at the data).
--
-- RETURNS text, not RAISE: an exception loses the house vocabulary unless the caller parses
-- SQLSTATE/message. A returned code maps straight to IdentityErrors.* and is testable.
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

CREATE OR REPLACE FUNCTION identity.platform_update_admin(
    p_actor uuid, p_user uuid, p_display_name text, p_locale text)
RETURNS text
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM identity.users a WHERE a.id = p_actor AND a.tenant_id IS NULL) THEN
        RETURN 'identity:forbidden';
    END IF;
    UPDATE identity.users SET display_name = p_display_name, locale = p_locale
     WHERE id = p_user AND tenant_id IS NULL;
    IF NOT FOUND THEN RETURN 'identity:user_not_found'; END IF;
    RETURN NULL;
END $$;

CREATE OR REPLACE FUNCTION identity.platform_delete_admin(p_actor uuid, p_user uuid)
RETURNS text
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = identity, pg_temp
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM identity.users a WHERE a.id = p_actor AND a.tenant_id IS NULL) THEN
        RETURN 'identity:forbidden';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM identity.users WHERE id = p_user AND tenant_id IS NULL) THEN
        RETURN 'identity:user_not_found';
    END IF;
    -- The LAST-admin guard lives in the database, so no caller can skip it — including a
    -- caller deleting themselves. One rule, no second C# check that could drift.
    IF (SELECT count(*) FROM identity.users WHERE tenant_id IS NULL) <= 1 THEN
        RETURN 'identity:last_admin';
    END IF;
    DELETE FROM identity.users WHERE id = p_user AND tenant_id IS NULL;  -- tokens CASCADE (0004)
    RETURN NULL;
END $$;

COMMENT ON FUNCTION identity.platform_create_admin(uuid, uuid, text, text, text, text) IS
  'P5 spec 09b S5: the only create path for a staff row. Self-guarding on p_actor. Never widen its surface.';
COMMENT ON FUNCTION identity.platform_update_admin(uuid, uuid, text, text) IS
  'P5 spec 09b S5: the only update path for a staff row. Self-guarding on p_actor. Never widen its surface.';
COMMENT ON FUNCTION identity.platform_delete_admin(uuid, uuid) IS
  'P5 spec 09b S5: the only delete path for a staff row. Refuses the last admin inside the function.';

REVOKE ALL ON FUNCTION identity.platform_create_admin(uuid, uuid, text, text, text, text) FROM PUBLIC;
REVOKE ALL ON FUNCTION identity.platform_update_admin(uuid, uuid, text, text)                 FROM PUBLIC;
REVOKE ALL ON FUNCTION identity.platform_delete_admin(uuid, uuid)                            FROM PUBLIC;
GRANT EXECUTE ON FUNCTION identity.platform_create_admin(uuid, uuid, text, text, text, text) TO nabd_app;
GRANT EXECUTE ON FUNCTION identity.platform_update_admin(uuid, uuid, text, text)             TO nabd_app;
GRANT EXECUTE ON FUNCTION identity.platform_delete_admin(uuid, uuid)                         TO nabd_app;

COMMIT;
