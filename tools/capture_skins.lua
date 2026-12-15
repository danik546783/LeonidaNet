-- =============================================================================
-- tools/capture_skins.lua — авто-фотосессия скинов для каталога аватарок
-- лаунчера (assets/skins_img/<id>.png → поле "preview" в assets/skins.json).
--
-- Запуск (Lua 5.4, без внешних зависимостей), из корня репозитория:
--     lua5.4 tools/capture_skins.lua [файл_со_списком_id]
--
-- Источники ID (по убыванию приоритета):
--   1) argv[1] — текстовый файл: по строке на скин "id [model] [название]";
--   2) assets/skins.json — "id" + необязательное поле "model" (0x…-хэш или имя
--      модели). Хэши копируются в игре: Menyoo → Ped Spawner/Wardrobe →
--      подсветить модель → Copy Hash → вставить в skins.json.
--
-- Режимы:
--   HOST — в глобальной таблице `menyoo` есть хост-мост клиента с функциями:
--          change_player_model(model), set_camera_portrait(), notify(title, body),
--          wait(ms), take_screenshot(path). Скрипт по очереди применяет модели
--          к игроку, ставит камеру портретным планом, ждёт 1.5 с и делает
--          скриншот в captures/<id>.png.
--   DRY-RUN — таблицы `menyoo` нет: печатает план фотосессии и генерирует
--          tools/capture_out/leonida_capture.ms — готовый .ms-скрипт Menyoo DX12
--          (команды notify/wait). В .ms-режиме модели применяются вручную
--          (Menyoo → Wardrobe → Wear NPC appearance), скриншоты — вручную во
--          время пауз 1.5 с (имя текущего ID показывается на экране через
--          notify). Подробно: tools/README_SKINS_CAPTURE.md.
--
-- После съёмки: python tools/crop_skins.py <папка_со_скриншотами>
-- =============================================================================

local CAPTURE_WAIT_MS = 1500 -- пауза на каждый скин под скриншот

-- --- пути --------------------------------------------------------------------

local function script_dir()
    local src = debug.getinfo(1, "S").source
    local at = src:match("^@(.+)$")
    if not at then return "." end
    return at:match("^(.*[\\/])") or "."
end

local ROOT = script_dir() .. ".." -- корень репозитория (скрипт лежит в tools/)

local function join(...)
    local parts = { ... }
    local path = parts[1]
    for i = 2, #parts do
        path = path:gsub("[\\/]+$", "") .. "/" .. parts[i]:gsub("^[\\/]+", "")
    end
    return path
end

-- --- чтение списка ID ----------------------------------------------------------

local function read_file(path)
    local f = io.open(path, "rb")
    if not f then return nil end
    local src = f:read("*a")
    f:close()
    return src
end

-- Минимальный парсер assets/skins.json: каждая запись — на своей строке (формат файла).
local function parse_skins_json(src)
    local list = {}
    for line in src:gmatch("[^\r\n]+") do
        local id = line:match('"id"%s*:%s*"([^"]+)"')
        if id then
            list[#list + 1] = {
                id = id,
                model = line:match('"model"%s*:%s*"([^"]+)"'),
                name = line:match('"name_ru"%s*:%s*"([^"]+)"')
                    or line:match('"name_en"%s*:%s*"([^"]+)"'),
            }
        end
    end
    return list
end

-- Текстовый список: по строке "id [model] [название]"; строки с # — комментарии.
local function parse_ids_file(src)
    local list = {}
    for raw in src:gmatch("[^\r\n]+") do
        local line = raw:gsub("^%s+", ""):gsub("%s+$", "")
        if line ~= "" and not line:match("^#") then
            local id, model, name = line:match("^(%S+)%s+(%S+)%s+(.+)$")
            if id then
                list[#list + 1] = { id = id, model = model, name = name }
            else
                id, model = line:match("^(%S+)%s+(%S+)$")
                if id then
                    list[#list + 1] = { id = id, model = model }
                else
                    local single = line:match("^(%S+)$")
                    if single then list[#list + 1] = { id = single } end
                end
            end
        end
    end
    return list
end

local function load_id_list()
    local custom = arg and arg[1]
    if custom then
        local src = read_file(custom)
        if not src then
            io.stderr:write("ошибка: не найден файл списка ID: " .. custom .. "\n")
            os.exit(1)
        end
        local list = parse_ids_file(src)
        if #list == 0 then
            io.stderr:write("ошибка: в " .. custom .. " нет ни одного ID\n")
            os.exit(1)
        end
        return list, custom
    end

    local skins_path = join(ROOT, "assets", "skins.json")
    local src = read_file(skins_path)
    if not src then
        -- Запасной вариант: assets/ относительно текущего каталога.
        skins_path = "assets/skins.json"
        src = read_file(skins_path)
    end
    if not src then
        io.stderr:write("ошибка: не найден " .. skins_path
            .. " (запусти из корня репозитория или укажи файл списка ID)\n")
        os.exit(1)
    end
    local list = parse_skins_json(src)
    if #list == 0 then
        io.stderr:write("ошибка: в " .. skins_path .. " не найдено ни одного \"id\"\n")
        os.exit(1)
    end
    return list, skins_path
end

-- --- вспомогательное -----------------------------------------------------------

local function busy_wait(ms)
    local deadline = os.clock() + ms / 1000
    while os.clock() < deadline do end
end

local function ensure_dir(path)
    -- mkdir тихо игнорируем: если каталог уже есть — не критично.
    pcall(os.execute, string.format('mkdir "%s" >NUL 2>NUL', path))
end

-- --- основной сценарий ----------------------------------------------------------

local list, source = load_id_list()
local host = type(menyoo) == "table" and menyoo or nil
local n = #list

print(string.format("capture_skins: источник ID — %s; скинов: %d; режим: %s",
    source, n, host and "HOST (менyoo-мост)" or "DRY-RUN (генерация .ms)"))

local ms_lines = {
    "# LeonidaNet: авто-фотосессия скинов для каталога аватарок.",
    "# Сгенерировано tools/capture_skins.lua. Скопируй в <папка_игры>\\menyooStuff\\scripts\\",
    "# и запусти: Menyoo → Scripts & Macros → leonida_capture (Ctrl+F7 — перечитать скрипты).",
    "# Модели применяй вручную: Menyoo → Wardrobe → Wear NPC appearance (по названию из notify).",
    "# Скриншоты делай вручную во время пауз 1.5 с; затем: python tools/crop_skins.py <папка>",
    "notify LeonidaNet | Фотосессия скинов: начата",
    "wait 1000",
}

if host then
    ensure_dir(join(ROOT, "captures"))
end

for i, skin in ipairs(list) do
    local label = string.format("Скин %d/%d", i, n)
    local body = string.format("%s · id %s%s",
        skin.name or skin.id, skin.id, skin.model and (" · " .. skin.model) or "")

    if host then
        -- HOST-режим: мост клиента (меню/аддон) выполняет команды игры.
        if host.notify then pcall(host.notify, label, body) end
        if skin.model then
            if host.change_player_model then
                local ok, err = pcall(host.change_player_model, skin.model)
                if not ok then
                    print(string.format("! %s: не удалось применить модель %s (%s)",
                        skin.id, tostring(skin.model), tostring(err)))
                end
            else
                print(string.format("! %s: мост не поддерживает change_player_model", skin.id))
            end
        else
            print(string.format("! %s: нет поля model в %s — пропуск применения", skin.id, source))
        end
        if host.set_camera_portrait then pcall(host.set_camera_portrait) end
        if host.wait then pcall(host.wait, CAPTURE_WAIT_MS) else busy_wait(CAPTURE_WAIT_MS) end
        if host.take_screenshot then
            pcall(host.take_screenshot, join(ROOT, "captures", skin.id .. ".png"))
        end
        print(string.format("[%s] %s — снят/пропущен", label, body))
    else
        -- DRY-RUN: печатаем план и копим строки для .ms-скрипта Menyoo DX12.
        print(string.format("[dry-run] %s — %s (пауза %d мс под скриншот)",
            label, body, CAPTURE_WAIT_MS))
        ms_lines[#ms_lines + 1] = string.format("notify %s | %s", label, body)
        ms_lines[#ms_lines + 1] = string.format("wait %d", CAPTURE_WAIT_MS)
    end
end

if not host then
    ms_lines[#ms_lines + 1] = "notify LeonidaNet | Фотосессия завершена — обрежь скриншоты: python tools/crop_skins.py"
    local out_dir = join(ROOT, "tools", "capture_out")
    local out_path = join(out_dir, "leonida_capture.ms")
    ensure_dir(out_dir)
    local f = io.open(out_path, "wb")
    if f then
        f:write(table.concat(ms_lines, "\r\n"), "\r\n")
        f:close()
        print("")
        print("Готово. .ms-скрипт записан: " .. out_path)
        print("Скопируй его в <папка_игры>\\menyooStuff\\scripts\\ и запусти через Menyoo → Scripts & Macros.")
    else
        io.stderr:write("ошибка: не удалось записать " .. out_path .. "\n")
        os.exit(1)
    end
else
    print("")
    print("Готово. Скриншоты в captures/. Следующий шаг: python tools/crop_skins.py captures")
end