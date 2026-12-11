# Три сервера LeonidaNet на Windows

> **Миграция на VPS (декабрь 2026):** три реле LeonidaNet переехали с Playit.gg на выделенный Ubuntu VPS
> `169.40.37.158` (UDP-порты `27019`, `27020`, `27021`; мониторинг — `deploy_vps/relay_monitor.py` + systemd
> `leonidanet-relay@27019/27020/27021.service`, установка — `deploy_vps/setup.sh`). Разделы ниже описывают
> легаси-схему «Windows + Playit.gg» и оставил только для справки по истории.

Все команды выполняются в обычном PowerShell под учётной записью хоста. Игроки подключаются к публичным адресам Playit. Агент Playit передаёт UDP на локальный порт, Python читает подтверждения комнат, а процесс menyoo-relay.exe обслуживает игру. Для захвата комнат достаточно обычных прав пользователя.

## 1. Подготовить рабочую папку

На этом компьютере откройте PowerShell и выполните команды ниже. На другом ПК укажите путь к своей рабочей копии LeonidaNet. Для переноса текущей локальной версии понадобятся актуальные файлы из этой папки и menyoo-relay.exe рядом со start_servers.ps1. В комплекте Control уже есть exe сервера. Для публикации статуса нужна рабочая копия Git с правом записи в ветку main.

```powershell
Set-Location 'A:\Menyoo-DX12-v3.3.7-Windows-x64\Menyoo-DX12-v3.3.7-Windows-x64\LeonidaNet'
$py = "$env:LOCALAPPDATA\LeonidaNet\Python313\python.exe"
& $py --version
git status --short --branch
git remote -v
git branch -vv
$relays = (Get-Content .\manifest.json -Raw -Encoding UTF8 | ConvertFrom-Json).relays
$relays | Format-Table name,host,port,local_port
```

Для другого установленного Python задайте `$py` равным полному пути к python.exe и выполните `$env:LEONIDA_PYTHON = $py`. Хостовые скрипты используют стандартную библиотеку Python. Для Git нужны настроенные имя и адрес автора и вход в Git Credential Manager под аккаунтом с правом push. Проверка доступа из этой рабочей копии — `git push --dry-run origin HEAD:main`. Основной лаунчер читает status.json из main репозитория danik546783/LeonidaNet.

Команды можно запускать из dist\LeonidaNet-Control. Рядом с исходной рабочей копией start_servers.bat автоматически выбирает её, поэтому журналы, файлы комнат и живой status.json ищите в LeonidaNet. При отдельном размещении Control они находятся рядом со скриптами. Для автоматической отправки в Git перенесите файлы хоста в корень настроенной рабочей копии. В отдельной папке без .git статус обновляется только на диске.

## 2. Запустить Playit и проверить туннели

1. Проверьте уже запущенный агент. В установленной версии Windows он может называться playitd и работать как служба.

```powershell
Get-Process -Name playit,playitd,playit-gui -ErrorAction SilentlyContinue |
    Select-Object ProcessName,Id
```

2. Если агент остановлен, запустите установленный playit.exe. Для переносной версии укажите её фактический путь. Оставьте агент работающим. При первом запуске привяжите его к своему аккаунту по ссылке, которую он покажет.

```powershell
& "$env:ProgramFiles\playit_gg\bin\playit.exe"
```

3. В панели своего аккаунта Playit откройте Tunnels. Убедитесь, что агент подключён, включены три UDP-туннеля и каждый ведёт к правильному локальному адресу. Порядок карточек отличается от порядка портов. Действующую конфигурацию всегда сверяйте с командой вывода manifest.json выше.

| Карточка | Публичный адрес Playit | Локальная цель Playit | Внутренний порт реле |
|---|---|---|---|
| Server #1 | 147.185.221.213:58417 | 127.0.0.1:27020 | 37020 |
| Server #2 | 147.185.221.217:12297 | 127.0.0.1:27019 | 37019 |
| Server #3 | 147.185.221.218:58453 | 127.0.0.1:27021 | 37021 |

## 3. Запустить серверы и проверить состояние

В другом окне PowerShell откройте ту же рабочую папку и выполните команды ниже. Повторный запуск оставляет уже работающие серверы на месте. Для каждого нового сервера скрипт показывает PID монитора и реле. Отдельный экземпляр host_metrics.py без параметров собирает данные всех трёх портов.

```powershell
.\start_servers.bat
Get-NetUDPEndpoint -LocalPort 27019,27020,27021,37019,37020,37021 -ErrorAction SilentlyContinue |
    Sort-Object LocalPort | Format-Table LocalAddress,LocalPort,OwningProcess
Get-CimInstance Win32_Process -Filter "Name='menyoo-relay.exe' OR Name='python.exe'" |
    Where-Object { $_.Name -eq 'menyoo-relay.exe' -or $_.CommandLine -match 'host_metrics\.py' } |
    Format-Table ProcessId,ParentProcessId,CommandLine -Wrap
Get-ChildItem .\relay-*.metrics | Select-Object Name,LastWriteTime
(Get-Content .\status.json -Raw -Encoding UTF8 | ConvertFrom-Json).relays |
    Format-Table host,port,players,room_code,rooms
```

На внешних портах 27019–27021 слушает Python, на внутренних 37019–37021 — три menyoo-relay.exe, привязанных к 127.0.0.1. Если старт сообщает «legacy relay», на этом порту запущен старый процесс. Когда игроки выйдут, перезапустите именно этот порт по следующему разделу. До перехода старый монитор передаёт достоверные значения 0 и 1. При большем сыром счётчике карточка показывает прочерк. Автоматические коды начинают поступать после перехода.

Для сквозной проверки выберите соответствующую карточку в лаунчере и создайте комнату в игре через F7 → Online → Create Room. Обновите карточки кнопкой ↻. Ожидаемые значения для одного игрока — «Игроки: 1/15» и «Комната: ABC123», где ABC123 заменён кодом игры. При нескольких комнатах видны все коды. «Копировать» и «Играть» копируют первый показанный код, без подписи и пробелов. После выхода последнего игрока ожидайте «0/15» и «Комната: —».

## 4. Остановить или перезапустить

Остановка сбрасывает комнаты выбранного реле. Предупредите игроков перед перезапуском. Для одного сервера задайте нужный порт в первой строке. Выполните обе команды для перезапуска, только первую команду с -Stop для остановки или только последнюю для запуска.

```powershell
$port = 27019   # также допустимы 27020 и 27021
.\start_servers.bat -Port $port -Stop
.\start_servers.bat -Port $port
```

Для всех трёх серверов используйте те же действия без -Port.

```powershell
.\start_servers.bat -Stop
.\start_servers.bat
```

При остановке реле сборщик остаётся запущенным. Он передаст неизвестное состояние остановленных портов после устаревания снимков. Для полного выключения дождитесь отправки status.json, затем остановите только сборщик этой папки. Для перезапуска одного сборщика выполните весь блок из корня рабочей копии. Комнаты продолжают работать.

```powershell
$helper = (Resolve-Path .\host_metrics.py).Path
$py = "$env:LOCALAPPDATA\LeonidaNet\Python313\python.exe"
Get-CimInstance Win32_Process -Filter "Name='python.exe'" |
    Where-Object { $_.CommandLine -match ([regex]::Escape($helper) + '"?\s*$') } |
    ForEach-Object { Stop-Process -Id $_.ProcessId }
Start-Process $py -ArgumentList ('"' + $helper + '"') -WindowStyle Hidden
```

При полном выключении пропустите Start-Process и завершите агент Playit через его окно или менеджер служб, если этот агент обслуживает только эти серверы.

## 5. Вручную задать или снять код комнаты

Выберите локальный порт по таблице. Допускаются шесть латинских букв или цифр. Код должен соответствовать комнате, уже созданной в игре. Команды меняют объявление в карточке. Пустое реле отображает прочерк. Ручной режим сохраняется после перезапуска.

```powershell
.\start_servers.bat -RoomPort 27019 -RoomCode ABC123
.\start_servers.bat -RoomPort 27019 -RoomCode clear
.\start_servers.bat -RoomPort 27019 -RoomCode auto
```

Первая команда закрепляет указанный код, вторая скрывает все коды, третья возвращает автоматический список. Проверить текущую настройку можно командой `Get-ChildItem .\relay-*.room`. В автоматическом режиме файл этого порта отсутствует.

## 6. Проверить отправку status.json на GitHub

Монитор сохраняет локальный снимок примерно каждые две секунды. Чистый выход убирает игрока сразу из учёта. При потере связи тайм-аут составляет 25 секунд. Сборщик проверяет изменения каждые пять секунд, отдельно фиксирует status.json и выполняет git push. Публикация релиза для этого не требуется.

```powershell
git log -5 --oneline -- status.json
git status --short --branch
git fetch origin main
git rev-list --left-right --count origin/main...HEAD
git show origin/main:status.json
Test-Path .\host_metrics.pending
Get-Content .\host_metrics.log -Tail 30 -ErrorAction SilentlyContinue
$stamp = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$url = "https://raw.githubusercontent.com/danik546783/LeonidaNet/main/status.json?refresh=$stamp"
(Invoke-RestMethod $url).relays | Format-Table host,port,players,room_code,rooms
```

Два нуля от rev-list означают совпадающие вершины веток после fetch. Временный файл host_metrics.pending исчезает после успешной отправки. Для наблюдения за появляющимися ошибками оставьте в отдельном окне `Get-Content .\host_metrics.log -Tail 10 -Wait`, если журнал существует. Ctrl+C завершает просмотр.

## 7. Быстрая диагностика

- **Playit отключил туннель.** Проверьте статус агента и включите туннель в Tunnels. Сверьте UDP, локальный порт и публичный адрес с таблицей из manifest.json. Если Playit выдал другой публичный адрес, согласованно обновите host и port этой записи в manifest.json и status.json рабочей ветки. Проверьте подключение из другой сети и обновите список в лаунчере.
- **Порт занят.** Команды из раздела 3 покажут PID как внешнего, так и внутреннего порта. Посмотрите точный процесс командой `Get-CimInstance Win32_Process -Filter "ProcessId=1234" | Select-Object ExecutablePath,CommandLine`, подставив свой PID. Штатный сервер остановите через -Port и -Stop. Для посторонней программы сначала определите владельца и освободите порт в её настройках. Ошибка запуска нового монитора записывается в relay-27019.log, relay-27020.log или relay-27021.log.
- **Счётчик или код запаздывает.** Сначала проверьте время relay-*.metrics, затем локальный status.json, origin/main:status.json и ответ по ссылке из раздела 6. Снимок активного монитора содержит уникальные ID и коды, пустой снимок выглядит как {}. После 10 секунд без новых снимков сборщик показывает неизвестное значение. Выйдите из ручного режима командой с auto. Если GitHub уже получил изменение, дождитесь обновления кэша и нажмите ↻. При остановленном сборщике опубликованный файл сохраняет последнее значение.
- **Изменения остаются локальными.** Проверьте host_metrics.log, связь с GitHub, учётные данные, текущую ветку и результаты git fetch. При разошедшихся ветках изучите `git log --oneline --left-right origin/main...HEAD` и согласуйте изменения перед следующей отправкой. В рабочей ветке хоста держите только готовые к отправке коммиты. Обычный git push отправляет все исходящие коммиты ветки.
- **Нужен ник создателя.** В Windows-профиле, где запускается лаунчер, выполните команды ниже. После этого снова введите служебный ник, например [Creator] danik. Доступ хранится на этом компьютере. Чтобы убрать его, удалите только созданный creator.key.

```powershell
$prefs = Join-Path $env:LOCALAPPDATA 'LeonidaNet'
New-Item -ItemType Directory -Force -Path $prefs | Out-Null
$key = Join-Path $prefs 'creator.key'
if (!(Test-Path -LiteralPath $key)) { New-Item -ItemType File -Path $key | Out-Null }
Test-Path -LiteralPath $key
```

## Аккаунты, друзья и статистика

Из каталога LeonidaNet выполните в PowerShell следующую команду с компьютера создателя:

```powershell
.\deploy_vps\deploy-social.ps1
```

Команда использует SSH-доступ root к 169.40.37.158, загружает сервер, unit и установщик в /opt/leonidanet и запускает только социальную службу. Скрипт создаёт случайный секрет в %LOCALAPPDATA%\LeonidaNet\creator.key, если файл пуст или отсутствует. Сохраните резервную копию ключа. На VPS передаётся только его SHA-256. Вкладка статистики появляется после подтверждения ключа сервером. Пустой файл из инструкции для служебного ника даёт доступ только к локальному нику.

Для первоначального выпуска и продления TLS-сертификата Certbot в режиме standalone требуется свободный и доступный извне TCP-порт 80. Для API используется HTTPS на 27025/tcp. Проверка состояния службы: `systemctl status leonidanet-social`. База SQLite находится в /var/lib/leonidanet-social/social.sqlite3. Для согласованной резервной копии работающей базы используйте SQLite backup API.

Аккаунт игрока привязан к %LOCALAPPDATA%\LeonidaNet\account.key. Повторный запуск и смена ника сохраняют код друга. Карточка друга показывает комнату после принятия заявки. При смене или создании комнаты через F7 укажите её код на вкладке «Друзья» и нажмите «Поделиться текущей комнатой». Статус обновляется примерно каждые 30 секунд и истекает через 75 секунд без связи. Время игры учитывается по подтверждённым интервалам между heartbeat. Разбивка по сборкам отражает последний выбранный runner игрока.
