-- 0035__user_scoped_session.sql — P5 spec 09b S2b (plan/04 §10, plan/07 §3 rows 2–4)
-- (a) The realm-keyed lookup from 0034 is the only login lookup now: the one-argument
--     overload has no callers left after this commit, and leaving it would keep an
--     ambiguous door open on an email that can exist in both realms (0034's per-realm
--     uniqueness). Dropped, not deprecated — one door, one signature.
-- (b) The session lane is USER-scoped, not tenant-scoped: a staff session has no tenant
--     to scope by, and a customer's own tokens must be reachable without naming one.
--     Strictly NARROWER than the wall it replaces (one user, not a whole tenant): the
--     rotation UPDATE, logout revoke and reset writes all go through app.current_user.
--     The pre-auth lookups (find_refresh_session, find_reset_token) are SECURITY DEFINER
--     and unaffected; rotation still runs in a user scope, so n != 1 still means replay.
--
-- NULLIF is not decoration: a transaction-local set_config on a custom GUC resets to ''
-- (measured in S1), and a pooled connection that ran a self query then a tenant query
-- would cast ''::uuid and die with 22P02. Every tenant policy in the house already
-- guards this; the two rewritten policies do the same.
BEGIN;

DROP FUNCTION IF EXISTS identity.find_login_user(text);

DROP POLICY IF EXISTS tenant_isolation_refresh_tokens ON identity.refresh_tokens;
CREATE POLICY user_isolation_refresh_tokens ON identity.refresh_tokens
    USING (user_id = NULLIF(current_setting('app.current_user', true), '')::uuid);

DROP POLICY IF EXISTS tenant_isolation_password_reset_tokens ON identity.password_reset_tokens;
CREATE POLICY user_isolation_password_reset_tokens ON identity.password_reset_tokens
    USING (user_id = NULLIF(current_setting('app.current_user', true), '')::uuid);

COMMIT;
