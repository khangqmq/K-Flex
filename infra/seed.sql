BEGIN;

INSERT INTO catalog.movies (id, title, overview, attribution)
VALUES ('f86ec37e-035d-4bac-b0fb-637ce5ccbc75', 'Sample title', 'Development fixture.',
        'Synthetic development fixture')
ON CONFLICT (id) DO NOTHING;

INSERT INTO search.documents (movie_id, title, overview)
VALUES ('f86ec37e-035d-4bac-b0fb-637ce5ccbc75', 'Sample title', 'Development fixture.')
ON CONFLICT (movie_id) DO NOTHING;

INSERT INTO platform.jobs (id, kind, payload, dedup_key, max_attempts)
VALUES ('0890c668-ba45-41c9-be32-3d6aa7c1701c', 'system.noop', '{}', 'local-seed', 1)
ON CONFLICT (kind, dedup_key) DO NOTHING;

COMMIT;
