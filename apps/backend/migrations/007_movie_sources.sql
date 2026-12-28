BEGIN;

ALTER TABLE catalog.movies ADD COLUMN source_url text;

COMMIT;
