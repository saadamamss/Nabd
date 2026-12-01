-- scripts/purge-demo-tenant.sql — P5 spec 09b S6 step 4, the owner's hand.
--
-- Run as the OWNER, never the app (RLS would hide these rows):
--     psql -U nabd -d nabd -f scripts/purge-demo-tenant.sql
--
-- ONE statement on purpose: the guard and the two DELETEs commit together or not at all, so
-- a non-zero dependent count can never leave a half-deleted demo tenant behind. Every other
-- FK to identity.tenants is NO ACTION (verified 2026-11-30: alert_events, alerts,
-- notification_log, assets, devices, device_credentials_log, feedback.messages,
-- user_channels, rules, mute_windows; identity.users too, and identity.user_roles CASCADE),
-- so a dependent row must be a decision, not a raw FK error.
DO $$
DECLARE
    fake uuid := '943a59f9-b440-40fe-abef-c7d813b51249';
    t text;
    n bigint;
    gone_users bigint;
    gone_tenants bigint;
BEGIN
    FOREACH t IN ARRAY ARRAY[
        'alerting.alerts', 'alerting.alert_events', 'alerting.notification_log',
        'assets.assets', 'assets.devices', 'assets.device_credentials_log',
        'feedback.messages', 'notifications.user_channels',
        'rules.rules', 'rules.mute_windows'] LOOP
        EXECUTE format('SELECT count(*) FROM %s WHERE tenant_id = $1', t) INTO n USING fake;
        IF n > 0 THEN
            RAISE EXCEPTION 'fake tenant still has % rows in % — STOP and decide', n, t;
        END IF;
    END LOOP;

    DELETE FROM identity.users  WHERE tenant_id = fake;
    GET DIAGNOSTICS gone_users = ROW_COUNT;
    DELETE FROM identity.tenants WHERE id = fake;
    GET DIAGNOSTICS gone_tenants = ROW_COUNT;

    RAISE NOTICE 'fake tenant purged: % user(s), % tenant(s)', gone_users, gone_tenants;
END $$;
