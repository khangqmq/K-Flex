BEGIN;

CREATE FUNCTION catalog.api_media_movie(uuid) RETURNS SETOF uuid LANGUAGE sql STABLE AS $$
    SELECT id FROM catalog.movies WHERE id = $1 AND deleted_at IS NULL;
$$;

CREATE FUNCTION catalog.api_lock_media_movie(uuid) RETURNS uuid LANGUAGE sql AS $$
    SELECT id FROM catalog.movies WHERE id = $1 FOR UPDATE;
$$;

CREATE FUNCTION media.api_asset_precedes(uuid, timestamptz, uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT FROM media.assets WHERE id = $1 AND (created_at, id) < ($2, $3)
    );
$$;

CREATE FUNCTION catalog.api_activate_media_asset(uuid, uuid, timestamptz) RETURNS void LANGUAGE sql AS $$
    UPDATE catalog.movies SET active_asset_id = $2, updated_at = CURRENT_TIMESTAMP
    WHERE id = $1 AND deleted_at IS NULL
        AND (active_asset_id IS NULL OR media.api_asset_precedes(active_asset_id, $3, $2));
$$;

CREATE FUNCTION platform.api_enqueue_media_job(uuid) RETURNS void LANGUAGE sql AS $$
    INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
    VALUES (gen_random_uuid(), 'media.encode', jsonb_build_object('assetId', $1), $1::text, 3);
$$;

CREATE FUNCTION platform.api_expire_media_jobs() RETURNS SETOF text LANGUAGE sql AS $$
    WITH exhausted AS (
        SELECT id FROM platform.jobs
        WHERE kind = 'media.encode' AND state = 'running' AND attempts = max_attempts
            AND lease_until <= CURRENT_TIMESTAMP
        ORDER BY lease_until, id LIMIT 50 FOR UPDATE SKIP LOCKED
    )
    UPDATE platform.jobs AS job SET state = 'dead', lease_token = NULL, lease_until = NULL,
        finished_at = CURRENT_TIMESTAMP, last_error_code = 'lease_expired'
    FROM exhausted WHERE job.id = exhausted.id
    RETURNING job.dedup_key;
$$;

CREATE FUNCTION platform.api_claim_media_job(interval)
RETURNS TABLE (id uuid, lease_token uuid, dedup_key text, lease_until timestamptz) LANGUAGE sql AS $$
    WITH candidate AS (
        SELECT id FROM platform.jobs
        WHERE kind = 'media.encode' AND attempts < max_attempts AND
            ((state = 'queued' AND available_at <= CURRENT_TIMESTAMP) OR
             (state = 'running' AND lease_until <= CURRENT_TIMESTAMP))
        ORDER BY available_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
    )
    UPDATE platform.jobs AS job SET state = 'running', attempts = attempts + 1,
        lease_token = gen_random_uuid(), lease_until = clock_timestamp() + $1
    FROM candidate WHERE job.id = candidate.id
    RETURNING job.id, job.lease_token, job.dedup_key, job.lease_until;
$$;

CREATE FUNCTION platform.api_renew_media_job(uuid, uuid, interval) RETURNS timestamptz LANGUAGE sql AS $$
    UPDATE platform.jobs SET lease_until = clock_timestamp() + $3
    WHERE id = $1 AND state = 'running' AND lease_token = $2 AND lease_until > clock_timestamp()
    RETURNING lease_until;
$$;

CREATE FUNCTION platform.api_finish_media_job(uuid, uuid) RETURNS text LANGUAGE sql AS $$
    UPDATE platform.jobs SET state = 'succeeded', lease_token = NULL, lease_until = NULL,
        last_error_code = NULL, finished_at = CURRENT_TIMESTAMP
    WHERE id = $1 AND state = 'running' AND lease_token = $2 AND lease_until > clock_timestamp()
    RETURNING dedup_key;
$$;

CREATE FUNCTION platform.api_fail_media_job(uuid, uuid, text, boolean)
RETURNS TABLE (dedup_key text, state text) LANGUAGE sql AS $$
    UPDATE platform.jobs AS job SET
        state = CASE WHEN $4 AND attempts < max_attempts THEN 'queued' ELSE 'dead' END,
        finished_at = CASE WHEN $4 AND attempts < max_attempts THEN NULL ELSE CURRENT_TIMESTAMP END,
        lease_token = NULL, lease_until = NULL, last_error_code = $3,
        available_at = CURRENT_TIMESTAMP + make_interval(secs => 20 * attempts + random() * 5)
    WHERE id = $1 AND job.state = 'running' AND lease_token = $2 AND lease_until > clock_timestamp()
    RETURNING job.dedup_key, job.state;
$$;

CREATE FUNCTION media.api_fail_encode_asset(uuid, text) RETURNS void LANGUAGE sql AS $$
    UPDATE media.assets SET state = 'failed', error_code = $2, updated_at = CURRENT_TIMESTAMP
    WHERE id = $1 AND state = 'processing';
$$;

CREATE FUNCTION media.api_register_encode_attempt(uuid, uuid, timestamptz)
RETURNS TABLE (asset_id uuid, source_key text, expected_bytes bigint, source_etag text) LANGUAGE sql AS $$
    WITH processing AS (
        UPDATE media.assets AS asset SET state = 'processing', updated_at = CURRENT_TIMESTAMP
        WHERE asset.id = $1 AND asset.state IN ('uploaded', 'processing')
        RETURNING asset.id, asset.source_key, asset.expected_bytes, asset.source_etag
    ), registered AS (
        INSERT INTO media.encode_attempts (lease_token, asset_id, cleanup_after)
        SELECT $2, id, $3 FROM processing
        RETURNING media.encode_attempts.asset_id
    )
    SELECT id, processing.source_key, processing.expected_bytes, processing.source_etag
    FROM processing JOIN registered ON registered.asset_id = processing.id;
$$;

CREATE FUNCTION media.api_claim_encode_job(interval, interval)
RETURNS TABLE (job_id uuid, lease_token uuid, asset_id uuid, source_key text, expected_bytes bigint, source_etag text)
LANGUAGE sql AS $$
    SELECT media.api_fail_encode_asset(dead.dedup_key::uuid, 'lease_expired')
    FROM platform.api_expire_media_jobs() AS dead(dedup_key);

    SELECT job.id, job.lease_token, asset.asset_id, asset.source_key, asset.expected_bytes, asset.source_etag
    FROM platform.api_claim_media_job($1) AS job
    CROSS JOIN LATERAL media.api_register_encode_attempt(job.dedup_key::uuid, job.lease_token, job.lease_until + $2) AS asset;
$$;

CREATE FUNCTION media.api_record_encode_failure(uuid, uuid, text, boolean, interval) RETURNS void LANGUAGE sql AS $$
    SELECT media.api_fail_encode_asset($1, $3) WHERE $4;

    UPDATE media.encode_attempts SET cleanup_after = CURRENT_TIMESTAMP + $5 WHERE lease_token = $2;
$$;

COMMIT;
