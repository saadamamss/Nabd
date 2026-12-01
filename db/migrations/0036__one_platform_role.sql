-- 0036__one_platform_role.sql — P5 spec 09b S3.
-- A staff identity is a tenantless row; platform_admin never belongs in user_roles.
-- The CHECK lands HERE, not in 0034: three tests still minted a tenant platform_admin
-- until this commit (FeedbackDoorTests, FeedbackReadDoorTests, PlatformFleetDoorTests),
-- and those now log in through the platform realm instead. An early CHECK would have
-- made the suite red on S1's own green point.
--
-- The one-role index (uq_user_roles_one_per_user, S1) already made a dual grant
-- impossible; this belt makes the platform code itself unwritable from the tenant world.
BEGIN;

DELETE FROM identity.user_roles WHERE role_code = 'platform_admin';  -- any leftover promotion row

ALTER TABLE identity.user_roles DROP CONSTRAINT IF EXISTS user_roles_not_platform;
ALTER TABLE identity.user_roles
    ADD CONSTRAINT user_roles_not_platform CHECK (role_code <> 'platform_admin');

COMMIT;
