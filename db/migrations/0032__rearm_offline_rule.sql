-- 0032__rearm_offline_rule.sql — P4 spec 13 S1 (FR-31, plan/06 §4 + §5.3; D13-1/D13-2)
-- 1) rule_eval_state gains a version. The watchdog PUBLISHES before it persists
--    (0025/0024 law: a crash between the two re-publishes, and Alerting's dedup
--    absorbs it). That order means a subscriber which resets the latch during the
--    publish is overwritten by the watchdog's stale write — the re-arm would be
--    invisible. The persist is now conditional on the version it read: whoever
--    bumped the version during the publish wins, and the next tick re-reads.
-- 2) offline_watchdog_candidates() returns that version. The OUT list grows, so
--    CREATE OR REPLACE is illegal — DROP + CREATE + grants again.
-- 3) rearm_offline_rule(tenant, rule): the ONE seam Alerting uses to clear the
--    latch. Offline rules only (a threshold rule's state belongs to its engine),
--    tenant-filtered, and it ALWAYS bumps the version — even when the row already
--    reads normal — so every suppressed tick is detectable as a human look.
--    The boolean means "the row was reset", i.e. it existed and belongs to an
--    offline rule of this tenant. `last_state='normal'` after a re-arm is NOT a
--    health claim: it says "look again", never "the device is fine".
BEGIN;

ALTER TABLE rules.rule_eval_state
    ADD COLUMN IF NOT EXISTS state_version bigint NOT NULL DEFAULT 0;

DROP FUNCTION IF EXISTS rules.offline_watchdog_candidates();

CREATE FUNCTION rules.offline_watchdog_candidates()
RETURNS TABLE (
    tenant_id             uuid,
    device_id             uuid,
    rule_id               uuid,
    severity              text,
    cooldown_minutes      int,
    duration_seconds      int,
    offline_after_minutes int,
    last_seen_at          timestamptz,
    state_last_state      text,
    violating_since       timestamptz,
    fired                 boolean,
    state_version         bigint
)
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = rules, assets, telemetry, pg_temp
AS $$
    SELECT r.tenant_id, r.device_id, r.id,
           r.severity, r.cooldown_minutes, r.duration_seconds, r.offline_after_minutes,
           ds.last_seen_at,
           st.last_state, st.violating_since, COALESCE(st.fired, false),
           COALESCE(st.state_version, 0)
      FROM rules.rules r
      JOIN assets.devices d           ON d.id = r.device_id
      JOIN telemetry.device_status ds ON ds.device_id = r.device_id
      LEFT JOIN rules.rule_eval_state st ON st.rule_id = r.id
     WHERE r.rule_type = 'offline'
       AND r.enabled
       AND d.is_active
       AND d.token_revoked_at IS NULL;
$$;

REVOKE EXECUTE ON FUNCTION rules.offline_watchdog_candidates() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION rules.offline_watchdog_candidates() TO nabd_app;

CREATE OR REPLACE FUNCTION rules.rearm_offline_rule(p_tenant uuid, p_rule_id uuid)
RETURNS boolean
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = rules, pg_temp
AS $$
DECLARE
    changed boolean;
BEGIN
    UPDATE rules.rule_eval_state s
       SET last_state      = 'normal',
           violating_since = NULL,
           fired           = false,
           state_version   = s.state_version + 1
      FROM rules.rules r
     WHERE r.id = s.rule_id
       AND r.id = p_rule_id
       AND r.tenant_id = p_tenant
       AND r.rule_type = 'offline'
    RETURNING true INTO changed;

    RETURN COALESCE(changed, false);
END;
$$;

REVOKE ALL ON FUNCTION rules.rearm_offline_rule(uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION rules.rearm_offline_rule(uuid, uuid) TO nabd_app;

COMMIT;
