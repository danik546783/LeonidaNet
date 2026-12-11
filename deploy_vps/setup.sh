#!/usr/bin/env bash
# Idempotent LeonidaNet relay deployment for the Ubuntu VPS (169.40.37.158).
# Upload deploy_vps/ + menyoo-relay.exe to /opt/leonidanet/, then run:
#   bash /opt/leonidanet/setup.sh
# Instances 27019, 27020 and 27021 run on 0.0.0.0 under systemd, 24/7.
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
    (umask 077; printf 'TG_BOT_TOKEN=\nTG_CHAT_ID=\n' > /etc/leonidanet-notify.env)
  fi
  chmod 600 /etc/leonidanet-notify.env
  install -m 644 leonidanet-{notify,backup}.{service,timer} /etc/systemd/system/
  systemctl daemon-reload
  systemctl enable --now leonidanet-{notify,backup}.timer
}
if [[ ${1:-} == --social-only ]]; then
  install_social "${2:-}"
  exit
fi
PORTS=(27019 27020 27021)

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
command -v wine    >/dev/null 2>&1 || missing+=(wine wine64)
command -v ufw     >/dev/null 2>&1 || missing+=(ufw)
if [[ ${#missing[@]} -gt 0 ]]; then
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -y
  apt-get install -y "${missing[@]}"
fi

# 3. Firewall: SSH plus the three relay UDP ports.
ufw allow 22/tcp >/dev/null
for port in "${PORTS[@]}"; do ufw allow "${port}/udp" >/dev/null; done
ufw status | grep -q '^Status: active' || ufw --force enable

# 4. Relay binary must live beside this script.
if [[ ! -f ./menyoo-relay.exe ]]; then
  if [[ -f /root/menyoo-relay.exe ]]; then
    install -m 755 /root/menyoo-relay.exe ./menyoo-relay.exe
  else
    echo "ERROR: place menyoo-relay.exe beside setup.sh (or in /root) first." >&2
    exit 1
  fi
fi

# 5. Install the templated systemd unit and start every instance.
install -m 644 'leonidanet-relay@.service' /etc/systemd/system/'leonidanet-relay@.service'
systemctl daemon-reload
units=()
for port in "${PORTS[@]}"; do units+=("leonidanet-relay@${port}.service"); done
systemctl enable --now "${units[@]}"

# 6. Verify all three instances are active.
sleep 3
failed=0
for unit in "${units[@]}"; do
  state=$(systemctl is-active "$unit" || true)
  echo "${unit}: ${state}"
  [[ "$state" == active ]] || failed=1
done
install_social
exit "$failed"
