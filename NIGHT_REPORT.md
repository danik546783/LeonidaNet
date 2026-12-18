# NIGHT_REPORT — ночной прогон этапов (18.12.2026)

## Этап 1 — Погода и Новогодний снег (`/snow`)

### Сделано
- **`resources/leonida-core/server.lua`**:
  - Автоцикл погоды каждые 15 мин: `EXTRASUNNY → CLEAR → CLOUDS → OVERCAST → RAIN → THUNDER → CLEARING` (в `handle_tick`, накопитель `weather_acc`).
  - Игровые часы: 1 игровой час = 2 реальные минуты (1 игровая минута = 2 с), перенос через полночь, плавный `world.set_time` тиком.
  - Протокол: всем рассылается `WEATHER <type> <hour> <minute>` при каждой смене погоды и по командам.
  - Зимние режимы `XMAS`/`SNOWLIGHT`: команды `/snow` (XMAS ↔ EXTRASUNNY, admin/creator), `/weather <тип>`, `/time <0-23>`, `/forecast`.
  - Состояние погоды переживает рестарт (KV `leonida_weather` → `state`), мусорные записи игнорируются.
  - `/testall` расширен 12 новыми проверками weather-ядра (всего 62).
- **`tests/test_leonida_core.py`**: +7 тестов (цикл 15 мин, часы, /snow, /weather, /time, /forecast, persistence, парсеры, формат строки). Stub `WEATHER_OK` дополнен `clearing/xmas/snowlight`.
- **`addon/src/lib.rs`**: безопасный приём погоды/времени — парсер протокольной строки `WEATHER <type> <hour> <minute>` (мусор → `None`, без паник), таблица id типов, `apply_weather_once` (однократное применение после появления local ped, неизвестный тип — warning+skip), ключи `weather/hour/minute` в `addon.ini`, 3 unit-теста.

### Проверки
- `pytest tests -q`: **198 passed, 0 failed**.
- `tools/lua_check.py resources/leonida-core/server.lua`: **OK (exit 0)**.
- `cargo check --release --tests` (addon): **OK** — код и unit-тесты компилируются.

### Ограничение окружения (cargo build)
`cargo build --release` для `LeonidaNet_Addon.dll` **не завершается**: в системе есть MSVC (`link.exe`, VS 18 Community), но **отсутствуют импортные библиотеки Windows SDK** (`user32.lib` не найден ни в одном `Windows Kits\10\Lib` — каталог пуст). Повторные попытки (чистый build, build через `vcvars64.bat`, поиск SDK) не помогли — это не ошибка кода, а неполная установка Build Tools. Требуется установить компонент «Windows 10/11 SDK» в Visual Studio Build Tools, после чего `cargo build --release` отработает без правок кода.

## Этап 2 — Экономика и граничные случаи

### Проверка (код уже безопасен, добавлено покрытие тестами)
- **`/duel`**: отрицательная/нулевая/нечисловая/переполненная ставка отклоняется `sanitize_amount` (nil → «Ставка»); пустые аргументы и цель без ставки → Usage; вызов не списывает деньги; выход инициатора до принятия не даёт выплат (`resolve_duel_defeat` обрабатывает только принятые дуэли), истёкшие чистятся тиком.
- **`/savecar` / `/mycar`**: пустой/отрицательный/нечисловой слот → Usage до обращения к БД; гараж не записывается мусором.
- **Daily Streak (00:00 МСК)**: подряд +1 день (стек 3→4 = $10 000); разрыв ≥2 дней и первый вход → сброс на день 1 ($2 500); повтор в тот же день → nil.
- **8 достижений**: реестр ровно 8; отрицательный/нулевой прирост статистики не триггерит награды и не падает; `set_ach_stat` с отрицательным значением безопасен; выход игрока начисляет «Ветеран 10 часов» (покрыто ранее).

### Новые тесты (`tests/test_leonida_core.py`)
`test_duel_edge_args_safe`, `test_duel_challenger_leave_before_accept`, `test_garage_edge_args_safe`, `test_daily_streak_gap_and_consecutive`, `test_achievements_count_and_safe_values`.

### Проверки
- `pytest tests -q`: **203 passed, 0 failed**.
- `tools/lua_check.py resources/leonida-core/server.lua`: **OK (exit 0)**.
- Изменений в `server.lua` не потребовалось — логика граничных случаев уже корректна.

## Этап 3 — Стресс- и фазз-тесты

### Python: `tests/test_fuzz_and_stress.py` (18 тестов)
- **Битый JSON** (13 кейсов): обрезанный объект/значение, массив, `null`/число/строка/булево, глубокая вложенность (40 ур.), не-UTF-8 байты, незакрытая скобка, синтаксический мусор, одинарные кавычки, лишняя запятая — все → **400**, сервер продолжает отвечать на `/health`.
- **Гоночные потоки**: 30 одновременных запросов (валидные/битый JSON/неверная подпись) через `ThreadPoolExecutor` и 15 потоков с одинаковым `id` — без исключений/зависаний, БД остаётся валидным SQLite, сервер жив.
- **Отсутствие прав записи**: БД в несуществующем каталоге → HTTP **500** (`do_POST` ловит `sqlite3.Error`), `/health` отвечает; прямой `handle_alert` бросает перехватываемый `sqlite3.Error` (не жёсткий краш).
- **Кривые подписи** (5 форматов: неверный hex, не-hex, пустой префикс, короткий/верхний регистр, слишком длинный) → **401**, сервер жив.

### .NET: `tests/LeonidaNet.Core.Tests/CorruptArchiveTests.cs` (5 тестов)
- Случайные байты как `.zip`, усечённый zip, пустой файл, отсутствующий файл → `SafeArchive.ExtractToDirectory` бросает **перехватываемое** исключение (не жёсткий краш).
- **Конкурентная распаковка** одного валидного архива в 8 разных целей (8 потоков) → без ошибок, все файлы на месте.

### Проверки
- `pytest tests -q`: **221 passed, 0 failed** (203 базовых + 18 новых).
- `dotnet test LeonidaNet.Core.Tests -c Release`: **351 passed, 0 failed**.
- Изменений в `donate_webhook.py` не потребовалось: `do_POST` уже перехватывает `sqlite3.Error` → 500.

### Найденное ограничение (не чинилось в этом прогоне)
`queue_item`/`seen`-список в `donate_webhook.py` используют read-modify-write в SQLite **без явной транзакции** (`BEGIN IMMEDIATE`). Под `ThreadingHTTPServer` конкурентные донаты теоретически могут потерять запись в общий ключ очереди/`seen`. Конкурентный тест покрывает «без крашей + БД валидна», но не точный счётчик. Рекомендация на будущее: обернуть обработку алерта в `BEGIN IMMEDIATE` или сериализовать записи через `threading.Lock`.

## Этап 4 — Финальная сборка

### Сборки (обе успешны)
- **Публичная** — `tools\build_public.ps1` → `publish\LeonidaNet.Launcher.exe`: автономный (self-contained) single-file exe на win-x64, **155 МБ**, + `SHA256SUMS.txt`. В каталоге раздачи **ровно два файла** (`LeonidaNet.Launcher.exe`, `SHA256SUMS.txt`) — без `creator.key`, без `.pdb`, без админ-кода.
- **Приватная (ADMIN_BUILD)** — `tools\build_admin.ps1` → `LeonidaNet_Admin\LeonidaNet.Launcher.exe` (**155.1 МБ**) + скопированный `creator.key` (из `%LOCALAPPDATA%\LeonidaNet\`). Конфигурация `AdminBuild` (не `Release`), `-p:DefineConstants=ADMIN_BUILD`.

### Smoke-тест в `C:\Temp\NightSmokeTest` (публичный exe)
- **Валидный PE**: магическое число `MZ`, размер 155 МБ.
- **Нет `creator.key`** в папке смоук-теста и в `publish\`; в `LeonidaNet_Admin\` `creator.key` присутствует (разделение сборок корректно).
- **Админ-код физически отсутствует в публичной сборке**: бинарный поиск маркера класса `AdminApiClient` → `PUB=False`, `ADM=True`. Весь код `MainWindow.Admin.cs` обёрнут в `#if ADMIN_BUILD`, поэтому в публичном exe нет ни `AdminApiClient`, ни обработчиков, ни токенов. (`AdminOverlay` — XAML-статика, присутствует в обеих по конструкции, но логика — только в admin.)
- **Чистый старт**: запуск `LeonidaNet.Launcher.exe` → процесс жив через 5 с, `Responding=True` (без раннего краша).
- Временная папка `C:\Temp\NightSmokeTest` и вспомогательные файлы (`_smoke_grep.ps1`, `_dbg2.py`) удалены после проверки.

### Ограничение окружения (перенос из Этапа 1)
`cargo build --release` для `LeonidaNet_Addon.dll` по-прежнему **невозможен**: отсутствуют импортные библиотеки Windows SDK (`user32.lib` не найден, `Windows Kits\10\Lib` пуст), хотя `link.exe` (MSVC 14.52.37025) есть. Код и unit-тесты `addon\src\lib.rs` компилируются (`cargo check --release --tests` — OK), но **пересобранный DLL не выпускался**. В exe лаунчера зашит **существующий пред-собранной** `addon\target\release\LeonidaNet_Addon.dll` (186 880 байт) — weather-изменения из Этапа 1 в него не попали. Для выпуска DLL с поддержкой погоды требуется установить компонент «Windows 10/11 SDK» в Build Tools, после чего `cargo build --release` отработает без правок кода. Рабочая Stage 1 не откатывалась.

### Итоговый гейт верификации
- `pytest tests -q`: **221 passed, 0 failed**.
- `dotnet test tests\LeonidaNet.Core.Tests -c Release`: **351 passed, 0 failed**.
- `tools\lua_check.py resources\leonida-core\server.lua`: **OK (exit 0)**.
- `cargo check --release --tests` (addon): **OK**.
- `git status`: дерево чистое; временные файлы удалены.
- **GitHub Release НЕ публиковался** (согласно политике: без явной команды пользователя). Версия лаунчера в `manifest.json` не повышалась.

### Коммиты прогона
`2bdc6ee` (Этап 1) → `9d6e88a` (Этап 2) → `e1d9446` (Этап 3) → этот коммит (Этап 4, отчёт).