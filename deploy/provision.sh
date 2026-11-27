#!/usr/bin/env bash
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive
. /etc/os-release
if [[ "$ID" != ubuntu || "$VERSION_CODENAME" != noble ]]; then
  echo 'This provisioning script expects Ubuntu 24.04 (noble).' >&2
  exit 1
fi
apt-get update -qq
apt-get install -y --no-install-recommends ca-certificates curl gnupg ufw fail2ban unattended-upgrades python3 openssl
install -m 0755 -d /etc/apt/keyrings
curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
chmod a+r /etc/apt/keyrings/docker.asc
cat >/etc/apt/sources.list.d/docker.sources <<'EOF'
Types: deb
URIs: https://download.docker.com/linux/ubuntu
Suites: noble
Components: stable
Signed-By: /etc/apt/keyrings/docker.asc
EOF
apt-get update -qq
apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
systemctl enable --now docker
install -m 0700 -d /opt/smartrent /opt/smartrent/secrets /opt/smartrent/backups /opt/smartrent/incoming /opt/smartrent/releases
# Only SSH and the HTTPS reverse proxy are published; database/API have no host port mappings.
ufw default deny incoming
ufw default allow outgoing
ufw allow 22/tcp
ufw allow 80/tcp
ufw allow 443/tcp
ufw --force enable
cat >/etc/fail2ban/jail.d/smartrent-sshd.local <<'EOF'
[sshd]
enabled = true
backend = systemd
maxretry = 6
findtime = 10m
bantime = 1h
EOF
systemctl enable --now fail2ban
timedatectl set-timezone Asia/Ho_Chi_Minh
docker version --format '{{.Server.Version}}'
docker compose version
ufw status
