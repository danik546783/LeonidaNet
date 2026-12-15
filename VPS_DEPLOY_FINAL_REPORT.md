# LeonidaNet VPS Deploy — Финальный отчёт (15.12.2026)

## Статус: ✅ ЗАВЕРШЕНО — relay-стек развёрнут и стабилен на VPS 82.24.145.109

### ✅ Что выполнено
1. **Deploy-скрипты доведены до рабочего вида**:
   - `tools/deploy_vps.ps1`: упаковка бандла в tar.gz → base64 → чанки по 3500 символов,
     загрузка серией коротких ssh-команд с паузами 20 с, финальная команда собирает
     tar и запускает `setup.sh`; retry-цикл (5 попыток × 45 с) на случай бана соединений.
   - `deploy_vps/setup.sh`: LF-only (117 строк), step-0 CRLF normalize + re-exec,
     `RELEASE_BIN_URL` закреплён на `v4.1.1/menyoo-relay-linux-x86_64`
     (v4.3.0 релизов Linux-бинарника релея не содержит — только Windows .exe).

2. **На VPS развёрнуто и проверено**:
   - `/opt/leonidanet/menyoo-relay` — MYRL v1 (menyoo-relay v4.1.1 Linux x86_64, статический ELF).
   - systemd: `leonidanet-relay@27019/27020/27021.service` — **active**, enabled, `NRestarts=0`.
   - `leonida-relay-monitor.service` — active; проба MYRL PING раз в 2 с;
     лог: `27019:ok n=30 avg=0.2ms | 27020:ok | 27021:ok` — циклов рестарта нет.
   - `ss -lunp`: `menyoo-relay` слушает `0.0.0.0:27019/27020/27021`.
   - UFW/sysctl применены setup.sh; UDP 27019-27021 открыты снаружи.

3. **Протокол пробы исправлен (LNPING → MYRL PING)**:
   - Реальный `menyoo-relay` игнорирует не-протокольные пакеты: старый `LNPING`-запрос
     не получал ответа → монитор уходил в цикл рестартов, а лаунчер показывал бы
     «офлайн» при живых релеях.
   - `deploy_vps/relay_monitor.py`: проба теперь MYRL v1 PING (kind=14, payload
     nonce u32 + client_ms u64 LE); релеи отвечают PONG (kind=15) — проверено на VPS.
   - `src/LeonidaNet.Core/Net/RelayProbe.cs`: аналогичный переход на MYRL PING
     (лаунчер-проба теперь совместима с реальным релеем). `dotnet build`: 0 errors, 0 warnings.

4. **Сетевые ограничения пути к VPS (задокументировано эмпирически)**:
   - stdin-потоки > ~2 КБ рвутся RST (middlebox/DPI) — потому загрузка чанками через аргументы;
   - аргументы команд > ~7K символов зависают, ≤6K проходят;
   - частые новые ssh-соединения (4+ за минуту) ловят временный бан (таймаут TCP 22
     на ~5–10 мин, потом самостоятельное восстановление);
   - ранее «SSH недоступен» был локальным VPN — отключать VPN перед деплоем.

### ✅ Верификация (verification gate)
- **pytest**: 90/90 passed (установлен pytest 9.2.0 в bundled Python 3.13).
- **dotnet build** (LeonidaNet.sln, Release): успешно, 0 ошибок/предупреждений.
- **Внешняя UDP-проба** (с Windows-машины на 82.24.145.109): все 3 порта отвечают
  PONG (kind=15), RTT ≈ 121–138 мс.
- **Монитор**: 2+ минуты сводок без единого ACTION-restart, все юниты active.
- **git hygiene**: изменён только `RelayProbe.cs` (+10/−7); новые: `deploy_vps/`,
  `tools/deploy_vps.ps1`, эти отчёты. Временных файлов нет.
- **GitHub Release не публиковался**; `manifest.json` не менялся (launcher_version не поднимался).

### 📦 Файлы
- `tools/deploy_vps.ps1` — чанковая загрузка + retry (рабочая форма).
- `deploy_vps/setup.sh`, `relay_monitor.py`, `leonidanet-relay@.service`,
  `leonida-relay-monitor.service`, `README.md` — бандл на VPS.
- `src/LeonidaNet.Core/Net/RelayProbe.cs` — MYRL PING-проба.
- VPS: `/opt/leonidanet/` (релеи, монитор, MenyooServer на 27025 — подготовлен ранее).

### 🔄 Следующие шаги ROADMAP
1. Пересобрать лаунчер (изменён `RelayProbe.cs`) и проверить статус релея в UI.
2. Commit изменений (`deploy_vps/`, `tools/deploy_vps.ps1`, отчёты, RelayProbe.cs).
3. Аудит launcher + in-game UI bugs.