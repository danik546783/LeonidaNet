#!/usr/bin/env bash
# ============================================================================
# LeonidaNet VPS setup — идемпотентный деплой 3 релеев (27019-27021) + монитор.
#
# Запуск на Ubuntu 24.04 от root:
#   scp -r deploy_vps/ root@<vps>:/opt/leonidanet-src/ && ssh root@<vps> \
#     'cd /opt/leonidanet-src && bash setup.sh'
# Флаги:
#   (нет)     — установить/запустить недостающее, не трогая работающее;
#   --update  — перекачать бинарник и перезапустить все инстансы.
# ============================================================================
set -euo pipefail

PORTS=(27019 27020 27021)
PREFIX=/opt/leonidanet
# v4.3.0+ не содержит Linux-ассет relay; последний тег с menyoo-relay-linux-x86_64 — v4.1.1.
RELEASE_BIN_URL="https://github.com/joeplenty/menyoo-dx12/releases/download/v4.1.1/menyoo-relay-linux-x86_64"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
MODE="${1:-}"

log() { echo "[setup] $*"; }

# 0. Нормализация CRLF->LF (scp из Windows может добавить CR).
for f in setup.sh relay_monitor.py leonidanet-relay@.service leonida-relay-monitor.service leonidanet-donate.service; do
  if [ -f "$HERE/$f" ] && tr -cd '\015' < "$HERE/$f" | grep -q .; then
    tr -d '\015' < "$HERE/$f" > "$HERE/$f.lf"
    log "normalized CRLF -> LF: $f.lf"
  fi
done
if [ -z "${LEONIDA_RELAY_CRLF_REEXEC:-}" ]; then
  if tr -cd '\015' < "$HERE/setup.sh" | grep -q .; then
    export LEONIDA_RELAY_CRLF_REEXEC=1
    exec bash "$HERE/setup.sh.lf" "$@"
  fi
  [ -f "$HERE/relay_monitor.py.lf" ] && mv -f "$HERE/relay_monitor.py.lf" "$HERE/relay_monitor.py"
  [ -f "$HERE/leonidanet-relay@.service.lf" ] && mv -f "$HERE/leonidanet-relay@.service.lf" "$HERE/leonidanet-relay@.service"
  [ -f "$HERE/leonida-relay-monitor.service.lf" ] && mv -f "$HERE/leonida-relay-monitor.service.lf" "$HERE/leonida-relay-monitor.service"
  [ -f "$HERE/leonidanet-donate.service.lf" ] && mv -f "$HERE/leonidanet-donate.service.lf" "$HERE/leonidanet-donate.service"
fi

# 1. Директория и непривилегированный сервис-пользователь
mkdir -p "$PREFIX"
id -u menyoo &>/dev/null || \
  useradd --system --no-create-home --shell /usr/sbin/nologin menyoo

# 2. Бинарник релея: локальный из бандла или скачанный с GitHub Releases
BIN="$PREFIX/menyoo-relay"
if [[ ! -x "$BIN" || "$MODE" == "--update" ]]; then
  if [[ -f "$HERE/menyoo-relay-linux-x86_64" ]]; then
    log "использую бинарник из бандла deploy_vps/"
    cp "$HERE/menyoo-relay-linux-x86_64" "$BIN.tmp"
  else
    log "скачиваю бинарник релея ($RELEASE_BIN_URL)"
    curl --proto '=https' --tlsv1.2 -fsSL --retry 3 --connect-timeout 15 \
      -o "$BIN.tmp" "$RELEASE_BIN_URL"
  fi
  head -c 4 "$BIN.tmp" | grep -q $'\x7fELF' || { log "ОШИБКА: загруженный файл не ELF"; exit 1; }
  chmod +x "$BIN.tmp"
  "$BIN.tmp" --help >/dev/null 2>&1 || true
  mv "$BIN.tmp" "$BIN"
  chown root:menyoo "$BIN"
  chmod 755 "$BIN"
  log "бинарник готов: $BIN ($("$BIN" --version 2>/dev/null || echo unknown))"
fi

# 3. systemd-юниты и монитор
install -m 644 "$HERE/leonidanet-relay@.service" /etc/systemd/system/leonidanet-relay@.service
install -m 644 "$HERE/leonida-relay-monitor.service" /etc/systemd/system/leonida-relay-monitor.service
install -m 755 "$HERE/relay_monitor.py" "$PREFIX/relay_monitor.py"
systemctl daemon-reload

for p in "${PORTS[@]}"; do
  unit="leonidanet-relay@$p.service"
  if systemctl is-active --quiet "$unit"; then
    if [[ "$MODE" == "--update" ]]; then
      systemctl restart "$unit"
      log "релей $p: перезапущен (--update)"
    else
      log "релей $p: уже активен"
    fi
  else
    systemctl enable --now "$unit"
    log "релей $p: запущен"
  fi
done
systemctl enable --now leonida-relay-monitor.service
log "монитор: активен"

# 3c. Donate webhook (DonationAlerts -> leonida_adminq, порт 27027/tcp)
DONATE_SRC="$HERE/tools/donate_webhook.py"
if [[ -f "$DONATE_SRC" ]]; then
  tr -d '\015' < "$DONATE_SRC" > "$PREFIX/donate_webhook.py"
  chmod 755 "$PREFIX/donate_webhook.py"
  install -m 644 "$HERE/leonidanet-donate.service" /etc/systemd/system/leonidanet-donate.service
  if [[ ! -f "$PREFIX/donate_secret.txt" ]]; then
    if command -v openssl >/dev/null 2>&1; then
      ( umask 027; openssl rand -hex 32 > "$PREFIX/donate_secret.txt" )
    else
      ( umask 027; tr -dc 'a-f0-9' < /dev/urandom | head -c 64 > "$PREFIX/donate_secret.txt" )
    fi
    chown root:menyoo "$PREFIX/donate_secret.txt" 2>/dev/null || true
    chmod 640 "$PREFIX/donate_secret.txt"
    log "donate: секрет сгенерирован ($PREFIX/donate_secret.txt, chmod 640)"
  else
    log "donate: секрет уже есть — не трогаю"
  fi
  systemctl daemon-reload
  if systemctl is-active --quiet leonidanet-donate.service && [[ "$MODE" != "--update" ]]; then
    log "donate webhook: уже активен"
  else
    systemctl enable --now leonidanet-donate.service
    systemctl restart leonidanet-donate.service
    log "donate webhook: активен (tcp 27027, POST /donate)"
  fi
else
  log "WARNING: нет tools/donate_webhook.py в бандле — вебхук донатов пропущен"
fi


# 3b. Ежедневный бэкап SQLite-баз game-сервера (.backup) + retention 7 дней
mkdir -p "$PREFIX/backups"
cat > "$PREFIX/backup_db.sh" <<'EOF'
#!/usr/bin/env bash
# LeonidaNet: ежедневный бэкап всех *.db в /opt/leonidanet/data (retention 7 дней).
set -euo pipefail
DEST=/opt/leonidanet/backups
KEEP_DAYS=7
STAMP=$(date +%Y%m%d-%H%M%S)
shopt -s nullglob
for DB in /opt/leonidanet/data/*.db; do
  base=$(basename "$DB" .db)
  sqlite3 "$DB" ".backup '$DEST/$base-$STAMP.db'"
done
# retention: удалить бэкапы старше KEEP_DAYS дней
find "$DEST" -name '*.db' -mtime +"$KEEP_DAYS" -delete
EOF
chmod 755 "$PREFIX/backup_db.sh"
( crontab -l 2>/dev/null | grep -v backup_db.sh
  echo "17 4 * * * $PREFIX/backup_db.sh >> /var/log/leonida-backup.log 2>&1" ) | crontab -
log "бэкап БД: cron '17 4 * * *' installed (retention 7d)"

# 4. UDP-тюнинг ядра
cat > /etc/sysctl.d/99-leonidanet-relay.conf <<'EOF'
net.core.rmem_max=16777216
net.core.wmem_max=16777216
net.core.netdev_max_backlog=16384
EOF
sysctl --system >/dev/null 2>&1 || log "WARNING: sysctl apply partial"

# 5. Файрвол (только если ufw установлен; SSH-порт детектится автоматически)
SSH_PORT="$(awk '/^Port /{print $2}' /etc/ssh/sshd_config 2>/dev/null | head -1)"
SSH_PORT="${SSH_PORT:-22}"
if command -v ufw >/dev/null 2>&1; then
  ufw limit "${SSH_PORT}/tcp" >/dev/null 2>&1 || true
  ufw allow 27019:27021/udp >/dev/null
  # 27025/udp (menyoo-server) и 27026/tcp (Admin API) — если юниты/монитор активны.
  if systemctl is-active --quiet menyoo-server.service; then
    ufw allow 27025/udp >/dev/null
    log "ufw: udp 27025 (menyoo-server) разрешён"
  fi
  if systemctl is-active --quiet leonida-relay-monitor.service; then
    ufw allow 27026/tcp >/dev/null
    log "ufw: tcp 27026 (Admin API) разрешён"
  fi
  if systemctl is-active --quiet leonidanet-donate.service; then
    ufw allow 27027/tcp >/dev/null
    log "ufw: tcp 27027 (donate webhook) разрешён"
  fi

  ufw --force enable >/dev/null 2>&1 || true
  log "ufw: ssh=$SSH_PORT/tcp, udp 27019-27021 (+27025 при активном сервере), tcp 27026 (+при активном мониторе), tcp 27027 (+при активном donate webhook)"
else
  log "WARNING: ufw не установлен — файрвол не настроен (apt-get install -y ufw)"
fi

# 5b. Admin-токен (Bearer = sha256-hex содержимого creator.key): передаётся как
#     /opt/leonidanet/admin_token.txt (chmod 600) и нормализуется в sha256.
if [[ -f "$HERE/admin_token.txt" ]]; then
  install -m 600 "$HERE/admin_token.txt" "$PREFIX/admin_token.txt"
  TOK_HEX=$(tr -d '[:space:]' < "$PREFIX/admin_token.txt" \
    | tr 'A-Z' 'a-z' | sha256sum | awk '{print $1}')
  install -m 600 /dev/null "$PREFIX/admin_token.sha256"
  printf '%s\n' "$TOK_HEX" > "$PREFIX/admin_token.sha256"
  chown root:menyoo "$PREFIX/admin_token.sha256" 2>/dev/null || true
  log "admin-токен: admin_token.sha256 установлен (sha256 от admin_token.txt)"
else
  log "WARNING: нет admin_token.txt — пропущу admin_token.sha256"
fi

# 6. Итоговый статус
FAIL=0
for p in "${PORTS[@]}"; do
  if systemctl is-active --quiet "leonidanet-relay@$p.service"; then
    log "релей $p: ACTIVE"
  else
    log "релей $p: FAILED"; FAIL=1
  fi
done
if systemctl is-active --quiet leonidanet-donate.service; then
  log "donate webhook: ACTIVE (tcp 27027)"
else
  log "donate webhook: INACTIVE (нет tools/donate_webhook.py или юнит не стартовал)"
fi

[[ $FAIL -eq 0 ]] || exit 1
log "ГОВОТО: 3 релея + монитор работают."
