#!/usr/bin/env bash
set -eu
cd -- "$(dirname -- "$0")"
sudo apt-get update
sudo apt-get install -y wine wine64 screen ufw
sudo ufw allow 22/tcp
for port in 27019 27020 27021; do sudo ufw allow "$port/udp"; done
sudo ufw --force enable
cat > start_relays.sh <<'RELAYS'
#!/usr/bin/env bash
set -eu
cd -- "$(dirname -- "$0")"
for i in 1 2 3; do
  screen -dmS "relay$i" wine menyoo-relay.exe --bind "0.0.0.0:$((27018+i))"
done
RELAYS
chmod +x start_relays.sh
