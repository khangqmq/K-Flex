BEGIN;

INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
VALUES ('0890c668-ba45-41c9-be32-3d6aa7c1701c', 'system.noop', '{}', 'local-seed', 1)
ON CONFLICT (kind, dedup_key) DO NOTHING;

COMMIT;
