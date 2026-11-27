#!/usr/bin/env bash
set -euo pipefail
compose=/opt/smartrent/current/deploy/compose.sh
bash "$compose" ps
bash "$compose" exec -T db psql -U postgres -d smartrent -At <<'SQL'
SELECT 'properties',count(*) FROM smartrent.properties
UNION ALL SELECT 'rooms',count(*) FROM smartrent.rooms
UNION ALL SELECT 'customers',count(*) FROM smartrent.users WHERE role='user'
UNION ALL SELECT 'contracts',count(*) FROM smartrent.contracts
UNION ALL SELECT 'invoices',count(*) FROM smartrent.invoices
UNION ALL SELECT 'tickets',count(*) FROM smartrent.tickets;
SELECT 'admin',email FROM smartrent.users WHERE role='admin';
SELECT 'original_invoice',payment_status,outstanding_amount FROM smartrent.v_invoice_balances
 WHERE id='8c796bfa-1166-487b-a31c-fb743f3a8678';
SQL
bash "$compose" exec -T api id -u
systemctl is-active docker fail2ban smartrent.service
systemctl list-timers smartrent-backup.timer --no-pager
