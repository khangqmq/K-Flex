BEGIN;

ALTER TABLE identity.accounts ADD COLUMN password_changed_at timestamptz;

CREATE INDEX jobs_account_email_claim_idx ON platform.jobs (available_at, id)
    WHERE kind IN ('identity.verify_email', 'identity.reset_password') AND state IN ('queued', 'running');

CREATE UNIQUE INDEX jobs_account_email_active_idx
    ON platform.jobs (kind, (COALESCE(payload->>'emailKey', payload->>'accountId')))
    WHERE kind IN ('identity.verify_email', 'identity.reset_password') AND state IN ('queued', 'running');

CREATE INDEX jobs_account_email_finished_idx ON platform.jobs (finished_at, id)
    WHERE kind IN ('identity.verify_email', 'identity.reset_password') AND finished_at IS NOT NULL;

COMMIT;
