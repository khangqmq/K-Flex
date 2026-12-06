BEGIN;

DO $test$
DECLARE
    test_account_id uuid := gen_random_uuid();
    test_profile_id uuid := gen_random_uuid();
    test_movie_id uuid := gen_random_uuid();
    other_movie_id uuid := gen_random_uuid();
    test_asset_id uuid := gen_random_uuid();
BEGIN
    INSERT INTO identity.accounts (id, email, normalized_email, password_hash)
    VALUES (test_account_id, 'schema-test@example.test', 'schema-test@example.test', 'test-hash');
    INSERT INTO identity.profiles (id, account_id, name)
    VALUES (test_profile_id, test_account_id, 'Schema test');

    INSERT INTO catalog.movies (id, title, overview, attribution)
    VALUES (test_movie_id, 'Interstellar', 'Test', 'Synthetic data'),
           (other_movie_id, 'Other title', '', 'Synthetic data');
    INSERT INTO search.documents (movie_id, title, overview)
    VALUES (test_movie_id, 'Interstellar', 'Test');
    IF NOT EXISTS (
        SELECT FROM search.documents
        WHERE movie_id = test_movie_id AND title % 'intersteller'
            AND fts @@ plainto_tsquery('simple', 'interstellar')
    ) THEN
        RAISE EXCEPTION 'Search did not index the sample title';
    END IF;

    INSERT INTO media.assets (id, movie_id, source_key, expected_bytes, upload_expires_at)
    VALUES (test_asset_id, test_movie_id, test_asset_id::text, 42, now() + interval '1 day');
    BEGIN
        UPDATE catalog.movies SET active_asset_id = test_asset_id WHERE id = other_movie_id;
        RAISE EXCEPTION 'Catalog accepted an asset belonging to another movie';
    EXCEPTION WHEN foreign_key_violation THEN
        NULL;
    END;

    INSERT INTO activity.progress (profile_id, movie_id, position_ms, playback_epoch, report_seq)
    VALUES (test_profile_id, test_movie_id, 0, nextval('playback.session_epoch'), 0);
    BEGIN
        DELETE FROM identity.profiles WHERE id = test_profile_id;
        RAISE EXCEPTION 'Profile deletion ignored existing progress';
    EXCEPTION WHEN foreign_key_violation THEN
        NULL;
    END;

    BEGIN
        INSERT INTO billing.subscriptions (account_id, provider, status)
        VALUES (test_account_id, 'stripe', 'active');
        RAISE EXCEPTION 'Active subscription omitted the paid-through date';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;
END
$test$;

ROLLBACK;
