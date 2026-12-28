BEGIN;

ALTER TABLE billing.subscriptions
    ADD COLUMN checkout_attempt uuid,
    ADD COLUMN checkout_session_id text,
    ADD CONSTRAINT subscriptions_checkout_pair CHECK ((checkout_attempt IS NULL) = (checkout_session_id IS NULL));

COMMIT;
