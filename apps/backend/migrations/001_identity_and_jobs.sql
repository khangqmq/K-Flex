BEGIN;

CREATE SCHEMA identity;
CREATE SCHEMA platform;

CREATE TABLE identity.accounts (
    id uuid PRIMARY KEY,
    email text NOT NULL,
    normalized_email text NOT NULL UNIQUE,
    password_hash text NOT NULL,
    role text NOT NULL DEFAULT 'viewer' CHECK (role IN ('viewer', 'admin')),
    email_verified_at timestamptz,
    deletion_requested_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE identity.profiles (
    id uuid PRIMARY KEY,
    account_id uuid NOT NULL REFERENCES identity.accounts (id) ON DELETE CASCADE,
    name text NOT NULL CHECK (char_length(btrim(name)) BETWEEN 1 AND 60),
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX profiles_account_pagination_idx
    ON identity.profiles (account_id, created_at DESC, id DESC);

CREATE TABLE identity.refresh_families (
    id uuid PRIMARY KEY,
    account_id uuid NOT NULL REFERENCES identity.accounts (id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    expires_at timestamptz NOT NULL CHECK (expires_at > created_at),
    revoked_at timestamptz
);

CREATE INDEX refresh_families_account_idx
    ON identity.refresh_families (account_id);

CREATE TABLE identity.refresh_tokens (
    id uuid PRIMARY KEY,
    family_id uuid NOT NULL REFERENCES identity.refresh_families (id) ON DELETE CASCADE,
    token_hash bytea NOT NULL UNIQUE,
    issued_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    used_at timestamptz
);

CREATE INDEX refresh_tokens_family_idx
    ON identity.refresh_tokens (family_id);

CREATE UNIQUE INDEX refresh_tokens_one_current_per_family_idx
    ON identity.refresh_tokens (family_id)
    WHERE used_at IS NULL;

CREATE TABLE identity.email_tokens (
    id uuid PRIMARY KEY,
    account_id uuid NOT NULL REFERENCES identity.accounts (id) ON DELETE CASCADE,
    purpose text NOT NULL CHECK (purpose IN ('verify_email', 'reset_password')),
    token_hash bytea NOT NULL UNIQUE,
    key_version smallint NOT NULL,
    issued_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    expires_at timestamptz NOT NULL CHECK (expires_at > issued_at),
    used_at timestamptz
);

CREATE INDEX email_tokens_account_purpose_idx
    ON identity.email_tokens (account_id, purpose);

CREATE INDEX email_tokens_expiration_idx ON identity.email_tokens (expires_at);

CREATE TABLE identity.audit_log (
    id uuid PRIMARY KEY,
    account_id uuid REFERENCES identity.accounts (id) ON DELETE SET NULL,
    event_type text NOT NULL,
    event_key text,
    details jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE UNIQUE INDEX audit_log_event_key_idx
    ON identity.audit_log (event_key)
    WHERE event_key IS NOT NULL;

CREATE INDEX audit_log_account_pagination_idx
    ON identity.audit_log (account_id, created_at DESC, id DESC);

CREATE TABLE platform.jobs (
    id uuid PRIMARY KEY,
    kind text NOT NULL,
    payload jsonb NOT NULL,
    dedup_key text NOT NULL,
    state text NOT NULL DEFAULT 'queued' CHECK (state IN ('queued', 'running', 'succeeded', 'dead')),
    available_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    attempts integer NOT NULL DEFAULT 0,
    max_attempts integer NOT NULL CHECK (max_attempts > 0),
    lease_token uuid,
    lease_until timestamptz,
    last_error_code text,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    finished_at timestamptz,
    UNIQUE (kind, dedup_key),
    CONSTRAINT jobs_attempts_in_range CHECK (attempts BETWEEN 0 AND max_attempts),
    CONSTRAINT jobs_lease_matches_state CHECK (
        (state = 'running' AND lease_token IS NOT NULL AND lease_until IS NOT NULL)
        OR (state <> 'running' AND lease_token IS NULL AND lease_until IS NULL)
    ),
    CONSTRAINT jobs_finished_at_matches_state CHECK (
        (state IN ('succeeded', 'dead')) = (finished_at IS NOT NULL)
    )
);

CREATE INDEX jobs_claim_idx
    ON platform.jobs (available_at, id)
    WHERE state = 'queued';

CREATE INDEX jobs_expired_lease_idx
    ON platform.jobs (lease_until, id)
    WHERE state = 'running';

COMMIT;
