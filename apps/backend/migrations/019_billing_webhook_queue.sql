BEGIN;

ALTER TABLE billing.payment_events ADD COLUMN next_attempt_at timestamptz;

UPDATE billing.payment_events SET next_attempt_at = now()
WHERE provider = 'stripe' AND outcome = 'error'
    AND event_type IN ('invoice.paid', 'invoice.payment_failed',
        'customer.subscription.updated', 'customer.subscription.deleted');

CREATE INDEX payment_events_ready_idx
    ON billing.payment_events (next_attempt_at, id)
    WHERE provider = 'stripe' AND next_attempt_at IS NOT NULL;

CREATE FUNCTION identity.api_record_stripe_event(uuid, text, text) RETURNS void LANGUAGE sql AS $$
    INSERT INTO identity.audit_log (id, account_id, event_type, event_key, details)
    VALUES (gen_random_uuid(), $1, 'billing.subscription_changed', 'stripe:' || $2,
        jsonb_build_object('status', $3));
$$;

COMMIT;
