BEGIN;

ALTER TABLE catalog.movies ADD COLUMN editorial_override boolean NOT NULL DEFAULT false;

COMMIT;
