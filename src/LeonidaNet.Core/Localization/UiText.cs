namespace LeonidaNet.Core.Localization;

/// <summary>Язык интерфейса лаунчера (сохраняется в prefs.json).</summary>
public enum UiLanguage
{
    Ru,
    En,
}

/// <summary>
/// Словарь локализации UI (RU/EN): все заголовки, кнопки, статус-пилюли, подсказки
/// и уведомления. Неизвестный ключ возвращается как есть (без падения UI).
/// </summary>
public static class UiText
{
    private static readonly Dictionary<string, (string Ru, string En)> Entries = new(StringComparer.Ordinal)
    {
        // ── Шапка окна ──
        ["app.subtitle"] = ("ночной Майами · v2", "neon Miami · v2"),
        ["status.offline"] = ("Оффлайн", "Offline"),
        ["status.online"] = ("Онлайн", "Online"),
        ["ping"] = ("пинг — мс", "ping — ms"),
        ["ping.value"] = ("{0} мс", "{0} ms"),

        // ── Карточка 1: папка с игрой ──
        ["card.game_folder"] = ("ПАПКА С ИГРОЙ", "GAME FOLDER"),
        ["btn.browse"] = ("Обзор", "Browse"),
        ["tooltip.game_folder"] = ("Полный путь к папке с игрой", "Full path to the game folder"),
        ["hint.game_folder"] = ("Выбери папку, внутри которой лежит файл game_scarlett_master.exe",
            "Select the folder containing game_scarlett_master.exe"),
        ["link.no_gta_files"] = ("Нет файлов GTA 6?", "No GTA 6 files?"),
        ["tooltip.no_gta_files"] = ("Открыть Telegram-канал — там гайд по файлам игры",
            "Open the Telegram channel — game files guide is there"),
        ["pill.game"] = (" Игра", " Game"),
        ["pill.build"] = (" Сборка", " Build"),
        ["pill.build_ready"] = (" Сборка готова", " Build ready"),
        ["pill.coop"] = (" Menyoo Co-Op", " Menyoo Co-Op"),
        ["pill.save"] = (" Чистый сейв", " Clean save"),
        ["pill.save.beginner"] = (" Пропуск тюрьмы", " Skip Prison"),

        // ── Карточка 2: сборка VODKA (единственный официальный раннер) ──
        ["card.runner"] = ("СБОРКА", "BUILD"),
        ["card.runner.brand"] = ("VODKA", "VODKA"),
        ["card.runner.subtitle"] = ("Официальный раннер · AMD и NVIDIA", "Official runner · AMD & NVIDIA"),
        ["gpu.unknown"] = ("GPU: не определена", "GPU: not detected"),
        ["gpu.found"] = ("GPU: {0} ({1} ГБ VRAM)", "GPU: {0} ({1} GB VRAM)"),
        ["tooltip.version"] = ("Версия сборки Vodka", "Vodka build version"),
        ["label.version"] = ("Версия: {0}", "Version: {0}"),
        ["toggle.clean_save"] = ("Авто-установка чистого сейва", "Auto-install clean save"),
        ["tooltip.clean_save"] = ("Чистый сейв ставится автоматически перед запуском — старт без тюрьмы", "Clean save is installed automatically before launch — jail-free start"),
        ["toggle.run_after_install"] = ("Запустить после установки", "Launch after install"),
        ["tooltip.run_after_install"] = ("Если включено — игра запустится сразу после распаковки сборки", "When on — the game launches right after the build is extracted"),
        ["toggle.auto_update"] = ("Автообновление сборки и мода", "Auto-update build & mod"),
        ["tooltip.auto_update"] = ("Тихо обновляет сборку Vodka, аддон и мод при запуске. Сам лаунчер обновляется всегда.",
            "Silently updates the Vodka build, addon and mod at launch. The launcher itself always updates."),

        // ── Тихое автообновление при запуске (без участия игрока) ──
        ["auto.self_restarting"] = ("Лаунчер: установлена версия {0} — перезапуск…", "Launcher: version {0} installed — restarting…"),
        ["auto.build_updating"] = ("Сборка: тихое обновление до {0}…", "Build: silently updating to {0}…"),
        ["auto.build_updated"] = ("Сборка автоматически обновлена до {0}.", "Build auto-updated to {0}."),
        ["auto.addon_updated"] = ("Аддон обновлён до {0}.", "Addon updated to {0}."),
        ["auto.mod_updating"] = ("Мод: тихое обновление до {0}…", "Mod: silently updating to {0}…"),
        ["auto.mod_updated"] = ("Мод автоматически обновлён до {0}.", "Mod auto-updated to {0}."),
        ["auto.game_running"] = ("Игра запущена — обновление сборки/мода отложено до следующего запуска.", "Game is running — build/mod update deferred until next launch."),
        ["auto.pending_applied"] = ("Применена замена, подготовленная при предыдущем запуске.", "Swap staged from the previous launch has been applied."),
        ["auto.failed"] = ("Автообновление пропущено: {0}", "Auto-update skipped: {0}"),
        ["auto.checking"] = ("Проверка обновлений…", "Checking for updates…"),
        ["auto.self_updating"] = ("Лаунчер: тихое обновление до {0}…", "Launcher: silently updating to {0}…"),
        ["auto.addon_updating"] = ("Аддон: тихое обновление до {0}…", "Addon: silently updating to {0}…"),
        ["auto.in_progress"] = ("Идёт тихое обновление — подождите…", "Silent update in progress — please wait…"),
        ["btn.pick_build_folder"] = ("Указать папку готовой сборки", "Point to an installed build folder"),
        ["btn.cancel_download"] = ("⏹ Остановить", "⏹ Stop"),
        ["tooltip.open_folder"] = ("Открыть папку игры в проводнике", "Open game folder in Explorer"),
        ["tooltip.pill_build"] = ("Клик — скачать сборку", "Click — download the build"),
        ["tooltip.pill_coop"] = ("Клик — доустановить Menyoo Co-Op", "Click — install Menyoo Co-Op"),
        ["tooltip.pill_save"] = ("Клик — установить чистый сейв", "Click — install clean save"),

        // ── Action dock ──
        ["btn.play"] = ("▶  ИГРАТЬ", "▶  PLAY"),
        // Главная кнопка Action Dock (§ UX 2026-12): «▶ ИГРАТЬ / СКАЧАТЬ» — один клик делает ВЕСЬ путь
        // (докачка файлов → настройка кооператива → автозаход на сервер → открытие Vodka),
        // поэтому в подписи больше нет «1 КЛИК».
        ["btn.play.oneclick"] = ("▶  ИГРАТЬ / СКАЧАТЬ", "▶  PLAY / DOWNLOAD"),
        ["caption.play.oneclick"] = ("Сам настроит кооператив, автозаход на сервер и откроет Vodka",
            "Sets up co-op, auto-joins the server and opens Vodka for you"),
        ["btn.download"] = ("⬇  Скачать", "⬇  Download"),
        ["btn.update"] = ("↻  Обновить", "↻  Update"),
        ["btn.downloaded"] = ("✔  Скачано", "✔  Downloaded"),
        ["tooltip.download"] = ("Скачает сборку раннера в папку игры \\_LeonidaNet", "Downloads the runner build into the game folder \\_LeonidaNet"),
        ["tooltip.re_download"] = ("Сборка уже установлена — нажми, чтобы скачать заново", "Build is installed — click to download again"),
        ["btn.repair"] = ("🛠  Починить", "🛠  Repair"),
        ["status.ready"] = ("Готов к запуску.", "Ready to launch."),

        // ── Статусные сообщения ──
        ["status.folder_set"] = ("Папка игры: {0}", "Game folder: {0}"),
        ["status.build_detected"] = ("Сборка готова: {0} — карточка активирована, скачивание не требуется.",
            "Build ready: {0} — card activated, no download needed."),
        ["status.build_rejected"] = ("Поддерживается только готовая сборка Vodka",
            "Only ready Vodka builds are supported"),
        ["status.build_attached"] = ("Готовая сборка привязана: {0}. Co-Op: {1}",
            "Installed build attached: {0}. Co-Op: {1}"),
        ["status.runner_selected"] = ("Выбран раннер: {0}", "Runner selected: {0}"),
        ["status.need_folder"] = ("Сначала укажи папку с игрой — кнопка «Обзор».",
            "Select the game folder first — use «Browse»."),
        ["status.files_ok"] = ("Файлы на месте. Статус-пилюли обновлены.", "Files in place. Status pills updated."),
        ["status.files_missing"] = ("Не найдено: {0}. Скачай сборку (нужен manifest/сеть).",
            "Missing: {0}. Download the build (manifest/network required)."),
        ["status.hwid_copied"] = ("HWID скопирован: {0}", "HWID copied: {0}"),
        ["status.clipboard_busy"] = ("Буфер обмена занят — не удалось скопировать.", "Clipboard busy — copy failed."),
        ["status.nick_invalid"] = ("Укажи корректный ник (латиница, 3–24 символа).",
            "Enter a valid nickname (latin, 3–24 characters)."),
        ["status.need_folder_short"] = ("Сначала укажи папку с игрой.", "Select the game folder first."),
        ["status.quarantined"] = ("Запуск… В карантин перемещено: {0}", "Launching… quarantined: {0}"),
        ["status.all_clean"] = ("Всё чисто. Запуск игры…", "All clean. Launching game…"),
        ["status.launch_error"] = ("Ошибка подготовки к запуску: {0}", "Launch preparation error: {0}"),
        ["status.game_not_found"] = ("Игра не найдена в выбранной папке — скачай сборку (нужен manifest/сеть).",
            "Game not found in the selected folder — download the build (manifest/network required)."),
        ["status.launched"] = ("Запущено ({0}): {1}", "Launched ({0}): {1}"),
        ["status.game_closed"] = ("Игра закрыта.", "Game closed."),
        // § UX 2026-12 (Часть 2): в «Новичке» кнопки «🛠 Починить» скрыты — текст ошибки ведёт игрока
        // к оверлею «❓ Не могу запустить!» или к режиму «Эксперт» вверху окна.
        ["toast.game_crashed"] = ("Игра завершилась с кодом {0} — открой «❓ Не могу запустить!» или переключись в режим «Эксперт» вверху и нажми «🛠 Починить».",
            "Game exited with code {0} — open «❓ Can't launch?» or switch to «Expert» mode at the top and press «🛠 Repair»."),
        ["status.repaired"] = ("Починено: компоненты переустановлены, профиль и VRAM применены, чистый сейв установлен («Пропуск тюрьмы» ✔). Нажми ИГРАТЬ.",
            "Repaired: components reinstalled, profile and VRAM applied, clean save installed (Skip Prison OK). Press PLAY."),
        ["status.repair_failed"] = ("Не удалось починить: {0}", "Repair failed: {0}"),
        ["status.crash_copied"] = ("Скопировано: краш-лог в буфере обмена.", "Copied: crash log is in the clipboard."),

        // ── Скачивание сборки (прогресс, версия, отмена) ──
        ["download.resolving"] = ("Определение последнего релиза {0}…", "Resolving latest {0} release…"),
        ["download.resolving_version"] = ("Определение сборки {0} {1}…", "Resolving build {0} {1}…"),
        ["download.extracting"] = ("Распаковка архива…", "Extracting archive…"),
        ["download.component_status"] = ("Установка компонента: {0}…", "Installing component: {0}…"),
        // Единая строка прогресса («⬇ Скачать» и «▶ ИГРАТЬ В 1 КЛИК» — сборка и runtime-компоненты):
        // фаза + проценты/МБ; без известного итога — только накопленные МБ.
        ["download.progress_with_total"] = ("{0}: {1}% · {2} / {3} МБ", "{0}: {1}% · {2} / {3} MB"),
        ["download.progress_bytes_only"] = ("{0}: {1} МБ", "{0}: {1} MB"),
        ["version.latest_suffix"] = ("(Latest)", "(Latest)"),
        ["download.status"] = ("Скачивание {0} {1}: {2}% ({3} / {4} МБ)", "Downloading {0} {1}: {2}% ({3} / {4} MB)"),
        ["download.done"] = ("Сборка {0} {1} установлена.", "Build {0} {1} installed."),
        ["download.cancelled"] = ("Скачивание отменено — временный файл удалён.", "Download cancelled — temporary file removed."),
        ["download.failed"] = ("Не удалось скачать: {0}", "Download failed: {0}"),
        ["download.no_manifest"] = ("manifest.json не найден рядом с лаунчером — скачать сборку нельзя.",
            "manifest.json not found next to the launcher — cannot download the build."),
        // Подсказка под полосой прогресса загрузки (видна во время скачивания).
        ["hint.download_vpn"] = ("💡 Если загрузка идёт слишком медленно — закрой лаунчер, включи VPN и запусти заново.",
            "💡 If the download is too slow — close the launcher, enable a VPN and start it again."),

        // ── Доустановка по клику на красную пилюлю ──
        ["pill.install_coop"] = ("Menyoo Co-Op доустановлен.", "Menyoo Co-Op installed."),
        ["pill.install_save"] = ("Чистый сейв установлен.", "Clean save installed."),
        ["pill.no_local_files"] = ("Нет локальных файлов — нажми «Обновить» для скачивания.",
            "No local files — press «Update» to download."),

        // ── Toast-кнопки подтверждения ──
        ["toast.yes"] = ("Да", "Yes"),
        ["toast.no"] = ("Нет", "No"),
        ["toast.install_ok"] = ("{0} {1} установлен и распакован — папка открыта в Проводнике.",
            "{0} {1} installed and extracted — folder opened in Explorer."),
        ["toast.need_download"] = ("Сборка не установлена — сначала нажмите «⬇ Скачать».",
            "Build not installed — press «⬇ Download» first."),
        ["toast.missing_game_exe"] = ("В папке игры не найден game_scarlett_master.exe — файлы GTA 6 не скопированы или папка выбрана неверно. «Нет файлов GTA 6?» → проверьте папку игры.",
            "game_scarlett_master.exe is missing from the game folder — the GTA 6 files were not copied, or the folder was chosen incorrectly. Use «No GTA 6 files?» → check the game folder."),
        ["toast.no_rpf"] = ("В папке игры нет .rpf-архивов — файлы игры не скопированы. «Нет файлов GTA 6?» → закончите перенос.",
            "No .rpf archives found in the game folder — game files were not copied. Use «No GTA 6 files?» → finish the transfer."),
        ["toast.corrupt_rpf"] = ("Файл {0} пустой или обрезан — докопируйте игру с диска и повторите.",
            "File {0} is empty or truncated — finish copying the game from disk and retry."),
        ["download.extracted_to"] = ("Распаковано в {0}", "Extracted to {0}"),

        // ── Диалоги ──
        ["dialog.pick_game_folder"] = ("Укажи папку с игрой", "Select the game folder"),
        ["dialog.pick_build_folder"] = ("Укажи папку с готовой сборкой Vodka",
            "Select a folder with an installed Vodka build"),
        ["dialog.pick_download_folder"] = ("Выбери папку для скачивания сборки",
            "Choose a folder to download the build to"),
        ["coop.no_files"] = ("локальные Co-Op файлы не найдены", "local Co-Op files not found"),

        // ── Карточка 3: профиль ──
        ["card.profile"] = ("ПРОФИЛЬ ИГРОКА", "PLAYER PROFILE"),
        ["label.nickname"] = ("Ник (латиница, автосохранение)", "Nickname (latin, auto-saved)"),
        ["profile.skin_selected"] = ("Выбран: #{0} {1}", "Selected: #{0} {1}"),
        ["label.weight"] = ("Телосложение (пресеты 1–5)", "Body weight (presets 1–5)"),
        ["label.style"] = ("Стиль одежды (пресеты 1–5)", "Clothing style (presets 1–5)"),
        ["label.weight.short"] = ("Телосложение", "Body weight"),
        ["label.style.short"] = ("Стиль одежды", "Clothing style"),
        ["weight.1"] = ("1 · Худощавое", "1 · Slim"),
        ["weight.2"] = ("2 · Среднее", "2 · Average"),
        ["weight.3"] = ("3 · Атлетичное", "3 · Athletic"),
        ["weight.4"] = ("4 · Heavy", "4 · Heavy"),
        ["weight.5"] = ("5 · Очень heavy", "5 · Very heavy"),
        ["style.1"] = ("1 · Повседневный", "1 · Casual"),
        ["style.2"] = ("2 · Уличный", "2 · Street"),
        ["style.3"] = ("3 · Деловой", "3 · Business"),
        ["style.4"] = ("4 · Спортивный", "4 · Sport"),
        ["style.5"] = ("5 · Формальный", "5 · Formal"),
        ["tooltip.hwid"] = ("Клик — скопировать HWID в буфер", "Click to copy HWID to clipboard"),

        // ── Карточка 4: сервер и поддержка ──
        ["card.server"] = ("СЕРВЕР И ПОДДЕРЖКА", "SERVER & SUPPORT"),
        ["server.relays"] = ("Релеи: {0}", "Relays: {0}"),
        ["server.mode"] = ("Режим: Strict Co-Op Only", "Mode: Strict Co-Op Only"),
        ["btn.vip"] = ("VIP и Донат", "VIP & Donate"),
        ["btn.telegram"] = ("Telegram-канал", "Telegram channel"),
        ["btn.crash_log"] = ("Скопировать краш-лог", "Copy crash log"),
        ["toggle.trainer"] = ("Вернуть одиночный трейнер", "Restore single-player trainer"),
        ["toggle.singleplayer"] = ("Режим одиночной игры", "Singleplayer mode"),

        // ── VRAM-профиль NVIDIA (vodka.exe nvprofile) ──
        ["btn.vram_profile"] = ("⚡ Применить VRAM-профиль ({0} МБ)", "⚡ Apply VRAM profile ({0} MB)"),
        ["tooltip.vram_profile"] = ("Тихо применит 'vodka.exe nvprofile' (нужны права администратора)",
            "Quietly runs 'vodka.exe nvprofile' (admin rights required)"),
        ["toast.nvprofile_need_admin"] = ("Нужны права администратора — подтверди запрос UAC и нажми ещё раз.",
            "Admin rights required — confirm the UAC prompt and click again."),
        ["toast.nvprofile_ok"] = ("VRAM-профиль применён: vodka.exe nvprofile", "VRAM profile applied: vodka.exe nvprofile"),
        ["toast.nvprofile_cancelled"] = ("Запрос прав отменён — VRAM-профиль не применён.", "Admin prompt cancelled — VRAM profile not applied."),
        ["toast.nvprofile_failed"] = ("Не удалось применить VRAM-профиль: {0}", "Failed to apply VRAM profile: {0}"),
        ["toast.nvprofile_no_build"] = ("vodka.exe не найден — сначала скачай сборку Vodka кнопкой «⬇ Скачать».",
            "vodka.exe not found — download the Vodka build with «⬇ Download» first."),
        ["toast.nvprofile_nothing"] = ("Нечего применять — VRAM-профиль уже настроен для этой видеокарты.",
            "Nothing to do — the VRAM profile is already set for this GPU."),

        // ── Подсказка по ОЗУ ──
        ["hint.low_ram"] = ("Обнаружено ≤16 ГБ ОЗУ — рекомендуется профиль Series S и файл подкачки от 16 ГБ",
            "≤16 GB RAM detected — Series S profile and a 16 GB+ page file are recommended"),

        // ── Профиль консоли Series S / Series X ──
        ["label.console_profile"] = ("Профиль консоли", "Console profile"),
        ["console.series_s"] = ("Series S", "Series S"),
        ["console.series_x"] = ("Series X", "Series X"),
        ["tooltip.console_profile"] = ("Профиль графики для прямого запуска: S — экономный (≤8 ГБ VRAM), X — полный (>8 ГБ VRAM)",
            "Graphics profile for direct launch: S — light (≤8 GB VRAM), X — full (>8 GB VRAM)"),
        ["status.console_selected"] = ("Профиль консоли: {0}", "Console profile: {0}"),

        // ── Проверка места на диске ──
        ["toast.disk_low"] = ("На диске {0} мало места: не хватает {1} ГБ (нужно ≥10 ГБ свободно). Освободите место и повторите.",
            "Drive {0} is low on space: missing {1} GB (≥10 GB free required). Free up space and retry."),

        // ── Каталог скинов: чипы-фильтры и каста (тир минимальной роли) ──
        ["skin.filter.all"] = ("Все", "All"),
        ["skin.filter.male"] = ("Мужчины", "Male"),
        ["skin.filter.female"] = ("Женщины", "Female"),
        ["skin.caste.creator"] = ("Создатель", "Creator"),
        ["skin.caste.admin"] = ("Админ", "Admin"),
        ["skin.caste.moder"] = ("Модер", "Moder"),
        ["skin.caste.vip"] = ("VIP", "VIP"),
        ["skin.caste.player"] = ("Игрок", "Player"),
        ["badge.creator"] = ("[CREATOR]", "[CREATOR]"),
        ["toast.skin_locked"] = ("Эксклюзив доступен только создателю (creator.key рядом с лаунчером).",
            "Exclusive is creator-only (creator.key next to the launcher)."),

        // ── Локализованные подписи тегов групп каталога (карточки и чипы галереи) ──
        ["tag.civilian"] = ("Гражданские", "Civilians"),
        ["tag.civilians"] = ("Гражданки", "Citizens"),
        ["tag.gangs"] = ("Банды", "Gangs"),
        ["tag.gov"] = ("Гос. структура", "Government"),
        ["tag.swat"] = ("Спецназ", "SWAT"),
        ["tag.exclusive"] = ("Эксклюзив", "Exclusive"),

        // ── Мини-лента новостей ──
        ["card.news"] = ("НОВОСТИ", "NEWS"),
        ["news.empty"] = ("Новостей пока нет — заглядывай позже.", "No news yet — check back later."),

        // ── Галерея скинов (страница «Скины») ──
        ["gallery.title"] = ("ГАЛЕРЕЯ СКИНОВ", "SKIN GALLERY"),
        ["gallery.section.caste"] = ("Каста", "Caste"),
        ["gallery.section.gender"] = ("Пол", "Gender"),
        ["gallery.section.tags"] = ("Теги", "Tags"),
        ["gallery.search"] = ("Поиск скина или тега…", "Search skins or tags…"),
        ["gallery.found"] = ("Найдено: {0}", "Found: {0}"),
        ["gallery.empty"] = ("Ничего не найдено — измени запрос или фильтры.", "Nothing found — change the query or filters."),
        ["gallery.locked"] = ("Недоступно для твоей роли", "Not available for your role"),
        ["btn.character"] = ("🎭 Настроить персонажа", "🎭 Customize character"),

        // ── Неоновый статус-бейдж «● ОНЛАЙН · Игроки · Пинг» ──
        ["badge.online"] = ("● ОНЛАЙН", "● ONLINE"),
        ["badge.offline"] = ("● ОФФЛАЙН", "● OFFLINE"),
        ["badge.players"] = ("Игроки: {0}", "Players: {0}"),
        ["badge.ping"] = ("Пинг: {0} мс", "Ping: {0} ms"),

        // ── Админ-панель (приватная ADMIN_BUILD-сборка; код — MainWindow.Admin.cs) ──
        ["admin.btn"] = ("🛡 Админ-панель", "🛡 Admin panel"),
        ["admin.tooltip"] = ("Панель администратора — доступна только создателю (creator.key)",
            "Admin panel — creator only (creator.key)"),
        ["admin.title"] = ("🛡 Админ-панель и статистика сервера", "🛡 Admin panel & server stats"),
        ["admin.back"] = ("← Назад в лаунчер", "← Back to launcher"),
        ["admin.api_waiting"] = ("Ожидание подключения к Admin API сервера (порт 27026)...",
            "Waiting for Admin API server connection (port 27026)..."),
        ["admin.stat.total"] = ("Всего игроков в базе (HWID)", "Total players in DB (HWID)"),
        ["admin.stat.online"] = ("Онлайн сейчас (X / 25)", "Online now (X / 25)"),
        ["admin.stat.priv"] = ("Привилегированных (VIP / Модер / Админ)", "Privileged (VIP / Moder / Admin)"),
        ["admin.stat.banned"] = ("Забанено по HWID", "Banned by HWID"),
        ["admin.filter.online"] = ("Онлайн", "Online"),
        ["admin.filter.banned"] = ("В бане", "Banned"),
        ["admin.search"] = ("Поиск по нику или HWID…", "Search by nickname or HWID…"),
        ["admin.refresh"] = ("↻ Обновить", "↻ Refresh"),
        ["admin.empty"] = ("Нет игроков под фильтр.", "No players match the filter."),
        ["admin.status.in_game"] = ("● В игре", "● In game"),
        ["admin.status.offline"] = ("Оффлайн · {0}", "Offline · {0}"),
        ["admin.col.role"] = ("Кастана/Роль", "Caste/Role"),
        ["admin.col.balance"] = ("Баланс денег ($)", "Money balance ($)"),
        ["admin.col.playtime"] = ("Время в игре (ч/мин)", "Playtime (h/m)"),
        ["admin.col.warns"] = ("Варны", "Warns"),
        ["admin.col.skin"] = ("Скин", "Skin"),
        ["admin.playtime"] = ("{0} ч {1} мин", "{0}h {1}m"),
        ["admin.btn.kick"] = ("⚡ Кик", "⚡ Kick"),
        ["admin.btn.cash"] = ("+ $", "+ $"),
        ["admin.btn.role"] = ("Роль", "Role"),
        ["admin.btn.ban"] = ("Бан", "Ban"),
        ["admin.btn.unban"] = ("Разбан", "Unban"),
        ["admin.confirm.ban"] = ("Забанить игрока {0} по HWID?", "Ban player {0} by HWID?"),
        ["admin.action.ok"] = ("Действие «{0}» для игрока {1} поставлено в очередь", "Action «{0}» for {1} queued"),
        ["admin.action.failed"] = ("Действие не выполнено: {0}", "Action failed: {0}"),
        ["admin.btn.vip"] = ("⭐ VIP", "⭐ VIP"),
        ["admin.btn.event"] = ("🎲 Ивент", "🎲 Event"),
        ["admin.tooltip.cash"] = ("Выдать деньги — сумма вводится в диалоге (1 … 10 000 000)",
            "Give cash — the amount is entered in a dialog (1 … 10,000,000)"),
        ["admin.tooltip.vip"] = ("Выдать VIP-роль на N дней (adminq vip → TTL, 1 … 365)",
            "Grant the VIP role for N days (adminq vip → TTL, 1 … 365)"),
        ["admin.tooltip.event"] = ("Запустить хаос-ивент на сервере (adminq event → events:force)",
            "Force a chaos event on the server (adminq event → events:force)"),
        ["admin.prompt.cash"] = ("Выдать деньги игроку {0} — сумма ($)", "Give cash to {0} — amount ($)"),
        ["admin.prompt.vip"] = ("VIP для игрока {0} — количество дней (1 … 365)",
            "VIP for {0} — number of days (1 … 365)"),
        ["admin.prompt.event"] = ("Хаос-ивент: выбери событие из белого списка",
            "Chaos event: pick an event from the whitelist"),
        ["admin.prompt.apply"] = ("Выполнить", "Apply"),
        ["admin.prompt.cancel"] = ("Отмена", "Cancel"),
        ["admin.cash_invalid"] = ("Сумма: целое число 1 … 10 000 000.", "Amount: integer 1 … 10,000,000."),
        ["admin.vip_invalid"] = ("Дни VIP: целое число 1 … 365.", "VIP days: integer 1 … 365."),

        // ── «❓ Не могу запустить!» — шпаргалка-инструкция из 4 шагов ──
        ["btn.cant_launch"] = ("❓ Не могу запустить!", "❓ Can't launch?"),
        ["help.title"] = ("❓ Как запустить игру за 4 шага", "❓ How to launch the game in 4 steps"),
        ["help.step.1"] = ("Нажми «Обзор» и выбери папку, где лежит game_scarlett_master.exe.",
            "Press «Browse» and pick the folder containing game_scarlett_master.exe."),
        ["help.step.2"] = ("Нажми «⬇ Скачать» внизу окна и дождись зелёных галочек статуса.",
            "Press «⬇ Download» at the bottom of the window and wait for the green status checks."),
        ["help.step.3"] = ("Нажми «Оптимизировать память видеокарты» (важно для карт на 6–8 ГБ).",
            "Press «Optimize video memory» (important for 6–8 GB graphics cards)."),
        ["help.step.4"] = ("Нажми «▶ ИГРАТЬ / СКАЧАТЬ» (при сбое открой «❓ Не могу запустить!» или переключись в режим «Эксперт» вверху и нажми «🛠 Починить».",
            "Press «▶ PLAY / DOWNLOAD» (if it fails, open «❓ Can't launch?» or switch to «Expert» mode at the top and press «🛠 Repair»."),
        ["help.telegram"] = ("✈ Помощь в Telegram", "✈ Help on Telegram"),
        ["help.close"] = ("Понятно", "Got it"),
        // § UX 2026-12 (Часть 2): блок «Инструменты «Эксперта»» внутри оверлея «❓ Не могу запустить!» —
        // как переключиться в режим «Эксперт» в правом верхнем углу и зачем нужна каждая кнопка там.
        // Блок виден в обоих режимах («Новичок» и «Эксперт»).
        ["help.expert.title"] = ("Инструменты «Эксперта» — зачем они нужны", "«Expert» tools — what they are for"),
        ["help.expert.switch"] = ("Переключатель «Новичок | Эксперт» — в правом верхнем углу окна. Нажми «Эксперт», чтобы открыть все инструменты.",
            "The «Beginner | Expert» switch is in the top-right corner of the window. Press «Expert» to unlock all tools."),
        ["help.expert.repair"] = ("🛠 Починить — перекачает пропавшие файлы и чистый сейв, если антивирус удалил dxgi.dll.",
            "🛠 Repair — re-downloads missing files and the clean save if the antivirus removed dxgi.dll."),
        ["help.expert.vram"] = ("⚡ Оптимизировать память — настроит VRAM под твою видеокарту.",
            "⚡ Optimize memory — tunes VRAM for your graphics card."),
        ["help.expert.shaders"] = ("⚡ Прогреть шейдеры — уберёт фризы в игре.",
            "⚡ Warm up shaders — removes in-game stuttering."),
        // Спокойное объяснение про dxgi.dll и Защитник Windows (ручное добавление в исключения;
        // лаунчер НИКОГДА не меняет настройки системы/антивируса автоматически).
        ["hint.dxgi_antivirus"] = ("Если Защитник Windows заблокировал dxgi.dll: это стандартный загрузчик модов Menyoo (как ScriptHookV в GTA 5). Лаунчер не лезет в настройки системы — просто добавь папку с игрой в исключения Безопасности Windows вручную. Открой «❓ Не могу запустить!» или переключись в режим «Эксперт» вверху и нажми «🛠 Починить».",
            "If Windows Defender blocked dxgi.dll: it is the standard Menyoo mod loader (like ScriptHookV in GTA 5). The launcher never touches system settings — just add the game folder to Windows Security exclusions manually. Open «❓ Can't launch?» or switch to «Expert» mode at the top and press «🛠 Repair»."),

        // ── Режим «Новичок | Эксперт» (переключатель в шапке; prefs.json → SkillLevel) ──
        ["mode.beginner"] = ("Новичок", "Beginner"),
        ["mode.expert"] = ("Эксперт", "Expert"),
        ["btn.vram_profile.beginner"] = ("⚡ Оптимизировать память видеокарты ({0} МБ)", "⚡ Optimize video memory ({0} MB)"),
        ["tooltip.vram_profile.beginner"] = ("Тихо оптимизирует память видеокарты под твою карту (нужны права администратора)",
            "Quietly optimizes video memory for your GPU (admin rights required)"),
        ["card.runner.subtitle.beginner"] = ("Движок запуска игры · AMD и NVIDIA", "Game engine · AMD & NVIDIA"),
        ["toggle.clean_save.beginner"] = ("Пропустить вступление в тюрьме", "Skip the jail intro"),
        ["server.mode.beginner"] = ("Защита от читеров включена", "Anti-cheat protection enabled"),

        // ── «🗑 Удалить сборку и мод» + обязательные компоненты (D3D12/SDL3/DLSS) ──
        ["btn.uninstall"] = ("🗑  Удалить сборку и мод", "🗑  Remove build & mod"),
        ["tooltip.uninstall"] = ("Удаляет сборку Vodka и мод из папки игры и возвращает прежние сейвы",
            "Removes the Vodka build and mod from the game folder and restores your previous saves"),
        ["toast.uninstall_confirm"] = ("Удалить сборку и мод из папки игры? Прежние сейвы будут восстановлены.",
            "Remove the build and mod from the game folder? Your previous saves will be restored."),
        ["toast.uninstall_ok"] = ("Сборка и мод удалены из {0}.",
            "Build and mod removed from {0}."),
        ["toast.uninstall_running"] = ("Игра запущена — закрой игру перед удалением сборки.",
            "Game is running — close it before removing the build."),
        ["toast.uninstall_failed"] = ("Не удалось удалить: {0}", "Removal failed: {0}"),
        ["download.components_pending"] = ("Установка компонентов игры (D3D12 / SDL3 / DLSS)…",
            "Installing game components (D3D12 / SDL3 / DLSS)…"),
        ["download.components_ok"] = ("Компоненты игры на месте (D3D12 / SDL3 / DLSS).",
            "Game components in place (D3D12 / SDL3 / DLSS)."),
        ["download.components_failed"] = ("Не удалось установить компоненты (D3D12 / SDL3 / DLSS): {0}",
            "Failed to install components (D3D12 / SDL3 / DLSS): {0}"),
    };

    /// <summary>Все ключи словаря (для тестов полноты).</summary>
    public static IReadOnlyCollection<string> Keys => Entries.Keys;

    /// <summary>Разобрать сохранённое значение языка; всё отличное от 'en' → русский.</summary>
    public static UiLanguage Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return UiLanguage.Ru;
        return string.Equals(value.Trim(), "en", StringComparison.OrdinalIgnoreCase)
            ? UiLanguage.En
            : UiLanguage.Ru;
    }

    /// <summary>Строка по ключу на выбранном языке; неизвестный ключ → сам ключ.</summary>
    public static string T(string key, UiLanguage lang)
    {
        if (Entries.TryGetValue(key, out var entry))
            return lang == UiLanguage.En ? entry.En : entry.Ru;
        return key;
    }

    /// <summary>Строка по ключу с подстановкой аргументов ({0}, {1}, …).</summary>
    public static string Format(string key, UiLanguage lang, params object[] args)
    {
        string template = T(key, lang);
        return args.Length == 0 ? template : string.Format(template, args);
    }
}