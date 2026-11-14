#!/usr/bin/env bash
set -euo pipefail
umask 077
root="$(mktemp -d)"
compose=(docker compose -f deploy/compose.pilot.yaml)
export COMPOSE_PROJECT_NAME="opspilot-ci-${GITHUB_RUN_ID:-$$}-${GITHUB_RUN_ATTEMPT:-1}"
cleanup() {
  "${compose[@]}" down -v --remove-orphans || true
  rm -f "$root"/tls.crt "$root"/tls.key "$root"/key-ring.pfx "$root"/key-ring-password "$root"/sql-connection "$root"/seq-read "$root"/collector-relay
  rmdir "$root"
}
trap cleanup EXIT
export OPSPILOT_CERT_DIR="$root" OPSPILOT_SECRET_DIR="$root" OPSPILOT_HOST=localhost
export OPSPILOT_HTTP_PORT=18088 OPSPILOT_HTTPS_PORT=18443 OPSPILOT_SEQ_ADMIN_PORT=15341
export OPSPILOT_OIDC_ENABLED=false OPSPILOT_DETECTION=false
export SEQ_ACCEPT_EULA=Y SEQ_ADMIN_PASSWORD="Ci!$(openssl rand -hex 20)"
export OPSPILOT_COLLECTOR_RELAY_TOKEN="$(openssl rand -hex 32)" OPSPILOT_SEQ_INGEST_KEY="$(openssl rand -hex 20)"
key_password="$(openssl rand -hex 20)"
openssl req -x509 -newkey rsa:2048 -noenc -days 1 -subj /CN=localhost -addext subjectAltName=DNS:localhost   -keyout "$root/tls.key" -out "$root/tls.crt" >/dev/null 2>&1
openssl pkcs12 -export -inkey "$root/tls.key" -in "$root/tls.crt" -out "$root/key-ring.pfx" -passout "pass:$key_password"
printf '%s' "$key_password" > "$root/key-ring-password"
printf '%s' 'Server=127.0.0.1,1;Database=OpsPilot_Test_Unavailable;Encrypt=True;Connect Timeout=2' > "$root/sql-connection"
openssl rand -hex 20 > "$root/seq-read"
printf '%s' "$OPSPILOT_COLLECTOR_RELAY_TOKEN" > "$root/collector-relay"
chmod 644 "$root/tls.crt"
sudo chown 1654:1654 "$root"/key-ring.pfx "$root"/key-ring-password "$root"/sql-connection "$root"/seq-read "$root"/collector-relay
chmod 711 "$root"
"${compose[@]}" config --quiet
"${compose[@]}" run --rm --no-deps collector validate --config=/etc/otelcol-contrib/config.yaml
"${compose[@]}" up -d --build
failure_logs() {
  "${compose[@]}" ps
  "${compose[@]}" logs --tail 35 api proxy
}
trap failure_logs ERR
for _ in $(seq 1 45); do
  if curl --silent --fail --cacert "$root/tls.crt" https://localhost:18443/health/live >/dev/null; then break; fi
  sleep 2
done
curl --fail --silent --cacert "$root/tls.crt" https://localhost:18443/ | grep -q '<div id="root"'
curl --silent --cacert "$root/tls.crt" -D - -o /dev/null https://localhost:18443/ | grep -i '^Content-Security-Policy:'
test "$(curl --silent --cacert "$root/tls.crt" -o /dev/null -w '%{http_code}' https://localhost:18443/health/ready)" = 503
test "$(curl --silent --cacert "$root/tls.crt" -o /dev/null -w '%{http_code}' https://localhost:18443/api/operations)" = 401
test "$(curl --silent -o /dev/null -w '%{redirect_url}' http://localhost:18088/health/live)" = https://localhost:18443/health/live
docker image inspect "opspilot-api:${OPSPILOT_RELEASE:-local}" --format '{{.Config.User}} {{.Architecture}}' | grep -E '^[1-9][0-9]* amd64$'
"${compose[@]}" restart api
for _ in $(seq 1 20); do
  if curl --silent --fail --cacert "$root/tls.crt" https://localhost:18443/health/live; then exit 0; fi
  sleep 2
done
exit 1
