# ROADMAP.md — LeonidaNet v2 · Полный архитектурный перезапуск

> Документ — источник истины для вечерней разработки по фазам. Каждая фаза самодостаточна: её можно закончить и остановиться в любой момент без риска «сломать всё».
> Визуальный язык — в `DESIGN.md` (Dark Neon / Ночной Майами).

---

## Статус выполнения — журнал работ

> Правило (из конца документа): при завершении пункта отмечать ✅ и приступать к следующему.
> Пункты, требующие запущенного сервера/VPS, пока пропускаются и остаются ⬜ «не сделано».
> Обновлено: 17.12.2026.

- ✅ **Фаза 1 — Сервер 24/7 на VPS (§2) — ЗАВЕРШЕНА (15.12.2026):**
  VPS `82.24.145.109` (Ubuntu, `/opt/leonidanet/`): menyoo-relay v4.1.1 (MYRL v1) на 27019–27021 (systemd `leonidanet-relay@`, active, NRestarts=0),
  `leonida-relay-monitor` (MYRL PING-проба каждые 2с + авто-рестарт), menyoo-server v4.3.0 на UDP 27025 (systemd `menyoo-server`, User=menyoo, MemoryMax=384M);
  базовая оптимизация: swap 2 ГБ (`/swapfile` + fstab), ufw (22 LIMIT; 27019–27021 + 27025 ALLOW), fail2ban (jail sshd active);
  внешняя UDP-проба с Windows: PONG на всех 3 релеях, RTT 121–123 мс (`tools/probe_relay.py`); деплой: `tools/deploy_vps.ps1` (чанки через ssh).
  стресс-тест: 5 ботов direct 25 с + 2 cheat + 5 ботов relay 15 с + финальные 3+3 — все exit 0.
  ✅ Бэкапы SQLite — на VPS: cron «17 4 * * *» + endpoint /admin/backup, retention 7д (16.12.2026). PC-скачивание бэкапа снято по решению пользователя.
- ✅ **Фаза 2 — Лаунчер «в 3 кнопки» (§3) — ЗАВЕРШЕНА (локальная часть, 14.12.2026):**
  - ✅ 3.0 Каркас решения C# .NET 8 + WPF (sln + Core + Launcher + xUnit) + manifest-парсер — готов (26/26 тестов, 14.12.2026)
  - ✅ 3.0.1 Загрузчик сборок: GitHub Releases API (releases/latest → fallback releases?per_page=20 + фильтр стабильных), AssetPicker (точное имя/glob), Sha256Sums-парсер, BuildDownloader (HTTPS-only, temp-файл + SHA-256-сверка, карантин при несовпадении) — готов, 62/62 тестов (14.12.2026)
  - ✅ 3.1 GPU-детект: DXGI EnumAdapters1 (raw P/Invoke, vtable-слоты, фильтр SOFTWARE) + реестр-fallback (Class\{4d36e968-...}, advapi32 P/Invoke), UserGpuPreferences (GpuPreference=2, существующее значение не перезаписываем), GpuPlatformDetector (nvidia/amd по VendorId, NVIDIA приоритет), CompositeGpuEnumerator DXGI→реестр — готов, 85/85 тестов, живой реестр-тест: RTX 5060 найден (14.12.2026). UI-отображение — шаг 3.7
  - ✅ 3.2 Быстрый поиск папки игры + автокоррекция пути — готов (см. ниже)
  - ✅ 3.2 Поиск папки игры (GameFolderScanner: корни дисков + Games, 1 уровень, маркеры game-dir.txt/bin\larp.exe/series-s.cmd/options.ini/game_scarlett_master.exe) + автокоррекция (GamePathCorrector: вверх/вниз с предложением) — готов, 94/94 тестов (14.12.2026)
  - ✅ 3.3 Сейвы (SaveLayout §1.2): FNV-1a64-имена папок (safe-name ≤100 + '~' + hex), XGame-manifest (u32 LE + UTF-8), поиск полной vN-версии, SyncManager push/pull с manifest.csum (SHA-256) — готов, 110/110 тестов (14.12.2026). + SaveInstaller: установка чистого сейва в data\7952987A\...\00000000-...-00007952987a, бэкап в .before-leonidanet\<timestamp>, маркер .leonidanet-jason со сбросом «ПОЧИНИТЬ», проверка полных слотов после установки (148/148 тестов, 14.12.2026)
  - ✅ 3.4 Strict Co-Op Only: StrictCoOpVerifier (SHA-256-сверка dxgi.dll/version.dll/конфигов, плейсхолдер «<фикс>» — пропуск; карантин посторонних .asi/.dll в .leonidanet-quarantine\) + StrictCoOpConfig (install_mode.txt=online, принудительный [coop] player_name/relay_addr с сохранением open_key=F7, auto_join.json + relays.json) — готов (130/130 тестов, 14.12.2026)
  - ✅ 3.5 Селектор скинов по группам ролей: SkinRoles/SkinSelector (вкладки Гражданские/Мафиозные/Полиция/Спецназ/Эксклюзив; «Эксклюзив» только creator) + SkinList (каталог скинов) + PrefsStore (сохранение выбора/ника между перезапусками, %LOCALAPPDATA%\LeonidaNet\prefs.json) — готов (148/148 тестов, 14.12.2026)
  - ✅ 3.6 Режим dev.txt: DevModeConfig.LoadFromFile (рядом с exe; host 127.0.0.1, порты 27019/27025 по умолчанию, переопределение relay=/server=, бейдж «DEV») — готов
  - ✅ 3.7 Главный экран: MainWindow по DESIGN.md — ровно 3 кнопки (ИГРАТЬ pink CTA / СЕРВЕР·VIP cyan / ПОЧИНИТЬ mint, высота 76px) + ник (валидация латиницы, авто-сохранение) + HWID-бейдж (MachineGuid) + DEV-бейдж + выбор папки игры с автокоррекцией + GPU-строка + краш-лог в буфер обмена; конвейер ИГРАТЬ: ник → папка → Strict Co-Op → сейв → запуск раннера — готов (148/148 тестов, 14.12.2026). Сетевая часть (manifest-обновления, онлайн серверов) — этап VPS (фаза 1 пропущена)
- ⬜ **Фаза 3 — Аддон + серверное ядро Lua (§4) — частично сделано:** ✅ серверный ресурс `leonida-core` (Lua 5.4) готов локально (14.12.2026): HWID-античит/регистрация (`hwid_registry`/`hwid_bans`/`api_tokens` в `server_kv`), автосохранение позиций и телепорт к дому Джейсона, 5 ролей + валидация `/skin` по группам, комфорт-команды (`/help` `/skin` `/car` кулдаун 5 мин/лимит 1 авто, `/tp_hub`, `/report`, `/pay`), модер-команды (`/tp` `/spectate` `/warn` `/kick` `/mute` `/freeze` `/ban`+HWID, `/weather` `/time` `/givecash`), creator-команды (`/setrole` `/vanish` `/streammode`); 26/26 pytest-тестов через lupa (Lua 5.4) + заглушки API; локальный конфиг `server-local/server.toml` (127.0.0.1:27025).
  ✅ Аддон `LeonidaNet_Addon.dll` готов (15.12.2026, Rust, `menyoo-plugin-sdk` v6): `addon/` — авто-применение профиля из `addon.ini` (`%LOCALAPPDATA%\LeonidaNet\`), цветной HUD-бейдж `[РОЛЬ] НИК`, `/vanish`-скрытие пед через live-фичу тренера (детект из `list_trainer_capabilities()`), F7 — переключение бейджа через raw `GetAsyncKeyState`; сборка `addon/build.ps1` (cargo release → `publish\` + `LeonidaNet_Admin\`, 185 КБ).
  ✅ Расширение каталога/профиля (15.12.2026): `assets/skins.json` + `SkinCatalog` (200+ скинов, 6 групп, детерминированный FNV-1a), UI-селекторы веса и стиля одежды (5+5 пресетов, `BodyWeight`/`ClothStyle` в `prefs.json`), серверные команды `/weight <1-5>` и `/style <1-5>` + группы скинов `citizen/criminal/gov/special/exclusive`; 277/277 dotnet-тестов.
- ⬜ **Фаза 4 — Инструменты (§5):** ✅ fake-client (§5.1) готов локально (`tools/fake_client.py`, 33/33 pytest-тестов, 14.12.2026); ✅ донат-вебхук (§5.2) готов локально (`tools/donate_webhook.py` + `tests/test_donate_webhook.py`, 37/37 тестов, 17.12.2026) — остаётся деплой на VPS (`deploy_vps/leonidanet-donate.service`, порт 27027/tcp).
- ✅ **Админ-панель (приватная ADMIN_BUILD-сборка, шаг Б) — расширена (17.12.2026):** `MainWindow.Admin.cs` — «+ $» с вводом суммы (1 … 10 000 000, `admin.cash_invalid`), «⭐ VIP» с вводом дней (1 … 365 → adminq `vip` → `leonida_vipuntil` TTL), «🎲 Ивент» с выбором одного из 16 хаос-ивентов белого списка relay_monitor `EVENT_IDS` (adminq `event` → `events:force`); модальный диалог ввода на `GlassInput`/`DarkCombo`, шесть кнопок в `WrapPanel`; `AdminApiClient.SendActionAsync` шлёт `days`/`id` в `/admin/action`. Сборка: публичная — `tools/build_public.ps1` (`dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true` → `publish\`: единственный exe + `SHA256SUMS.txt` (manifest/skins/addon зашиты внутрь), без `creator.key` и `.pdb`), приватная — `tools/build_admin.ps1` (`dotnet publish -c AdminBuild -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DefineConstants=ADMIN_BUILD` → `LeonidaNet_Admin\`, отдельные `obj|bin\AdminBuild\` — публичный `Release` не подхватывает админ-код; оставляет exe + `creator.key` + `Spawn_VPS_Bots.bat`). Проверка: ADMIN_BUILD-сборка 0 ошибок (exit 0), публичная 0 ошибок, в публичном DLL админ-кода нет (строковый поиск `PromptAdminEventAsync`: publish=False, admin=True); dotnet-тесты 333/333, pytest 191/191. Сборки — self-contained single-file (~155 МБ, .NET 8 не нужен): `publish\LeonidaNet.Launcher.exe` 162 240 123 Б (154.7 МБ) + `SHA256SUMS.txt`, `LeonidaNet_Admin\LeonidaNet.Launcher.exe` 162 290 299 Б (154.8 МБ); smoke-запуск обоих exe — окно живо 8 с. Ресурсы `manifest.json`, `assets\skins.json` и `LeonidaNet_Addon.dll` зашиты в exe как `EmbeddedResource`; `LeonidaNet.Core.Bundled.BundledAssetsExtractor` разворачивает их при старте (рядом с exe, а при read-only каталоге — в `%LOCALAPPDATA%\LeonidaNet`, куда указывает `App.AssetRoot`), поэтому в `publish\` лежит ровно один `LeonidaNet.Launcher.exe` + `SHA256SUMS.txt`. Изолированный прогон в пустом `C:\Temp\TestSingleExe` (скопирован только exe): лаунчер развернул `manifest.json`, `assets\skins.json` (350 скинов) и `LeonidaNet_Addon.dll`; dotnet-тесты 340/340 (+7 на экстрактор). Портреты `assets\skins_img\*.png` подключены как `<EmbeddedResource>` (`LogicalName = LeonidaNet.skins_img.<id>.png`) и перечисляются в рантайме `BundledAssetsCatalog` (сверка по размеру файла); сам каталог пока пуст — файлы создаёт `tools/crop_skins.py` из скриншотов фотосессии (`capture_skins.lua`, нужен запуск в игре), после чего достаточно пересобрать exe. Проверено на временном портрете 40 828 Б (`crop_skins.py` из репозиторной картинки): в `C:\Temp\CleanPlayerTest` из одного exe распаковались `manifest.json`, `assets\skins.json` (350), `LeonidaNet_Addon.dll` и `assets\skins_img\1.png` — размер совпал, окно живо; временный PNG удалён, финальные exe пересобраны. dotnet-тесты 344/344.
- ⬜ **Фаза 5 — Идеи (§6) — не сделано.**

---


## Инфраструктура — наш сервер (справка для агентов)

> Актуально на 15.12.2026. Единственный официальный раннер лаунчера — **Vodka** (LarpCity удалён из кода и manifest).

**VPS:** `82.24.145.109` (Ubuntu, Германия, H1Cloud; 1 vCPU 2.0 GHz / 1 GB RAM / 200 Мбит/с), SSH `root@82.24.145.109`.
Ранее использовались `169.40.37.158` и Playit.gg-туннели — **выведены из эксплуатации, не использовать**.

**Сервисы (systemd):**
- `leonidanet-relay@1/2/3.service` — menyoo-relay v4.1.1 (MYRL v1), UDP **27019/27020/27021** на `0.0.0.0`, авто-рестарт;
- `leonida-relay-monitor` — MYRL PING-проба каждого релея каждые 2 с + авто-рестарт упавшего;
- `menyoo-server.service` — dedicated-сервер v4.3.0, UDP **27025**, `User=menyoo`, `MemoryMax=384M`, ресурс `leonida-core`; локальный аналог для отладки — `server-local/server.toml` (127.0.0.1:27025).

**Файлы на VPS:** `/opt/leonidanet/` — `menyoo-relay.exe`, бандл `deploy_vps/` (`relay_monitor.py`, `leonidanet-relay@.service`, `setup.sh` — идемпотентная установка 24/7).

**Сеть/безопасность:** ufw (22/tcp LIMIT; 27019–27021 + 27025 udp ALLOW), fail2ban (jail sshd), swap 2 ГБ (`/swapfile` + fstab), `vm.swappiness=10`.

**Доступ из лаунчера:** релеи в `manifest.json` (`relays`: `82.24.145.109:27019-27021`) и fallback `GetRelayEndpoints` в `MainWindow.xaml.cs`; gameplay-сервер — UDP 27025. Статус-пробы каждые 2 с (read-only UDP, `request_id` монотонно) НЕ регистрируют пиров (правило AGENTS.md); таймаут неактивного пира — 25 с.

**Инструменты:** `tools/probe_relay.py` — внешняя UDP-проба релеев (PONG + RTT); `tools/deploy_vps.ps1` — деплой чанками через ssh; `tools/fake_client.py` — боты для нагрузочных тестов (direct/relay/чит-кейсы).

**Репозиторий/контакты:** GitHub `danik546783/LeonidaNet`; Telegram `@nok01101`. Публикация GitHub Releases — только по прямой команде владельца (AGENTS.md §5).

---

## 0. Принципы перезапуска

1. **Старый код — только справка.** Из текущего проекта забираем **единственное**: готовый чистый сейв `jason_house_save\` (слоты `Player~333dc56ddffd8ea0`, `SARC0015~f3ad35e1a05a7da0`, `SettingsProfileSettings~0b4e25fca06268d0`). Он переносится в новый репозиторий как `assets/saves/jason_house/`.
2. **Никаких захардкоженных ссылок и версий в бинарнике.** Все URL сборок (LarpCity, Vodka, Menyoo DX12, наш аддон, чистый сейв, лаунчер) живут во **внешнем `manifest.json`**, который лаунчер скачивает по фиксированному URL (GitHub raw / release-asset). Внутри бинарника — только шаблон URL репозитория и поведение «если manifest недоступен — показать ошибку и оффлайн-режим».
3. **Динамические версии через GitHub Releases API.** Для каждого репозитория-источника лаунчер ходит в `GET https://api.github.com/repos/<owner>/<repo>/releases/latest` (fallback — `releases?per_page=20` + фильтр стабильных, как в `revived-mp/launcher/src/update.rs`: stable = релизы, test = + prereleases) и выбирает актив по имени/платформе из `manifest.json`. Скачивание — только по HTTPS, с проверкой SHA-256 из `SHA256SUMS.txt`/полей manifest.
4. **Политика релизов (из AGENTS.md):** не публиковать/редактировать GitHub Releases без прямой команды пользователя; копить в мажорные версии; не поднимать `launcher_version` без явной команды.
5. **Стек v2:** лаунчер — C# .NET 8 + WPF + WPF-UI (сборка в один `.exe`); сервер — официальный `menyoo-server` (встроенный Lua 5.4 + SQLite) как рантайм + наши Lua-ресурсы; ретранслятор — официальный `menyoo-relay`; аддон — Rust DLL по Plugin SDK v6; инструменты — Python.

### Формат внешнего `manifest.json` (единый реестр ссылок)

```jsonc
{
  "manifest_version": 2,
  "launcher": { "repo": "danik546783/LeonidaNet", "asset": "LeonidaNet.exe" },
  "mod": { "repo": "joeplenty/menyoo-dx12", "asset_pattern": "Menyoo-DX12-*.zip", "proxy": "version" },
  "runners": [
    { "id": "larpcity", "repo": "larpcity/larp", "platforms": ["nvidia", "amd"] },
    { "id": "vodka",    "repo": "skuza-oss/vodka", "platforms": ["amd"] }
  ],
  "addon": { "repo": "danik546783/LeonidaNet-Addon", "asset": "LeonidaNet_Addon.dll" },
  "clean_save": { "repo": "danik546783/LeonidaNet", "asset": "jason_house_save.zip", "sha256": "<фикс>" },
  "relays": [ { "host": "82.24.145.109", "port": 27019 }, { "host": "82.24.145.109", "port": 27020 } ],
  "telegram_url": "...", "donate_url": "..."
}
```

Правило: обновить сборку = отредактировать manifest (или выложить новый релиз в source-репо), **перекомпиляция лаунчера не нужна**.

---

## 1. Технический аудит референсных репозиториев (выводы для реализации)

### 1.1 `menyoo-dx12` (joeplenty) — мод, сервер, ретранслятор, SDK

**Режим [2] Online Co-Op (без Trainer) — как включается:**
- Installer `Install-Menyoo.cmd` пишет `menyooStuff\install_mode.txt` со значением `online`; DLL берётся из `bins\online\dxgi.dll` (zero-cheats сборка, «zero trainer cheats»). CLI-эквивалент: `powershell -File scripts\install.ps1 -Mode online -GameDir "<runner>" [-ProxyName version]`.
- В online-режиме все trainer-фичи возвращают `STATUS_DISABLED_IN_ONLINE_MODE (-3)`; F7-меню недоступно. **Вывод для нас:** «эксклюзивный F7 для `creator`» — это НЕ разблокировка trainer-меню мода (он выключен в online-сборке), а **собственное меню нашего аддона `LeonidaNet_Addon.dll`**, открываемое по F7 только после подтверждения роли `creator` сервером (см. §4.3).
- Конфиг `menyooStuff\menyooConfig.ini`, секция `[coop]`: `player_name = <Ник>`, `relay_addr = <host:port>` (пусто = выкл). Автоподключение к dedicated-серверу лаунчер мода делает через `menyooStuff\auto_join.json` и staging online-DLL. Свой каталог ретрансляторов без перекомпиляции — `menyooStuff\relays.json` рядом с конфигом. Открытие меню: `[settings] open_key = 118|F7…`.

**Смена модели персонажа (Ped Model) и 3D-оверлеи:**
- Синхронизация внешности — пакеты `MYCP_PKT_STATE_BAG` (kind 6): `PED_APPEARANCE` (до 24 items), `VEH_APPEARANCE`, `PLAYER_META`. Ник/позиция/стойка — `MYCP_PKT_STATE` (kind 2, фикс 160 B, 30–60 Hz).
- Встроенный HUD мода (лобби): 3D-ники (nametags), minimap-блипы, killfeed, session pill — рисуются DX12 multi-rect overlay внутри `dxgi.dll`. **Вывод:** базовые 3D-ники над игроками уже есть в моде — наш аддон добавляет цветной тег роли и префикс скина, не переписывая оверлей.
- Смена модели: trainer-action SDK `change_player_model` (u64 ped hash, «no permanent skin lock, no NPC clone»), `restore_original_character`; в online-режиме trainer-действия запрещены → своя реализация смены педа в аддоне через ped pool (`[0x0abb6918]`, игрок — slot 1; `[ped+0x20]` = model info; RVA из `revived-mp/docs/game-facts.md`) + ретрансляция внешности через `PED_APPEARANCE`.

**Lua-сервер (`menyoo-server`, ядро Phase 3):**
- События `on(...)`: `playerJoin`, `playerLeave`, `chatMessage` (return false = скрыть из общего чата), `command(player, cmd, args)`, `playerMove`, `playerDeath`, `vehicleEnter`, `tick(dt_ms)`.
- API: `players.all/get/notify/chat/broadcast/teleport/get_money/set_money/give_money/kick/ban`; `inventory.list/count/add/remove`; `vehicles.list/give/spawn`; `world.set_weather(name_or_idx)`, `world.set_time(h, m)`; `commands.register(name, usage, fn)`; `db.get/db.set` (namespace/key в `server_kv`); `server.log/info`. Live reload без рестарта: `reload`.
- Готовые примеры: `examples/server-resources/freeroam-core` (`/tp`, `/car <hash>`, `/weather`, `/time`, `/cash`, `/pay`, `/inv`, `/giveitem`, `/garage`, старт-кэш, автосохранение позиции) и `rp-starter` (зарплата по `tick`, SQLite-магазин `/shop` `/buy`, RP-команды `/me` `/ooc`, `/kick`, `/announce`).

**Dedicated-сервер headless (Linux VPS):** standalone ELF, zero dependencies (SQLite WAL + Lua 5.4 внутри), 2–64 игрока (default 32). Конфиг `server.toml`: `name`, `description`, `tags`, `bind_addr="0.0.0.0:27025"`, `public_addr`, `max_players`, `password` (пусто = публичный), `master_relays` (пинг ~12 c; `[]` = не листиться в публичном браузере), `admins` (uid/имя), `db_path="data/menyoo_server.db"`, `resources_dir`, `autosave_secs=60`. Деплой: `scripts/deploy-server-ubuntu.sh --name ... --port 27025 --max-players 32` (systemd `menyoo-server.service`, UFW UDP 27025, системный юзер, стартовые ресурсы). Консоль: `status/players/say/kick/ban/op/deop/reload/stop`. SQLite-схема: `players` (uid, display_name, role, cash, bank, xp, level, last_x/y/z/heading, model_hash, outfit_json, kv_json), `inventory`, `vehicles` (owner_uid, plate, mods_json, garage_name, pos), `server_kv`.

**Ретранслятор `menyoo-relay` headless:** zero-dependency статический ELF; флаги `--bind 0.0.0.0:27019 --bind-v6 [::]:27019 --stun-port 27020 --max-unauth-pps-per-ip 25 --max-rooms-per-ip 4 --region custom`; деплой `scripts/deploy-relay-ubuntu.sh --region custom --stun-port 27020` (hardened systemd: `Restart=always`, `MemoryMax=512M`, `CPUQuota=90%`, sandbox; sysctl `99-menyoo-relay.conf`: rmem/wmem 16MB, backlog 16384; UFW с автодетектом SSH-порта). 85–90% сессий автоматически апгрейдятся до direct P2P через STUN → relay держит только handshake и фолбэк.

**Протокол (для Fake Client, §5):** `MYCP` v3 (заголовок magic+ver+kind; kinds: 1 HELLO, 2 STATE 160B, 3 BYE, 4 EVENT, 5 WORLD_SYNC, 6 STATE_BAG, 7 STORY_SYNC, 8 PARTY_SYNC, 9 CHAT, 10 KILL_NOTICE; MTU 1200 B; gameplay-порт 7788 UDP) + `MYRL` v1 (комнаты 6-символьными кодами, STUN/NAT, relay; порт 27019). Кроссплей C99-заголовок: `crates/menyoo-mp-proto/include/menyoo_mp_proto.h`. Кросс-игра NVIDIA↔AMD не зависит от протокола: runners дают одинаковый DX12-мир.

### 1.2 `launcher-do-rafa` (C# / Avalonia-референс) — GPU-детект, Releases, SHA-256, saves

- **GPU-детект (`LauncherDoRafa/GpuInfo.cs`):** enumeration через DXGI: `CreateDXGIFactory1` (IID `770aae78-f26f-4dba-a829-253c83d1b387`) → `EnumAdapters1` → `GetDesc1` (VendorId, DeviceId, `DedicatedVideoMemory`), фильтр `DXGI_ADAPTER_FLAG_SOFTWARE` (Microsoft Basic Render). Fallback — реестр `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}` (DriverDesc/DriverVersion/MatchingDeviceId; NVIDIA = `ven_10de&dev_*`). Важно: реестр хранит и удалённые карты, DXGI — только актуальные адаптеры; для гибридных ноутбуков доверять DXGI.
- **Скачивание с GitHub Releases + SHA-256:** workflow-паттерн `.github/workflows/backup-*.yml` (`gh release download`, `gh api repos/.../releases/latest`, `gh api .../zipball`, генерация `SHA256SUMS.txt`); в C#-частях — сверка хешей при распаковке пакетов. Для v2-лаунчера берём тот же контракт: API `releases/latest` → актив → download → SHA-256 из `SHA256SUMS.txt` → распаковка.
- **Формат сохранений портов (`SaveLayout.cs`, `SaveProgress.cs`)** — формат XGameSave (одинаков у Larp, Victory, Vodka и всех форков):
  - Путь: `saves\<XUID>\<SCID>\<имя>~<hash>\v<N>\{0,1,2,...,manifest}`, где XUID = `0009000000000001`, SCID = `00000000-0000-0000-0000-00007952987a` (в нижнем регистре), папка сейва = safe-name (≤100 симв., `[A-Za-z0-9-_]`, иначе `%XX`) + `~` + FNV-1a 64-bit hex от UTF-8 имени; актуальна только максимальная полная версия `v<N>`.
  - `manifest` = последовательность строк: u32 LE длина + UTF-8 (имя сейва, display-имя, имена blob'ов); blob `i` — файл с именем `i`.
  - Игровые слоты истории: `SARC0000..SARC0015`. Файл «Save Game Data» начинается с магии `ASAV`: UTF-16 тайтл миссии по смещению `0x28`, процент прохождения (f32) по `0x158`. «Save Game Header»: u32=6, Unix-время в байте 16.
  - **Подмена сейва = запись папки `jason_house_save` в точный путь `data\7952987A\saves\0009000000000001\00000000-0000-0000-0000-00007952987a\`** порта (тот же путь уже использовал старый `game.py`: `SAVE_PROFILE`). Порт молча игнорирует сейвы «не в том» XUID/SCID/регистре — поэтому нормализация обязательна. Наш `jason_house_save` уже содержит `Player~...`, `SARC0015~...`, `SettingsProfileSettings~...` — проверяем manifest-ы при установке и бэкапим старое в `.before-leonidanet`.

### 1.3 `revived-mp` — фикс NVIDIA `0x887A0005` и паттерны обновления

- **Фикс для кнопки «ПОЧИНИТЬ» (кратко, из `docs/crash-reports/20261208-2302-InkyScud.md` + `docs/findings/a65-larp-deep-dive.md`):** краш `0x887A0005` («The GPU device instance has been suspended», device removed) на картах NVIDIA возникает из-за дефолтного шейдер-хипа 512 MiB. Larp сам печатает в логе: `[advisor] NVIDIA shader heap is at default 512 MiB (can cause 0x887A0005 Device Lost crashes)` и рекомендацию: **один раз запустить из PowerShell от администратора `.\larp.exe nv-profile --mb 2048`** (поднимает NVIDIA-шейдер-хип до 2048 MiB). Для v2: кнопка «ПОЧИНИТЬ» при обнаружении NVIDIA-адаптера (DXGI, VendorId `0x10DE`) предлагает/выполняет `larp.exe nv-profile --mb 2048` с UAC-elevation (паттерн `Elevation.cs` у Rafa), логирует результат.
- **Полезные RVA из `docs/game-facts.md`** (для аддона): `LOCAL_PLAYER` `0x0ab56e38`; ped transform +0x40/+0x50/+0x60, позиция f32×3 + i16-сектора ×32 по +0x70; ped pool `[0x0abb6918]` (элемент 0x100, capacity 600, игрок = slot 1); camera director `[0x098c14e8]` (fov +0x70, near +0x74, far +0x78) — база для нашей проекции world→screen, если свой 3D-ник понадобится.
- **Паттерн апдейта (`launcher/src/update.rs`):** список релизов через `api.github.com/repos/<repo>/releases?per_page=20` встроенным `curl.exe`; проверка каждого файла по `SHA256SUMS.txt`; хранение последних 3 версий в `%APPDATA%` с откатом. Берём в v2-лаунчер.

---

## 2. Фаза 1 — Сервер 24/7 на Linux VPS (Германия, H1Cloud)

**Железо:** 1 vCPU 2.0 GHz, 1 GB RAM, 200 Мбит/с. Цель: 1 игровой сессии-инстанс на **20–25 слотов** + relay; второй инстанс — шаблон на рост.

### 2.1 Базовая оптимизация VPS (первая ночь)
1. **Swap 2 ГБ** (страховка от OOM при 1 GB RAM): `fallocate -l 2G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile` + запись в `/etc/fstab`; `vm.swappiness=10`, `vm.vfs_cache_pressure=50` в `/etc/sysctl.d/99-leonidanet.conf`.
2. **UDP-буферы** (из аудита §1.1): rmem/wmem до 16 MB, `netdev_max_backlog=16384` (скрипт `deploy-relay-ubuntu.sh` делает это сам — не дублировать вручную, проверить).
3. **Фаервол `ufw`:** default deny incoming; `ufw limit <ssh-port>/tcp` ДО enable; открыть `27019-27021/udp` (relay+STUN), `27025/udp` (gameplay), `7788/udp` (direct P2P хосты не нужны на VPS — закрыть). Лимит сети: `tc` не ставим (200 Мбит/с с запасом), но включаем апликэйшн-лимиты самого relay (`--max-unauth-pps-per-ip 25`, `--max-rooms-per-ip 4`).
4. **Fail2ban + unattended-upgrades** — минимальная гигиена.

### 2.2 Экономия канала (200 Мбит/с) — правило «VPS только для игры»
- ВСЕ тяжёлые файлы — сборки LarpCity (NVIDIA/AMD), Vodka, Menyoo DX12, чистый сейв `jason_house_save.zip`, `LeonidaNet_Addon.dll`, обновления лаунчера — раздаются **строго через GitHub Releases / зеркала** (см. §0 п.2–3). VPS их НЕ хостит вообще.
- На VPS живут только: игровые UDP-порты, relay, наш лёгкий API/вебхук (§5.2), статические JSON (онлайн-статус, manifest-зеркало при сбое GitHub — опционально, КБ-масштаба).
- Проверка на этапе 1: `vnstat`/`iftop` показывают, что загрузка VPS ≈ только игровой трафик.

### 2.3 Игровые сервисы (systemd)
1. **`menyoo-relay`** (RU-ретранслятор, порт 27019 + STUN 27020): `deploy-relay-ubuntu.sh --region custom --stun-port 27020`; юнит hardened (MemoryMax 512M → для 1 GB RAM ставим **MemoryMax=256M, CPUQuota=50%**).
2. **`menyoo-server`** (наш dedicated, порт 27025): `server.toml` с `max_players = 22` (оптимум для 1 ядра 2.0 GHz), `password = ""`, `master_relays = []` (мы сами точка входа), `admins = ["<наш uid>"]`, ресурсы `leonida-core` (наши Lua-команды/ивенты, §4) + `freeroam-core`.
3. **Шаблон второго инстанса:** скрипт `deploy-second-instance.sh` — копия `server.toml` с `bind_addr="0.0.0.0:27026"`, юнит `menyoo-server@2.service` (`systemd template`), UFW-правило на новый порт. Поднимаем при онлайне >20.
4. Таймауты: peer timeout relay (60 s) и чистый leave — не трогаем; status-пробы не регистрируют пиров (правило AGENTS.md).

### 2.4 Наблюдаемость
- `journalctl -u menyoo-server -f` / `-u menyoo-relay`; ежечасный cron-скрипт: онлайн, PPS, память → Telegram-уведомление при падениях (паттерн старого `relay_monitor.py`, но компактный).
- Бэкап SQLite: `sqlite3 data/menyoo_server.db ".backup backup.db"` раз в сутки + выгрузка бэкапа на GitHub (приватный repo) — никогда не хранить дамп только на VPS.

**Definition of Done фазы 1:** `systemctl is-active` обоих сервисов = active после ребута VPS; UDP-пробы 27019/27020/27025 отвечают извне; swap активен; канал чист от статик.

---

## 3. Фаза 2 — Умный лаунчер LeonidaNet «в 3 кнопки» (C# .NET 8 + WPF + WPF-UI)

> Сборка в один `.exe` (PublishSingleFile + Trim). UI — строго по `DESIGN.md`. Все тексты — RU.

### 3.1 Умное определение GPU (гибридные ноутбуки AMD iGPU + NVIDIA dGPU)
1. Перебираем **все** адаптеры через DXGI `EnumAdapters1` (код-паттерн `GpuInfo.cs`, §1.2), отфильтровывая software-адаптеры.
2. Если найден хотя бы один **NVIDIA** (VendorId `0x10DE`, даже вторая dGPU на ноутбуке) → ветка **LarpCity**; иначе → ветка **Vodka** (AMD).
3. Для NVIDIA: прописать в `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` значение `<путь к exe игры>\u0000...` формата `GpuPreference=2;` (принудительный high-performance GPU) для исполняемых файлов игры и runner-лаунчера. Значение пишется один раз и не перезаписывается, если пользователь сам менял.
4. UI показывает определённую карту («Ваша видеокарта: NVIDIA RTX 4060 → сборка LarpCity») и даёт возможность вручную переключить ветку.

### 3.2 Быстрый выбор папки игры без подвисания HDD
1. Мгновенный скан (<0.1 с): корни дисков `C:\, D:\, E:\…` + папка `Games` — только **1 уровень вглубь**; ищем маркеры runner-папки (`game-dir.txt`, `bin\larp.exe`, `series-s.cmd`, `options.ini`).
2. Если не найдено — крупная кнопка **«Указать папку с игрой»** + подсказка: *«Выбери папку, внутри которой лежит файл `game_scarlett_master.exe`»*.
3. **Автокоррекция пути:** если пользователь выбрал папку на 1 уровень глубже/выше маркера — лаунчер сам предлагает исправление (вверх: есть `game-dir.txt`/`bin\`; вниз: есть вложенная папка с маркером) и переписывает путь после подтверждения.

### 3.3 Автоустановка чистого «мультиплеерного» сейва
1. Источник — `clean_save` из внешнего manifest (asset `jason_house_save.zip`, SHA-256 зафиксирован в manifest; локальный fallback — папка `assets\saves\jason_house\` в составе репо).
2. Целевой путь (аудит §1.2): `data\7952987A\saves\0009000000000001\00000000-0000-0000-0000-00007952987a\` в папке **выбранного порта** (LarpCity или Vodka — путь одинаков, XUID/SCID общие).
3. Перед записью: бэкап существующих сохранений игрока в `<профиль>\.before-leonidanet\<timestamp>\` (никогда не удаляем молча).
4. Нормализация по `SaveLayout`-правилам (manifest u32LE+UTF-8, FNV-1a-папки, только полная `v<N>`): после установки проверяем manifest каждого слота и при битом — перекачиваем из zip.
5. Игрок спавнится в открытом мире (дом Jason), без тюрьмы за Люсию и длинных катсцен. Флаг-маркер `.leonidanet-jason` в профиле — чтобы не переустанавливать сейв на каждом запуске (сбрасывается кнопкой «ПОЧИНИТЬ»).

### 3.4 Жёсткий режим Strict Co-Op Only (защита от читеров)
Перед КАЖДЫМ запуском:
1. Ставится online-режим мода: `install_mode.txt = online`, DLL из `bins\online\dxgi.dll` (или `version.dll`-прокси, если в папке уже есть сторонний `dxgi.dll` — OptiScaler/ReShade).
2. **SHA-256-сверка:** `dxgi.dll`/`version.dll` (Menyoo DX12), `menyooConfig.ini`, `menyooStuff\plugins\LeonidaNet_Addon.dll`. Несовпадение → принудительная перекачка актива из manifest.
3. Конфиг переписывается принудительно: `[coop] player_name=<ник из лаунчера>`, `relay_addr=<наш VPS:27019>`; `[settings] open_key` остаётся F7 (меню trainer в online-режиме всё равно заблокировано кодом `-3` — F7 работает только в меню нашего аддона для `creator`).
4. Посторонние `.asi`/`.dll` в папке игры (не из белого списка: Menyoo, наш аддон, VC++-редистрибутывы, сохранённый OptiScaler) — перемещаются в карантин `<папка>\.leonidanet-quarantine\` с уведомлением.
5. Автоподключение: запись `menyooStuff\auto_join.json` (ip:port нашего сервера) + `relays.json` с адресом VPS; запуск runner- exe.

### 3.5 Выбор скина персонажа (группы по ролям)
- Селектор в лаунчере: вкладки «Гражданские» (player), «Мафиозные» (vip), «Полиция» (moder), «Спецназ» (admin), «Эксклюзив» (creator — неактивна без роли).
- Выбор сохраняется в локальный prefs + отправляется серверу при handshake (сервер валидирует группу, §4.2) и транслируется через `PED_APPEARANCE`.

### 3.6 Режим локального тестирования (`dev.txt`)
- Если рядом с `LeonidaNet.exe` лежит файл `dev.txt` — все подключения (relay, server, manifest) переключаются на `127.0.0.1` (порты из содержимого файла или дефолт 27019/27025), бейдж «DEV» в углу окна. Оффлайн-проверка обновлений без второго окна игры.

### 3.7 Главный экран — ровно 3 кнопки + ник + скин
1. **«ИГРАТЬ»** (primary, розовый): проверить обновления (manifest → releases/latest → SHA-256) → проверить сейв → Strict Co-Op хеши → запустить игру с автоподключением.
2. **«СЕРВЕР / VIP»** (cyan): онлайн по серверам (наш API на VPS), уникальный **ID/HWID** игрока (копируемый бейдж для привязки/банов), ссылка на донат (DonationAlerts) и Telegram.
3. **«ПОЧИНИТЬ»** (mint): самолечение — удалить кэш шейдеров (`cache\`), перекачать сломанные DLL по хешам, восстановить чистый сейв (сброс маркера `.leonidanet-jason`), сбросить конфиг к строгому онлайн-режиму, снять карантин-файлы; для NVIDIA — пункт «Фикс краша 0x887A0005» (§1.3: `larp.exe nv-profile --mb 2048`, UAC).
- **+ Кнопка краш-логов (1 клик):** собрать в буфер обмена: версию лаунчера, GPU, runner, хеши DLL, последние 200 строк `logs\play.log`, `menyoo_proxy.log`, HWID. Тост «Скопировано».

**Definition of Done фазы 2:** чистая Windows-машина → 3 клика → игра в мире; сломанный конфиг/DLL чинятся кнопкой «ПОЧИНИТЬ» без ручных действий; на гибридном ноутбуке выбирается LarpCity + GpuPreference=2.

---

## 4. Фаза 3 — Закрытый клиентский аддон `LeonidaNet_Addon.dll` + серверное ядро (Lua 5.4 + SQLite)

### 4.0 Архитектура
- **Аддон (Rust, Plugin SDK v6):** ставится в `menyooStuff\plugins\LeonidaNet_Addon.dll`, грузится хостом мода, hot-reload из меню плагинов. Экспорт `menyoo_plugin_init` / `menyoo_plugin_tick` / `menyoo_plugin_shutdown`; проверка `api_version >= 6`.
  - Задачи: (а) свой 2D/3D-оверлей тега роли над ником (SDK-коллбэки отрисовки); (б) F7-менью только для `creator` (собственная реализация, т.к. trainer в online-режиме запрещён кодом `-3`); (c) применение скина при спавне + смена модели педа (ped pool RVA §1.3); (d) клиентский канал к серверу (наш handshake/чат-команды поверх UDP 7788 или через chat-мост).
- **Серверное ядро:** Lua-ресурсы `resources/leonida-core/` на официальном `menyoo-server` (не пишем свой сервер — используем встроенные SQLite/Lua/консоль). Схема SQLite расширяется через `db.set(namespace,...)` и таблицы `vehicles`/`inventory` (уже есть); свои таблицы добавляем только через Lua `db`-KV (ядро сервера не перекомпилируем).
- **Handshake и роли:** лаунчер при запуске шлёт на наш API (VPS) `{hwid, nickname, skin_id, launcher_version}` → API отвечает подписанным токеном; аддон/сервер сверяют HWID при `playerJoin`. Баны по HWID хранятся в `players.banned` + отдельная таблица KV `hwid_bans`.

### 4.1 Роли и команды (матрица доступа)
| Роль | Команды |
|---|---|
| `player` | базовые: `/skin`, `/car` (базовый транспорт, см. §6.1), `/tp_hub`, `/report` |
| `vip` | + `/pay`, приоритет в лобби, VIP-скины |
| `moder` | `/tp <id>`, `/spectate <id>`, `/warn <id> <reason>`, `/kick <id>`, `/mute <id>`, `/freeze <id>` |
| `admin` | `/ban <uid> [hwid]`, `/car <hash>` (любой), `/weather <name>`, `/time <h> <m>`, `/givecash <id> <n>`, `/event <name>` |
| `creator` | `/setrole <uid> <role>`, `/vanish` (невидимость педа и 3D-ника для скрытой слежки/съёмок), `/streammode` (скрытие служебных сообщений от OBS), **разблокировка F7-меню в аддоне** |

Правило проверки: роль приходит от сервера при join (SQLite), клиенту не доверяем; `/skin <id>` валидируется сервером по группе: `player` → гражданские/банды, `vip` → VIP-пак, `moder` → полиция/охрана, `admin` → SWAT/спецслужбы, `creator` → эксклюзив + доступ ко всем группам. Смена скина синхронизируется всем через `PED_APPEARANCE` (kind 6 STATE_BAG).

### 4.2 3D-ники
- Базовый ник рисует мод (встроенный nametag HUD). Аддон дорисовывает слева тег роли цветом из `DESIGN.md §2` (контракт цветов!). Для `/vanish` — пропуск рендера и exclusion из синка видимости для обычных игроков (сервер помечает peer как hidden; другие клиенты не спавнят его педа).

### 4.3 Фаза 3.1 — MVP запуска и стримов (порядок работ)
1. ✅ `leonida-core` resource: welcome-toast, `/help`, `/skin`, `/report`, сохранение позиции (`playerMove` + автосейв `last_x/y/z` раз в 60 с в KV `leonida_positions`, телепорт на последнюю точку / к дому Джейсона при первом входе).
2. ✅ HWID-handshake + роли в KV (`hwid_registry`, `hwid_bans`, `leonida_roles`) + `/setrole` (серверная часть; клиентский handshake — в аддоне).
3. ⬜ Аддон: тег роли над ником, применение скина по команде сервера, `/vanish` (серверная половина готова: KV `leonida_vanish`), `/streammode` (серверная половина готова: KV `leonida_streammode`, скрытие служебных broadcast).
4. ✅ Чат (серверная половина: муты, скрытие `/auth` из общего чата), админ-команды модер/admin уровня (`/warn` `/kick` `/mute` `/freeze` `/ban` `/weather` `/time` `/givecash`); релей системных сообщений — этап VPS.
5. ⬜ Прогон на VPS с 2 fake-клиентами → первый стрим «Будни админа» (локальный запуск: `server-local/server.toml`, 127.0.0.1:27025).

### 4.4 Фаза 3.2 — Банк случайных ивентов (15+ сценариев)

**Общая механика (реализуется в `leonida-events` resource):**
- Диспетчер на `tick`: таймер следующего авто-ивента `random(15..20 мин)`; выбран ивент из пула с учётом условий (минимум 2 живых игрока, не в катсцене, нет активного ивента); за 60 с — тизер в чат (`players.broadcast`), за 0 — старт.
- Каждый ивент = чёткая пара (триггер-условия, цели, награда, длительность, условия завершения, таймаут-завершение). Все телепорты/спавны — через `players.teleport`, `vehicles.spawn`, `inventory.add`, `players.give_money`; глобальные состояния (погода/время) — `world.set_weather/set_time` с восстановлением после ивента (сохраняем previous в `db.set("event", "restore", ...)`).
- Счёт очков ивента: KV в `server_kv` (namespace `events`); победитель — `players.notify` + `give_money` + баннер в аддоне (через системный чат-сообщение с префикс-тегом `[EVENT]`, который аддон рендерит крупнее).
- Хаос-ивенты запускаются **только вебхуком доната** (§5.2) или `/event <name>` у admin; они не ставятся в очередь авто-ивентов.

**Авто-ивенты (12 сценариев):**
1. **Царь горы.** Точка = случайная крыша/башня (`players.teleport` всех на вершину в радиусе 10 м). Победа: игрок провёл на зоне 60 с непрерывно (проверка по `playerMove` + дистанция до точки). Награда: $10 000 + тег «Горный король» на 10 мин. Завершение: таймаут 5 мин без владельца.
2. **Случайный заезд (спринт).** Маршрут из 4 waypoint'ов генерируется из пула точек города; всех игроков телепортирует в стартовую точку, спавн спорткаров (`vehicles.spawn` по хешам из белого списка). Победа: первый пересёк финиш. Награда: машина-победитель остаётся у победителя (запись в `vehicles.give`) или $15 000.
3. **Перехват бронированного фургона.** NPC-фургон (или плейсхолдер-транспорт) едет по маршруту от банка к точке; 2–3 игрока-«охраны» (или боты fake-client, §5.1) преследуют. Успели за 25 мин — грабители делят $50 000. Провал охраны — бонус им.
4. **Выживание против волн копов.** `world.set_wanted` через триггер: всем выдаётся wanted 3★ (через аддон-синк, т.к. wanted — локальный; упрощение: спавн копов волнами каждые 45 с, волна N = N+2 юнита). Выжил 5 мин — победа, $20 000. Пал — респавн в хабе.
5. **Угон редкой тачки.** На карту спавнится 1 редкий авто (уникальный номерной знак «LN-RARE»). Задача: уехать на нём и продержаться 3 мин, не выйдя. Успех — машина остаётся угнавшему (`vehicles.give`, plate закреплён).
6. **Дрифт-король района.** Зона = случайный район; очки = время в зоне на скорости >40 км/ч в поворотe (упрощённо: дистанция в зоне × бонус за скорость, считается по `playerMove` в транспортe). Король района получает тег на 30 мин.
7. **Дерби на выживание.** Все телепорт в арену, спавн одинаковых машин, friendly fire ON; последний живой/едущий wins. $12 000.
8. **Заражение (Infected Tag).** 1 случайный игрок = «заражённый» (тег `[INF]`), касается других — они заражаются; последний нетронутый wins (продержался 60 с). Реализуемо через `MYCP_PKT_EVENT.EMOTE_TRIGGER`/дистанцию.
9. **Сброс припасов.** Самолёт (спавн plane) сбрасывает 5 ящиков-пропов в случайные точки; кто первым донёс ящик в хаб — `inventory.add("supply")` + $8 000.
10. **Блэкаут.** `world.set_time(0,0)` + погода «night»; все BG-машины гаснут (аддон-синк headlights off); задача — найти 3 фонаря-пропа (пропы спавнятся у сервера) и принести в хаб.
11. **Такси-рейш.** Игроки по очереди «водитель» (роль ротируется); «пассажир» ставит точку; водитель обязан довезти за 90 с. Оба получают $5 000.
12. **Ограбление магазина.** Случайный магазин = хаб ивента; 10 мин «грабитель» (случайный игрок, тег) собирает лут-пропы; «охрана» (остальные) пытается его остановить. Лут делится.

**Хаос-ивенты за донат (7 сценариев, запуск вебхуком §5.2 или `/event`):**
13. **Метеоритный дождь.** 20 падающих пропов-«метеоритов» (взрывы `EVT_EXPLOSION_EX`-синк) в случайных точках; кто выжил 2 мин — $10 000.
14. **Скользкие дороги.** Гравитация/сцепление: SDK-фича `world_gravity` недоступна в online-режиме → эмулируем эффектом п.15 (низкая гравитация) либо просто дождь+ночь + отключённый фоновый трафик (серверный тик): чистый веселье-хаос.
15. **Низкая гравитация.** Аналог 14 через синхронизацию `world_gravity`-флага аддоном для всех клиентов (наш собственный серверный канал, не trainer-фича мода).
16. **Случайный взрыв авто.** Каждые 30 с 1 случайное авто игрока детонирует (аддон-действие по серверной команде); выжившие получают утешительные $2 000.
17. **Раздача суперкаров всем.** `vehicles.spawn` каждому игроку рандомный суперкар на 5 мин (после — авто исчезает, в гараж НЕ пишется).
18. **Шторм и гроза.** `world.set_weather("storm")` + гром; на каждый гром — вспышка-взрыв вдалеки; атмосфера для RP-стрима.
19. **Гравитационный шторм (бонус-хаос).** Все игроки телепортируются в одну точку неба и падают (ragdoll-синк); побеждает последний на земле.

**Баланс ивентов:** не более 1 ивента на 15 мин; награды авто-ивентов ограничены кэпом ($50 000/сутки на uid в KV); ивенты не стартуют при <2 игроках онлайн; все ивенты логируются в `server_kv.events.log` (последние 50) для статистики стрима.

### 4.5 Фаза 3.3 — Долгосрочная прогрессия (на будущее)
- **Экономика:** стартовые $5 000 (как `freeroam-core`), зарплата по `tick` (как `rp-starter`), кэш-капы ивентов (§4.4). Все операции — `players.give_money/set_money` (сразу пишутся в SQLite и пушатся клиенту).
- **Личные гаражи:** таблица `vehicles` (уже есть: owner_uid, model_hash, plate, mods_json, `stored`, garage_name, pos). Правила: **2 слота для `player`, 10 слотов для `vip`** (лимит проверяется сервером в `vehicles.give`; для admin/creator — без лимита). `/garage` — список сохранённых авто; `/garage spawn <n>` — `vehicles.spawn` из гаража; авто хранится при выходе игрока (хук `playerLeave` → `db.set("garage", ...)` если не в гараже).
- **Тюнинг:** `mods_json` в записи `vehicles` — сохраняем выбранные моды (покупка в `/shop` за кэш, цены в KV `shop_prices`), применение при спавне через аддон (paint/mods синк `VEH_APPEARANCE`, kind 6).
- **Прогрессия:** `xp`/`level` в `players` — начисление за ивенты/убийства-дерби; уровни открывают слоты гаража и скины (таблица KV `level_rewards`).

---

## 5. Фаза 4 — Инструменты тестирования в одиночку и автодонат

### 5.1 Консольный бот-тестировщик (Fake Client, Python) — ✅ готов (14.12.2026)
- ✅ Реализовано: `tools/fake_client.py` — чистый stdlib (`asyncio`/`socket`/`struct`/`argparse`/`math`/`random`), 1–5 ботов, HELLO/STATE 20–30 Hz по кругу у спавна (дом Джейсона), CHAT по таймеру, EVENT, BYE при Ctrl+C/остановке; `--cheat-test` шлёт NaN/гигантские координаты; relay-режим MYRL (JOIN/HEARTBEAT/LEAVE_ROOM/PING). Байтовая раскладка сверена с `menyoo_mp_proto.h` (STATE ровно 160 B, guard |coord|<100000, |vel|<1000). Юнит-тесты: `tests/test_fake_client.py` — 33/33 pass.
- Лёгкий скрипт `tools/fake_client.py` (asyncio + socket, без внешних зависимостей кроме stdlib), имитирующий 1–5 игроков по протоколу `menyoo-mp-proto`:
  - `MYRL` v1: CREATE_ROOM/JOIN к нашему relay 27019 (или direct к серверу 27025 для dedicated-режима);
  - `MYCP` v3: HELLO (kind 1, 160 B: peer_id, platform=PC_WINDOWS, UTF-8 имя), STATE (kind 2, 30–60 Hz: позиции/стойка), CHAT (kind 9), EVENT (kind 4), BYE (kind 3);
  - опора на C99-заголовок `crates/menyoo-mp-proto/include/menyoo_mp_proto.h` (байты/эндiаншн) + проверка guard-правил (finite f32, |coord|<100000, |vel|<1000);
- Сценарии теста: массовый join (5 ботов) → проверка 3D-ников/тегов ролей, скинов по группам, античита (бот шлёт NaN/гигантские координаты — сервер обязан отбрасывать), админ-команды, ивенты (§4.4 диспетчер видит ≥2 «игроков»), HWID-дубликаты (2 бота с одним HWID → бан).
- Запуск: `python tools/fake_client.py --host 127.0.0.1 --count 3` (режим `dev.txt` лаунчера, §3.6).

### 5.2 Автодонат (окупаемость VPS) — ✅ готов локально (17.12.2026), ждёт деплоя на VPS
- ✅ Реализовано: `tools/donate_webhook.py` (stdlib: `http.server`/`hmac`/`sqlite3`), POST `/donate` на порту `27027/tcp`, GET `/health`. Проверка `X-Signature: HMAC-SHA256(raw body, secret)` (`hmac.compare_digest`, префикс `sha256=` допустим), секрет — `/opt/leonidanet/donate_secret.txt` (chmod 640). Тело ≤ 4096 B (413), не-JSON → 400, не-объект → 400, 5 неверных подписей/60 с с одного IP → блок 600 с (429). Идемпотентность по `id` алерта (`leonida_donate.seen`, хвост 200). Маппинг: `vip_30d|vip_90d|vip_180d` → adminq `vip` (30/90/180 дней), `skin_pack` → vip 30, `chaos:<id>|event:<id>` → adminq `event` (белый список 16 id из `leonida-events`), `stream_bonus` → adminq `say`, `#хэштег` из `message` при отсутствии `product`, прочее → аудит `leonida_donate.log` без выдачи. Ник не в `players` → отложено в `leonida_donate.pending` (хвост 64) и выдаётся фоновым потоком `reconcile_pending()` каждые 30 с. Очередь — та же, что у Admin API: `leonida_adminq.list` (хвост 64, элементы `{action, uid, target, name, ts, days|id|text}`). Юнит-тесты: `tests/test_donate_webhook.py` — 37/37 pass (всего 191/191 по `tests/`).
- Отличия от спеки ниже (осознанные): вместо nginx/caddy+TLS — прямой HTTP на 27027 с HMAC-подписью (TLS-прокси можно навесить позже без правок кода); вместо unix-сокета к диспетчеру ивентов — запись в `server_kv` + тик-поллинг (`menyoo-server` исполняет в ближайшем тике), как и предлагалось в п.3.
- Деплой: `deploy_vps/leonidanet-donate.service` (+ секция 3c в `setup.sh`: установка, генерация секрета, ufw `27027/tcp`); `tools/deploy_vps.ps1` кладёт `tools/donate_webhook.py` в бандл.
- Исходная спека (для истории):
- Сервис `tools/donate-webhook/` (Python FastAPI или Go, один бинарник на VPS, порт 8443 за nginx/caddy c TLS):
  - Приём уведомлений **DonationAlerts** (webhook `alert.created`) и **Boosty** (подписки/поступления) с проверкой подписи/секретного токена.
  - Логика: сумма → продукт: `vip_30d` → роль `vip` в SQLite (TTL 30 дней, cron-чистка), `vip_90d`, `skin_pack` (открытие VIP-группы скинов), `chaos:<event>` → запуск хаос-ивента прямо сейчас (§4.4 п.13–19), `stream_bonus` → сообщение в чат + тост стримеру.
  - Идемпотентность: каждый alert имеет id; повторный вебхук с тем же id игнорируется (таблица/SET в KV).
  - Безопасность: вебхук не имеет доступа к игровым портам; только SQL к своей БД + HTTP-команда диспетчеру ивентов через unix-сокет/локальный порт `menyoo-server` (или запись в `server_kv` + тик-поллинг диспетчера — проще и надёжнее).
- Метрики окупаемости: счётчик донатов/выданных VIP в KV → еженедельный отчёт в Telegram.

---

## 6. Фаза 5 — Мозговой штурм: «Что мы забыли?»

### 6.1 Критические геймплейные мелочи (без них игрокам неудобно)
1. **Базовый транспорт без трейнера.** Игрок без F7 не может спавнить тачку. Решение: серверная команда `/car` (базовый список: мотобайк, легковушка, спорткар из белого пула хешей) с кулдауном 5 мин и лимитом «1 авто одновременно» — `vehicles.spawn(id, hash, x, y, z, heading)` спавнит перед игроком. Для vip — расширенный пул.
2. **Защита от спавн-килла и возрождение.** Фиксированная точка респавна: `/spawn` у дома Jason (или у последнего хаб-точка), 3 с неуязвимости после респавна (синк «god»-флага на время через наш канал — не trainer-фича мода). `playerDeath`-хук: респавн через 5 с, инвентарь/кэш не теряются (в Free-Roam wanted/cash и так независимы).
3. **Точки сборов и быстрые телепорты.** `/tp_hub` — телепорт в главный хаб (дом Jason); `/tp <id>` к другу (только с согласия цели или у модер+); координаты хабов в KV `hubs` — можно добавлять новые без перекомпиляции.
4. **Жалоба на читера `/report`.** Игрок пишет `/report <nick> <причина>` → сообщение улетает всем модер+/admin в чат с тегом `[REPORT]` + в KV `reports` (для разбора оффлайн). Авто-уведомление creator в Telegram (наш TG-бот, паттерн старого `tg_notify.py`).
5. **Сохранение последней позиции.** Уже в SQLite (`last_x/y/z/heading`, autosave 60 с): при reconnect игрок появляется там, где ушёл (хук `playerJoin` → `players.teleport`), с проверкой «не в лаве/под водой» (пул валидных точек, откат на хаб при мусоре).
6. **Очередь/наполненность.** Кнопка «ИГРАТЬ» показывает онлайн серверов до запуска (API VPS), чтобы не было «сервер забит».
7. **Стабильный Nick.** Ник сохраняется между запусками (локальные prefs + серверный профиль по HWID), латиница-only валидация (правило AGENTS.md), зарезервированные имена (ADMIN/MODER/CREATOR-префиксы) заблокированы.
8. **Понятный первый запуск.** Onboarding-экран: «1. Выбери папку игры → 2. Введи ник → 3. Жми ИГРАТЬ» (как `MainWindow.Onboarding.cs` у Rafa, но 3 шага).
9. **Авто-рестарт после падения игры.** Лаунчер видит exit-code != 0, предлагает «ПОЧИНИТЬ» и прикладывает краш-лог.
10. **Пинг/RTT до сервера** на карточке серверов (ICMP не всегда проходит — меряем UDP-эхо relay-пробой).

> **Аудит §6.1 по коду (17.12.2026):**
> ✅ п.1 `/car` (белый пул, кулдаун 5 мин, лимит 1 авто) — `resources/leonida-core/server.lua`;
> ✅ п.3 `/tp_hub` + KV `hubs` (`jason_house`) — `NS_HUBS`, команда `tp_hub`;
> ✅ п.4 `/report <ник> <причина>` → KV `leonida_reports.list` (хвост 50) + `staff_broadcast("[REPORT] …")` модер+;
> ✅ п.6 онлайн до запуска — бейдж «● ОНЛАЙН · Игроки · Пинг» (UDP-пробы relay, `MainWindow.xaml.cs`);
> ✅ п.7 стабильный ник — prefs.json + серверный профиль по HWID, латиница-only, резервы;
> ✅ п.10 пинг/RTT — UDP PONG-пробы relay (`badge.ping`, `_lastPingMs`);
> ✅ п.9 — после запуска `vodka.exe` лаунчер следит за процессом (`WatchRunnerExit`): ненулевой exit-code → красный Toast «Игра завершилась с кодом N — 🛠 Починить / краш-лог»; копия краш-лога кнопкой `CrashLogButton`;
> ⬜ п.2 спавн-килл/3 с неуязвимости + авто-респавн — не сделано (есть только `playerDeath`-хук дуэлей);
> ⬜ п.5 восстановление последней позиции на reconnect — координаты пишет сам `menyoo-server` (autosave 60 c, `players.last_x/y/z`), телепорт на `playerJoin` в `leonida-core` не реализован;
> ❌ п.8 onboarding — снят по решению пользователя (коммит `c472749`), вместо него «❓ Не могу запустить!».

### 6.2 10 свежих идей для онлайна и TikTok-клипов (лёгкие поверх нашего стека)
1. **Дуэли 1 на 1 на ставки.** `/duel <id> <ставка>` → арена-телепорт, ставки в KV, проигравший платит; клипы «камбэк на последней секунде».
2. **Спрятаные кейсы по карте.** Сервер раз в час спавнит 1 проп-кейс в случайной точке (кулер-координаты в KV); кто нашёл — рандом-лут (кэш, редкая краска, суперкар-билет). Формат «искомое сокровище Майами» идеально для Shorts.
3. **Радио-приколы и голосовые стикеры.** Пульт-команда `/sound <id>` (заранее записанные смешные файлы, проигрываются через встроенный audio мода у всех в радиусе) — «взрыв смеха» на стриме.
4. **Кланы/банды.** `/clan <name>` — тег клана перед ником в 3D-нике (цвет клана в DESIGN-палитре), клан-чат `/c`, рейтинг кланов по победам в ивентах (KV). Социальный клей онлайн-аудитории.
5. **«Бег в мяче»/футбольный матч.** Проп-мяч (спавн) + ворота; сервер ведёт счёт по касаниям (`EMOTE_TRIGGER`/дистанция). Мини-спорт без читерства.
6. **Паркур-башня.** Спавн-столб из пропов; кто выше продержится — победил; таймер на каждый этаж. Визуально эффектно, тривиально в реализации (`vehicles.spawn`/пропы + `playerMove`).
7. **Рандом-катаклизма по таймеру.** Каждые 20 мин сервер выбирает «стихию» (урон-зона, прилив воды-пропов, шторм) — фон для хаос-контента, объявляется тизером за минуту.
8. **«Тайный Санта» / обмен.** Команда `/gift <id> <item>` с лимитом; внутриигровая экономика дарения — толкает донат-меценатство и общение.
9. **Стрим-интерактив «народный админ».** Зритель донатит → голосует за следующее действие админа (телепорт к стримеру, спавн копов, смена погоды) — прямой драйвер автодоната (§5.2) и живого чата.
10. **Еженедельный ивент-рейтинг и «Зал славы».** Таблица топ-10 по очкам за неделю (KV `leaderboard`), награда в VIP на 7 дней; баннер в лаунчере «Игрок недели: <ник>» — мотивация возвращаться и скриншотить.

---

## 7. Контроль качества и Definition of Done проекта

- **Каждая фаза** заканчивается: зелёные тесты (`pytest` юнит-тестов Lua-логики через эмуляторы событий; для C# — xUnit на GPU-детект/SaveLayout/manifest-парсер), прогон fake-client сценариев (§5.1), обновление раздела CHANGELOG.
- **Перед публичным релизом:** проверка AGENTS.md-правил (никаких графических/FPS-правок в лаунчере; Larp — прямой URL/GTAHub fallback; Vodka вместо Darner; статус-пробы relay не регистрируют пиров; латинские ники; creator.key; **никаких публикаций GitHub Releases без прямой команды**).
- **Порядок вечера-по-вечеру (антивыгорание):** 1) VPS-фундамент (§2, 1 вечер) → 2) manifest+загрузчик в лаунчере (§3.1–3.4, 2–3 вечера) → 3) сейв+3 кнопки (§3.3, 3.7, 1 вечер) → 4) leonida-core Lua (§4.3, 2 вечера) → 5) аддон-теги (§4.2, 2 вечера) → 6) fake-client (§5.1, 1 вечер) → 7) ивенты (§4.4, по ивенту за вечер) → 8) донат-вебхук (§5.2, 1 вечер) → 9) идеи (§6.2, по одной за вечер).
- **Риски:** (а) RVA игры устаревают после обновления runner-сборки → RVA-таблица выносится в конфиг (`game-facts.json`), проверяются по prologue-байтам перед применением (как делает revived-mp); (б) GitHub API rate-limit → кэш manifest 15 мин + fallback на raw-файл; (в) 1 GB RAM VPS → жёсткие MemoryMax юнитов + swap; (г) читеры → Strict Co-Op хеши + HWID-баны + серверная валидация всех действий.
ПРИ ЗАВЕРШЕНИИ ЛЮБОГО ПУНКТА ВЫДЕЛИ ЧТО ОН ВЫПОЛНЕН
ЕСЛИ ПУНКТ ВЫПОЛНЕН ПРИСТУПАЕМ К СЛЕДУЮЩЕМУ