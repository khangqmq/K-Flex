BEGIN;

CREATE TABLE platform.mail_delivery_metrics (
    outcome text PRIMARY KEY CHECK (outcome IN ('success', 'failure')),
    total bigint NOT NULL DEFAULT 0 CHECK (total >= 0)
);
INSERT INTO platform.mail_delivery_metrics (outcome) VALUES ('success'), ('failure');

COMMIT;
