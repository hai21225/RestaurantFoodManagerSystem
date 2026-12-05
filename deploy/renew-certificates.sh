#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
[[ -f .env ]] || { echo 'Missing runtime .env for certificate renewal' >&2; exit 1; }

# Serialize scheduled renewals with renewals triggered by a deployment.
exec 9>/var/lock/restaurant-cert-renew.lock
flock -w 300 9

docker compose -f docker-compose.yml run --rm -T --no-deps certbot renew --quiet
docker compose -f docker-compose.yml -f docker-compose.https.yml exec -T frontend nginx -t
docker compose -f docker-compose.yml -f docker-compose.https.yml exec -T frontend nginx -s reload
