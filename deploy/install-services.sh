#!/usr/bin/env bash
set -euo pipefail
cat >/etc/systemd/system/smartrent.service <<'EOF'
[Unit]
Description=SmartRent production containers
Requires=docker.service
After=docker.service network-online.target
Wants=network-online.target

[Service]
Type=oneshot
RemainAfterExit=yes
WorkingDirectory=/opt/smartrent/current
ExecStart=/bin/bash /opt/smartrent/current/deploy/compose.sh up -d --no-build
ExecStop=/bin/bash /opt/smartrent/current/deploy/compose.sh stop
TimeoutStartSec=180
TimeoutStopSec=90

[Install]
WantedBy=multi-user.target
EOF
cat >/etc/systemd/system/smartrent-backup.service <<'EOF'
[Unit]
Description=Backup SmartRent SQL, uploads and keys
After=docker.service smartrent.service

[Service]
Type=oneshot
ExecStart=/bin/bash /opt/smartrent/current/deploy/backup.sh
EOF
cat >/etc/systemd/system/smartrent-backup.timer <<'EOF'
[Unit]
Description=Daily SmartRent backup

[Timer]
OnCalendar=*-*-* 03:15:00
Persistent=true
RandomizedDelaySec=300

[Install]
WantedBy=timers.target
EOF
systemctl daemon-reload
systemctl enable --now smartrent.service smartrent-backup.timer
