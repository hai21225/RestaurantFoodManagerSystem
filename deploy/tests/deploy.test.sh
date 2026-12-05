#!/usr/bin/env bash
set -euo pipefail

source_directory=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
test_directory=$(mktemp -d "${TMPDIR:-/tmp}/restaurant-deploy-test.XXXXXX")
cleanup() {
  case "$test_directory" in
    "${TMPDIR:-/tmp}"/restaurant-deploy-test.*) rm -rf -- "$test_directory" ;;
    *) echo 'Refusing to clean an unexpected test path' >&2; return 1 ;;
  esac
}
trap cleanup EXIT

mkdir -p "$test_directory/bin" "$test_directory/project/deploy"
cp "$source_directory/deploy.sh" "$test_directory/project/deploy/deploy.sh"
printf 'test-only-runtime-configuration\n' > "$test_directory/project/.env"
export TEST_DIRECTORY="$test_directory"
export TEST_LOG="$test_directory/commands.log"
export PATH="$test_directory/bin:$PATH"

cat > "$test_directory/project/deploy/renew-certificates.sh" <<'SH'
#!/usr/bin/env bash
printf 'renewal-script\n' >> "$TEST_LOG"
SH

cat > "$test_directory/bin/sudo" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == -n ]] && shift
case "$1" in
  env|bash) exec "$@" ;;
  tee)
    [[ "$2" == /etc/cron.d/restaurant-cert-renew ]]
    cat > "$TEST_DIRECTORY/cron"
    ;;
  chmod) [[ "$2" == 644 && "$3" == /etc/cron.d/restaurant-cert-renew ]] ;;
  *) echo 'Unexpected sudo command in test' >&2; exit 90 ;;
esac
SH

cat > "$test_directory/bin/docker" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
printf 'docker IMAGE_TAG=%s NAMESPACE=%s %s\n' "$IMAGE_TAG" "$DOCKERHUB_USERNAME" "$*" >> "$TEST_LOG"
if [[ "$*" == *'--entrypoint sh certbot'* ]]; then
  printf '%s' "$TEST_CERTIFICATE_STATE"
elif [[ "$*" == *'certbot certonly'* && "${TEST_CERTBOT_FAIL:-0}" == 1 ]]; then
  exit 23
elif [[ "$*" == *'frontend nginx -t'* && "${TEST_NGINX_FAIL:-0}" == 1 ]]; then
  exit 24
fi
SH

cat > "$test_directory/bin/curl" <<'SH'
#!/usr/bin/env bash
printf 'curl %s\n' "$*" >> "$TEST_LOG"
[[ "$*" != *'/api/foods'* || "${TEST_API_FAIL:-0}" != 1 ]]
SH
chmod +x "$test_directory/bin/"*

sha=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
script="$test_directory/project/deploy/deploy.sh"

reset_case() {
  : > "$TEST_LOG"
  : > "$test_directory/cron"
  export TEST_CERTIFICATE_STATE=ready
  export TEST_CERTBOT_FAIL=0 TEST_NGINX_FAIL=0 TEST_API_FAIL=0
}
run_deploy() {
  bash "$script" "$sha" testnamespace deploy@example.com > "$test_directory/output" 2>&1
}
assert_logged() { grep -Fq -- "$1" "$TEST_LOG"; }
assert_not_logged() { ! grep -Fq -- "$1" "$TEST_LOG"; }

reset_case
export TEST_CERTIFICATE_STATE=missing
run_deploy
assert_logged 'compose -f docker-compose.yml up -d --no-deps frontend'
assert_logged 'certbot certonly --webroot --webroot-path /var/www/certbot'
assert_logged 'docker-compose.https.yml up -d --no-deps frontend'
assert_logged 'renewal-script'
assert_logged "docker IMAGE_TAG=$sha NAMESPACE=testnamespace"
assert_logged '--no-recreate --wait --wait-timeout 180 sqlserver'
grep -Fq 'root bash ' "$test_directory/cron"
echo 'PASS: first deployment bootstraps HTTP, obtains certificate, enables HTTPS and installs renewal.'

reset_case
run_deploy
assert_not_logged 'compose -f docker-compose.yml up -d --no-deps frontend'
assert_not_logged 'certbot certonly'
assert_logged 'docker-compose.https.yml run --rm -T --no-deps frontend nginx -t'
assert_logged '--resolve donghai.centralindia.cloudapp.azure.com:443:127.0.0.1'
echo 'PASS: existing certificate keeps HTTPS enabled and checks API with TLS verification.'

reset_case
export TEST_CERTIFICATE_STATE=missing TEST_CERTBOT_FAIL=1
if run_deploy; then echo 'Expected certificate failure' >&2; exit 1; fi
assert_not_logged 'docker-compose.https.yml up -d --no-deps frontend'
[[ ! -s "$test_directory/cron" ]]
echo 'PASS: failed certificate issuance never activates HTTPS.'

reset_case
export TEST_NGINX_FAIL=1
if run_deploy; then echo 'Expected Nginx validation failure' >&2; exit 1; fi
assert_not_logged 'docker-compose.https.yml up -d --no-deps frontend'
echo 'PASS: invalid Nginx configuration stops before frontend replacement.'

reset_case
export TEST_API_FAIL=1
if run_deploy; then echo 'Expected API health failure' >&2; exit 1; fi
[[ ! -s "$test_directory/cron" ]]
echo 'PASS: failing API prevents a successful deployment result.'

reset_case
if bash "$script" invalid-tag testnamespace deploy@example.com > "$test_directory/output" 2>&1; then
  echo 'Expected invalid image tag to fail' >&2; exit 1
fi
[[ ! -s "$TEST_LOG" ]]
echo 'PASS: invalid image tag is rejected before Docker is called.'
