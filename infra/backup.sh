#!/bin/sh
# Container shell variables are intentionally expanded inside PostgreSQL.
# shellcheck disable=SC2016
set -eu
umask 077

export AWS_REGION="${AWS_REGION:-auto}"
: "${BACKUP_S3_ENDPOINT:?S3 endpoint required}"
: "${BACKUP_BUCKET:?backup bucket required}"
: "${AWS_ACCESS_KEY_ID:?S3 access key required}"
: "${AWS_SECRET_ACCESS_KEY:?S3 secret key required}"

cd "$(dirname "$0")/.."
# Keep Docker's standard dotenv discovery for local runs.
compose() {
    if [ -n "${COMPOSE_ENV_FILE:-}" ]; then
        docker compose --env-file "$COMPOSE_ENV_FILE" "$@"
    else
        docker compose "$@"
    fi
}

case "$AWS_ACCESS_KEY_ID:$AWS_SECRET_ACCESS_KEY" in
    *[!A-Za-z0-9_+/:=-]*) echo 'Unsupported character in S3 credentials.' >&2; exit 1 ;;
esac
case "$BACKUP_BUCKET" in
    *[!a-z0-9.-]*|'') echo 'Invalid backup bucket.' >&2; exit 1 ;;
esac
case "$BACKUP_S3_ENDPOINT" in
    https://*) ;;
    http://127.0.0.1:*|http://localhost:*)
        case "${BACKUP_S3_ENDPOINT##*:}" in
            ''|*[!0-9]*) echo 'Invalid loopback backup port.' >&2; exit 1 ;;
        esac ;;
    *) echo 'Use an HTTPS backup endpoint or loopback for a local test.' >&2; exit 1 ;;
esac

temp=$(mktemp)
trap 'rm -f "$temp"' EXIT
curl_s3() {
    # Send the signing credentials on stdin so they stay out of the process arguments.
    status=$(printf 'user = "%s:%s"\n' "$AWS_ACCESS_KEY_ID" "$AWS_SECRET_ACCESS_KEY" |
        curl --config - --aws-sigv4 "aws:amz:$AWS_REGION:s3" --fail --silent --show-error \
            --connect-timeout 10 --retry 3 --retry-connrefused --retry-delay 2 --write-out '%{http_code}' "$@")
    case "$status" in
        2[0-9][0-9]) ;;
        *) echo "S3 returned HTTP $status." >&2; return 1 ;;
    esac
}
object_url() {
    printf '%s/%s/%s' "${BACKUP_S3_ENDPOINT%/}" "$BACKUP_BUCKET" "$1"
}

case "${1:-}" in
    backup)
        key="postgres/$(date -u +%Y%m%dT%H%M%SZ)-$(basename "$temp").dump"
        compose exec -T postgres sh -ec 'exec pg_dump -U "$POSTGRES_USER" -d "${1:-$POSTGRES_DB}" --format=custom' \
            sh "${BACKUP_DATABASE:-}" > "$temp"
        compose exec -T postgres pg_restore --list < "$temp" > /dev/null
        # shortcut: uses one S3 PUT, switch to multipart before dumps exceed 5 GiB.
        curl_s3 --output /dev/null --upload-file "$temp" "$(object_url "$key")"
        printf '%s\n' "$key"
        ;;
    restore)
        key=${2:?backup object key required}
        database=${3:?new restore_check database name required}
        case "$key" in
            postgres/*[!A-Za-z0-9._-]*|*[!A-Za-z0-9/._-]*|*..*|postgres/*/*)
                echo 'Invalid backup object key.' >&2; exit 1 ;;
            postgres/*.dump) ;;
            *) echo 'Invalid backup object key.' >&2; exit 1 ;;
        esac
        case "$database" in
            restore_check_[a-z0-9]*) ;;
            *) echo 'Restore requires a new database named restore_check_…' >&2; exit 1 ;;
        esac
        case "$database" in
            *[!a-z0-9_]*) echo 'Invalid restore database name.' >&2; exit 1 ;;
        esac
        [ "${#database}" -le 63 ] || { echo 'Restore database name is too long.' >&2; exit 1; }
        curl_s3 --output "$temp" "$(object_url "$key")"
        compose exec -T postgres pg_restore --list < "$temp" > /dev/null
        compose exec -T postgres sh -ec 'createdb -U "$POSTGRES_USER" "$1"' sh "$database"
        if ! compose exec -T postgres sh -ec 'exec pg_restore -U "$POSTGRES_USER" --dbname="$1" --exit-on-error --single-transaction --no-owner --no-acl' \
            sh "$database" < "$temp"; then
            compose exec -T postgres sh -ec 'dropdb -U "$POSTGRES_USER" --if-exists "$1"' sh "$database" ||
                echo "Could not remove failed restore database $database." >&2
            exit 1
        fi
        printf 'Restored %s into %s\n' "$key" "$database"
        ;;
    *) echo 'Usage: backup.sh backup | restore <object key> <new restore_check database>' >&2; exit 1 ;;
esac
