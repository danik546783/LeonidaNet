#!/usr/bin/env bash
set -eu
cd -- "$(dirname -- "$0")"
if [[ -f menyoo-relay.exe ]] && ! sudo test menyoo-relay.exe -ef /root/menyoo-relay.exe; then
  sudo install -m 755 menyoo-relay.exe /root/menyoo-relay.exe
fi
if ! sudo test -f /root/menyoo-relay.exe; then
  echo "Place menyoo-relay.exe beside this script or in /root before running setup." >&2
  exit 1
fi
sudo apt-get update
sudo apt-get install -y wine wine64 ufw
sudo ufw allow 22/tcp
for port in 27019 27020 27021; do sudo ufw allow "$port/udp"; done
sudo ufw --force enable
services=()
for i in 1 2 3; do
  unit="leonidanet-relay$i.service"
  services+=("$unit")
  sudo tee "/etc/systemd/system/$unit" >/dev/null <<UNIT
[Unit]
Description=LeonidaNet relay $i
After=network-online.target
Wants=network-online.target
StartLimitIntervalSec=0

[Service]
WorkingDirectory=/root
Environment=HOME=/root
Environment=WINEPREFIX=/root/.wine-leonidanet-relay$i
ExecStart=/usr/bin/wine /root/menyoo-relay.exe --bind 0.0.0.0:$((27018+i))
Restart=always
RestartSec=2

[Install]
WantedBy=multi-user.target
UNIT
done
sudo systemctl daemon-reload
if command -v screen >/dev/null; then
  # Release ports held by sessions from the previous setup.
  for i in 1 2 3; do
    screen -S "relay$i" -X quit >/dev/null 2>&1 || true
    if [[ $EUID != 0 ]]; then sudo screen -S "relay$i" -X quit >/dev/null 2>&1 || true; fi
  done
fi
sudo systemctl enable --now "${services[@]}"
