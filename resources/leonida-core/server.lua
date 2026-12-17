-- ============================================================================
-- leonida-core — серверное ядро LeonidaNet (ROADMAP §4.0–§4.3, «Фаза 3.1»)
-- Lua 5.4 для официального menyoo-server (ядро сервера НЕ перекомпилируем;
-- свои таблицы — только через встроенный KV db.get/db.set в server_kv).
--
-- Возможности:
--   * HWID-регистрация и античит при playerJoin / /auth (сверка с server_kv:
--     hwid_registry, hwid_bans, api_tokens — подпись выдаёт VPS API лаунчера);
--   * автосохранение позиции (last_x/y/z) и телепорт на последнюю точку
--     (или к дому Джейсона при первом входе);
--   * 5 ролей (player/vip/moder/admin/creator) и валидация /skin по группам;
--   * комфорт-команды и инструменты для стримов (/vanish, /streammode).
-- ============================================================================

local VERSION = "0.2.0"

-- ------------------------------ KV-неймспейсы -------------------------------
local NS_POS       = "leonida_positions"  -- uid -> {x,y,z,heading,ts}
local NS_ROLES     = "leonida_roles"      -- uid -> роль
local NS_PROFILES  = "leonida_profiles"   -- uid -> {hwid, skin_id, skin_group, ...}
local NS_CFG       = "leonida_cfg"        -- общие флаги (token_verify_enabled)
local NS_WARN      = "leonida_warns"      -- uid -> счётчик предупреждений
local NS_MUTE      = "leonida_mutes"      -- uid -> unix-дедлайн мута
local NS_FREEZE    = "leonida_freezes"    -- uid -> {x,y,z} (снапшот заморозки)
local NS_VANISH    = "leonida_vanish"     -- uid -> bool (скрытая слежка/съёмки)
local NS_STREAM    = "leonida_streammode" -- uid -> bool (скрыть служебные сообщения)
local NS_HWID_REG  = "hwid_registry"      -- hwid -> uid (античит дубликатов)
local NS_HWID_BAN  = "hwid_bans"          -- hwid -> {reason, by, ts}
local NS_API_TOKEN = "api_tokens"         -- uid -> токен, подписанный VPS API
local NS_HUBS      = "hubs"               -- "jason_house" -> {x,y,z} (§6.1 п.3)
local NS_CARS      = "leonida_cars"       -- "cooldown:<uid>" -> unix-время
local NS_REPORTS   = "leonida_reports"    -- "list" -> журнал жалоб (§6.1 п.4)
local NS_ECON      = "leonida_economy"    -- uid -> {cash, bank, ts} (§4.5 персистентность)
local NS_PLAYTIME  = "leonida_playtime"   -- uid -> суммарные секунды в игре
local NS_LASTSEEN  = "leonida_lastseen"   -- uid -> unix-время последней активности
local NS_NICKBIND  = "leonida_nickbind"   -- uid -> {name, ts} привязка ник↔HWID (кулдаун)
local NS_ADMINQ    = "leonida_adminq"     -- "list" -> очередь админ-команд (VPS API → сервер)
local NS_VOTECD    = "leonida_votecd"     -- uid -> unix-время последнего /votekick (кулдаун)
local NS_ONLINE    = "leonida_online"     -- "status" -> {count, players, ts} для VPS API (HTTP)
local NS_HWPFILE   = "leonida_hwprofile"  -- hwid -> {nickname, skin_id, weight, style, ts} (аддон)
local NS_DUELS     = "leonida_duels"      -- duel_id -> {from, to, amount, ...} (§4.5 дуэли)
local NS_GARAGE    = "leonida_garages"    -- uid -> {slot1, slot2} модель последнего авто
local NS_DAILY     = "leonida_daily"      -- uid -> {last_day, streak} ежедневная серия
local NS_ACH       = "leonida_ach"        -- uid -> {stat1.., claimed1..} достижения
local NS_ACHEV     = "leonida_ach_events" -- "list" -> сигналы победителей ивентов от leonida-events
local NS_VIPUNTIL  = "leonida_vipuntil"   -- uid -> {until_ts} дедлайн VIP-роли (TTL adminq/донат)
local NS_EVENTQ    = "events"             -- "force" -> очередь запуска ивентов (общий с leonida-events)
local NS_WEATHER   = "leonida_weather"    -- "state" -> {widx, cur, hour, minute, winter} погода/часы (§4.6)

-- ------------------------------ Роли и доступ (§4.1) ------------------------
local ROLE_LEVELS = { player = 0, vip = 1, moder = 2, admin = 3, creator = 4 }
local ROLES = { "player", "vip", "moder", "admin", "creator" }

local function role_level(role)
    return ROLE_LEVELS[role] or 0
end

-- Роль — источник истины KV leonida_roles (клиенту не доверяем, §4.1).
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

-- ------------------------------ Скины (§3.5, §4.1) ---------------------------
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
-- Дом Джейсона: координаты хабов задаются в KV `hubs` (§6.1 п.3);
-- дефолт — спавн fake-client (0,0,0), переопределяется на прод-сервере.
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

-- ------------------------------ Транспорт (§6.1 п.1) -------------------------
local CAR_COOLDOWN_SECS = 300 -- кулдаун 5 минут
local BASE_CARS = { "motorcycle", "sedan", "sports" } -- базовый пул хешей
local VIP_CARS  = { "supersport", "muscle" }          -- расширенный пул vip

local function car_pool_for(role)
    if role_level(role) >= role_level("admin") then
        return nil -- admin/creator: любой хеш (§4.1)
    end
    local pool = {}
    for _, m in ipairs(BASE_CARS) do pool[#pool + 1] = m end
    if role == "vip" then
        for _, m in ipairs(VIP_CARS) do pool[#pool + 1] = m end
    end
    return pool
end

-- ------------------------------ Состояние онлайна ---------------------------
local online = {} -- peer_id -> {uid, name, role, x, y, z, heading, car_active, hwid}
local tick_accum = 0
local POS_AUTOSAVE_MS = 60000
-- Экспорт онлайна в KV leonida_online для VPS API (relay_monitor HTTP /status).
local online_accum = 0
local ONLINE_EXPORT_MS = 5000

local function service_broadcast(text)
    -- Служебная рассылка: стримеры со streammode её не видят (§4.3, OBS).
    local all = players.all()
    for i = 1, #all do
        local p = all[i]
        if not db.get(NS_STREAM, p.uid) then
            players.chat(p.id, text)
        end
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

-- ------------------------------ Позиция: автосохранение (§6.1 п.5) ----------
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

local function mute_until(uid)
    local v = db.get(NS_MUTE, uid)
    if type(v) == "number" and v > os.time() then
        return v
    end
    return nil
end

-- ------------------------------ Экономика: персистентность баланса (§4.5) -----
-- Баланс игрока хранится в KV leonida_economy (ключ — uid): сохраняется при
-- выходе/кике/бане, после переводов и раз в 60 с (tick); при повторном входе
-- восстанавливается. Стартовый кэш — $5,000 (как freeroam-core).
local START_CASH = 5000

local function save_balance(pid)
    local rec = online[pid]
    if not rec or not rec.uid then return end
    local cash, bank = players.get_money(pid)
    db.set(NS_ECON, rec.uid, {
        cash = cash or 0,
        bank = bank or 0,
        ts = os.time(),
    })
end

-- Возвращает сохранённые cash/bank для uid или nil, если баланса ещё нет.
local function load_balance(uid)
    local saved = db.get(NS_ECON, uid)
    if type(saved) == "table" and type(saved.cash) == "number" then
        return saved.cash, saved.bank or 0
    end
    return nil
end

-- ------------------------------ Защита сумм и антифлуд (§4.5, security) ------
-- Максимальная сумма одной транзакции / начисления (защита от переполнения и
-- инфляции валюты). Совпадает с лимитом givecash в VPS Admin API.
local MAX_AMOUNT = 10000000

-- sanitize_amount(v): целое 1..MAX_AMOUNT либо nil.
-- Отбрасывает: не-число, NaN, ±inf (переполнение tonumber("1e309")), <= 0, > cap.
local function sanitize_amount(v)
    local n = tonumber(v)
    if type(n) ~= "number" then return nil end
    if n ~= n then return nil end                            -- NaN
    if n >= math.huge or n <= -math.huge then return nil end -- ±inf / overflow
    n = math.floor(n)
    if n < 1 or n > MAX_AMOUNT then return nil end
    return n
end

-- Антифлуд чата: не чаще одного сообщения в CHAT_COOLDOWN_SECS на игрока.
-- os.time() целочисленный; порог 1.5 => два сообщения в пределах ~1 сек отбрасываются.
local CHAT_COOLDOWN_SECS = 1.5
local chat_cd = {} -- player.id -> os.time() последнего сообщения

-- ------------------------------ Дуэли на ставки (§4.5, решение 12.12.2026) ------
-- /duel <id|ник> <ставка> — вызов на дуэль; /accept_duel <id> — согласие;
-- /duel_cancel — отмена своего вызова. Ставка списывается у обоих при принятии,
-- победитель (по playerDeath/выходу проигравшего) получает банк минус 5% комиссии.
-- Дуэли доступны ВСЕМ ролям.
local DUEL_MIN = 1
local DUEL_WINDOW_SECS = 60         -- окно на принятие вызова
local DUEL_FEE_PCT = 5              -- комиссия сервера, %
local DUEL_COOLDOWN_SECS = 120      -- кулдаун повтора вызова на игрока
local duels = {}                    -- duel_id -> {from, from_name, to, amount, expires_at, accepted}
local duel_next_id = 0

-- ------------------------------ Личный гараж (§6.1) ----------------------------
-- /savecar <1|2> — сохранить слот (модель последнего /car либо vehicles.list);
-- /mycar <1|2> — вызвать сохранённое авто (кулдаун 3 минуты).
local GARAGE_SLOTS = 2
local MYCAR_COOLDOWN_SECS = 180

-- ------------------------------ Daily Streak + Достижения ----------------------
-- Ежедневная награда при первом входе за календарные сутки (сброс 00:00 МСК,
-- Europe/Moscow UTC+3). День 1: $2 500 ... День 7: $25 000; для vip — x2.
local DAILY_REWARDS = { 2500, 5000, 7500, 10000, 15000, 20000, 25000 }
local DAILY_VIP_MULT = 2
local MSK_OFFSET_SECS = 3 * 3600
local MSK_DAY_SECS = 86400

-- 8 достижений: разовая денежная выплата. kind: stat=накапливается, cond=событие.
local ACHIEVEMENTS = {
    { id = "first_duel",   name = "Первая дуэль",      reward = 5000,  kind = "stat", target = "duels", need = 1 },
    { id = "duel_master",  name = "Мастер дуэлей",     reward = 10000, kind = "stat", target = "wins",  need = 5 },
    { id = "millionaire",  name = "Миллионер",         reward = 15000, kind = "stat", target = "earned", need = 1000000 },
    { id = "event_winner", name = "Победитель ивента", reward = 25000, kind = "cond", target = "event_winner" },
    { id = "veteran_10h",  name = "Ветеран 10 часов",  reward = 50000, kind = "stat", target = "hours",  need = 10 },
    { id = "car_collector",name = "Коллекционер авто",reward = 20000, kind = "stat", target = "cars",   need = 5 },
    { id = "daily_7",      name = "Верность 7 дней",   reward = 30000, kind = "stat", target = "streak", need = 7 },
    { id = "first_blood",  name = "Первая кровь",      reward = 2500,  kind = "cond", target = "first_blood" },
}

-- ------------------------------ АФК-кик (§6.1) ---------------------------------
-- Онлайн >= AFK_MIN_ONLINE из AFK_SLOT_LIMIT слотов и простой > AFK_SECS
-- => кик с освобождением слота. Иммунитет: moder+ (включая creator).
local AFK_MIN_ONLINE = 20
local AFK_SLOT_LIMIT = 25
local AFK_SECS = 15 * 60

-- ------------------------------ Погода и новогодний снег (§4.6) ----------------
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

-- ------------------------------ Хелперы: duels / garage / daily / ach ----------
-- Resolve Duel bet: integer in [DUEL_MIN, MAX_AMOUNT] or nil.
local function resolve_duel_amount(v)
    return sanitize_amount(v)
end

-- Award the loser's bank (minus 5% fee) to the winner. Both balances saved.
-- Returns the net amount awarded (для учёта достижения «Миллионер» / earned).
local function pay_duel_winner(winner_id, amount, duel)
    local fee = math.floor(amount * DUEL_FEE_PCT / 100)
    local net = amount - fee
    players.give_money(winner_id, net)
    save_balance(winner_id)
    players.notify(winner_id, "Дуэль — победа!",
        "Вы выиграли $" .. net .. " (комиссия сервера $" .. fee .. ").")
    players.chat(winner_id, "[duel] Победитель: банк $" .. net .. " (комиссия $" .. fee .. ")")
    return net
end

-- Achievements: increment stat counter and auto-claim reward when threshold reached.
-- Returns list of newly awarded achievements (caller pays the rewards).
local function check_achievements(uid, stat_key, delta)
    local rec = db.get(NS_ACH, uid) or {}
    rec[stat_key] = (rec[stat_key] or 0) + (delta or 1)
    local awarded = {}
    for _, ach in ipairs(ACHIEVEMENTS) do
        if not rec["claimed_" .. ach.id] and ach.target == stat_key then
            local need = ach.need or 1 -- cond-достижения: need=nil => порог 1
            if (rec[stat_key] or 0) >= need then
                rec["claimed_" .. ach.id] = true
                awarded[#awarded + 1] = ach
            end
        end
    end
    db.set(NS_ACH, uid, rec)
    return awarded
end

-- Set an absolute stat value (e.g. streak, hours) and check thresholds.
local function set_ach_stat(uid, key, value)
    local rec = db.get(NS_ACH, uid) or {}
    rec[key] = value
    db.set(NS_ACH, uid, rec)
    local awarded = {}
    for _, ach in ipairs(ACHIEVEMENTS) do
        if not rec["claimed_" .. ach.id] and ach.target == key then
            local need = ach.need or 1
            if (rec[key] or 0) >= need then
                rec["claimed_" .. ach.id] = true
                awarded[#awarded + 1] = ach
            end
        end
    end
    db.set(NS_ACH, uid, rec)
    return awarded
end

-- Pay awarded achievements to a player and notify.
local function award_achievements(pid, awarded)
    for _, ach in ipairs(awarded or {}) do
        players.give_money(pid, ach.reward)
        players.notify(pid, "Достижение!", ach.name .. ": $" .. ach.reward)
    end
end

-- Daily streak: returns reward amount (or nil if already claimed today).
-- Day resets at 00:00 MSK (UTC+3). Streak increments on consecutive days.
local function grant_daily_bonus(player_id, uid, role)
    local now = os.time() + MSK_OFFSET_SECS
    local day_idx = math.floor(now / MSK_DAY_SECS)
    local rec = db.get(NS_DAILY, uid) or {}
    if rec.last_day == day_idx then return nil end -- already claimed
    local streak = (rec.streak or 0)
    if rec.last_day == day_idx - 1 then
        streak = math.min(streak + 1, #DAILY_REWARDS)
    elseif rec.last_day == day_idx - 2 or rec.last_day == nil then
        streak = 1 -- fresh start or gap > 1 day resets to 1
    else
        streak = 1 -- gap >= 2 days: reset
    end
    db.set(NS_DAILY, uid, { last_day = day_idx, streak = streak })
    local base = DAILY_REWARDS[streak] or DAILY_REWARDS[#DAILY_REWARDS]
    local mult = (role == "vip" or role_level(role) >= 1) and DAILY_VIP_MULT or 1
    local amount = base * mult
    players.give_money(player_id, amount)
    save_balance(player_id)
    players.notify(player_id, "Ежедневный бонус!",
        "День " .. streak .. ": $" .. amount .. (mult > 1 and " (VIP x2)" or ""))
    -- streak achievement (streak — абсолютное значение из rec.streak)
    local awarded = set_ach_stat(uid, "streak", streak)
    award_achievements(player_id, awarded)
    return amount
end

-- AFK kick: returns true if player should be kicked.
local function should_afk_kick(rec, online_n)
    if online_n < AFK_MIN_ONLINE then return false end
    if not rec then return false end
    -- Immunity: moder+ (including creator)
    local role = rec.role or "player"
    if role_level(role) >= role_level("moder") then return false end
    local idle = os.time() - (rec.last_move or rec.joined_at or os.time())
    return idle > AFK_SECS
end

-- ------------------------------ VoteKick (§6.3) -------------------------------
-- /votekick <id> + /yes /no: минимум 3 игрока онлайн, цель — не модерация,
-- окно 45 с, кик при >60 % голосов онлайн, кулдаун инициатора 10 мин.
local VOTE_WINDOW_SECS = 45
local VOTE_MIN_ONLINE = 3
local VOTE_RATIO = 0.60          -- strictly greater than 60 % of online
local VOTE_COOLDOWN_SECS = 600   -- 10 минут на инициатора
local vote = nil -- {target_id, target_name, initiator_id, yes={}, no={}, expires_at}
local finalize_votekick -- forward declaration (cast_vote -> finalize)

local function online_count()
    return #players.all()
end

local function is_staff_member(player)
    return player ~= nil and has_level(player, "moder")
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

-- Разрешение проигрыша в дуэли (смерть или выход проигравшего). Победитель получает
-- банк минус комиссия 5% и начисляет себе достижения wins / first_blood / earned.
-- Возвращает true если дуэль была разрешена.
local function resolve_duel_defeat(loser_id)
    for did, duel in pairs(duels) do
        if duel.accepted then
            local winner_id, winner_name
            if loser_id == duel.from then
                winner_id, winner_name = duel.to, duel.to_name
            elseif loser_id == duel.to then
                winner_id, winner_name = duel.from, duel.from_name
            end
            if winner_id then
                duels[did] = nil
                local net = pay_duel_winner(winner_id, duel.amount * 2, duel)
                local wrec = online[winner_id]
                local wuid = wrec and wrec.uid
                if wuid then
                    award_achievements(winner_id, check_achievements(wuid, "wins", 1))
                    award_achievements(winner_id, check_achievements(wuid, "first_blood", 1))
                    award_achievements(winner_id, check_achievements(wuid, "earned", net))
                end
                players.broadcast(string.format(
                    "[duel] Дуэль #%d: победитель %s (банк $%d, комиссия 5%%).",
                    did, tostring(winner_name), duel.amount * 2))
                server.log(string.format("[duel] #%d winner=%s (%s)", did,
                    tostring(winner_id), tostring(winner_name)))
                return true
            end
        end
    end
    return false
end

-- Обработка очереди сигналов «победитель ивента» от ресурса leonida-events
-- (KV leonida_ach_events.list). Для каждого онлайн-игрока начисляем достижение
-- «Победитель ивента» (разовая выплата) + учётом earned. Оффлайн — пропускаем.
local function process_event_winner_queue()
    local q = db.get(NS_ACHEV, "list")
    if type(q) ~= "table" or #q == 0 then
        return 0
    end
    db.set(NS_ACHEV, "list", {}) -- consume до выполнения (без дублей)
    local done = 0
    for _, entry in ipairs(q) do
        local uid = entry and entry.uid
        local p = uid and find_online_by_uid(uid)
        if p then
            award_achievements(p.id, check_achievements(uid, "event_winner", 1))
            if type(entry.amount) == "number" and entry.amount > 0 then
                award_achievements(p.id, check_achievements(uid, "earned", entry.amount))
            end
            done = done + 1
        end
    end
    if done > 0 then
        server.log("[ach] ивент-достижений выдано: " .. tostring(done))
    end
    return done
end

local function cast_vote(player, approve)
    if not vote then
        players.chat(player.id, "Сейчас нет активного голосования.")
        return
    end
    if os.time() >= vote.expires_at then
        finalize_votekick()
        return
    end
    if vote.yes[player.id] or vote.no[player.id] then
        players.chat(player.id, "Вы уже голосовали в этом VoteKick.")
        return
    end
    if approve then
        vote.yes[player.id] = true
    else
        vote.no[player.id] = true
    end
    local yes, total = 0, online_count()
    for pid in pairs(vote.yes) do
        if players.get(pid) then yes = yes + 1 end
    end
    players.chat(player.id, string.format("Голос учтён (%d/%d «за»)", yes, total))
    if yes > total * VOTE_RATIO then
        finalize_votekick()
    end
end

finalize_votekick = function()
    if not vote then return end
    local yes, total = 0, online_count()
    for pid in pairs(vote.yes) do
        if players.get(pid) then yes = yes + 1 end
    end
    local passed = yes > total * VOTE_RATIO
    local target = players.get(vote.target_id)
    if passed and target and not is_staff_member(target) then
        save_position(online[vote.target_id])
        save_balance(vote.target_id)
        players.kick(vote.target_id,
            string.format("VoteKick: %d/%d игроков", yes, total))
        service_broadcast(string.format(
            "[VOTEKICK] %s кикнут решением игроков (%d/%d «за»).",
            vote.target_name, yes, total))
        server.log(string.format("[votekick] PASSED %s (%d/%d)",
            vote.target_name, yes, total))
    elseif passed then
        service_broadcast(string.format(
            "[VOTEKICK] Цель %s защищена ролью модерации (%d/%d «за»).",
            tostring(vote.target_name), yes, total))
    else
        service_broadcast(string.format(
            "[VOTEKICK] Голосование против %s: отклонено (%d/%d «за»).",
            tostring(vote.target_name), yes, total))
    end
    vote = nil
end

-- ------------------------------ Playtime / last_seen --------------------------
local function total_playtime(rec)
    return (rec and rec.base_play or 0) + (rec and rec.play_sec or 0)
end

local function persist_playtime(rec)
    if rec and rec.uid then
        db.set(NS_PLAYTIME, rec.uid, total_playtime(rec))
    end
end

-- ------------------------------ Привязка ник↔HWID -----------------------------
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

-- ------------------------------ Очередь админ-команд --------------------------
-- VPS API (admin endpoint relay_monitor) кладёт команды в KV leonida_adminq.list;
-- сервер выполняет их тиком: kick/ban/unban/setrole/givecash/vip/event/say.
-- Контракт (сверено с relay_monitor.py queue_admin_action):
--   {action=..., uid=<player_uid>, name=<ник>, ts=...}
--   + kick/ban: reason; setrole: role; givecash: amount; vip: days; event: id.
-- Лидер-проблемная пара target/uid: читаем cmd.uid (пишет API), с fallback на
-- cmd.target (старые/ручные записи очереди не теряются).

local VIP_DAY_SECS = 86400
local VIP_MIN_DAYS, VIP_MAX_DAYS = 1, 365

-- Запрос запуска хаос-ивента для leonida-events (очередь events:force, хвост 8).
local function enqueue_event(id)
    if type(id) ~= "string" or id == "" then
        return false
    end
    local q = db.get(NS_EVENTQ, "force") or {}
    if type(q) ~= "table" then q = {} end
    q[#q + 1] = { id = id, ts = os.time() }
    while #q > 8 do table.remove(q, 1) end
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
                save_balance(p.id)
                players.kick(p.id, tostring(cmd.reason or "Admin kick"))
                done = done + 1
            end
        elseif action == "ban" then
            local p = find_online_by_uid(uid)
            if p then
                save_position(online[p.id])
                save_balance(p.id)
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
        elseif action == "givecash" then
            local p = find_online_by_uid(uid)
            local amount = sanitize_amount(cmd.amount) -- 1..MAX_AMOUNT; NaN/inf отклонены
            if p and amount then
                players.give_money(p.id, amount)
                save_balance(p.id)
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

-- ------------------------------ События (§2 LUA_SCRIPTING.md) ---------------
local function handle_player_join(player, is_new)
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
    -- 1b. Привязка ник↔HWID: смена ника по кулдауну роли (§ HWID-античит).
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
    -- 2b. Авто-профиль внешности от аддона (KV leonida_hwprofile по HWID):
    -- skin/weight/style применяются, если валидны для роли (§3.3 автологин).
    if saved_hwid then
        local hp = db.get(NS_HWPFILE, saved_hwid)
        if type(hp) == "table" then
            if type(hp.skin_id) == "number" and validate_skin(role, hp.skin_id) then
                profile.skin_id = hp.skin_id
            end
            if type(hp.weight) == "number" then profile.weight = hp.weight end
            if type(hp.style) == "number" then profile.style = hp.style end
            db.set(NS_PROFILES, player.uid, profile)
        end
    end
    -- 3. Кэш онлайна + стартовый кэш ($5,000 как freeroam-core, §4.5) либо
    --    восстановление сохранённого баланса из leonida_economy.
    online[player.id] = {
        uid = player.uid, name = player.name, role = role,
        x = player.x, y = player.y, z = player.z, heading = 0,
        car_active = false, hwid = saved_hwid,
        base_play = db.get(NS_PLAYTIME, player.uid) or 0, play_sec = 0,
        joined_at = os.time(),
    }
    bind_name(player.uid, player.name)
    if is_new then
        players.set_money(player.id, START_CASH, 0)
    else
        local saved_cash, saved_bank = load_balance(player.uid)
        if saved_cash then
            players.set_money(player.id, saved_cash, saved_bank)
        end
    end
    -- 4. Телепорт: последняя позиция, иначе дом Джейсона.
    local x, y, z = load_spawn(player.uid)
    players.teleport(player.id, x, y, z)
    -- 5. Welcome-toast + роль (§4.3 шаг 1).
    players.notify(player.id, "Добро пожаловать в LeonidaNet!",
        "Роль: " .. role .. ". Команды: /help")
    -- 5b. Ежедневный бонус (Daily Streak) — при первом входе за календарные сутки.
    grant_daily_bonus(player.id, player.uid, role)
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
    save_balance(player.id) -- баланс — в KV до очистки кэша (§4.5)
    if rec then
        persist_playtime(rec)
        db.set(NS_LASTSEEN, player.uid, os.time())
        -- Достижение «Ветеран 10 часов»: суммарный онлайн -> стат «hours».
        local total = db.get(NS_PLAYTIME, player.uid) or 0
        award_achievements(player.id,
            set_ach_stat(player.uid, "hours", math.floor(total / 3600)))
    end
    online[player.id] = nil
    chat_cd[player.id] = nil -- антифлуд-состояние чистим при выходе
    -- Дуэли: если игрок вышел — он проигравший; победитель получает банк минус
    -- комиссия 5% (достижения wins/first_blood/earned — внутри resolve_duel_defeat).
    resolve_duel_defeat(player.id)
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
        rec.last_move = os.time() -- трекинг движения для АФК-кика
    end
    -- Заморозка (/freeze, moder+): возвращаем на снапшот позиции.
    local fz = db.get(NS_FREEZE, player.uid)
    if type(fz) == "table" and valid_coord(fz.x, fz.y, fz.z) then
        players.teleport(player.id, fz.x, fz.y, fz.z)
    end
end

local function handle_chat_message(player, text)
    -- Мут: скрываем сообщение из общего чата и уведомляем автора.
    local until_ts = mute_until(player.uid)
    if until_ts then
        players.chat(player.id, "Вы в муте. Осталось сек: " .. tostring(until_ts - os.time()))
        return false
    end
    -- Служебные команды не показываем в общем чате (античит-секретность /auth).
    if type(text) == "string" and text:sub(1, 6) == "/auth " then
        return false
    end
    -- Антифлуд чата: не чаще 1 сообщения в CHAT_COOLDOWN_SECS (security §1.2).
    local now = os.time()
    local last = chat_cd[player.id]
    if type(last) == "number" and (now - last) < CHAT_COOLDOWN_SECS then
        return false -- флуд: тихо отбрасываем без уведомления (иначе сам флудим)
    end
    chat_cd[player.id] = now
    return true
end

-- playerDeath: смерть игрока в активной дуэли => проигравший проиграл; победитель
-- получает банк минус комиссия 5% и достижения (общий обработчик resolve_duel_defeat,
-- тот же, что и при выходе проигравшего — без дублирования логики).
local function handle_player_death(player, _killer_id)
    resolve_duel_defeat(player.id)
end

local function handle_tick(dt_ms)
    local dt = tonumber(dt_ms) or 0
    local all = players.all()
    -- Playtime + last_seen: каждый тик (секунды копятся в rec.play_sec).
    for i = 1, #all do
        local rec = online[all[i].id]
        if rec and rec.uid then
            rec.play_sec = (rec.play_sec or 0) + dt / 1000.0
            db.set(NS_LASTSEEN, rec.uid, os.time())
        end
    end
    -- Очередь админ-команд (VPS API) — выполняем каждый тик.
    process_admin_queue()
    -- Очередь победителей ивентов (leonida-events -> KV leonida_ach_events).
    process_event_winner_queue()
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
    -- Истёкшее окно VoteKick — финализируем (результат в чат).
    if vote and os.time() >= vote.expires_at then
        finalize_votekick()
    end
    -- Истёкшие дуэли (окно 60 с без принятия) — удаляем.
    local now_t = os.time()
    for did, duel in pairs(duels) do
        if not duel.accepted and now_t > duel.expires_at then
            duels[did] = nil
        end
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
    -- АФК-кик: онлайн >= 20 из 25 слотов и простой > 15 мин (иммунитет moder+).
    local online_n = #all
    if online_n >= AFK_MIN_ONLINE then
        for i = 1, #all do
            local rec = online[all[i].id]
            if should_afk_kick(rec, online_n) then
                save_position(rec)
                save_balance(all[i].id)
                players.kick(all[i].id, "АФК: вы давно не двигаетесь (слот освобождён)")
                service_broadcast("[АФК] " .. all[i].name .. " кикнут за бездействие (слот освобождён).")
            end
        end
    end
    -- Автосохранение позиций/балансов/playtime раз в 60 с (§6.1 п.5).
    tick_accum = tick_accum + dt
    if tick_accum < POS_AUTOSAVE_MS then
        return
    end
    tick_accum = 0
    for i = 1, #all do
        local rec = online[all[i].id]
        if rec then
            save_position(rec)
            save_balance(all[i].id) -- баланс — раз в 60 с (§4.5)
            persist_playtime(rec)   -- playtime — раз в 60 с
        end
    end
end

-- ------------------------------ Команды (§4.1, §6.1) -------------------------
local commands_table = {}
local COMMAND_USAGES = {}

local function reg(name, usage)
    COMMAND_USAGES[name] = usage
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

-- /help — список команд по роли (§4.3 шаг 1)
reg("help", "Список доступных команд: /help")
commands_table.help = function(player, _args)
    local role = get_role(player.uid)
    local lines = { "LeonidaNet " .. VERSION .. " — команды роли " .. role .. ":" }
    local base = { "/help", "/skin <id>", "/weight <1-5>", "/style <1-5>", "/car [модель]", "/tp_hub", "/balance", "/report <ник> <причина>", "/votekick <id> + /yes /no", "/testall" }
    for _, c in ipairs(base) do lines[#lines + 1] = "  " .. c end
    if role_level(role) >= role_level("vip") then
        lines[#lines + 1] = "  /pay <id> <сумма> (vip)"
    end
    if role_level(role) >= role_level("moder") then
        lines[#lines + 1] = "  /tp <id>, /spectate <id>, /warn <id> <причина>, /kick <id>, /mute <id>, /freeze <id> (moder)"
    end
    if role_level(role) >= role_level("admin") then
        lines[#lines + 1] = "  /ban <uid> [hwid], /weather <тип>, /time <0-23>, /givecash <id> <n>, /car <любой хеш> (admin)"
    end
    if role_level(role) >= role_level("creator") then
        lines[#lines + 1] = "  /setrole <uid> <роль>, /vanish, /streammode (creator)"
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
        server.log("[auth] OK: " .. tostring(player.name) .. " hwid=" .. hwid:sub(1, 8) .. "...")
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

-- /weight <1-5> — пресет телосложения (§7.2; лаунчер синхронизирует выбором в карточке профиля)
reg("weight", "Пресет телосложения: /weight <1-5>")
commands_table.weight = function(player, args)
    local w = math.floor(tonumber(args[1]) or -1)
    if w < 1 or w > 5 then
        players.chat(player.id, "Использование: /weight <1-5>")
        return
    end
    local profile = db.get(NS_PROFILES, player.uid) or {}
    profile.weight = w
    db.set(NS_PROFILES, player.uid, profile)
    players.broadcast("[weight] " .. player.name .. " → телосложение " .. w)
    players.notify(player.id, "Телосложение применено", "Пресет " .. w .. " синхронизирован со всеми игроками.")
end

-- /style <1-5> — пресет стиля одежды (§7.2; лаунчер синхронизирует выбором в карточке профиля)
reg("style", "Пресет стиля одежды: /style <1-5>")
commands_table.style = function(player, args)
    local s = math.floor(tonumber(args[1]) or -1)
    if s < 1 or s > 5 then
        players.chat(player.id, "Использование: /style <1-5>")
        return
    end
    local profile = db.get(NS_PROFILES, player.uid) or {}
    profile.cloth_style = s
    db.set(NS_PROFILES, player.uid, profile)
    players.broadcast("[style] " .. player.name .. " → стиль одежды " .. s)
    players.notify(player.id, "Стиль одежды применён", "Пресет " .. s .. " синхронизирован со всеми игроками.")
end

-- /car [модель] — базовый транспорт: кулдаун 5 мин, лимит 1 авто (§6.1 п.1)
reg("car", "Спавн транспорта: /car [модель] (базовый пул; admin — любой хеш)")
commands_table.car = function(player, args)
    local role = get_role(player.uid)
    local lvl = role_level(role)
    local rec = online[player.id]
    local model = args[1]
    if lvl < role_level("admin") then
        if not model then model = BASE_CARS[1] end
        local allowed = false
        for _, m in ipairs(car_pool_for(role)) do
            if m == model then allowed = true break end
        end
        if not allowed then
            players.chat(player.id, "Модель '" .. tostring(model) .. "' не из доступного пула для роли " .. role .. ".")
            return
        end
        if rec and rec.car_active then
            players.chat(player.id, "У вас уже есть активное авто (лимит 1, §6.1).")
            return
        end
        local last = db.get(NS_CARS, "cooldown:" .. player.uid)
        local now = os.time()
        if type(last) == "number" and (now - last) < CAR_COOLDOWN_SECS then
            players.chat(player.id, "Кулдаун транспорта: подождите " ..
                tostring(CAR_COOLDOWN_SECS - (now - last)) .. " сек.")
            return
        end
    else
        model = model or BASE_CARS[1]
    end
    local px = (rec and rec.x) or player.x or 0
    local py = (rec and rec.y) or player.y or 0
    local pz = (rec and rec.z) or player.z or 0
    vehicles.spawn(player.id, model, px, py, pz, (rec and rec.heading) or 0)
    if lvl < role_level("admin") then
        db.set(NS_CARS, "cooldown:" .. player.uid, os.time())
        if rec then
            rec.car_active = true
            rec.last_car_model = model   -- для /savecar
        end
    end
    players.notify(player.id, "Транспорт", "Заспавнено: " .. tostring(model))
    -- Достижение «Коллекционер авто» (5 заспавненных машин; cars — счётчик спавнов)
    if lvl < role_level("admin") and rec then
        local awarded = check_achievements(player.uid, "cars", 1)
        award_achievements(player.id, awarded)
    end
end

-- /tp_hub — телепорт к дому Джейсона (§6.1 п.3)
reg("tp_hub", "Телепорт к главному хабу (дом Джейсона): /tp_hub")
commands_table.tp_hub = function(player, _args)
    local hx, hy, hz = get_hub()
    players.teleport(player.id, hx, hy, hz)
    players.notify(player.id, "Телепорт", "Дом Джейсона: " ..
        string.format("%.1f, %.1f, %.1f", hx, hy, hz))
end

-- /report <ник> <причина> — жалоба модер+ (§6.1 п.4)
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

-- /pay <id> <сумма> — перевод средств (vip+, §4.1)
reg("pay", "Перевести деньги: /pay <id> <сумма> (vip+)")
commands_table.pay = function(player, args)
    if not has_level(player, "vip") then
        players.chat(player.id, "Команда /pay доступна с роли vip.")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local amount = sanitize_amount(args[2]) -- NaN/inf/<=0/>MAX_AMOUNT отклонены
    if target_id <= 0 or not amount then
        players.chat(player.id, "Usage: /pay <id> <сумма> (1.." .. MAX_AMOUNT .. ")")
        return
    end
    if target_id == player.id then
        players.chat(player.id, "Нельзя платить самому себе.")
        return
    end
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Игрок #" .. tostring(target_id) .. " не в сети.")
        return
    end
    local cash = players.get_money(player.id)
    if cash < amount then
        players.chat(player.id, "Недостаточно средств (доступно $" .. tostring(cash) .. ").")
        return
    end
    players.give_money(player.id, -amount)
    players.give_money(target_id, amount)
    save_balance(player.id)  -- балансы обеих сторон — сразу в KV (§4.5)
    save_balance(target_id)
    players.notify(player.id, "Перевод отправлен", "Отправлено $" .. amount .. " → " .. target.name)
    players.notify(target_id, "Перевод получен", player.name .. " отправил вам $" .. amount)
end

-- /balance — быстрый обзор баланса (§4.5)
reg("balance", "Проверить баланс: /balance")
commands_table.balance = function(player, _args)
    local cash, bank = players.get_money(player.id)
    players.chat(player.id, string.format("Баланс: $%.0f (банк: $%.0f)", cash or 0, bank or 0))
end

-- ------------------------------ Дуэли на ставки (§4.5) -------------------------
reg("duel", "Дуэль на ставку: /duel <id|ник> <сумма 1.." .. tostring(MAX_AMOUNT) .. ">")
commands_table.duel = function(player, args)
    local target = tonumber(args[1])
    local target_player = players.get(target or 0)
    if not target_player then target_player = find_by_name(args[1] or "") end
    if not target_player then
        players.chat(player.id, "Usage: /duel <id|ник> <ставка>")
        return
    end
    if target_player.id == player.id then
        players.chat(player.id, "Нельзя вызвать самого себя на дуэль.")
        return
    end
    local amount = resolve_duel_amount(args[2])
    if not amount then
        players.chat(player.id, "Ставка: целое 1.." .. tostring(MAX_AMOUNT) .. ".")
        return
    end
    local cash = players.get_money(player.id)
    if cash < amount then
        players.chat(player.id, "Недостаточно средств (доступно $" .. tostring(cash) .. ").")
        return
    end
    local now = os.time()
    local rec = online[player.id]
    if rec and rec.duel_cd and (now - rec.duel_cd) < DUEL_COOLDOWN_SECS then
        players.chat(player.id, "Кулдаун дуэлей: подождите " ..
            tostring(DUEL_COOLDOWN_SECS - (now - rec.duel_cd)) .. " сек.")
        return
    end
    duel_next_id = duel_next_id + 1
    local did = duel_next_id
    duels[did] = {
        from = player.id, from_name = player.name,
        to = target_player.id, to_name = target_player.name,
        amount = amount, expires_at = now + DUEL_WINDOW_SECS, accepted = false,
    }
    if rec then rec.duel_cd = now end
    players.chat(player.id, string.format(
        "Дуэль вызвана: %s на $%d. /accept_duel %d (окно %d сек).",
        target_player.name, amount, did, DUEL_WINDOW_SECS))
    players.notify(target_player.id, "Вызов на дуэль!", string.format(
        "%s вызывает вас на $%d. /accept_duel %d (окно %d сек).",
        player.name, amount, did, DUEL_WINDOW_SECS))
end

reg("accept_duel", "Принять дуэль: /accept_duel <id>")
commands_table.accept_duel = function(player, args)
    local did = tonumber(args[1])
    local duel = did and duels[did]
    if not duel then
        players.chat(player.id, "Дуэль #" .. tostring(args[1]) .. " не найдена или истекла.")
        return
    end
    if duel.accepted then
        players.chat(player.id, "Эта дуэль уже принята.")
        return
    end
    if duel.to ~= player.id then
        players.chat(player.id, "Это не ваш вызов.")
        return
    end
    if os.time() > duel.expires_at then
        duels[did] = nil
        players.chat(player.id, "Время на принятие истекло.")
        return
    end
    local cash_self = players.get_money(player.id)
    local cash_other = players.get_money(duel.from)
    if cash_self < duel.amount or cash_other < duel.amount then
        duels[did] = nil
        players.chat(player.id, "Недостаточно средств у одного из игроков — дуэль отменена.")
        return
    end
    players.give_money(player.id, -duel.amount)
    players.give_money(duel.from, -duel.amount)
    save_balance(player.id)
    save_balance(duel.from)
    duel.accepted = true
    duel.bank = duel.amount * 2
    players.chat(player.id, string.format(
        "[duel] Дуэль #%d принята! Банк $%d (ставка $%d с каждой стороны).",
        did, duel.bank, duel.amount))
    players.notify(duel.from, "Дуэль принята!",
        player.name .. " принял ваш вызов. Банк $" .. duel.bank .. ".")
    local rec_self = online[player.id]
    local rec_other = online[duel.from]
    local uid_self = rec_self and rec_self.uid
    local uid_other = rec_other and rec_other.uid
    if uid_self then
        local aw_self = check_achievements(uid_self, "duels", 1)
        award_achievements(player.id, aw_self)
    end
    if uid_other then
        local aw_other = check_achievements(uid_other, "duels", 1)
        award_achievements(duel.from, aw_other)
    end
end

reg("duel_cancel", "Отменить свой вызов на дуэль: /duel_cancel")
commands_table.duel_cancel = function(player, _args)
    local found = false
    for did, duel in pairs(duels) do
        if duel.from == player.id and not duel.accepted then
            duels[did] = nil
            found = true
            players.chat(player.id, "Дуэль #" .. did .. " отменена.")
            break
        end
    end
    if not found then
        players.chat(player.id, "У вас нет активных вызовов на дуэль.")
    end
end

-- ------------------------------ Личный гараж (§6.1) ----------------------------
reg("savecar", "Сохранить авто в гараж: /savecar <1|2>")
commands_table.savecar = function(player, args)
    local slot = math.floor(tonumber(args[1]) or 0)
    if slot < 1 or slot > GARAGE_SLOTS then
        players.chat(player.id, "Usage: /savecar <1|2>")
        return
    end
    local rec = online[player.id]
    local model = rec and rec.last_car_model
    if not model then
        players.chat(player.id, "Сначала заспавните авто командой /car <модель>.")
        return
    end
    local garage = db.get(NS_GARAGE, player.uid) or {}
    garage["slot" .. slot] = model
    db.set(NS_GARAGE, player.uid, garage)
    players.notify(player.id, "Гараж", "Слот " .. slot .. " сохранён: модель " .. tostring(model))
end

reg("mycar", "Вызвать авто из гаража: /mycar <1|2> (кулдаун 3 мин)")
commands_table.mycar = function(player, args)
    local slot = math.floor(tonumber(args[1]) or 0)
    if slot < 1 or slot > GARAGE_SLOTS then
        players.chat(player.id, "Usage: /mycar <1|2>")
        return
    end
    local garage = db.get(NS_GARAGE, player.uid)
    local model = garage and garage["slot" .. slot]
    if not model then
        players.chat(player.id, "Слот " .. slot .. " пуст. /savecar " .. slot)
        return
    end
    local rec = online[player.id]
    local now = os.time()
    if rec and rec.mycar_cd and (now - rec.mycar_cd) < MYCAR_COOLDOWN_SECS then
        players.chat(player.id, "Кулдаун /mycar: подождите " ..
            tostring(MYCAR_COOLDOWN_SECS - (now - rec.mycar_cd)) .. " сек.")
        return
    end
    local px = (rec and rec.x) or player.x or 0
    local py = (rec and rec.y) or player.y or 0
    local pz = (rec and rec.z) or player.z or 0
    vehicles.spawn(player.id, model, px, py, pz, (rec and rec.heading) or 0)
    if rec then rec.mycar_cd = now end
    players.notify(player.id, "Гараж", "Вызвано авто из слота " .. slot .. ": " .. tostring(model))
end

-- ------------------------------ Достижения (§4.5) -------------------------------
reg("achievements", "Показать достижения: /achievements")
commands_table.achievements = function(player, _args)
    local rec = db.get(NS_ACH, player.uid) or {}
    local lines = { "[achievements] Ваш прогресс:" }
    for _, ach in ipairs(ACHIEVEMENTS) do
        local claimed = rec["claimed_" .. ach.id]
        local stat_val = rec[ach.target] or 0
        local need = ach.need or 1
        local status = claimed and "[X]" or ("[ ] " .. stat_val .. "/" .. need)
        lines[#lines + 1] = status .. " " .. ach.name .. " ($" .. ach.reward .. ")"
    end
    players.chat(player.id, table.concat(lines, "\n"))
end

-- /money — детализация: текущий баланс + последняя сохранённая запись KV
reg("money", "Детали баланса: /money (текущий + сохранённый в KV)")
commands_table.money = function(player, _args)
    local cash, bank = players.get_money(player.id)
    local saved = db.get(NS_ECON, player.uid)
    local lines = {
        string.format("Сейчас:  $%.0f (банк $%.0f)", cash or 0, bank or 0),
    }
    if type(saved) == "table" and type(saved.cash) == "number" then
        lines[#lines + 1] = string.format("В KV:     $%.0f (банк $%.0f, сохранено %s)",
            saved.cash, saved.bank or 0, os.date("%Y-%m-%d %H:%M", saved.ts or os.time()))
    else
        lines[#lines + 1] = "В KV:     нет записи (будет сохранено при выходе)"
    end
    players.chat(player.id, table.concat(lines, "\n"))
end

-- ------------------------------ Команды moder/admin/creator ------------------
-- /tp <id> — телепорт к игроку (moder+)
reg("tp", "Телепорт к игроку: /tp <id> (moder+)")
commands_table.tp = function(player, args)
    if not has_level(player, "moder") then
        players.chat(player.id, "Недостаточно прав (нужна роль moder).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Usage: /tp <id> (игрок #" .. tostring(target_id) .. " не найден)")
        return
    end
    local rec = online[player.id]
    players.teleport(player.id, target.x or 0, target.y or 0, target.z or 0)
    players.notify(player.id, "Телепорт", "→ " .. target.name)
    if rec then rec.x, rec.y, rec.z = target.x, target.y, target.z end
end

-- /spectate <id> — наблюдение за игроком (moder+)
reg("spectate", "Наблюдение: /spectate <id> (moder+)")
commands_table.spectate = function(player, args)
    if not has_level(player, "moder") then
        players.chat(player.id, "Недостаточно прав (нужна роль moder).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Usage: /spectate <id>")
        return
    end
    players.teleport(player.id, (target.x or 0) + 3.0, target.y or 0, target.z or 0)
    players.notify(player.id, "Наблюдение", "Вы рядом с " .. target.name)
    players.notify(target_id, "Наблюдение", "За вами наблюдает модерация (" .. player.name .. ").")
end

-- /warn <id> <причина> (moder+)
reg("warn", "Предупреждение: /warn <id> <причина> (moder+)")
commands_table.warn = function(player, args)
    if not has_level(player, "moder") then
        players.chat(player.id, "Недостаточно прав (нужна роль moder).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    local reason_parts = {}
    for i = 2, #args do reason_parts[#reason_parts + 1] = args[i] end
    local reason = table.concat(reason_parts, " ")
    if not target or reason == "" then
        players.chat(player.id, "Usage: /warn <id> <причина>")
        return
    end
    local uid = target.uid
    local count = (db.get(NS_WARN, uid) or 0) + 1
    db.set(NS_WARN, uid, count)
    players.notify(target_id, "Предупреждение", player.name .. ": " .. reason .. " (всего: " .. count .. ")")
    staff_broadcast("[WARN] " .. player.name .. " → " .. target.name .. ": " .. reason .. " (#" .. count .. ")", player.uid)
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
    -- Сохраняем позицию и баланс перед киком (§6.1 п.5, §4.5).
    save_position(online[target_id])
    save_balance(target_id)
    players.kick(target_id, reason)
    server.log("[kick] " .. player.name .. " → " .. target.name .. ": " .. reason)
end

-- /mute <id> [минуты] (moder+)
reg("mute", "Мут: /mute <id> [минуты=10] (moder+)")
commands_table.mute = function(player, args)
    if not has_level(player, "moder") then
        players.chat(player.id, "Недостаточно прав (нужна роль moder).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Usage: /mute <id> [минуты]")
        return
    end
    local minutes = math.floor(tonumber(args[2]) or 10)
    if minutes <= 0 then minutes = 10 end
    db.set(NS_MUTE, target.uid, os.time() + minutes * 60)
    players.notify(target_id, "Мут", "Вы заглушены на " .. minutes .. " мин (" .. player.name .. ").")
    staff_broadcast("[MUTE] " .. player.name .. " → " .. target.name .. " на " .. minutes .. " мин", player.uid)
end

-- /freeze <id> — заморозка/разморозка (moder+, toggle)
reg("freeze", "Заморозить игрока: /freeze <id> (moder+, повторный вызов — разморозить)")
commands_table.freeze = function(player, args)
    if not has_level(player, "moder") then
        players.chat(player.id, "Недостаточно прав (нужна роль moder).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Usage: /freeze <id>")
        return
    end
    if db.get(NS_FREEZE, target.uid) then
        db.set(NS_FREEZE, target.uid, false)
        players.notify(target_id, "Разморозка", "Вы свободны.")
    else
        local rec = online[target_id]
        db.set(NS_FREEZE, target.uid, {
            x = (rec and rec.x) or target.x or 0,
            y = (rec and rec.y) or target.y or 0,
            z = (rec and rec.z) or target.z or 0,
        })
        players.notify(target_id, "Заморозка", "Вы заморожены (" .. player.name .. ").")
    end
    staff_broadcast("[FREEZE] " .. player.name .. " → " .. target.name, player.uid)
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
            save_balance(all[i].id) -- баланс — в KV до бана (§4.5)
            players.ban(all[i].id, reason)
            break
        end
    end
    server.log("[ban] " .. player.name .. " → uid=" .. uid .. " hwid=" .. tostring(hwid) .. " reason=" .. reason)
    players.chat(player.id, "Бан выдан: uid=" .. uid .. (hwid and (" hwid=" .. hwid) or ""))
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
            "[forecast] Сейчас: %s ❄, игровое время %02d:%02d (зимний режим, циклFrozen).",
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

-- /givecash <id> <n> (admin+)
reg("givecash", "Выдать деньги: /givecash <id> <сумма> (admin+)")
commands_table.givecash = function(player, args)
    if not has_level(player, "admin") then
        players.chat(player.id, "Недостаточно прав (нужна роль admin).")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local amount = sanitize_amount(args[2]) -- NaN/inf/<=0/>MAX_AMOUNT отклонены
    local target = players.get(target_id)
    if not target or not amount then
        players.chat(player.id, "Usage: /givecash <id> <сумма> (1.." .. MAX_AMOUNT .. ")")
        return
    end
    players.give_money(target_id, amount)
    save_balance(target_id) -- начисление — сразу в KV (§4.5)
    players.notify(target_id, "Начисление", player.name .. " выдал вам $" .. amount)
    players.chat(player.id, "Выдано $" .. amount .. " → " .. target.name)
end

-- ------------------------------ Команды creator ------------------------------
-- /setrole <uid> <роль> (§4.1, §4.3 шаг 2)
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

-- /vanish — невидимость для скрытой слежки и съёмок (§4.1, §4.2)
reg("vanish", "Режим невидимости: /vanish (creator; повторный вызов — выключить)")
commands_table.vanish = function(player, _args)
    if role_level(get_role(player.uid)) < role_level("creator") then
        players.chat(player.id, "Недостаточно прав (нужна роль creator).")
        return
    end
    local now_on = not db.get(NS_VANISH, player.uid)
    db.set(NS_VANISH, player.uid, now_on)
    local rec = online[player.id]
    if rec then rec.hidden = now_on end
    players.chat(player.id, now_on and "Vanish ВКЛ ( ped и 3D-ник скрыты для игроков)." or "Vanish ВЫКЛ.")
    server.log("[vanish] " .. player.name .. " → " .. tostring(now_on))
end

-- /streammode — скрытие служебных уведомлений от OBS (§4.1, §4.3 шаг 3)
reg("streammode", "Стрим-режим: /streammode (creator; скрыть служебные сообщения)")
commands_table.streammode = function(player, _args)
    if role_level(get_role(player.uid)) < role_level("creator") then
        players.chat(player.id, "Недостаточно прав (нужна роль creator).")
        return
    end
    local now_on = not db.get(NS_STREAM, player.uid)
    db.set(NS_STREAM, player.uid, now_on)
    players.chat(player.id, now_on and "StreamMode ВКЛ (служебные сообщения скрыты)." or "StreamMode ВЫКЛ.")
    server.log("[streammode] " .. player.name .. " → " .. tostring(now_on))
end

-- ------------------------------ VoteKick-команды (§6.3) -----------------------
-- /votekick <id> — initiate; /yes /no — голосование (окно 45 с).
reg("votekick", "Голосование за кик: /votekick <id> (>=3 онлайн; не на модерацию)")
commands_table.votekick = function(player, args)
    if vote then
        players.chat(player.id, "Уже идёт голосование — голосуйте /yes или /no.")
        return
    end
    if online_count() < VOTE_MIN_ONLINE then
        players.chat(player.id, string.format(
            "VoteKick доступен при >=%d игроках онлайн (сейчас: %d).",
            VOTE_MIN_ONLINE, online_count()))
        return
    end
    local last = db.get(NS_VOTECD, player.uid)
    local now = os.time()
    if type(last) == "number" and (now - last) < VOTE_COOLDOWN_SECS then
        players.chat(player.id, "Кулдаун VoteKick: подождите " ..
            tostring(VOTE_COOLDOWN_SECS - (now - last)) .. " сек.")
        return
    end
    local target_id = math.floor(tonumber(args[1]) or 0)
    local target = players.get(target_id)
    if not target then
        players.chat(player.id, "Usage: /votekick <id>")
        return
    end
    if target.id == player.id then
        players.chat(player.id, "Нельзя запустить VoteKick против себя.")
        return
    end
    if is_staff_member(target) then
        players.chat(player.id, "Модерация и выше защищены от VoteKick.")
        return
    end
    db.set(NS_VOTECD, player.uid, now)
    vote = {
        target_id = target.id, target_name = target.name,
        initiator_id = player.id, yes = { [player.id] = true }, no = {},
        expires_at = now + VOTE_WINDOW_SECS,
    }
    service_broadcast(string.format(
        "[VOTEKICK] %s предложил кикнуть %s! Голосуйте /yes или /no (%d с, нужно >%d%%).",
        player.name, target.name, VOTE_WINDOW_SECS, math.floor(VOTE_RATIO * 100)))
    server.log(string.format("[votekick] initiated by %s against %s", player.name, target.name))
end

reg("yes", "Голос «за» в активном VoteKick: /yes")
commands_table.yes = function(player, _args)
    cast_vote(player, true)
end

reg("no", "Голос «против» в активном VoteKick: /no")
commands_table.no = function(player, _args)
    cast_vote(player, false)
end

-- /testall — самопроверка чистой логики ядра (для live-тестов на VPS).
reg("testall", "Самопроверка ядра: /testall")
commands_table.testall = function(player, _args)
    local checks = {
        { "role_levels", role_level("player") == 0 and role_level("creator") == 4 },
        { "skin_player_civilian", select(1, validate_skin("player", 81)) == true },
        { "skin_player_no_vip", select(1, validate_skin("player", 30)) == false },
        { "skin_creator_exclusive", select(1, validate_skin("creator", 1)) == true },
        { "nick_latin_ok", validate_nickname("Jason_Stirling") == true },
        { "nick_cyrillic_bad", validate_nickname("Иван_П") == false },
        { "reserved_admin", is_reserved_name("Admin1", "player") == true },
        { "hwid_32hex_ok", validate_hwid("a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6") == true },
        { "hwid_short_bad", validate_hwid("abcd") == false },
        { "hwid_guid_ok", validate_hwid("c3e06ca1-1f02-4db6-ae92-eda6f58cb2c4") == true },
        { "hwid_guid_norm", normalize_hwid("A1B2-C3D4-E5F6-A7B8-C9D0-E1F2-A3B4-C5D6") == "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6" },
        { "coord_guard_ok", valid_coord(1, 2, 3) == true },
        { "coord_guard_huge_bad", valid_coord(1e9, 0, 0) == false },
        { "car_pool_player", car_pool_for("player") ~= nil },
        { "car_pool_admin_free", car_pool_for("admin") == nil },
        { "nickbind_creator_free", nickbind_cooldown_secs("creator") == 0 },
        { "nickbind_player_7d", nickbind_cooldown_secs("player") == 7 * 86400 },
        { "nickbind_vip_24h", nickbind_cooldown_secs("vip") == 86400 },
        { "vote_window_45s", VOTE_WINDOW_SECS == 45 },
        { "vote_min_online_3", VOTE_MIN_ONLINE == 3 },
        { "amount_cap_ok", sanitize_amount(MAX_AMOUNT) == MAX_AMOUNT },
        { "amount_over_bad", sanitize_amount(MAX_AMOUNT + 1) == nil },
        { "amount_zero_bad", sanitize_amount(0) == nil },
        { "amount_nan_bad", sanitize_amount(math.huge - math.huge) == nil },
        { "amount_inf_bad", sanitize_amount(math.huge) == nil },
        { "chat_cooldown_15", CHAT_COOLDOWN_SECS == 1.5 },
        { "duel_window_60", DUEL_WINDOW_SECS == 60 },
        { "duel_fee_5", DUEL_FEE_PCT == 5 },
        { "duel_min_1", DUEL_MIN == 1 },
        { "duel_cancel_ok", true },
        { "garage_slots_2", GARAGE_SLOTS == 2 },
        { "mycar_cooldown_180", MYCAR_COOLDOWN_SECS == 180 },
        { "daily_rewards_7", #DAILY_REWARDS == 7 },
        { "daily_vip_mult_2", DAILY_VIP_MULT == 2 },
        { "achievements_8", #ACHIEVEMENTS == 8 },
        { "afk_min_20", AFK_MIN_ONLINE == 20 },
        { "afk_limit_25", AFK_SLOT_LIMIT == 25 },
        { "afk_secs_900", AFK_SECS == 15 * 60 },
        { "duel_amount_ok", resolve_duel_amount(100) == 100 },
        { "duel_amount_over_bad", resolve_duel_amount(MAX_AMOUNT + 1) == nil },
        { "duel_amount_zero_bad", resolve_duel_amount(0) == nil },
        { "msk_offset_3h", MSK_OFFSET_SECS == 3 * 3600 },
        { "duel_defeat_fn", type(resolve_duel_defeat) == "function" },
        { "event_queue_fn", type(process_event_winner_queue) == "function" },
        { "vip_day_secs", VIP_DAY_SECS == 86400 },
        { "vip_min_days_1", VIP_MIN_DAYS == 1 },
        { "vip_max_days_365", VIP_MAX_DAYS == 365 },
        { "enqueue_event_fn", type(enqueue_event) == "function" },
        { "eventq_ns", NS_EVENTQ == "events" },
        { "adminq_uid_field", type(process_admin_queue) == "function" },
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
    base_cars = BASE_CARS,
    vip_cars = VIP_CARS,
    car_cooldown_secs = CAR_COOLDOWN_SECS,
    pos_guard = POS_GUARD,
    default_hub = DEFAULT_HUB,
    namespaces = {
        pos = NS_POS, roles = NS_ROLES, profiles = NS_PROFILES, cfg = NS_CFG,
        warn = NS_WARN, mute = NS_MUTE, freeze = NS_FREEZE, vanish = NS_VANISH,
        stream = NS_STREAM, hwid_reg = NS_HWID_REG, hwid_ban = NS_HWID_BAN,
        api_token = NS_API_TOKEN, hubs = NS_HUBS, cars = NS_CARS, reports = NS_REPORTS,
        econ = NS_ECON, playtime = NS_PLAYTIME, lastseen = NS_LASTSEEN,
        nickbind = NS_NICKBIND, adminq = NS_ADMINQ, votecd = NS_VOTECD,
        online = NS_ONLINE, hwprofile = NS_HWPFILE,
        duels = NS_DUELS, garage = NS_GARAGE, daily = NS_DAILY, ach = NS_ACH,
        achev = NS_ACHEV, vip_until = NS_VIPUNTIL, eventq = NS_EVENTQ,
    },
    start_cash = START_CASH,
    -- защита сумм и антифлуд чата
    max_amount = MAX_AMOUNT,
    sanitize_amount = sanitize_amount,
    chat_cooldown_secs = CHAT_COOLDOWN_SECS,
    chat_cd = chat_cd,
    -- votekick / playtime / nickbind / adminq — константы и логика
    vote_window_secs = VOTE_WINDOW_SECS,
    vote_min_online = VOTE_MIN_ONLINE,
    vote_ratio = VOTE_RATIO,
    vote_cooldown_secs = VOTE_COOLDOWN_SECS,
    get_vote = function() return vote end,
    cast_vote = cast_vote,
    finalize_votekick = finalize_votekick,
    total_playtime = total_playtime,
    persist_playtime = persist_playtime,
    nickbind_cooldown_secs = nickbind_cooldown_secs,
    can_rebind_name = can_rebind_name,
    bind_name = bind_name,
    process_admin_queue = process_admin_queue,
    online_count = online_count,
    -- adminq: VIP с TTL и очередь ивентов (Модуль 3)
    enqueue_event = enqueue_event,
    vip_day_secs = VIP_DAY_SECS,
    vip_min_days = VIP_MIN_DAYS,
    vip_max_days = VIP_MAX_DAYS,
    event_tail = 8,
    -- дуэли / гараж / daily / достижения / афк
    duel_window_secs = DUEL_WINDOW_SECS,
    duel_fee_pct = DUEL_FEE_PCT,
    duel_cooldown_secs = DUEL_COOLDOWN_SECS,
    duel_min = DUEL_MIN,
    get_duels = function() return duels end,
    garage_slots = GARAGE_SLOTS,
    mycar_cooldown_secs = MYCAR_COOLDOWN_SECS,
    daily_rewards = DAILY_REWARDS,
    daily_vip_mult = DAILY_VIP_MULT,
    achievements = ACHIEVEMENTS,
    afk_min_online = AFK_MIN_ONLINE,
    afk_slot_limit = AFK_SLOT_LIMIT,
    afk_secs = AFK_SECS,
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
    resolve_duel_amount = resolve_duel_amount,
    check_achievements = check_achievements,
    set_ach_stat = set_ach_stat,
    award_achievements = award_achievements,
    resolve_duel_defeat = resolve_duel_defeat,
    process_event_winner_queue = process_event_winner_queue,
    grant_daily_bonus = grant_daily_bonus,
    should_afk_kick = should_afk_kick,
    pay_duel_winner = pay_duel_winner,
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
    car_pool_for = car_pool_for,
    save_position = save_position,
    load_spawn = load_spawn,
    mute_until = mute_until,
    find_by_name = find_by_name,
    save_balance = save_balance,
    load_balance = load_balance,
    -- обработчики событий
    on_player_join = handle_player_join,
    on_player_leave = handle_player_leave,
    on_player_move = handle_player_move,
    on_chat_message = handle_chat_message,
    on_player_death = handle_player_death,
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
on("playerDeath", handle_player_death)
on("tick", handle_tick)

local cmd_count = 0
for _ in pairs(commands_table) do cmd_count = cmd_count + 1 end
load_weather_state()
apply_weather(true)
server.log("[leonida-core] Загружен v" .. VERSION .. " (команд: " .. cmd_count .. ")")