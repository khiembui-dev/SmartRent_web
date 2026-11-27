#!/usr/bin/env bash
set -euo pipefail
umask 077
root=/opt/smartrent
compose="$root/current/deploy/compose.sh"
archive=$(find "$root/backups" -maxdepth 1 -type f -name 'smartrent-*.tar.gz' | sort | tail -n 1)
[[ -n "$archive" ]]
stage=$(mktemp -d "$root/backups/.restorecheck-XXXXXX")
case "$stage" in "$root/backups/.restorecheck-"*) ;; *) exit 1 ;; esac
database="smartrent_restorecheck_$(date -u +%Y%m%d_%H%M%S)"
[[ "$database" =~ ^smartrent_restorecheck_[0-9]{8}_[0-9]{6}$ ]]
cleanup() {
  bash "$compose" exec -T db dropdb -U postgres --if-exists "$database" >/dev/null
  rm -rf -- "$stage"
}
trap cleanup EXIT
tar -xzf "$archive" -C "$stage" ./database.dump ./app-data.tar.gz
bash "$compose" exec -T db createdb -U postgres "$database"
bash "$compose" exec -T db pg_restore -U postgres -d "$database" --no-owner --no-privileges --exit-on-error <"$stage/database.dump"
counts=$(bash "$compose" exec -T db psql -U postgres -d "$database" -Atc "SELECT (SELECT count(*) FROM smartrent.properties)||','||(SELECT count(*) FROM smartrent.rooms)||','||(SELECT count(*) FROM smartrent.users WHERE role='user')||','||(SELECT count(*) FROM smartrent.contracts)||','||(SELECT count(*) FROM smartrent.invoices)||','||(SELECT count(*) FROM smartrent.tickets)")
[[ "$counts" =~ ^[0-9]+(,[0-9]+){5}$ ]]
tar -tzf "$stage/app-data.tar.gz" >"$stage/inventory.txt"
grep -q '^./keys/.*\.xml$' "$stage/inventory.txt"
grep -q '^./ticket-files/' "$stage/inventory.txt"
echo "Backup restore check passed: SQL counts [$counts], uploaded files and persistent keys."
