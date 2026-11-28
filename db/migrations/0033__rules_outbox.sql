-- 0033__rules_outbox.sql — P4 spec 13 S2 (FR-33b, D13-3)
-- The transactional outbox for HTTP-ingested batches. An HTTP reading is durable
-- in telemetry.readings but never evaluated today (worth recap: the flush pump is
-- the ONLY CommittedBatch publisher — spec 13's hole (a)). The fix is not
-- publish-after-commit (a broker blip stores the reading and silently never
-- evaluates it) and not RabbitMQ (a second writer path to rule_eval_state): the
-- TICKET is written inside the readings' own transaction, and ProcessingHost
-- drains it into the same in-process bus MQTT uses (S3).
--
-- No FKs on tenant_id/device_id, same law as telemetry.readings (0003): a deleted
-- device must not block a commit that already passed the door, and the engine
-- drops what it cannot evaluate.
--
-- nabd_app: SELECT/INSERT/DELETE only — S3's drainer reads then deletes, and
-- nothing rewrites a ticket (no UPDATE). PUBLIC gets nothing.
BEGIN;

CREATE TABLE IF NOT EXISTS telemetry.rules_outbox (
    id         bigserial PRIMARY KEY,
    tenant_id  uuid        NOT NULL,
    device_id  uuid        NOT NULL,
    readings   jsonb       NOT NULL
                           CHECK (jsonb_typeof(readings) = 'array'
                                  AND jsonb_array_length(readings) > 0),
    created_at timestamptz NOT NULL DEFAULT now()
);

-- the drainer's ORDER BY id rides the primary key; this one serves S3's prune
CREATE INDEX IF NOT EXISTS rules_outbox_created_idx
    ON telemetry.rules_outbox (created_at);

REVOKE ALL ON telemetry.rules_outbox FROM PUBLIC;
GRANT SELECT, INSERT, DELETE ON telemetry.rules_outbox TO nabd_app;
GRANT USAGE, SELECT ON SEQUENCE telemetry.rules_outbox_id_seq TO nabd_app;

COMMIT;
