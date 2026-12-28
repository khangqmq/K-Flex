BEGIN;

DO $test$
DECLARE
    movie_id uuid := gen_random_uuid();
    asset_id uuid := gen_random_uuid();
BEGIN
    INSERT INTO catalog.movies (id, title, overview, attribution)
    VALUES (movie_id, 'Media state test', '', 'Synthetic data');

    INSERT INTO media.assets (id, movie_id, source_key, expected_bytes, upload_expires_at)
    VALUES (asset_id, movie_id, asset_id::text, 1, now() + interval '24 hours');
    UPDATE media.assets SET state = 'uploaded' WHERE id = asset_id;
    UPDATE media.assets SET state = 'processing' WHERE id = asset_id;
    UPDATE media.assets SET state = 'failed' WHERE id = asset_id;

    BEGIN
        UPDATE media.assets
        SET state = 'ready', master_playlist_key = 'test/master.m3u8', duration_ms = 1
        WHERE id = asset_id;
        RAISE EXCEPTION 'A failed media asset could be made ready';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;
END
$test$;

ROLLBACK;
