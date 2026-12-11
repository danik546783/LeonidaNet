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
exit "$failed"