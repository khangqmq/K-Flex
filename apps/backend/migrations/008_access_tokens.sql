BEGIN;

CREATE TABLE identity.access_tokens (
    token_hash bytea PRIMARY KEY,
    family_id uuid NOT NULL REFERENCES identity.refresh_families (id) ON DELETE CASCADE,
    expires_at timestamptz NOT NULL
);

CREATE INDEX access_tokens_family_idx ON identity.access_tokens (family_id);
CREATE INDEX access_tokens_expires_idx ON identity.access_tokens (expires_at);

COMMIT;
