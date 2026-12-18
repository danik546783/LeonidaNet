-- ============================================================================
-- leonida-core — серверное ядро LeonidaNet («чистый кооператив», v0.3.0)
-- Lua 5.4 для официального menyoo-server (ядро сервера НЕ перекомпилируем;
-- свои таблицы — только через встроенный KV db.get/db.set в server_kv).
--
-- Ядро чистого кооператива — БЕЗ экономики, дуэлей, гаражей, достижений,
-- стриков и VoteKick:
--   * HWID-авторизация и античит при playerJoin / /auth (сверка с server_kv:
--     hwid_registry, hwid_bans, api_tokens — подпись выдаёт VPS API лаунчера);
--   * 5 ролей (player/vip/moder/admin/creator) и валидация /skin по группам;
--     авто-применение skin_id, выбранного в лаунчере (KV leonida_hwprofile);
--   * смена ника /nick (латиница-only, кулдаун привязки ник↔HWID по роли);
--   * модерация: /kick, /ban, /report + очередь админ-команд VPS API;
--   * глобальный цикл погоды и времени суток (§4.6):
--     /weather /snow /time /forecast;
--   * автосохранение позиции (last_x/y/z) и телепорт на последнюю точку
--     (или к дому Джейсона при первом входе).
-- ============================================================================

local VERSION = "0.3.0"

-- ------------------------------ KV-неймспейсы -------------------------------
local NS_POS       = "leonida_positions"  -- uid -> {x,y,z,heading,ts}
local NS_ROLES     = "leonida_roles"      -- uid -> роль
local NS_PROFILES  = "leonida_profiles"   -- uid -> {hwid, nickname, skin_id, skin_group}
local NS_CFG       = "leonida_cfg"        -- общие флаги (token_verify_enabled)
local NS_HWID_REG  = "hwid_registry"      -- hwid -> uid (античит дубликатов)
local NS_HWID_BAN  = "hwid_bans"          -- hwid -> {reason, by, ts}
local NS_API_TOKEN = "api_tokens"         -- uid -> токен, подписанный VPS API
local NS_HUBS      = "hubs"               -- "jason_house" -> {x,y,z}
local NS_REPORTS   = "leonida_reports"    -- "list" -> журнал жалоб
local NS_NICKBIND  = "leonida_nickbind"   -- uid -> {name, ts} привязка ник↔HWID (кулдаун)
local NS_ADMINQ    = "leonida_adminq"     -- "list" -> очередь админ-команд (VPS API → сервер)
local NS_ONLINE    = "leonida_online"     -- "status" -> {count, players, ts} для VPS API (HTTP)
local NS_HWPFILE   = "leonida_hwprofile"  -- hwid -> {nickname, skin_id, ts} (аддон лаунчера)
local NS_VIPUNTIL  = "leonida_vipuntil"   -- uid -> {until_ts} дедлайн VIP-роли (TTL adminq/донат)
local NS_EVENTQ    = "events"             -- "force" -> очередь ивентов (заглушка leonida-events)
local NS_WEATHER   = "leonida_weather"    -- "state" -> {idx, hour, minute, winter} погода/часы (§4.6)

-- ------------------------------ Роли и доступ -------------------------------
local ROLE_LEVELS = { player = 0, vip = 1, moder = 2, admin = 3, creator = 4 }
local ROLES = { "player", "vip", "moder", "admin", "creator" }

local function role_level(role)
    return ROLE_LEVELS[role] or 0
end

-- Роль — источник истины KV leonida_roles (клиенту не доверяем).
-- VIP-роль выдаётся через adminq/донат с дедлайном (NS_VIPUNTIL): ленивое
-- истечение — по истечении срока роль тихо возвращается к player.
local function get_role(uid)
    local role = db.get(NS_ROLES, uid) or "player"
    if role == "vip" then
        local rec = db.get(NS_VIPUNTIL, uid)
        if type(rec) == "table" and rec.until_ts and os.time() > rec.until_ts then
            db.set(NS_ROLES, uid, "player")
            db.set(NS_VIPUNTIL, uid, false)
            return "player"
        end
    end
    return role
end

local function has_level(player, min_role)
    if not player then return false end
    return role_level(get_role(player.uid)) >= role_level(min_role)
end

-- ------------------------------ Скины (§4.1) ---------------------------------
-- Каталог синхронизирован с src/LeonidaNet.Core/Skins/SkinCatalog.cs
-- (генератор: tools/gen_skin_catalog.py). Каталог = assets/skins.json (350 записей):
-- ID 1 — эксклюзив (creator); 2–10 — SWAT (admin); 11–25 — гос. служащие (moder);
-- 26–80 — банды/VIP-пак (vip); 81–350 — гражданские (player).
local SKIN_GROUPS = {}
SKIN_GROUPS[1] = "exclusive"
for id = 2, 10 do SKIN_GROUPS[id] = "swat" end
for id = 11, 25 do SKIN_GROUPS[id] = "gov" end
for id = 26, 80 do SKIN_GROUPS[id] = "vip" end
for id = 81, 350 do SKIN_GROUPS[id] = "civilian" end
local ALL_GROUPS = { "civilian", "vip", "gov", "swat", "exclusive" }
-- Матрица §4.1 (кумулятивная, как roleRank >= minRole в C# SkinCatalog):
-- player → гражданские; vip → +VIP-пак; moder → +гос. служащие; admin → +SWAT;
-- creator → эксклюзив + доступ ко всем группам.
local SKIN_ALLOWED = {
    player  = { civilian = true },
    vip     = { civilian = true, vip = true },
    moder   = { civilian = true, vip = true, gov = true },
    admin   = { civilian = true, vip = true, gov = true, swat = true },
    creator = { civilian = true, vip = true, gov = true, swat = true, exclusive = true },
}

local function validate_skin(role, skin_id)
    local group = SKIN_GROUPS[skin_id]
    if not group then return false, nil, "unknown" end
    local allowed = SKIN_ALLOWED[role] or SKIN_ALLOWED.player
    if not allowed[group] then return false, group, "forbidden" end
    return true, group, "ok"
end

-- ------------------------------ Никнеймы (AGENTS.md) -------------------------
-- Только латиница; зарезервированные admin/creator-имена заблокированы
-- для обычных игроков.
local RESERVED_PREFIXES = { "admin", "creator", "moder" }

local function validate_nickname(name)
    if type(name) ~= "string" then return false end
    if #name < 3 or #name > 24 then return false end
    return name:match("^[A-Za-z0-9_]+$") ~= nil
end

local function is_reserved_name(name, role)
    local low = string.lower(tostring(name or ""))
    for _, pre in ipairs(RESERVED_PREFIXES) do
        if low:sub(1, #pre) == pre and role_level(role) < role_level("admin") then
            return true
        end
    end
    return false
end

-- ------------------------------ Привязка ник↔HWID ----------------------------
-- Смена ника привязанного HWID ограничена кулдауном по роли:
-- player — 7 дней; vip/moder/admin — 24 часа; creator — без ограничений.
local NICKBIND_CD = { creator = 0, vip = 86400, moder = 86400, admin = 86400,
                      player = 7 * 86400 }

local function nickbind_cooldown_secs(role)
    local cd = NICKBIND_CD[role]
    if cd == nil then return NICKBIND_CD.player end
    return cd -- 0 (creator) истинно в Lua, поэтому явная проверка выше
end

local function can_rebind_name(uid, new_name)
    local rec = db.get(NS_NICKBIND, uid)
    if type(rec) ~= "table" or rec.name == new_name then
        return true -- нет привязки или имя не меняется
    end
    return (os.time() - (rec.ts or 0)) >= nickbind_cooldown_secs(get_role(uid))
end

local function bind_name(uid, name)
    db.set(NS_NICKBIND, uid, { name = name, ts = os.time() })
end

-- ------------------------------ HWID и античит (§4.0) ------------------------
-- Примечание: в Lua-паттернах НЕТ квантора {n} (это PCRE), поэтому длина
-- проверяется отдельно от набора символов.
-- HWID из лаунчера — MachineGuid вида c3e06ca1-1f02-4db6-ae92-eda6f58cb2c4
-- (36 символов с дефисами); каноническая форма для KV-ключей: 32 нижних
-- hex-символа без дефисов. Нормализация применяется везде до записи/чтения.
local function normalize_hwid(hwid)
    if type(hwid) ~= "string" then return hwid end
    return (hwid:gsub("%-", "")):lower()
end

local function validate_hwid(hwid)
    if type(hwid) ~= "string" then return false end
    local h = normalize_hwid(hwid)
    return #h == 32 and h:match("^[0-9a-f]+$") ~= nil
end

-- Нулевой HWID (32 нуля; короткий вид бейджа «00000000») — строгая резервация
-- роли creator (ADMIN_BUILD-переключатель лаунчера «HWID: 00000000»). Сам uid
-- создателя прописывается в leonida_roles при деплое на VPS; вход с нулевым
-- HWID без прав создателя отклоняется киком (§4.0).
local ZERO_HWID = string.rep("0", 32)

-- Сверка HWID/токена с базой server_kv при /auth (вызывается аддоном после
-- handshake лаунчера с VPS API). Возвращает ok, код_ошибки.
local function verify_auth(player, hwid, token)
    if not validate_hwid(hwid) then
        return false, "bad_hwid"
    end
    hwid = normalize_hwid(hwid) -- канонический ключ KV (GUID -> 32 hex)
    -- Нулевой HWID зарезервирован за creator: без прав создателя — отказ (кик).
    if hwid == ZERO_HWID and role_level(get_role(player.uid)) < role_level("creator") then
        return false, "zero_hwid"
    end
    if db.get(NS_HWID_BAN, hwid) then
        return false, "banned"
    end
    local owner = db.get(NS_HWID_REG, hwid)
    if owner and owner ~= player.uid then
        return false, "duplicate"
    end
    -- Подпись токена проверяет VPS API лаунчера; сервер дополнительно сверяет
    -- токен из api_tokens, когда интеграция включена флагом token_verify_enabled.
    if db.get(NS_CFG, "token_verify_enabled") then
        local expected = db.get(NS_API_TOKEN, player.uid)
        if not expected or expected ~= token then
            return false, "bad_token"
        end
    end
    db.set(NS_HWID_REG, hwid, player.uid)
    local profile = db.get(NS_PROFILES, player.uid) or {}
    profile.hwid = hwid
    db.set(NS_PROFILES, player.uid, profile)
    return true, "ok"
end

-- ------------------------------ Координаты (§5.1 guard) ----------------------
local POS_GUARD = 100000.0
-- Дом Джейсона: координаты хабов задаются в KV `hubs`; дефолт — спавн
-- fake-client (0,0,0), переопределяется на прод-сервере.
local DEFAULT_HUB = { x = 0.0, y = 0.0, z = 0.0 }

local function valid_coord(x, y, z)
    if type(x) ~= "number" or type(y) ~= "number" or type(z) ~= "number" then
        return false
    end
    if x ~= x or y ~= y or z ~= z then -- NaN
        return false
    end
    return x >= -POS_GUARD and x <= POS_GUARD
       and y >= -POS_GUARD and y <= POS_GUARD
       and z >= -POS_GUARD and z <= POS_GUARD
end

local function get_hub()
    local h = db.get(NS_HUBS, "jason_house")
    if type(h) == "table" and valid_coord(h.x, h.y, h.z) then
        return h.x, h.y, h.z
    end
    return DEFAULT_HUB.x, DEFAULT_HUB.y, DEFAULT_HUB.z
end
-- ------------------------------ Состояние онлайна ---------------------------
local online = {} -- peer_id -> {uid, name, role, x, y, z, heading, hwid}
local tick_accum = 0
local POS_AUTOSAVE_MS = 60000
-- Экспорт онлайна в KV leonida_online для VPS API (relay_monitor HTTP /status).
local online_accum = 0
local ONLINE_EXPORT_MS = 5000

local function service_broadcast(text)
    local all = players.all()
    for i = 1, #all do
        players.chat(all[i].id, text)
    end
end

local function staff_broadcast(text, exclude_uid)
    local all = players.all()
    for i = 1, #all do
        local p = all[i]
        if has_level(p, "moder") and p.uid ~= exclude_uid then
            players.chat(p.id, text)
        end
    end
end

-- ------------------------------ Позиция: автосохранение ----------------------
local function save_position(rec)
    if not rec or not rec.uid then return end
    if valid_coord(rec.x, rec.y, rec.z) then
        db.set(NS_POS, rec.uid, {
            x = rec.x, y = rec.y, z = rec.z,
            heading = rec.heading or 0,
            ts = os.time(),
        })
    end
end

-- Точка спавна: последняя сохранённая позиция, иначе дом Джейсона (хаб).
local function load_spawn(uid)
    local saved = db.get(NS_POS, uid)
    if type(saved) == "table" and valid_coord(saved.x, saved.y, saved.z) then
        return saved.x, saved.y, saved.z
    end
    return get_hub()
end

-- ------------------------------ Антифлуд чата --------------------------------
-- Не чаще одного сообщения в CHAT_COOLDOWN_SECS на игрока.
-- os.time() целочисленный; порог 1.5 => два сообщения в пределах ~1 сек
-- отбрасываются.
local CHAT_COOLDOWN_SECS = 1.5
local chat_cd = {} -- player.id -> os.time() последнего сообщения

-- ------------------------------ Хелперы онлайна ------------------------------
local function online_count()
    return #players.all()
end

local function find_by_name(nick)
    local all = players.all()
    for i = 1, #all do
        if string.lower(all[i].name) == string.lower(nick) then
            return all[i]
        end
    end
    return nil
end

local function find_online_by_uid(uid)
    local all = players.all()
    for i = 1, #all do
        if all[i].uid == uid then
            return all[i]
        end
    end
    return nil
end

-- ------------------------------ Погода и новогодний снег (§4.6) --------------
-- Автоцикл погоды каждые WEATHER_STEP_SECS (15 мин):
-- EXTRASUNNY -> CLEAR -> CLOUDS -> OVERCAST -> RAIN -> THUNDER -> CLEARING.
-- Игровые часы: 1 игровой час = 2 реальные минуты (1 игровая минута = 2 сек).
-- Зимний режим (/snow, /weather xmas|snowlight): цикл приостановлен,
-- погода XMAS или SNOWLIGHT; выключение возвращает EXTRASUNNY и цикл.
-- Состояние переживает рестарт: KV leonida_weather "state".
local WEATHER_CYCLE = {
    "EXTRASUNNY", "CLEAR", "CLOUDS", "OVERCAST", "RAIN", "THUNDER", "CLEARING",
}
local WINTER_WEATHER = { XMAS = true, SNOWLIGHT = true }
local WEATHER_STEP_SECS = 15 * 60   -- смена погоды каждые 15 минут
local TIME_MIN_SECS = 2             -- 1 игровая минута = 2 реальных секунды

local weather_state = {
    idx = 1,          -- позиция в WEATHER_CYCLE (1-based)
    hour = 12,        -- игровые часы 0..23
    minute = 0,       -- игровые минуты 0..59
    winter = false,   -- зимний режим (/snow)
    wtype = nil,      -- XMAS | SNOWLIGHT (когда winter == true)
    weather_acc = 0,  -- накопитель мс до смены погоды
    time_acc = 0,     -- накопитель мс до тика игровых минут
}

-- Следующий индекс цикла (1-based, с заворачиванием); невалидный -> 1.
local function next_weather_index(idx)
    idx = math.floor(tonumber(idx) or 1)
    if idx < 1 or idx > #WEATHER_CYCLE then idx = 1 end
    return idx % #WEATHER_CYCLE + 1  -- (idx+1) % #+1 без 1-based хвоста
end

-- Продвигает игровые часы (hour, minute) на delta_secs реальных секунд:
-- 1 игровая минута = TIME_MIN_SECS реальных секунд; перенос через 24 часа.
local function advance_game_time(hour, minute, delta_secs)
    hour = math.floor(tonumber(hour) or 0)
    minute = math.floor(tonumber(minute) or 0)
    delta_secs = tonumber(delta_secs) or 0
    local total = hour * 60 + minute + math.floor(delta_secs // TIME_MIN_SECS)
    total = total % (24 * 60)
    if total < 0 then total = total + 24 * 60 end
    return math.floor(total // 60), total % 60
end

-- Разбор аргумента /weather: имя цикла или зимний тип (регистронезависимо).
local function parse_weather_arg(arg)
    if type(arg) ~= "string" then return nil end
    local up = string.upper(arg)
    for _, name in ipairs(WEATHER_CYCLE) do
        if name == up then return name end
    end
    if WINTER_WEATHER[up] then return up end
    return nil
end

-- Протокольная строка для клиентов: WEATHER <type> <hour> <minute>.
local function format_weather_line(wtype, hour, minute)
    return string.format("WEATHER %s %d %d", tostring(wtype or "CLEAR"),
        math.floor(tonumber(hour) or 0), math.floor(tonumber(minute) or 0))
end

-- Текущая погода: зимний тип (если winter) или позиция цикла.
local function current_weather_name()
    if weather_state.winter and weather_state.wtype then
        return weather_state.wtype
    end
    return WEATHER_CYCLE[weather_state.idx]
end

-- Загрузка сохранённого состояния погоды/часов после рестарта (§4.6).
local function load_weather_state()
    local st = db.get(NS_WEATHER, "state")
    if type(st) ~= "table" then return end
    weather_state.idx = tonumber(st.idx) or weather_state.idx
    weather_state.hour = math.floor(tonumber(st.hour) or weather_state.hour)
    weather_state.minute = math.floor(tonumber(st.minute) or weather_state.minute)
    weather_state.winter = st.winter == true
    if weather_state.winter and WINTER_WEATHER[string.upper(tostring(st.wtype or ""))] then
        weather_state.wtype = string.upper(tostring(st.wtype))
    else
        weather_state.winter = false
        weather_state.wtype = nil
    end
end

local function persist_weather_state()
    db.set(NS_WEATHER, "state", {
        idx = weather_state.idx, hour = weather_state.hour,
        minute = weather_state.minute, winter = weather_state.winter,
        wtype = weather_state.wtype,
    })
end

-- Применяет погоду к миру (safe: pcall — натив может быть недоступен) и
-- рассылает всем WEATHER <type> <hour> <minute>. apply_time — также часы.
local function apply_weather(apply_time)
    local name = current_weather_name()
    pcall(world.set_weather, string.lower(name))
    if apply_time then
        pcall(world.set_time, weather_state.hour, weather_state.minute)
    end
    players.broadcast(format_weather_line(name, weather_state.hour, weather_state.minute))
    persist_weather_state()
end

-- ------------------------------ VIP и очередь ивентов ------------------------
local VIP_DAY_SECS = 86400
local VIP_MIN_DAYS, VIP_MAX_DAYS = 1, 365

-- Запрос запуска ивента для leonida-events (очередь events:force, хвост 8).
-- Заглушка «чистого кооператива»: очередь пишется для совместимости с VPS API,
-- но ядро больше не начисляет за ивенты достижения/деньги (их нет).
local EVENT_QUEUE_TAIL = 8
local function enqueue_event(id)
    if type(id) ~= "string" or id == "" then
        return false
    end
    local q = db.get(NS_EVENTQ, "force") or {}
    if type(q) ~= "table" then q = {} end
    q[#q + 1] = { id = id, ts = os.time() }
    while #q > EVENT_QUEUE_TAIL do table.remove(q, 1) end
    db.set(NS_EVENTQ, "force", q)
    return true
end

local function queue_vip(uid, days)
    if type(uid) ~= "string" or uid == "" then
        return false
    end
    if type(days) ~= "number" or days < VIP_MIN_DAYS or days > VIP_MAX_DAYS then
        return false
    end
    db.set(NS_ROLES, uid, "vip")
    db.set(NS_VIPUNTIL, uid, { until_ts = os.time() + math.floor(days) * VIP_DAY_SECS })
    local p = find_online_by_uid(uid)
    if p then
        local rec = online[p.id]
        if rec then rec.role = "vip" end
        players.chat(p.id, "⭐ Выдан VIP на " .. tostring(days) .. " дн. — спасибо за поддержку!")
    end
    return true
end

-- ------------------------------ Очередь админ-команд -------------------------
-- VPS API (admin endpoint relay_monitor) кладёт команды в KV leonida_adminq.list;
-- сервер выполняет их тиком: kick/ban/unban/setrole/vip/event/say.
-- Контракт (сверено с relay_monitor.py queue_admin_action):
--   {action=..., uid=<player_uid>, name=<ник>, ts=...}
--   + kick/ban: reason; setrole: role; vip: days; event: id; say: text.
-- Лидер-проблемная пара target/uid: читаем cmd.uid (пишет API), с fallback на
-- cmd.target (старые/ручные записи очереди не теряются).

local function process_admin_queue()
    local q = db.get(NS_ADMINQ, "list")
    if type(q) ~= "table" or #q == 0 then
        return 0
    end
    db.set(NS_ADMINQ, "list", {}) -- consume до выполнения (без дублей)
    local done = 0
    for _, cmd in ipairs(q) do
        local action = tostring(cmd.action or "")
        -- uid из контракта API; target — legacy/ручной формат очереди.
        local uid = tostring(cmd.uid or cmd.target or "")
        if action == "kick" then
            local p = find_online_by_uid(uid)
            if p then
                save_position(online[p.id])
                players.kick(p.id, tostring(cmd.reason or "Admin kick"))
                done = done + 1
            end
        elseif action == "ban" then
            local p = find_online_by_uid(uid)
            if p then
                save_position(online[p.id])
                players.ban(p.id, tostring(cmd.reason or "Admin ban"))
                done = done + 1
            end
        elseif action == "unban" then
            if cmd.hwid then
                db.set(NS_HWID_BAN, tostring(cmd.hwid), false)
                done = done + 1
            end
        elseif action == "setrole" then
            if uid ~= "" and ROLE_LEVELS[cmd.role] then
                db.set(NS_ROLES, uid, cmd.role)
                local p = find_online_by_uid(uid)
                if p then
                    local rec = online[p.id]
                    if rec then rec.role = cmd.role end
                end
                done = done + 1
            end
        elseif action == "vip" then
            if queue_vip(uid, tonumber(cmd.days)) then
                done = done + 1
            end
        elseif action == "event" then
            if enqueue_event(tostring(cmd.id or "")) then
                done = done + 1
            end
        elseif action == "say" then
            -- broadcast-сообщение доната/уведомления; санитайз \r\n, обрезка 200.
            local text = tostring(cmd.text or "")
            text = text:gsub("[\r\n]+", " "):sub(1, 200)
            text = text:gsub("^%s+", ""):gsub("%s+$", "")
            if text ~= "" then
                players.broadcast("[DONATE] " .. text)
                done = done + 1
            end
        else
            server.log("[adminq] неизвестное действие: " .. action)
        end
    end
    if done > 0 then
        server.log("[adminq] выполнено команд: " .. tostring(done))
    end
    return done
end

-- ------------------------------ События (§2 LUA_SCRIPTING.md) ----------------
local function handle_player_join(player, _is_new)
    local role = get_role(player.uid)
    -- 1. Никнейм: латиница-only, зарезервированные имена — под блокировкой (AGENTS).
    if not validate_nickname(player.name) then
        players.kick(player.id, "Nickname: 3-24 символа, только латиница/цифры/_")
        return
    end
    if is_reserved_name(player.name, role) then
        players.kick(player.id, "Зарезервированный никнейм")
        return
    end
    -- 1b. Привязка ник↔HWID: смена ника по кулдауну роли.
    if not can_rebind_name(player.uid, player.name) then
        players.kick(player.id, "Смена ника по HWID: подождите окончания кулдауна")
        server.log("[nickbind] отказ " .. player.name .. ": кулдаун привязки")
        return
    end
    -- 2. Бан по ранее привязанному HWID (античит §4.0).
    local profile = db.get(NS_PROFILES, player.uid) or {}
    local saved_hwid = normalize_hwid(profile.hwid)
    if saved_hwid and db.get(NS_HWID_BAN, saved_hwid) then
        players.kick(player.id, "Аккаунт заблокирован по HWID")
        server.log("[hwid-ban] отклонён вход: " .. player.name .. " hwid=" .. tostring(saved_hwid))
        return
    end
    -- 2a. Нулевой HWID зарезервирован за creator: не-создатель с нулевым HWID
    --     в профиле отклоняется киком (ADMIN_BUILD-переключатель «HWID: 00000000»).
    if saved_hwid == ZERO_HWID and role_level(role) < role_level("creator") then
        players.kick(player.id, "Нулевой HWID 00000000 зарезервирован за создателем")
        server.log("[zero-hwid] отклонён вход: " .. player.name)
        return
    end
    -- 2b. Авто-применение skin_id от лаунчера (KV leonida_hwprofile по HWID):
    -- выбор персонажа в лаунчере применяется, если валиден для роли.
    if saved_hwid then
        local hp = db.get(NS_HWPFILE, saved_hwid)
        if type(hp) == "table" then
            if type(hp.skin_id) == "number" and validate_skin(role, hp.skin_id) then
                profile.skin_id = hp.skin_id
                db.set(NS_PROFILES, player.uid, profile)
            end
        end
    end
    -- 3. Кэш онлайна.
    online[player.id] = {
        uid = player.uid, name = player.name, role = role,
        x = player.x, y = player.y, z = player.z, heading = 0,
        hwid = saved_hwid, joined_at = os.time(),
    }
    bind_name(player.uid, player.name)
    -- 4. Телепорт: последняя позиция, иначе дом Джейсона.
    local x, y, z = load_spawn(player.uid)
    players.teleport(player.id, x, y, z)
    -- 5. Welcome-toast + роль.
    players.notify(player.id, "Добро пожаловать в LeonidaNet!",
        "Роль: " .. role .. ". Команды: /help")
    if not saved_hwid then
        players.notify(player.id, "Требуется HWID",
            "Авто-регистрация HWID запустится автоматически (лаунчер).")
    end
    service_broadcast(player.name .. " зашёл на сервер. [" .. role .. "]")
    server.log("Join: " .. player.name .. " (" .. tostring(player.uid) .. ") role=" .. role)
end

local function handle_player_leave(player, _reason)
    local rec = online[player.id]
    save_position(rec or { uid = player.uid, x = player.x, y = player.y, z = player.z })
    online[player.id] = nil
    chat_cd[player.id] = nil -- антифлуд-состояние чистим при выходе
    service_broadcast(player.name .. " вышел с сервера.")
    server.log("Leave: " .. player.name .. " (" .. tostring(player.uid) .. ")")
end

local function handle_player_move(player, x, y, z, heading)
    -- Античит: NaN/гигантские координаты отбрасываем (§5.1 guard fake-client).
    if not valid_coord(x, y, z) then
        local hx, hy, hz = get_hub()
        players.teleport(player.id, hx, hy, hz)
        players.chat(player.id, "Некорректные координаты — возврат в хаб.")
        server.log("[anticheat] " .. tostring(player.name) ..
            " невалидные координаты: " .. tostring(x) .. "," .. tostring(y) .. "," .. tostring(z))
        return
    end
    local rec = online[player.id]
    if rec then
        rec.x, rec.y, rec.z = x, y, z
        rec.heading = heading or rec.heading
    end
end

local function handle_chat_message(player, text)
    -- Служебные команды не показываем в общем чате (античит-секретность /auth).
    if type(text) == "string" and text:sub(1, 6) == "/auth " then
        return false
    end
    -- Антифлуд чата: не чаще 1 сообщения в CHAT_COOLDOWN_SECS.
    local now = os.time()
    local last = chat_cd[player.id]
    if type(last) == "number" and (now - last) < CHAT_COOLDOWN_SECS then
        return false -- флуд: тихо отбрасываем без уведомления (иначе сам флудим)
    end
    chat_cd[player.id] = now
    return true
end

local function handle_tick(dt_ms)
    local dt = tonumber(dt_ms) or 0
    local all = players.all()
    -- Очередь админ-команд (VPS API) — выполняем каждый тик.
    process_admin_queue()
    -- Экспорт онлайна для VPS API (HTTP /status + /admin/players): раз в 5 с.
    online_accum = online_accum + dt
    if online_accum >= ONLINE_EXPORT_MS then
        online_accum = 0
        local list = {}
        for i = 1, #all do
            local rec = online[all[i].id]
            list[#list + 1] = {
                uid = all[i].uid, name = all[i].name,
                role = (rec and rec.role) or get_role(all[i].uid),
            }
        end
        db.set(NS_ONLINE, "status", { count = #all, players = list, ts = os.time() })
    end
    -- Погода и игровые часы (§4.6): игровые минуты каждые TIME_MIN_SECS сек
    -- (1 игровой час = 2 реальные минуты), смена погоды каждые 15 мин.
    -- Часы идут тихо (world.set_time); протокольная строка WEATHER <type> <h> <m>
    -- рассылается всем при каждой смене погоды и при командах /snow /weather /time.
    -- В зимнем режиме (/snow) цикл Frozen — идёт только часы.
    weather_state.time_acc = weather_state.time_acc + dt
    if weather_state.time_acc >= TIME_MIN_SECS * 1000 then
        local mins = math.floor(weather_state.time_acc // (TIME_MIN_SECS * 1000))
        weather_state.time_acc = weather_state.time_acc - mins * TIME_MIN_SECS * 1000
        weather_state.hour, weather_state.minute =
            advance_game_time(weather_state.hour, weather_state.minute, mins * TIME_MIN_SECS)
        pcall(world.set_time, weather_state.hour, weather_state.minute)
    end
    if not weather_state.winter then
        weather_state.weather_acc = weather_state.weather_acc + dt
        if weather_state.weather_acc >= WEATHER_STEP_SECS * 1000 then
            weather_state.weather_acc = 0
            weather_state.idx = next_weather_index(weather_state.idx)
            apply_weather(true)
        end
    end
    -- Автосохранение позиций раз в 60 с.
    tick_accum = tick_accum + dt
    if tick_accum < POS_AUTOSAVE_MS then
        return
    end
    tick_accum = 0
    for i = 1, #all do
        save_position(online[all[i].id])
    end
end
-- ------------------------------ Команды --------------------------------------
local commands_table = {}
local COMMAND_USAGES = {}

local function reg(name, usage)
    COMMAND_USAGES[name] = usage
end

-- /help — список команд по роли
reg("help", "Список доступных команд: /help")
commands_table.help = function(player, _args)
    local role = get_role(player.uid)
    local lines = { "LeonidaNet " .. VERSION .. " — команды роли " .. role .. ":" }
    local base = { "/help", "/skin <id>", "/nick <ник>", "/report <ник> <причина>", "/testall" }
    for _, c in ipairs(base) do lines[#lines + 1] = "  " .. c end
    if role_level(role) >= role_level("moder") then
        lines[#lines + 1] = "  /kick <id> [причина] (moder)"
    end
    if role_level(role) >= role_level("admin") then
        lines[#lines + 1] = "  /ban <uid> [hwid] [причина], /weather <тип>, /time <0-23> (admin)"
    end
    if role_level(role) >= role_level("creator") then
        lines[#lines + 1] = "  /setrole <uid> <роль> (creator)"
    end
    lines[#lines + 1] = "  /snow, /forecast (погода)"
    players.chat(player.id, table.concat(lines, "\n"))
end

-- /auth — HWID-регистрация (скрытая; отправляется аддоном после handshake)
reg("auth", "(системная) /auth <hwid> <token>")
commands_table.auth = function(player, args)
    local hwid, token = args[1], args[2] or ""
    local ok, err = verify_auth(player, hwid, token)
    if ok then
        local rec = online[player.id]
        if rec then rec.hwid = normalize_hwid(hwid) end
        players.notify(player.id, "HWID привязан", "Ваш ПК зарегистрирован на сервере.")
        server.log("[auth] OK: " .. tostring(player.name) .. " hwid=" .. tostring(hwid):sub(1, 8) .. "...")
        return
    end
    local msgs = {
        bad_hwid  = "Ошибка формата HWID (нужно 32 hex-символа).",
        banned    = "Вы забанены по HWID.",
        duplicate = "HWID уже привязан к другому аккаунту.",
        bad_token = "Неверный токен. Перезапустите лаунчер.",
        zero_hwid = "Нулевой HWID 00000000 зарезервирован за создателем.",
    }
    players.chat(player.id, msgs[err] or "Ошибка авторизации.")
    if err == "banned" or err == "duplicate" or err == "zero_hwid" then
        players.kick(player.id, "HWID-античит: " .. err)
        server.log("[auth] отказ " .. tostring(player.name) .. ": " .. err)
    end
end

-- /skin <id> — смена скина с валидацией группы (§4.1; синк через PED_APPEARANCE)
reg("skin", "Сменить скин: /skin <id> (1, 2-10, 11-25, 26-80, 81-350)")
commands_table.skin = function(player, args)
    local id = math.floor(tonumber(args[1]) or -1)
    local role = get_role(player.uid)
    local ok, group, err = validate_skin(role, id)
    if not ok then
        if err == "unknown" then
            players.chat(player.id, "Неизвестный скин. Доступно: 1, 2-10, 11-25, 26-80, 81-350")
        else
            players.chat(player.id, "Скин #" .. id .. " недоступен для роли " .. role .. ".")
        end
        return
    end
    local profile = db.get(NS_PROFILES, player.uid) or {}
    profile.skin_id = id
    profile.skin_group = group
    db.set(NS_PROFILES, player.uid, profile)
    players.broadcast("[skin] " .. player.name .. " → модель #" .. id .. " (" .. group .. ")")
    players.notify(player.id, "Скин применён", "Модель #" .. id .. " синхронизирована со всеми игроками.")
end

-- /nick <новый_ник> — смена ника (латиница-only, кулдаун привязки по роли)
reg("nick", "Сменить ник: /nick <новый_ник> (латиница 3-24)")
commands_table.nick = function(player, args)
    local new_name = args[1]
    if not new_name then
        players.chat(player.id, "Usage: /nick <новый_ник> (латиница 3-24 символа)")
        return
    end
    if not validate_nickname(new_name) then
        players.chat(player.id, "Ник: 3-24 символа, только латиница/цифры/_")
        return
    end
    local role = get_role(player.uid)
    if is_reserved_name(new_name, role) then
        players.chat(player.id, "Зарезервированный никнейм.")
        return
    end
    if player.name == new_name then
        players.chat(player.id, "У вас уже этот ник.")
        return
    end
    if not can_rebind_name(player.uid, new_name) then
        players.chat(player.id, "Смена ника по HWID: подождите окончания кулдауна.")
        server.log("[nick] отказ " .. player.name .. ": кулдаун привязки")
        return
    end
    local old_name = player.name
    player.name = new_name
    local rec = online[player.id]
    if rec then rec.name = new_name end
    local profile = db.get(NS_PROFILES, player.uid) or {}
    profile.nickname = new_name
    db.set(NS_PROFILES, player.uid, profile)
    bind_name(player.uid, new_name)
    players.broadcast("[nick] " .. old_name .. " → " .. new_name)
    players.notify(player.id, "Ник изменён", "Теперь вас зовут " .. new_name .. ".")
    server.log("[nick] " .. old_name .. " → " .. new_name .. " (" .. tostring(player.uid) .. ")")
end

-- /report <ник> <причина> — жалоба на игрока
reg("report", "Жалоба на игрока: /report <ник> <причина>")
commands_table.report = function(player, args)
    local nick = args[1]
    local reason_parts = {}
    for i = 2, #args do reason_parts[#reason_parts + 1] = args[i] end
    if not nick or #reason_parts == 0 then
        players.chat(player.id, "Usage: /report <ник> <причина>")
        return
    end
    local reason = table.concat(reason_parts, " ")
    local found = find_by_name(nick)
    local reports = db.get(NS_REPORTS, "list") or {}
    reports[#reports + 1] = {
        from = player.name, from_uid = player.uid,
        target = nick, target_id = found and found.id,
        reason = reason, ts = os.time(),
    }
    while #reports > 50 do table.remove(reports, 1) end
    db.set(NS_REPORTS, "list", reports)
    staff_broadcast("[REPORT] " .. player.name .. " → " .. nick .. ": " .. reason, player.uid)
    if found then
        players.chat(player.id, "Жалоба передана модерации.")
    else
        players.chat(player.id, "Жалоба сохранена (" .. nick .. " оффлайн) — модерация разберёт.")
    end
end

-- /kick <id> [причина] (moder+)
reg("kick", "Кик: /kick <id> [причина] (moder+)")
commands_table.kick = function(player, args)
    if not has_level(player, "moder") then
        players.chat(player.id, "Недостаточно прав (нужна роль moder).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Usage: /kick <id> [причина]")
        return
    end
    local reason_parts = {}
    for i = 2, #args do reason_parts[#reason_parts + 1] = args[i] end
    local reason = table.concat(reason_parts, " ")
    if reason == "" then reason = "Кик модерацией" end
    -- Сохраняем позицию перед киком.
    save_position(online[target_id])
    players.kick(target_id, reason)
    server.log("[kick] " .. player.name .. " → " .. target.name .. ": " .. reason)
end

-- /ban <uid> [hwid] [причина] (admin+; бан по HWID — в hwid_bans, §4.0)
reg("ban", "Бан: /ban <uid> [hwid] [причина] (admin+)")
commands_table.ban = function(player, args)
    if not has_level(player, "admin") then
        players.chat(player.id, "Недостаточно прав (нужна роль admin).")
        return
    end
    local uid = args[1]
    local hwid = args[2]
    local reason_parts = {}
    local start_idx = 3
    if hwid and validate_hwid(hwid) then
        start_idx = 3
    else
        hwid = nil
        start_idx = 2
    end
    for i = start_idx, #args do reason_parts[#reason_parts + 1] = args[i] end
    local reason = table.concat(reason_parts, " ")
    if reason == "" then reason = "Ban by " .. player.name end
    if not uid then
        players.chat(player.id, "Usage: /ban <uid> [hwid] [причина]")
        return
    end
    if hwid then
        db.set(NS_HWID_BAN, hwid, { reason = reason, by = player.name, ts = os.time() })
    end
    local all = players.all()
    for i = 1, #all do
        if all[i].uid == uid then
            save_position(online[all[i].id])
            players.ban(all[i].id, reason)
            break
        end
    end
    server.log("[ban] " .. player.name .. " → uid=" .. uid .. " hwid=" .. tostring(hwid) .. " reason=" .. reason)
    players.chat(player.id, "Бан выдан: uid=" .. uid .. (hwid and (" hwid=" .. hwid) or ""))
end

-- /setrole <uid> <роль> (creator)
reg("setrole", "Выдать роль: /setrole <uid> <player|vip|moder|admin|creator> (creator)")
commands_table.setrole = function(player, args)
    if role_level(get_role(player.uid)) < role_level("creator") then
        players.chat(player.id, "Недостаточно прав (нужна роль creator).")
        return
    end
    local uid, new_role = args[1], string.lower(args[2] or "")
    if not uid or not ROLE_LEVELS[new_role] then
        players.chat(player.id, "Usage: /setrole <uid> <player|vip|moder|admin|creator>")
        return
    end
    db.set(NS_ROLES, uid, new_role)
    local all = players.all()
    for i = 1, #all do
        if all[i].uid == uid then
            local rec = online[all[i].id]
            if rec then rec.role = new_role end
            players.notify(all[i].id, "Роль изменена", "Ваша новая роль: " .. new_role)
            break
        end
    end
    server.log("[setrole] " .. player.name .. " → uid=" .. uid .. " роль=" .. new_role)
    players.chat(player.id, "Роль " .. uid .. " → " .. new_role)
end

-- /weather <тип> (admin+): имя цикла (clear|extrasunny|clouds|overcast|rain|
-- thunder|clearing) или зимний тип (xmas|snowlight). Ставит погоду в состояние,
-- применяет к миру и рассылает всем WEATHER <type> <hour> <minute>.
reg("weather", "Погода: /weather <clear|extrasunny|clouds|overcast|rain|thunder|clearing|xmas|snowlight> (admin+)")
commands_table.weather = function(player, args)
    if not has_level(player, "admin") then
        players.chat(player.id, "Недостаточно прав (нужна роль admin).")
        return
    end
    local w = parse_weather_arg(args[1])
    if not w then
        players.chat(player.id, "Usage: /weather <clear|extrasunny|clouds|overcast|rain|thunder|clearing|xmas|snowlight>")
        return
    end
    if WINTER_WEATHER[w] then
        weather_state.winter = true
        weather_state.wtype = w
        weather_state.weather_acc = 0 -- цикл Frozen, пока не зимний режим
    else
        weather_state.winter = false
        weather_state.wtype = nil
        for i, name in ipairs(WEATHER_CYCLE) do
            if name == w then weather_state.idx = i break end
        end
        weather_state.weather_acc = 0 -- отсчёт 15 минут заново от выбранной
    end
    apply_weather(true)
    players.chat(player.id, string.format("Погода → %s (%02d:%02d)",
        current_weather_name(), weather_state.hour, weather_state.minute))
end

-- /snow — новогодний снег (admin+): XMAS ↔ EXTRASUNNY. Включает зимний режим
-- со снегопадом XMAS; повторный вызов выключает и возвращает цикл погоды.
reg("snow", "Новогодний снег: /snow (admin+; XMAS ↔ EXTRASUNNY)")
commands_table.snow = function(player, _args)
    if not has_level(player, "admin") then
        players.chat(player.id, "Недостаточно прав (нужна роль admin).")
        return
    end
    if weather_state.winter and weather_state.wtype == "XMAS" then
        weather_state.winter = false
        weather_state.wtype = nil
        weather_state.idx = 1
        weather_state.weather_acc = 0
        apply_weather(true)
        players.chat(player.id, "[snow] Снег выключен — возвращён цикл погоды (EXTRASUNNY).")
    else
        weather_state.winter = true
        weather_state.wtype = "XMAS"
        apply_weather(true)
        players.chat(player.id, "[snow] Новогодний снег включён ❄ (XMAS).")
    end
end

-- /forecast — текущий прогноз: погода, время и следующий этап цикла.
reg("forecast", "Прогноз погоды: /forecast")
commands_table.forecast = function(player, _args)
    local cur = current_weather_name()
    if weather_state.winter then
        players.chat(player.id, string.format(
            "[forecast] Сейчас: %s ❄, игровое время %02d:%02d (зимний режим, цикл Frozen).",
            cur, weather_state.hour, weather_state.minute))
        return
    end
    local nxt = WEATHER_CYCLE[next_weather_index(weather_state.idx)]
    players.chat(player.id, string.format(
        "[forecast] Сейчас: %s, игровое время %02d:%02d; далее через ≤15 мин: %s.",
        cur, weather_state.hour, weather_state.minute, nxt))
end

-- /time <0-23> (admin+): выставляет игровые часы (минуты сбрасываются в 0).
reg("time", "Время сервера: /time <0-23> (admin+)")
commands_table.time = function(player, args)
    if not has_level(player, "admin") then
        players.chat(player.id, "Недостаточно прав (нужна роль admin).")
        return
    end
    local h = tonumber(args[1])
    if not h or h ~= math.floor(h) or h < 0 or h > 23 then
        players.chat(player.id, "Usage: /time <0-23>")
        return
    end
    weather_state.hour = math.floor(h)
    weather_state.minute = 0
    weather_state.time_acc = 0
    apply_weather(true)
    players.chat(player.id, string.format("[time] Игровое время → %02d:00", weather_state.hour))
end

-- /testall — самопроверка ядра
reg("testall", "Самопроверка ядра: /testall")
commands_table.testall = function(player, _args)
    local checks = {
        { "role_levels", role_level("player") == 0 and role_level("creator") == 4 },
        { "role_list_5", #ROLES == 5 },
        { "skin_player_civilian", select(1, validate_skin("player", 81)) == true },
        { "skin_player_no_vip", select(1, validate_skin("player", 30)) == false },
        { "skin_creator_exclusive", select(1, validate_skin("creator", 1)) == true },
        { "nick_latin_ok", validate_nickname("Jason_Stirling") == true },
        { "nick_cyrillic_bad", validate_nickname("Иван_П") == false },
        { "nick_short_bad", validate_nickname("ab") == false },
        { "reserved_admin", is_reserved_name("Admin1", "player") == true },
        { "reserved_admin_ok_for_admin", is_reserved_name("Admin1", "admin") == false },
        { "hwid_32hex_ok", validate_hwid("a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6") == true },
        { "hwid_short_bad", validate_hwid("abcd") == false },
        { "hwid_guid_ok", validate_hwid("c3e06ca1-1f02-4db6-ae92-eda6f58cb2c4") == true },
        { "hwid_guid_norm", normalize_hwid("A1B2-C3D4-E5F6-A7B8-C9D0-E1F2-A3B4-C5D6") == "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6" },
        { "zero_hwid_32", #ZERO_HWID == 32 },
        { "coord_guard_ok", valid_coord(1, 2, 3) == true },
        { "coord_guard_huge_bad", valid_coord(1e9, 0, 0) == false },
        { "nickbind_creator_free", nickbind_cooldown_secs("creator") == 0 },
        { "nickbind_player_7d", nickbind_cooldown_secs("player") == 7 * 86400 },
        { "nickbind_vip_24h", nickbind_cooldown_secs("vip") == 86400 },
        { "chat_cooldown_15", CHAT_COOLDOWN_SECS == 1.5 },
        { "vip_day_secs", VIP_DAY_SECS == 86400 },
        { "vip_min_days_1", VIP_MIN_DAYS == 1 },
        { "vip_max_days_365", VIP_MAX_DAYS == 365 },
        { "event_queue_fn", type(enqueue_event) == "function" },
        { "eventq_ns", NS_EVENTQ == "events" },
        { "adminq_fn", type(process_admin_queue) == "function" },
        { "weather_cycle_7", #WEATHER_CYCLE == 7 },
        { "weather_step_900", WEATHER_STEP_SECS == 15 * 60 },
        { "time_min_secs_2", TIME_MIN_SECS == 2 },
        { "weather_xmas", WINTER_WEATHER["XMAS"] == true },
        { "weather_snowlight", WINTER_WEATHER["SNOWLIGHT"] == true },
        { "weather_next_wrap", next_weather_index(#WEATHER_CYCLE) == 1 },
        { "weather_next_bogus", next_weather_index("abc") == 2 },
        { "weather_time_adv", advance_game_time(23, 59, TIME_MIN_SECS) == 0 and select(2, advance_game_time(23, 59, TIME_MIN_SECS)) == 0 },
        { "weather_parse_xmas", parse_weather_arg("xMas") == "XMAS" },
        { "weather_parse_bad", parse_weather_arg("tornado") == nil },
        { "weather_fmt_line", format_weather_line("XMAS", 7, 5) == "WEATHER XMAS 7 5" },
        { "weather_time_day_wrap", advance_game_time(0, 0, 24 * 3600 + 120) == 1 and select(2, advance_game_time(0, 0, 24 * 3600 + 120)) == 0 },
    }
    local pass, fails = 0, {}
    for _, c in ipairs(checks) do
        if c[2] then pass = pass + 1 else fails[#fails + 1] = c[1] end
    end
    local lines = { string.format("[testall] %d/%d проверок пройдено", pass, #checks) }
    if #fails > 0 then
        lines[#lines + 1] = "Провал: " .. table.concat(fails, ", ")
    end
    players.chat(player.id, table.concat(lines, "\n"))
end

-- ------------------------------ Экспорт для юнит-тестов ----------------------
-- В боевом runtime menyoo-server глобальная переменная отсутствует; в тестах
-- (tests/test_leonida_core.py, lupa Lua 5.4) выставляется __LEONIDA_TEST_MODE.
local Core = {
    version = VERSION,
    -- константы
    roles = ROLE_LEVELS,
    role_list = ROLES,
    skin_groups = SKIN_GROUPS,
    all_groups = ALL_GROUPS,
    pos_guard = POS_GUARD,
    default_hub = DEFAULT_HUB,
    namespaces = {
        pos = NS_POS, roles = NS_ROLES, profiles = NS_PROFILES, cfg = NS_CFG,
        hwid_reg = NS_HWID_REG, hwid_ban = NS_HWID_BAN, api_token = NS_API_TOKEN,
        hubs = NS_HUBS, reports = NS_REPORTS, nickbind = NS_NICKBIND,
        adminq = NS_ADMINQ, online = NS_ONLINE, hwprofile = NS_HWPFILE,
        vip_until = NS_VIPUNTIL, eventq = NS_EVENTQ, weather = NS_WEATHER,
    },
    -- антифлуд чата
    chat_cooldown_secs = CHAT_COOLDOWN_SECS,
    chat_cd = chat_cd,
    -- ник↔HWID / VIP / ивенты-заглушка
    nickbind_cooldown_secs = nickbind_cooldown_secs,
    can_rebind_name = can_rebind_name,
    bind_name = bind_name,
    vip_day_secs = VIP_DAY_SECS,
    vip_min_days = VIP_MIN_DAYS,
    vip_max_days = VIP_MAX_DAYS,
    event_tail = EVENT_QUEUE_TAIL,
    enqueue_event = enqueue_event,
    process_admin_queue = process_admin_queue,
    online_count = online_count,
    -- погода и новогодний снег (§4.6)
    weather_cycle = WEATHER_CYCLE,
    winter_weathers = WINTER_WEATHER,
    weather_step_secs = WEATHER_STEP_SECS,
    time_min_secs = TIME_MIN_SECS,
    weather_state = weather_state,
    weather_ns = NS_WEATHER,
    next_weather_index = next_weather_index,
    advance_game_time = advance_game_time,
    parse_weather_arg = parse_weather_arg,
    format_weather_line = format_weather_line,
    current_weather_name = current_weather_name,
    load_weather_state = load_weather_state,
    apply_weather = apply_weather,
    -- чистая логика
    role_level = role_level,
    get_role = get_role,
    has_level = has_level,
    validate_skin = validate_skin,
    validate_nickname = validate_nickname,
    is_reserved_name = is_reserved_name,
    validate_hwid = validate_hwid,
    normalize_hwid = normalize_hwid,
    zero_hwid = ZERO_HWID,
    verify_auth = verify_auth,
    valid_coord = valid_coord,
    get_hub = get_hub,
    save_position = save_position,
    load_spawn = load_spawn,
    find_by_name = find_by_name,
    -- обработчики событий
    on_player_join = handle_player_join,
    on_player_leave = handle_player_leave,
    on_player_move = handle_player_move,
    on_chat_message = handle_chat_message,
    on_tick = handle_tick,
    -- команды (прямой вызов fn(player, args) в тестах)
    commands = commands_table,
    command_usages = COMMAND_USAGES,
    online_cache = online,
}

if __LEONIDA_TEST_MODE then
    return Core
end

-- ------------------------------ Боевая проводка ------------------------------
for name, fn in pairs(commands_table) do
    commands.register(name, COMMAND_USAGES[name] or ("/" .. name), fn)
end

on("playerJoin", handle_player_join)
on("playerLeave", handle_player_leave)
on("playerMove", handle_player_move)
on("chatMessage", handle_chat_message)
on("tick", handle_tick)

local cmd_count = 0
for _ in pairs(commands_table) do cmd_count = cmd_count + 1 end
load_weather_state()
apply_weather(true)
server.log("[leonida-core] Загружен v" .. VERSION .. " (команд: " .. cmd_count .. ")")
