#!/usr/bin/env bash
# Idempotent LeonidaNet relay deployment for the Ubuntu VPS (169.40.37.158).
# Upload deploy_vps/ + menyoo-relay.exe to /opt/leonidanet/, then run:
#   bash /opt/leonidanet/setup.sh
# Instances 27019 (PvP), 27020 (story), 27021 (sandbox) and 27022 (private)
# run on 0.0.0.0 under systemd, 24/7, on the native Linux relay binary.
set -euo pipefail
cd -- "$(dirname -- "$0")"

# Re-run as root when invoked by an unprivileged user.
if [[ ${EUID} -ne 0 ]]; then
  exec sudo -- bash "$0" "$@"
fi

install_social() {
  command -v ufw >/dev/null && command -v python3 >/dev/null && command -v snap >/dev/null || {
    apt-get update && apt-get install -y ufw python3 snapd
  }
  ufw allow 22/tcp >/dev/null
  ufw allow 80/tcp >/dev/null  # ACME HTTP-01 renewal
  ufw allow 27025/tcp >/dev/null
  ufw status | grep -q '^Status: active' || ufw --force enable
  [[ -x /snap/bin/certbot ]] || snap install --classic certbot
  install -d -m 700 /etc/leonidanet
  touch /etc/leonidanet/creator.sha256
  if [[ -n ${1:-} ]]; then
    [[ $1 =~ ^[0-9a-f]{64}$ ]] || { echo "Invalid creator digest"; return 1; }
    if [[ -s /etc/leonidanet/creator.sha256 && $(cat /etc/leonidanet/creator.sha256) != "$1" ]]; then
      echo "Creator digest differs from the enrolled key." >&2
      return 1
    fi
    printf '%s\n' "$1" > /etc/leonidanet/creator.sha256
  fi
  /snap/bin/certbot certonly --standalone --ip-address 169.40.37.158 --preferred-profile shortlived \
    --cert-name leonidanet-social --non-interactive --agree-tos --register-unsafely-without-email --keep-until-expiring
  install -d /etc/letsencrypt/renewal-hooks/deploy
  printf '%s\n' '#!/bin/sh' 'if [ "$RENEWED_LINEAGE" = /etc/letsencrypt/live/leonidanet-social ]; then systemctl restart leonidanet-social; fi' \
    > /etc/letsencrypt/renewal-hooks/deploy/leonidanet-social
  chmod 755 /etc/letsencrypt/renewal-hooks/deploy/leonidanet-social
  install -m 644 leonidanet-social.service /etc/systemd/system/
  systemctl daemon-reload
  systemctl enable leonidanet-social.service
  systemctl restart leonidanet-social.service
  sleep 1
  systemctl is-active --quiet leonidanet-social.service
  install -d -m 700 /var/backups/leonidanet
  if [[ ! -e /etc/leonidanet-notify.env ]]; then
    (umask 077; printf 'TG_BOT_TOKEN=\nTG_CHAT_ID=\nDONATIONALERTS_TOKEN=\n' > /etc/leonidanet-notify.env)
  fi
  grep -q '^DONATIONALERTS_TOKEN=' /etc/leonidanet-notify.env || \
    printf 'DONATIONALERTS_TOKEN=\n' >> /etc/leonidanet-notify.env
  # Telegram bot credentials (empty token keeps leonidanet-bot inactive).
  grep -q '^TELEGRAM_BOT_TOKEN=' /etc/leonidanet-notify.env || \
    printf 'TELEGRAM_BOT_TOKEN=\nTELEGRAM_CHAT_ID=\n' >> /etc/leonidanet-notify.env
  chmod 600 /etc/leonidanet-notify.env
  install -m 644 leonidanet-{notify,backup}.{service,timer} leonidanet-bot.service /etc/systemd/system/
  systemctl daemon-reload
  systemctl enable --now leonidanet-{notify,backup}.timer
  # The bot only runs with a configured token; without one it exits 0 on purpose.
  if grep -q '^TELEGRAM_BOT_TOKEN=..' /etc/leonidanet-notify.env; then
    systemctl enable --now leonidanet-bot.service
  else
    systemctl disable --now leonidanet-bot.service || true
  fi
}
if [[ ${1:-} == --social-only ]]; then
  install_social "${2:-}"
  exit
fi
PORTS=(27019 27020 27021 27022)

# 1. Retire the previous Playit-era setup (screen sessions and old units).
if command -v screen >/dev/null 2>&1; then
  for i in 1 2 3; do
    screen -S "relay$i" -X quit >/dev/null 2>&1 || true
  done
fi
for unit in leonidanet-relay1 leonidanet-relay2 leonidanet-relay3; do
  if [[ -f "/etc/systemd/system/${unit}.service" ]]; then
    systemctl disable --now "${unit}.service" >/dev/null 2>&1 || true
    rm -f "/etc/systemd/system/${unit}.service"
  fi
done

# 2. Install missing packages only (idempotent).
missing=()
command -v python3 >/dev/null 2>&1 || missing+=(python3)
command -v curl    >/dev/null 2>&1 || missing+=(curl)
command -v ufw     >/dev/null 2>&1 || missing+=(ufw)
if [[ ${#missing[@]} -gt 0 ]]; then
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -y
  apt-get install -y "${missing[@]}"
fi

# 3. Firewall: SSH plus the four relay UDP ports.
ufw allow 22/tcp >/dev/null
for port in "${PORTS[@]}"; do ufw allow "${port}/udp" >/dev/null; done
ufw status | grep -q '^Status: active' || ufw --force enable

# 4. Native relay binary from the official v4.0.1 release, SHA-256 verified.
RELAY_SHA=4c06a0cb57d19ba5c936db9773bbbc92f8a160924ee9d42854c2c3de4c5e4040
RELAY_BIN=./menyoo-relay-linux-x86_64
if [[ ! -f $RELAY_BIN ]] || [[ $(sha256sum "$RELAY_BIN" | cut -d' ' -f1) != "$RELAY_SHA" ]]; then
  curl -fsSL -o "$RELAY_BIN.tmp" \
    https://github.com/joeplenty/menyoo-dx12/releases/download/v4.0.1/menyoo-relay-linux-x86_64
  actual=$(sha256sum "$RELAY_BIN.tmp" | cut -d' ' -f1)
  if [[ $actual != "$RELAY_SHA" ]]; then
    echo "ERROR: relay binary checksum mismatch ($actual)." >&2
    rm -f "$RELAY_BIN.tmp"
    exit 1
  fi
  mv "$RELAY_BIN.tmp" "$RELAY_BIN"
fi
chmod 755 "$RELAY_BIN"

# 4b. 16 MB UDP kernel buffers so bursty 8-16 player sessions never drop.
cat > /etc/sysctl.d/99-menyoo-relay.conf <<'EOF'
net.core.rmem_max = 16777216
net.core.wmem_max = 16777216
net.core.netdev_max_backlog = 16384
EOF
sysctl --system >/dev/null

# 4c. Shared telemetry salt (pseudonymises IPs; world-readable on purpose so the
# sandboxed social service can hash ban targets) and the telemetry database dir.
if [[ ! -s /etc/leonidanet-telemetry.env ]]; then
  printf 'LEONIDA_SALT=%s\n' "$(openssl rand -hex 32)" > /etc/leonidanet-telemetry.env
fi
chmod 644 /etc/leonidanet-telemetry.env
install -d -m 755 /var/lib/leonidanet-telemetry

# 5. Install the templated systemd unit and start every instance.
install -m 644 'leonidanet-relay@.service' /etc/systemd/system/'leonidanet-relay@.service'
systemctl daemon-reload
units=()
for port in "${PORTS[@]}"; do units+=("leonidanet-relay@${port}.service"); done
systemctl enable --now "${units[@]}"
# Restart so already-running instances pick up the new ExecStart/binary.
systemctl restart "${units[@]}"

# 6. Verify every instance is active.
sleep 3
failed=0
for unit in "${units[@]}"; do
  state=$(systemctl is-active "$unit" || true)
  echo "${unit}: ${state}"
  [[ "$state" == active ]] || failed=1
done
install_social
exit "$failed"
