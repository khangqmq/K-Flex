BEGIN;

ALTER TABLE media.assets ADD COLUMN source_etag text, ADD COLUMN source_deleted_at timestamptz;

CREATE INDEX assets_abandoned_cleanup_idx ON media.assets (upload_expires_at, id)
    WHERE state = 'abandoned' AND source_deleted_at IS NULL;

CREATE TABLE media.encode_attempts (
    lease_token uuid PRIMARY KEY,
    asset_id uuid NOT NULL REFERENCES media.assets (id) ON DELETE CASCADE,
    cleanup_after timestamptz NOT NULL
);
CREATE INDEX encode_attempts_cleanup_idx ON media.encode_attempts (cleanup_after, lease_token);

CREATE FUNCTION media.validate_asset_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (OLD.state = 'pending_upload' AND NEW.state IN ('uploaded', 'abandoned')) OR
       (OLD.state = 'uploaded' AND NEW.state = 'processing') OR
       (OLD.state = 'processing' AND NEW.state IN ('ready', 'failed')) THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'Invalid media asset transition from % to %', OLD.state, NEW.state
        USING ERRCODE = 'check_violation';
END;
$$;

CREATE TRIGGER assets_state_transition BEFORE UPDATE OF state ON media.assets
    FOR EACH ROW WHEN (OLD.state IS DISTINCT FROM NEW.state)
    EXECUTE FUNCTION media.validate_asset_state();

COMMIT;
