BEGIN;

DO $test$
DECLARE
    test_account_id uuid := gen_random_uuid();
    test_family_id uuid := gen_random_uuid();
    test_job_id uuid := gen_random_uuid();
    test_audit_id uuid := gen_random_uuid();
BEGIN
    INSERT INTO identity.accounts (id, email, normalized_email, password_hash)
    VALUES (test_account_id, 'Viewer@example.test', 'viewer@example.test', 'test-hash');

    BEGIN
        INSERT INTO identity.accounts (id, email, normalized_email, password_hash)
        VALUES (gen_random_uuid(), 'viewer@example.test', 'viewer@example.test', 'test-hash');
        RAISE EXCEPTION 'Duplicate normalized email was allowed';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;

    INSERT INTO identity.profiles (id, account_id, name)
    VALUES (gen_random_uuid(), test_account_id, 'Viewer');

    INSERT INTO identity.refresh_families (id, account_id, expires_at)
    VALUES (test_family_id, test_account_id, now() + interval '1 day');

    INSERT INTO identity.refresh_tokens (id, family_id, token_hash)
    VALUES (gen_random_uuid(), test_family_id, decode('1234', 'hex'));

    BEGIN
        INSERT INTO identity.refresh_tokens (id, family_id, token_hash)
        VALUES (gen_random_uuid(), test_family_id, decode('5678', 'hex'));
        RAISE EXCEPTION 'Two current refresh tokens were allowed in one family';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;

    INSERT INTO identity.email_tokens
        (id, account_id, purpose, token_hash, key_version, expires_at)
    VALUES
        (gen_random_uuid(), test_account_id, 'verify_email', decode('abcd', 'hex'), 1, now() + interval '1 day');

    INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
    VALUES (test_job_id, 'send_email', jsonb_build_object('account_id', test_account_id), test_account_id::text, 3);

    BEGIN
        INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
        VALUES (gen_random_uuid(), 'send_email', '{}', test_account_id::text, 3);
        RAISE EXCEPTION 'Duplicate job was allowed';
    EXCEPTION WHEN unique_violation THEN
        NULL;
    END;

    BEGIN
        UPDATE platform.jobs SET state = 'running', attempts = 1 WHERE id = test_job_id;
        RAISE EXCEPTION 'Running job without a lease was allowed';
    EXCEPTION WHEN check_violation THEN
        NULL;
    END;

    UPDATE platform.jobs
    SET state = 'running', attempts = 1,
        lease_token = gen_random_uuid(), lease_until = now() + interval '1 minute'
    WHERE id = test_job_id;

    INSERT INTO identity.audit_log (id, account_id, event_type)
    VALUES (test_audit_id, test_account_id, 'test_account_event');

    DELETE FROM identity.accounts WHERE id = test_account_id;
    IF EXISTS (SELECT 1 FROM identity.profiles WHERE account_id = test_account_id)
        OR EXISTS (SELECT 1 FROM identity.refresh_tokens WHERE family_id = test_family_id)
        OR EXISTS (SELECT 1 FROM identity.email_tokens WHERE account_id = test_account_id)
        OR NOT EXISTS (SELECT 1 FROM identity.audit_log WHERE id = test_audit_id AND account_id IS NULL) THEN
        RAISE EXCEPTION 'Account removal did not clean up Identity records';
    END IF;
END
$test$;

ROLLBACK;
