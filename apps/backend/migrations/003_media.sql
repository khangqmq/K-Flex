BEGIN;

CREATE SCHEMA media;

CREATE TABLE media.assets (
    id uuid PRIMARY KEY,
    movie_id uuid NOT NULL REFERENCES catalog.movies (id) ON DELETE RESTRICT,
    source_key text NOT NULL UNIQUE,
    expected_bytes bigint NOT NULL CHECK (expected_bytes > 0),
    state text NOT NULL DEFAULT 'pending_upload'
        CHECK (state IN ('pending_upload', 'uploaded', 'processing', 'ready', 'failed', 'abandoned')),
    master_playlist_key text,
    duration_ms bigint CHECK (duration_ms > 0),
    error_code text,
    upload_expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE (movie_id, id),
    CHECK (state <> 'ready' OR (master_playlist_key IS NOT NULL AND duration_ms IS NOT NULL))
);
CREATE INDEX assets_movie_pagination_idx ON media.assets (movie_id, created_at DESC, id DESC);
CREATE INDEX assets_pending_expiration_idx ON media.assets (upload_expires_at, id)
    WHERE state = 'pending_upload';

ALTER TABLE catalog.movies ADD CONSTRAINT movies_active_asset_fkey
    FOREIGN KEY (id, active_asset_id) REFERENCES media.assets (movie_id, id) ON DELETE RESTRICT;

COMMIT;
