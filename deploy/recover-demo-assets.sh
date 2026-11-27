#!/usr/bin/env bash
set -euo pipefail
root=/opt/smartrent
container=$(bash "$root/current/deploy/compose.sh" ps -q api)
image=$(docker inspect --format '{{.Config.Image}}' "$container")
docker run --rm --network none --user 0 --entrypoint bash \
  -v smartrent-production-api-data:/data -v "$root/incoming/recovered-demo-assets:/recovery:ro" "$image" -c '
    for file in /recovery/*; do
      name=$(basename "$file")
      [[ "$name" =~ ^[a-f0-9]{32}$ ]] || exit 1
      if [[ -e "/data/ticket-files/$name" ]]; then
        cmp "$file" "/data/ticket-files/$name"
      else
        install -m 600 -o 1654 -g 1654 "$file" "/data/ticket-files/$name"
      fi
    done'
echo 'Original empty demo placeholders recovered; no signed metadata was modified.'
