#!/usr/bin/env bash
set -euo pipefail
release=${1:?Pass the prepared release timestamp}
[[ "$release" =~ ^[0-9]{8}T[0-9]{6}Z$ ]]
root=/opt/smartrent
compose="$root/current/deploy/compose.sh"
bash "$compose" up -d db
state=starting
for i in $(seq 1 40); do
  id=$(bash "$compose" ps -q db)
  state=$(docker inspect --format '{{.State.Health.Status}}' "$id")
  [[ "$state" == healthy ]] && break
  sleep 2
done
[[ "$state" == healthy ]] || { echo 'PostgreSQL is not healthy.'; exit 1; }

if [[ ! -f "$root/incoming/restored-$release" ]]; then
  tables=$(bash "$compose" exec -T db psql -U postgres -d smartrent -Atc "SELECT count(*) FROM pg_tables WHERE schemaname='smartrent'")
  [[ "$tables" == 0 ]] || { echo 'Database already has application tables. Refusing to overwrite data.'; exit 1; }
  bash "$compose" exec -T db pg_restore -U postgres -d smartrent --no-owner --no-privileges --exit-on-error \
    <"$root/incoming/database-$release.dump"
  bash "$compose" exec -T db psql -U postgres -d smartrent -v ON_ERROR_STOP=1 <"$root/secrets/role.sql"
  touch "$root/incoming/restored-$release"
fi

if [[ ! -f "$root/incoming/uploads-restored-$release" ]]; then
  docker volume create smartrent-production-api-data >/dev/null
  docker run --rm --network none --user 0 --entrypoint bash \
    -v smartrent-production-api-data:/data -v "$root/incoming:/import:ro" "smartrent-api:$release" -c \
    "tar -xzf /import/uploads-$release.tar.gz -C /data && mkdir -p /data/keys && chown -R 1654:1654 /data && chmod 700 /data /data/keys /data/ticket-files"
  touch "$root/incoming/uploads-restored-$release"
fi

bash "$compose" run --rm --no-deps web caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
bash "$compose" up -d --no-build
for i in $(seq 1 50); do
  id=$(bash "$compose" ps -q api)
  state=$(docker inspect --format '{{.State.Health.Status}}' "$id")
  [[ "$state" == healthy ]] && break
  sleep 2
done
[[ "$state" == healthy ]] || { echo 'API did not become ready. Inspect private server logs.'; exit 1; }
bash "$root/current/deploy/install-services.sh"
bash "$compose" ps
echo 'Production containers started. Verify public HTTPS and a Pay2S test order (IPN) before payment cutover.'
