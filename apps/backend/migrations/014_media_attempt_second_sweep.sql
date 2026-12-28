BEGIN;

ALTER TABLE media.encode_attempts ADD COLUMN first_swept_at timestamptz;

COMMIT;
