#!/bin/sh
set -eu

for migration in /migrations/[0-9]*.sql; do
    version=$(basename "$migration")
    {
        cat <<'SQL'
BEGIN;
SELECT pg_advisory_xact_lock(20261130);
CREATE TABLE IF NOT EXISTS public.schema_migrations (
    version text PRIMARY KEY,
    applied_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);
SELECT NOT EXISTS (
    SELECT 1 FROM public.schema_migrations WHERE version = :'version'
) AS pending_migration \gset
\if :pending_migration
SQL
        # Keep the standalone SQL usable with psql and commit it once with the migration record.
        sed -e 's/\r$//' -e '/^BEGIN;$/d' -e '/^COMMIT;$/d' "$migration"
        cat <<'SQL'
INSERT INTO public.schema_migrations (version) VALUES (:'version');
\endif
COMMIT;
SQL
    } | psql -X -v ON_ERROR_STOP=1 -v "version=$version"
done
