#!/bin/sh
set -eu

root=${1:?deployment root required}
RELEASE_IMAGE_PREFIX=${2:?image prefix required}
RELEASE_TAG=${3:?commit tag required}
export RELEASE_IMAGE_PREFIX RELEASE_TAG
exec 9>"$root/.deploy.lock"
flock -x 9

cd "$(dirname "$0")/.."
release=$(pwd -P)
compose() {
    docker compose --env-file "$root/production.env" -f compose.yaml -f compose.production.yaml "$@"
}

compose config --quiet
compose pull api worker proxy
compose up -d --no-build --wait postgres redis redis-catalog redis-progress storage prometheus monitor grafana
compose run --rm --no-deps migrate
compose up -d --no-build --no-deps api api2 worker proxy

port=$(compose port proxy 8080)
# The loop runs and expands its variables inside the proxy container.
# shellcheck disable=SC2016
compose exec -T proxy sh -ec '
    for service in api api2; do
        attempts=0
        until wget -q -O /dev/null -T 5 "http://$service:8080/health/ready"; do
            attempts=$((attempts + 1))
            [ "$attempts" -lt 15 ] || { echo "$service is not ready." >&2; exit 1; }
            sleep 2
        done
    done
'
[ -n "$(compose ps --status running -q worker)" ] || { echo 'Worker is not running.' >&2; exit 1; }
curl -fsS --retry 15 --retry-all-errors --retry-delay 2 --max-time 5 "http://$port/health/ready"

next="$root/.current-$(basename "$release")-$$"
trap 'rm -f "$next"' EXIT
ln -s "$release" "$next"
mv -Tf "$next" "$root/current"
printf '\nDeployed %s\n' "$RELEASE_TAG"
