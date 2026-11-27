#!/usr/bin/env bash
set -euo pipefail
root=/opt/smartrent
exec docker compose --env-file "$root/secrets/stack.env" --project-directory "$root/current" \
  -f "$root/current/deploy/compose.production.yml" "$@"
