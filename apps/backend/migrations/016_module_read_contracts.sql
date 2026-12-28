CREATE FUNCTION identity.api_lock_account(uuid, boolean) RETURNS boolean
LANGUAGE sql AS $$
    SELECT true FROM identity.accounts a
    WHERE a.id = $1 AND a.deletion_requested_at IS NULL
        AND (NOT $2 OR a.email_verified_at IS NOT NULL)
    FOR UPDATE OF a
$$;

CREATE FUNCTION identity.api_account_verified(uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM identity.accounts a
        WHERE a.id = $1 AND a.email_verified_at IS NOT NULL AND a.deletion_requested_at IS NULL
    )
$$;

CREATE FUNCTION identity.api_verified_profile(uuid, uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM identity.profiles p JOIN identity.accounts a ON a.id = p.account_id
        WHERE a.id = $1 AND p.id = $2 AND a.email_verified_at IS NOT NULL AND a.deletion_requested_at IS NULL
    )
$$;

CREATE FUNCTION identity.api_authenticate_reporters(bytea[])
RETURNS TABLE (account_id uuid, role text, email_verified boolean, profile_ids uuid[], ordinality bigint)
LANGUAGE sql STABLE AS $$
    SELECT a.id, a.role, a.email_verified_at IS NOT NULL,
        ARRAY(SELECT p.id FROM identity.profiles p WHERE p.account_id = a.id), requested.ordinality
    FROM unnest($1) WITH ORDINALITY AS requested(hash, ordinality)
    JOIN identity.access_tokens t ON t.token_hash = requested.hash
    JOIN identity.refresh_families f ON f.id = t.family_id
    JOIN identity.accounts a ON a.id = f.account_id
    WHERE t.expires_at > now() AND f.expires_at > now()
        AND f.revoked_at IS NULL AND a.deletion_requested_at IS NULL
$$;

CREATE FUNCTION identity.api_lock_progress_profiles(uuid[]) RETURNS TABLE (id uuid)
LANGUAGE sql AS $$
    SELECT p.id FROM identity.profiles p WHERE p.id = ANY($1)
    ORDER BY p.id FOR KEY SHARE OF p
$$;

CREATE FUNCTION billing.api_entitled_through(uuid) RETURNS TABLE (paid_through_at timestamptz)
LANGUAGE sql STABLE AS $$
    SELECT s.paid_through_at FROM billing.subscriptions s
    WHERE s.account_id = $1 AND s.status IN ('active', 'cancel_at_period_end', 'past_due')
        AND s.paid_through_at > now()
$$;

CREATE FUNCTION catalog.api_playback_asset(uuid) RETURNS TABLE (asset_id uuid)
LANGUAGE sql STABLE AS $$
    SELECT m.active_asset_id FROM catalog.movies m WHERE m.id = $1 AND m.deleted_at IS NULL
$$;

CREATE FUNCTION catalog.api_lock_progress_movies(uuid[]) RETURNS TABLE (id uuid)
LANGUAGE sql AS $$
    SELECT m.id FROM catalog.movies m WHERE m.id = ANY($1)
    ORDER BY m.id FOR KEY SHARE OF m
$$;

CREATE FUNCTION media.api_ready_asset(uuid) RETURNS TABLE (master_playlist_key text, duration_ms bigint)
LANGUAGE sql STABLE AS $$
    SELECT a.master_playlist_key, a.duration_ms FROM media.assets a WHERE a.id = $1 AND a.state = 'ready'
$$;
