[![English](https://img.shields.io/badge/English-555)](README.md) [![Русский](https://img.shields.io/badge/Русский-2563eb)](README.ru.md)

# LeonidaNet

[![Latest Release v1.0.12](https://img.shields.io/github/v/release/danik546783/LeonidaNet?label=Latest%20Release&color=2563eb)](https://github.com/danik546783/LeonidaNet/releases/latest) [![Platform Windows DX12](https://img.shields.io/badge/Platform-Windows%20DX12-0078d4)](https://danik546783.github.io/LeonidaNet/) [![Telegram @nok01101](https://img.shields.io/badge/Telegram-%40nok01101-229ed9)](https://t.me/nok01101) [![Portal](https://img.shields.io/badge/LeonidaNet-Portal-6554c0)](https://danik546783.github.io/LeonidaNet/)

Установите Larp или Darner вместе с Menyoo DX12 и подключитесь к серверу для совместной игры в GTA VI. [Скачать LeonidaNet.exe](https://github.com/danik546783/LeonidaNet/releases/latest/download/LeonidaNet.exe) · [Открыть портал](https://danik546783.github.io/LeonidaNet/)

## Быстрый старт

1. Скачайте и запустите **LeonidaNet.exe**. На вкладке **Установка сборки** выберите **Larp** или **Darner**. Укажите подходящую сборку, папку установки и папку с игровыми данными GTA VI.
2. Отметьте установку раннера и мода **Menyoo DX12**, затем нажмите кнопку установки выбранных компонентов. Если раннер уже настроен, выберите только Menyoo. Мод также можно установить из локального ZIP-архива или распакованной папки.
3. На вкладке игры проверьте путь к раннеру или игре и введите никнейм. Для Larp выберите профиль **Series S** или **Series X**.
4. Нажмите **Играть** на карточке сервера. Перед запуском лаунчер запишет никнейм и адрес выбранного сервера в формате `хост:порт` в файл `menyooStuff/menyooConfig.ini`. В игре откройте **F7 → Online** и оставьте **Proximity Traffic & NPC Sync** выключенным.

## Возможности

- **Установка в один клик.** Лаунчер устанавливает выбранный раннер и мод вместе. Установщик сверяет SHA-256 скачанного архива Menyoo со значением в манифесте и создаёт резервные копии заменяемых файлов мода.
- **Профили Larp и NVIDIA VRAM Fix.** Переключайтесь между Series S и Series X. Для видеокарт NVIDIA можно применить настройки видеопамяти для выбранного профиля.
- **Список серверов с пингом.** На каждой карточке видны адрес и задержка. При обновлении лаунчер загружает список серверов и проверяет каждый хост на его порту. Если манифест недоступен, используются три встроенных адреса Playit.gg.
- **Интерфейс на русском и английском.** Язык можно переключить прямо в лаунчере. При выходе новой версии лаунчер предложит установить обновление и перезапуститься.

## Настройка

Лаунчер и [портал загрузок](https://danik546783.github.io/LeonidaNet/) берут адреса загрузок и ссылки сообщества из `manifest.json`. У каждого сервера в массиве `relays` есть имя `name`, хост `host` и числовой порт `port`. При обновлении Menyoo меняйте ссылку на архив, версию и SHA-256 одновременно. Объявление для портала хранится в `status.json`.

Настройки сохраняются в `%LOCALAPPDATA%\LeonidaNet\launcher_config.json`. Если Larp уже установлен, запустите его `configure.cmd` и укажите папку с игровыми данными. Исполняемый файл игры можно выбрать вручную в настройках лаунчера.

## Сборка в Windows

В корне репозитория выполните команды с помощью 64-разрядного Python версии 3.13 или новее с поддержкой Tk.

```powershell
python -m pip install -r requirements.txt
.\build.ps1 -Python python
```

После сборки скрипт запускает самопроверку готового приложения. Для дополнительной проверки через локальный ретранслятор укажите путь к его исполняемому файлу в переменной `MENYOO_RELAY_EXE`.

[Telegram · @nok01101](https://t.me/nok01101)
