#!/usr/bin/env bash
set -euo pipefail

image_tag=${1:?Pass the commit SHA}
image_namespace=${2:?Pass the Docker Hub username}
certificate_email=${3:?Pass the certificate email}
domain=donghai.centralindia.cloudapp.azure.com

[[ "$image_tag" =~ ^[a-f0-9]{40}$ ]] || { echo 'Invalid commit SHA' >&2; exit 1; }
[[ "$image_namespace" =~ ^[a-z0-9][a-z0-9_-]*$ ]] || { echo 'Invalid Docker Hub username' >&2; exit 1; }
[[ "$certificate_email" == *@*.* ]] || { echo 'Invalid certificate email' >&2; exit 1; }

cd "$(dirname "${BASH_SOURCE[0]}")/.."
[[ -f .env ]] || { echo 'Create the runtime .env in the deployment directory first' >&2; exit 1; }

base=(sudo -n env "IMAGE_TAG=$image_tag" "DOCKERHUB_USERNAME=$image_namespace" docker compose -f docker-compose.yml)
tls=("${base[@]}" -f docker-compose.https.yml)

"${base[@]}" config --quiet
"${tls[@]}" config --quiet
"${base[@]}" --profile tools pull backend frontend certbot

# Keep the existing database container and its named volume during app deployments.
"${base[@]}" up -d --no-recreate --wait --wait-timeout 180 sqlserver
"${base[@]}" up -d --no-deps backend

certificate_state=$("${base[@]}" run --rm -T --no-deps --entrypoint sh certbot -c '
  if [ -s /etc/letsencrypt/live/donghai.centralindia.cloudapp.azure.com/fullchain.pem ] &&
     [ -s /etc/letsencrypt/live/donghai.centralindia.cloudapp.azure.com/privkey.pem ]; then
    printf ready
  else
    printf missing
  fi
')

if [[ "$certificate_state" == missing ]]; then
  "${base[@]}" up -d --no-deps frontend
  curl --fail --silent --show-error --retry 12 --retry-all-errors --retry-delay 5 \
    --connect-timeout 5 --max-time 10 http://127.0.0.1/ > /dev/null
  "${base[@]}" run --rm -T --no-deps certbot certonly \
    --webroot --webroot-path /var/www/certbot \
    --cert-name "$domain" --domain "$domain" --email "$certificate_email" \
    --agree-tos --non-interactive --keep-until-expiring
elif [[ "$certificate_state" != ready ]]; then
  echo 'Could not determine the certificate state' >&2
  exit 1
fi

"${tls[@]}" run --rm -T --no-deps frontend nginx -t
"${tls[@]}" up -d --no-deps frontend

nginx_ready=false
for attempt in {1..30}; do
  if "${tls[@]}" exec -T frontend test -s /var/run/nginx.pid; then
    nginx_ready=true
    break
  fi
  sleep 2
done
[[ "$nginx_ready" == true ]] || { echo 'Nginx did not start' >&2; exit 1; }
sudo -n bash deploy/renew-certificates.sh

curl --fail --silent --show-error --retry 12 --retry-all-errors --retry-delay 5 \
  --resolve "$domain:443:127.0.0.1" --connect-timeout 5 --max-time 10 \
  "https://$domain/api/foods" > /dev/null

deploy_directory=$(pwd -P)
printf 'PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin\n0 3,15 * * * root bash "%s/deploy/renew-certificates.sh"\n' \
  "$deploy_directory" | sudo -n tee /etc/cron.d/restaurant-cert-renew > /dev/null
sudo -n chmod 644 /etc/cron.d/restaurant-cert-renew
printf 'Deployed commit %s at https://%s\n' "$image_tag" "$domain"
