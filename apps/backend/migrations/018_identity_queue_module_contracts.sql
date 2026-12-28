BEGIN;

CREATE FUNCTION platform.api_enqueue_job(uuid, text, jsonb, text, integer)
RETURNS void LANGUAGE sql AS $$
    INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
    VALUES ($1, $2, $3, $4, $5)
    ON CONFLICT DO NOTHING;
$$;

CREATE FUNCTION platform.api_enqueue_initial_verification(uuid)
RETURNS void LANGUAGE sql AS $$
    INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
    VALUES ($1, 'identity.verify_email', jsonb_build_object('accountId', $1), $1::text, 24);
$$;

CREATE FUNCTION platform.api_remove_account_email_jobs(uuid)
RETURNS void LANGUAGE sql AS $$
    DELETE FROM platform.jobs
    WHERE kind IN ('identity.verify_email', 'identity.reset_password') AND payload->>'accountId' = $1::text;
$$;

CREATE FUNCTION platform.api_obsolete_password_reset_jobs(uuid)
RETURNS void LANGUAGE sql AS $$
    UPDATE platform.jobs SET state = 'succeeded', lease_token = NULL, lease_until = NULL,
        finished_at = now(), last_error_code = NULL, payload = '{}'
    WHERE kind = 'identity.reset_password' AND payload->>'accountId' = $1::text
        AND state IN ('queued', 'running');
$$;

CREATE FUNCTION platform.api_claim_account_email(uuid)
RETURNS TABLE (id uuid, account_id uuid, purpose text) LANGUAGE sql AS $$
    WITH retired AS (
        DELETE FROM platform.jobs WHERE id IN (
            SELECT id FROM platform.jobs
            WHERE kind IN ('identity.verify_email', 'identity.reset_password') AND finished_at < now() - interval '30 days'
            ORDER BY finished_at, id LIMIT 50 FOR UPDATE SKIP LOCKED
        )
    ), exhausted AS (
        UPDATE platform.jobs SET state = 'dead', lease_token = NULL, lease_until = NULL,
            finished_at = now(), last_error_code = 'lease_expired',
            payload = CASE WHEN kind = 'identity.reset_password' THEN '{}'::jsonb ELSE payload END
        WHERE kind IN ('identity.verify_email', 'identity.reset_password')
            AND state = 'running' AND lease_until <= now() AND attempts = max_attempts
    ), ready AS (
        SELECT id FROM platform.jobs
        WHERE kind IN ('identity.verify_email', 'identity.reset_password') AND attempts < max_attempts
            AND (state = 'queued' AND available_at <= now() OR state = 'running' AND lease_until <= now())
        ORDER BY available_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
    )
    UPDATE platform.jobs j
    SET state = 'running', attempts = attempts + 1, lease_token = $1, lease_until = now() + interval '60 seconds'
    FROM ready WHERE j.id = ready.id
    RETURNING j.id, (j.payload->>'accountId')::uuid, split_part(j.kind, '.', 2);
$$;

CREATE FUNCTION platform.api_account_email_lease_created_at(uuid, uuid)
RETURNS TABLE (created_at timestamptz) LANGUAGE sql AS $$
    SELECT created_at FROM platform.jobs WHERE id = $1 AND lease_token = $2 AND lease_until > clock_timestamp();
$$;

CREATE FUNCTION platform.api_renew_account_email(uuid, uuid)
RETURNS boolean LANGUAGE sql AS $$
    WITH renewed AS (
        UPDATE platform.jobs SET lease_until = clock_timestamp() + interval '60 seconds'
        WHERE id = $1 AND lease_token = $2 AND lease_until > clock_timestamp()
        RETURNING 1
    )
    SELECT EXISTS (SELECT 1 FROM renewed);
$$;

CREATE FUNCTION platform.api_finish_account_email(uuid, uuid, boolean)
RETURNS void LANGUAGE sql AS $$
    WITH finished AS (
        UPDATE platform.jobs
        SET state = CASE WHEN $3 IS DISTINCT FROM false THEN 'succeeded'
                WHEN attempts = max_attempts THEN 'dead' ELSE 'queued' END,
            lease_token = NULL, lease_until = NULL,
            last_error_code = CASE WHEN $3 = false THEN 'smtp_error' END,
            available_at = CASE WHEN $3 = false THEN now() +
                make_interval(secs => LEAST(3600, 15 * power(2, attempts - 1) * (1 + random() / 5)))
                ELSE available_at END,
            finished_at = CASE WHEN $3 IS DISTINCT FROM false OR attempts = max_attempts THEN now() END,
            payload = CASE WHEN kind = 'identity.reset_password'
                AND ($3 IS DISTINCT FROM false OR attempts = max_attempts) THEN '{}'::jsonb ELSE payload END
        WHERE id = $1 AND lease_token = $2 AND lease_until > clock_timestamp() RETURNING id
    )
    UPDATE platform.mail_delivery_metrics SET total = total + 1
    WHERE outcome = CASE WHEN $3 THEN 'success' WHEN NOT $3 THEN 'failure' END AND EXISTS (SELECT 1 FROM finished);
$$;

CREATE FUNCTION platform.api_claim_tmdb_sync(uuid)
RETURNS integer LANGUAGE sql AS $$
    INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
    VALUES (gen_random_uuid(), 'catalog.tmdb', '{}', 'popular', 1)
    ON CONFLICT (kind, dedup_key) DO NOTHING;

    UPDATE platform.jobs
    SET state = 'running', attempts = 1, lease_token = $1, lease_until = now() + interval '15 minutes'
    WHERE kind = 'catalog.tmdb' AND dedup_key = 'popular'
        AND (state = 'queued' AND available_at <= now() OR state = 'running' AND lease_until <= now())
        AND coalesce((payload->>'tmdbOpenUntil')::timestamptz, '-infinity') <= now()
    RETURNING coalesce((payload->>'tmdbConsecutiveFailures')::integer, 0);
$$;

CREATE FUNCTION platform.api_finish_tmdb_sync(uuid, interval, text, integer, integer)
RETURNS boolean LANGUAGE sql AS $$
    WITH finished AS (
        UPDATE platform.jobs
        SET state = 'queued', attempts = 0, available_at = now() + $2, last_error_code = $3,
            lease_token = NULL, lease_until = NULL,
            payload = CASE WHEN $4 IS NULL THEN payload ELSE payload || jsonb_build_object(
                'tmdbConsecutiveFailures', $4,
                'tmdbOpenUntil', CASE WHEN $4 >= $5 THEN now() + $2 END
            ) END
        WHERE kind = 'catalog.tmdb' AND lease_token = $1 AND lease_until > now()
        RETURNING 1
    )
    SELECT count(*) = 1 FROM finished;
$$;

CREATE FUNCTION platform.api_complete_sample_job()
RETURNS uuid LANGUAGE sql AS $$
    WITH next_job AS (
        SELECT id FROM platform.jobs
        WHERE kind = 'system.noop' AND state = 'queued'
            AND available_at <= CURRENT_TIMESTAMP AND attempts < max_attempts
        ORDER BY available_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
    )
    UPDATE platform.jobs AS job
    SET state = 'succeeded', attempts = attempts + 1, finished_at = CURRENT_TIMESTAMP
    FROM next_job WHERE job.id = next_job.id
    RETURNING job.id;
$$;

CREATE FUNCTION platform.api_probe_jobs()
RETURNS integer LANGUAGE sql AS $$
    SELECT 1 FROM platform.jobs LIMIT 1;
$$;

CREATE FUNCTION platform.api_queue_metrics()
RETURNS TABLE (ready bigint, oldest_seconds double precision, errors bigint, mail_success bigint, mail_failure bigint)
LANGUAGE sql STABLE AS $$
    WITH jobs AS (
        SELECT state, last_error_code,
            CASE WHEN state = 'queued' THEN available_at WHEN state = 'running' THEN lease_until END AS ready_at
        FROM platform.jobs
    )
    SELECT count(*) FILTER (WHERE ready_at <= now()),
        coalesce(extract(epoch FROM now() - min(ready_at) FILTER (WHERE ready_at <= now())), 0)::double precision,
        count(*) FILTER (WHERE state = 'dead' OR last_error_code IS NOT NULL),
        (SELECT total FROM platform.mail_delivery_metrics WHERE outcome = 'success'),
        (SELECT total FROM platform.mail_delivery_metrics WHERE outcome = 'failure')
    FROM jobs;
$$;

CREATE FUNCTION identity.api_delete_account(uuid)
RETURNS void LANGUAGE sql AS $$
    SELECT platform.api_remove_account_email_jobs($1);
    DELETE FROM identity.accounts WHERE id = $1;
$$;

CREATE FUNCTION identity.api_claim_account_email(uuid)
RETURNS TABLE (id uuid, account_id uuid, purpose text) LANGUAGE sql AS $$
    DELETE FROM identity.email_tokens WHERE id IN (
        SELECT id FROM identity.email_tokens WHERE expires_at <= now()
        ORDER BY expires_at LIMIT 50 FOR UPDATE SKIP LOCKED
    );

    SELECT id, account_id, purpose FROM platform.api_claim_account_email($1);
$$;

CREATE FUNCTION identity.api_issue_account_email_token(uuid, uuid, uuid, text, bytea, interval)
RETURNS text LANGUAGE sql AS $$
    WITH recipient AS (
        SELECT a.id, a.email
        FROM identity.accounts a CROSS JOIN platform.api_account_email_lease_created_at($1, $2) j
        WHERE a.id = $3 AND a.deletion_requested_at IS NULL
            AND ($4 <> 'verify_email' OR a.email_verified_at IS NULL)
            AND ($4 <> 'reset_password' OR a.password_changed_at IS NULL OR j.created_at > a.password_changed_at)
        FOR UPDATE OF a
    ), issued AS (
        INSERT INTO identity.email_tokens (id, account_id, purpose, token_hash, key_version, expires_at)
        SELECT $2, id, $4, $5, 1, now() + $6 FROM recipient RETURNING account_id
    )
    SELECT r.email FROM recipient r JOIN issued i ON i.account_id = r.id;
$$;

COMMIT;
