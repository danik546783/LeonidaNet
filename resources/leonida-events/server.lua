-- ============================================================================
-- leonida-events — банк случайных ивентов LeonidaNet (ROADMAP §4.4, «Фаза 3.2»)
-- Lua 5.4 для официального menyoo-server.
--
-- Механика:
--   * Диспетчер на tick: таймер следующего авто-ивента random(15..20 мин);
--     старт только при ≥2 игроках онлайн и без активного ивента;
--     за 60 с — тизер «[EVENT] Через минуту: <имя>» (streammode скрыт).
--   * 10 авто-ивентов + 6 хаос-ивентов (хаос — только /event у admin+ или
--     вебхук доната /eventwebhook <token> <name>, токен в KV events:webhook_token).
--   * Награды с дневным кэпом $50,000/сутки на uid (KV events:reward:<uid>).
--   * Журнал последних 50 запусков (KV events:log) для статистики стрима.
--   * Глобальные состояния (погода/время) восстанавливаются после ивента
--     (снапшот в KV events:restore, дефолты в KV events_pois:normal_*).
-- ============================================================================

local VERSION = "0.1.0"

-- ------------------------------ KV-неймспейсы -------------------------------
local NS_STATE   = "events"          -- active/next/restore/log/webhook_token/reward:<uid>
local NS_POIS    = "events_pois"     -- list (пул точек), normal_weather, normal_time
local NS_STREAM  = "leonida_streammode" -- общий с leonida-core: скрытие служебных сообщений
local NS_HUBS    = "hubs"            -- общий с leonida-core: "jason_house" -> {x,y,z}

-- ------------------------------ Баланс (§4.4) --------------------------------
local MIN_PLAYERS        = 2
local GAP_MIN_MS         = 15 * 60 * 1000
local GAP_MAX_MS         = 20 * 60 * 1000
local TEASE_MS           = 60 * 1000
local DAILY_REWARD_CAP   = 50000
local LOG_LIMIT          = 50

-- ------------------------------ Точки интереса -------------------------------
-- Дефолтный пул; переопределяется через KV events_pois:list (прод-сервер).
local DEFAULT_POIS = {
    hill = {
        { x = 120.0, y = 60.0,  z = 45.0 },
        { x = -80.0, y = 140.0, z = 38.0 },
    },
    sprint_start  = { x = 0.0,   y = 0.0,   z = 0.0 },
    sprint_waypoints = {
        { x = 60.0,  y = 30.0,  z = 2.0 },
        { x = 130.0, y = 90.0,  z = 2.0 },
        { x = 90.0,  y = 170.0, z = 2.0 },
    },
    sprint_finish = { x = 20.0, y = 220.0, z = 2.0 },
    bank   = { x = -40.0, y = -60.0, z = 2.0 },
    drop   = { x = 150.0, y = 120.0, z = 2.0 },
    arena  = { x = 200.0, y = -150.0, z = 2.0 },
    district = { x = -120.0, y = 80.0, z = 2.0 },
    sky    = { x = 0.0, y = 0.0, z = 300.0 },
    supply = {
        { x = 40.0,  y = 10.0,  z = 2.0 },
        { x = -70.0, y = 55.0,  z = 2.0 },
        { x = 110.0, y = -30.0, z = 2.0 },
        { x = -20.0, y = 160.0, z = 2.0 },
        { x = 180.0, y = 90.0,  z = 2.0 },
    },
    lantern = {
        { x = 25.0,  y = -45.0, z = 2.0 },
        { x = -95.0, y = 120.0, z = 2.0 },
        { x = 140.0, y = 60.0,  z = 2.0 },
    },
}

local SUPER_CARS = { "supersport", "muscle" }

-- ------------------------------ Состояние диспетчера -------------------------
local active      = nil   -- {id, def, name, elapsed, data, by, start_s}
local next_in_ms  = nil   -- мс до следующего авто-ивента
local teaser_pick = nil   -- деф, показанный в тизере
local teaser_on   = false

local function pois()
    local p = db.get(NS_POIS, "list")
    if type(p) == "table" then return p end
    return DEFAULT_POIS
end

local function get_hub()
    local h = db.get(NS_HUBS, "jason_house")
    if type(h) == "table" and type(h.x) == "number" then
        return h.x, h.y, h.z
    end
    return 0.0, 0.0, 0.0
end

local function dist(x1, y1, z1, x2, y2, z2)
    local dx, dy, dz = x1 - x2, y1 - y2, z1 - z2
    return math.sqrt(dx * dx + dy * dy + dz * dz)
end

-- Служебный чат ивента: skip_streammode=true скрывает сообщения от стримеров
-- (§4.4 + /streammode leonida-core). Игровые уведомления/итоги видят все.
local function event_chat(text, skip_streammode)
    local all = players.all()
    for i = 1, #all do
        local p = all[i]
        if not (skip_streammode and db.get(NS_STREAM, p.uid)) then
            players.chat(p.id, text)
        end
    end
end

local function push_log(kind, id, extra)
    local log = db.get(NS_STATE, "log") or {}
    log[#log + 1] = { kind = kind, id = id, extra = extra, ts = os.time() }
    while #log > LOG_LIMIT do table.remove(log, 1) end
    db.set(NS_STATE, "log", log)
end

-- Награда с дневным кэпом $50,000/сутки на uid (§4.4 «Баланс ивентов»).
local function reward_for(uid, pid, amount)
    if not uid or amount <= 0 then return 0 end
    local today = os.date("%Y-%m-%d")
    local key = "reward:" .. uid
    local rec = db.get(NS_STATE, key)
    if type(rec) ~= "table" or rec.date ~= today then
        rec = { date = today, total = 0 }
    end
    local room = DAILY_REWARD_CAP - (rec.total or 0)
    local give = math.min(amount, math.max(room, 0))
    if give > 0 then
        rec.total = rec.total + give
        players.give_money(pid, give)
    end
    db.set(NS_STATE, key, rec)
    return give
end

-- ------------------------------ Погода/время: снапшот и восстановление -------
local function save_world_state()
    local nw = db.get(NS_POIS, "normal_weather") or "clear"
    local nt = db.get(NS_POIS, "normal_time") or { h = 12, m = 0 }
    db.set(NS_STATE, "restore", { weather = nw, time = nt })
end

local function restore_world()
    local r = db.get(NS_STATE, "restore")
    if type(r) == "table" then
        pcall(world.set_weather, r.weather or "clear")
        local t = r.time or { h = 12, m = 0 }
        pcall(world.set_time, t.h or 12, t.m or 0)
    end
    db.set(NS_STATE, "restore", false)
end

-- ------------------------------ Реестр ивентов -------------------------------
-- Заполняется ниже; функции диспетчера ссылаются на него как на upvalue.
local EVENTS, EVENTS_BY_ID, AUTO_EVENTS = {}, {}, {}

-- Запуск ивента. kind="auto" ограничена диспетчером (≥2 игрока); admin/webhook
-- могут стартовать любой ивент вручную. Возвращает ok, код_ошибки.
local function start_event(id, by)
    local def = EVENTS_BY_ID[id]
    if not def then return false, "unknown" end
    if active then return false, "already_active" end
    active = {
        id = id, def = def, name = def.name,
        elapsed = 0, data = {}, by = by or "?", start_s = os.time(),
    }
    if def.changes_world then save_world_state() end
    if def.setup then
        local ok, err = pcall(def.setup, active)
        if not ok then
            server.log("[events] setup error (" .. id .. "): " .. tostring(err))
        end
    end
    push_log("start", id, by)
    players.broadcast("[EVENT] Стартовал ивент: " .. def.name ..
        " (длительность " .. def.duration .. "с)")
    server.log("[events] старт " .. id .. " (источник: " .. tostring(by) .. ")")
    return true, "ok"
end

-- Завершение активного ивента: finish-хук, восстановление мира, лог, баннер.
-- winner_pid — досрочная победа (из update/on_tick/on_death).
local function finish_event(reason, winner_pid)
    if not active then return false end
    local def = active.def
    if def.finish then
        local ok, ret = pcall(def.finish, active, reason, winner_pid)
        if ok and ret then winner_pid = ret end
    end
    if def.changes_world then restore_world() end
    push_log("finish", def.id, reason)
    players.broadcast("[EVENT] Ивент завершён: " .. def.name .. " (" .. tostring(reason) .. ")")
    server.log("[events] финиш " .. def.id .. " (" .. tostring(reason) .. ")")
    active = nil
    return true
end

-- ------------------------------ Авто-ивенты (§4.4 п.1–12) --------------------
EVENTS[#EVENTS + 1] = {
    id = "hill_king", name = "Царь горы", kind = "auto", duration = 300,
    -- Победа: игрок провёл на вершине 60 с непрерывно. Награда: $10,000.
    setup = function(st)
        local ps = pois()
        local hill = ps.hill[math.random(#ps.hill)]
        st.data.hill = hill
        local all = players.all()
        for i = 1, #all do
            players.teleport(all[i].id, hill.x + (i - 1) * 2.0, hill.y, hill.z)
        end
        players.broadcast(string.format(
            "[EVENT] Точка: крыша %.0f, %.0f, %.0f — продержитесь на ней 60 секунд!",
            hill.x, hill.y, hill.z))
    end,
    update = function(st, player, x, y, z)
        local h = st.data.hill
        if h and dist(x, y, z, h.x, h.y, h.z) <= 10.0 then
            st.data.inside = true
            st.data.inside_id = player.id
        end
    end,
    on_tick = function(st, dt)
        if st.data.inside and st.data.inside_id then
            if st.data.last_id ~= st.data.inside_id then
                st.data.last_id = st.data.inside_id
                st.data.hold_ms = 0
            end
            st.data.hold_ms = (st.data.hold_ms or 0) + dt
            if st.data.hold_ms >= 60000 then
                finish_event("hill_king", st.data.inside_id)
                return
            end
        else
            st.data.hold_ms = 0
            st.data.last_id = nil
        end
        st.data.inside = false
    end,
    finish = function(_st, _reason, winner_pid)
        if winner_pid then
            local w = players.get(winner_pid)
            if w then
                local got = reward_for(w.uid, winner_pid, 10000)
                players.notify(winner_pid, "Победа: Царь горы",
                    "Тег «Горный король» на 10 мин. Награда: $" .. got)
                players.broadcast("[EVENT] Победитель: " .. w.name .. " (+$" .. got .. ")")
                return winner_pid
            end
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "sprint", name = "Случайный заезд (спринт)", kind = "auto", duration = 240,
    -- Победа: первый прошёл все waypoint'ы. Награда: $15,000 + авто в гараж.
    setup = function(st)
        local ps = pois()
        st.data.wp = 0
        local all = players.all()
        for i = 1, #all do
            players.teleport(all[i].id, ps.sprint_start.x, ps.sprint_start.y, ps.sprint_start.z)
            vehicles.spawn(all[i].id, "sports",
                ps.sprint_start.x, ps.sprint_start.y, ps.sprint_start.z)
        end
        players.broadcast("[EVENT] Спринт: " .. #ps.sprint_waypoints ..
            " waypoint'ов — кто первый доедет до финиша, заберёт приз!")
    end,
    update = function(st, player, x, y, z)
        local ps = pois()
        local wps = ps.sprint_waypoints or {}
        local target = wps[(st.data.wp or 0) + 1]
        if target and dist(x, y, z, target.x, target.y, target.z) <= 15.0 then
            st.data.wp = (st.data.wp or 0) + 1
            players.chat(player.id, "[EVENT] Waypoint " .. st.data.wp .. "/" .. #wps .. " пройден!")
            if st.data.wp >= #wps then
                finish_event("sprint", player.id)
            end
        end
    end,
    finish = function(_st, _reason, winner_pid)
        if winner_pid then
            local w = players.get(winner_pid)
            if w then
                local got = reward_for(w.uid, winner_pid, 15000)
                pcall(vehicles.give, w.uid, "supersport", "LN-WIN1")
                players.notify(winner_pid, "Победа в спринте",
                    "Спорткар LN-WIN1 записан в гараж. Награда: $" .. got)
                players.broadcast("[EVENT] Победитель спринта: " .. w.name .. " (+$" .. got .. ")")
                return winner_pid
            end
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "armored_truck", name = "Перехват бронированного фургона", kind = "auto", duration = 300,
    -- Охрана (2 первых игрока) должна доехать к точке сброса.
    -- Успех — охрана делит $50,000; досрочно — если доехала до точки.
    setup = function(st)
        local ps = pois()
        local all = players.all()
        st.data.guards = {}
        for i = 1, math.min(2, #all) do
            st.data.guards[#st.data.guards + 1] = all[i].id
            players.teleport(all[i].id, ps.bank.x, ps.bank.y, ps.bank.z)
        end
        players.broadcast("[EVENT] Фургон вышел из банка — охрана, перехватите его к точке сброса!")
    end,
    update = function(st, player, x, y, z)
        local ps = pois()
        local is_guard = false
        for _, gid in ipairs(st.data.guards or {}) do
            if gid == player.id then is_guard = true; break end
        end
        if is_guard and dist(x, y, z, ps.drop.x, ps.drop.y, ps.drop.z) <= 15.0 then
            finish_event("truck_early", nil)
        end
    end,
    finish = function(st, reason, _winner)
        local guards = st.data.guards or {}
        local share = math.floor(50000 / math.max(#guards, 1))
        for _, gid in ipairs(guards) do
            local g = players.get(gid)
            if g then
                local got = reward_for(g.uid, gid, share)
                players.notify(gid, "Фургон перехвачен",
                    (reason == "truck_early" and "Досрочно! ") .. "Ваша доля: $" .. got)
            end
        end
        players.broadcast("[EVENT] Охрана фургона разделила $" .. share * #guards)
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "cop_waves", name = "Выживание против волн копов", kind = "auto", duration = 300,
    -- Волна каждые 45 с (wanted — локальный, синк волн через аддон).
    -- Выжившие до таймера получают $20,000.
    setup = function(st)
        st.data.wave = 0
        st.data.wave_t = 0
        players.broadcast("[EVENT] Полиция объявила вас в розыск! Продержитесь 5 минут.")
    end,
    on_tick = function(st, dt)
        st.data.wave_t = st.data.wave_t + dt
        if st.data.wave_t >= 45000 then
            st.data.wave_t = st.data.wave_t - 45000
            st.data.wave = st.data.wave + 1
            players.broadcast("[EVENT] Волна " .. st.data.wave .. " копов (" ..
                (st.data.wave + 2) .. " юнит) выехала на вас!")
        end
    end,
    finish = function(_st, reason, _winner)
        if reason == "timeout" then
            local all = players.all()
            for i = 1, #all do
                local got = reward_for(all[i].uid, all[i].id, 20000)
                players.notify(all[i].id, "Выживание",
                    "Вы продержались! Награда: $" .. got)
            end
            players.broadcast("[EVENT] Все выжившие получили по $" .. 20000)
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "rare_car", name = "Угон редкой тачки", kind = "auto", duration = 180,
    -- На карту спавнится 1 редкий авто (plate LN-RARE). Угнать и продержаться
    -- 3 мин — машина остаётся угнавшему (vehicles.give).
    setup = function(st)
        local ps = pois()
        local spot = ps.supply[math.random(#ps.supply)]
        st.data.rare = spot
        st.data.plate = "LN-RARE"
        local all = players.all()
        for i = 1, #all do
            vehicles.spawn(all[i].id, "supersport", spot.x, spot.y, spot.z)
        end
        players.broadcast(string.format(
            "[EVENT] Редкий авто (%s) замечен у %.0f, %.0f — угоните и продержитесь 3 мин!",
            st.data.plate, spot.x, spot.y))
    end,
    update = function(st, player, x, y, z)
        if not st.data.holder and st.data.rare then
            if dist(x, y, z, st.data.rare.x, st.data.rare.y, st.data.rare.z) <= 15.0 then
                st.data.holder = player.id
                players.broadcast("[EVENT] " .. player.name ..
                    " угнал редкую тачку! Не дайте её отобрать.")
            end
        end
    end,
    finish = function(st, _reason, _winner)
        if st.data.holder then
            local h = players.get(st.data.holder)
            if h then
                pcall(vehicles.give, h.uid, "supersport", st.data.plate)
                players.notify(st.data.holder, "Редкая тачка ваша",
                    "Авто " .. st.data.plate .. " записано в гараж навсегда.")
                players.broadcast("[EVENT] " .. h.name .. " удержал редкую тачку!")
                return st.data.holder
            end
        end
        players.broadcast("[EVENT] Редкая тачка так и не была угнана — она исчезла с карты.")
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "drift_king", name = "Дрифт-король района", kind = "auto", duration = 300,
    -- Очки = движения в зоне района; король получает тег на 30 мин.
    setup = function(st)
        local ps = pois()
        st.data.center = ps.district
        st.data.scores = {}
        players.broadcast(string.format(
            "[EVENT] Зона дрифта: %.0f, %.0f (радиус 60м) — катайтесь в зоне и набирайте очки!",
            ps.district.x, ps.district.y))
    end,
    update = function(st, player, x, y, z)
        local c = st.data.center
        if c and dist(x, y, z, c.x, c.y, c.z) <= 60.0 then
            st.data.scores[player.id] = (st.data.scores[player.id] or 0) + 1
        end
    end,
    finish = function(st, _reason, _winner)
        local best_pid, best_score = nil, 0
        for pid, score in pairs(st.data.scores or {}) do
            if score > best_score then best_pid, best_score = pid, score end
        end
        if best_pid then
            local w = players.get(best_pid)
            if w then
                players.notify(best_pid, "Дрифт-король",
                    "Тег «Король района» на 30 мин. Очки: " .. best_score)
                players.broadcast("[EVENT] Дрифт-король района: " .. w.name ..
                    " (" .. best_score .. " очк.)")
                return best_pid
            end
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "derby", name = "Дерби на выживание", kind = "auto", duration = 300,
    -- Friendly fire ON; последний живой wins. $12,000 делят выжившие.
    setup = function(st)
        local ps = pois()
        st.data.alive = {}
        local all = players.all()
        for i = 1, #all do
            st.data.alive[all[i].id] = true
            players.teleport(all[i].id, ps.arena.x, ps.arena.y, ps.arena.z)
            vehicles.spawn(all[i].id, "muscle", ps.arena.x, ps.arena.y, ps.arena.z)
        end
        players.broadcast("[EVENT] Дерби: последний выживший забирает призовой фонд!")
    end,
    on_death = function(st, player, _killer_id)
        if st.data.alive[player.id] then
            st.data.alive[player.id] = false
            players.broadcast("[EVENT] " .. player.name .. " выбыл из дерби!")
            local left = 0
            for _, alive in pairs(st.data.alive) do
                if alive then left = left + 1 end
            end
            if left <= 1 then
                for pid, alive in pairs(st.data.alive) do
                    if alive then
                        finish_event("derby_last", pid)
                        break
                    end
                end
            end
        end
    end,
    finish = function(st, _reason, winner_pid)
        local survivors = {}
        if winner_pid then
            survivors[1] = winner_pid
        else
            for pid, alive in pairs(st.data.alive or {}) do
                if alive then survivors[#survivors + 1] = pid end
            end
        end
        local share = math.floor(12000 / math.max(#survivors, 1))
        for _, pid in ipairs(survivors) do
            local p = players.get(pid)
            if p then
                local got = reward_for(p.uid, pid, share)
                players.notify(pid, "Дерби", "Выжившая доля: $" .. got)
            end
        end
        players.broadcast("[EVENT] Дерби окончено: выживших " .. #survivors ..
            ", каждому по $" .. share)
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "infected", name = "Заражение (Infected Tag)", kind = "auto", duration = 180,
    -- 1 случайный игрок = «заражённый» [INF]; касается других (≤2 м по последним
    -- позициям из playerMove) — они заражаются. Последний нетронутый wins.
    setup = function(st)
        local all = players.all()
        st.data.infected = {}
        st.data.pos = {}
        st.data.last_infect_t = 0
        if #all > 0 then
            local first = all[math.random(#all)]
            st.data.infected[first.id] = true
            players.broadcast("[EVENT] Заражение: " .. first.name .. " [INF] — бегите!")
        end
    end,
    update = function(st, player, x, y, z)
        if st.data.infected[player.id] then return end
        for pid, is_inf in pairs(st.data.infected) do
            if is_inf then
                local op = st.data.pos[pid]
                if op and dist(x, y, z, op[1], op[2], op[3]) <= 2.0 then
                    st.data.infected[player.id] = true
                    st.data.last_infect_t = 0
                    players.broadcast("[EVENT] " .. player.name .. " заражён! [INF]")
                    break
                end
            end
        end
    end,
    on_tick = function(st, dt)
        st.data.last_infect_t = (st.data.last_infect_t or 0) + dt
        local all = players.all()
        local clean = 0
        local last_clean = nil
        for i = 1, #all do
            if not st.data.infected[all[i].id] then
                clean = clean + 1
                last_clean = all[i].id
            end
        end
        if clean == 0 then
            finish_event("infected_all", nil)
        elseif clean == 1 and (st.data.last_infect_t or 0) >= 60000 then
            finish_event("infected_last", last_clean)
        end
    end,
    finish = function(_st, reason, winner_pid)
        if reason == "infected_last" and winner_pid then
            local w = players.get(winner_pid)
            if w then
                local got = reward_for(w.uid, winner_pid, 10000)
                players.notify(winner_pid, "Выживший",
                    "Вы последний нетронутый! Награда: $" .. got)
                players.broadcast("[EVENT] Последний нетронутый: " .. w.name .. " (+$" .. got .. ")")
                return winner_pid
            end
        elseif reason == "infected_all" then
            players.broadcast("[EVENT] Заразил всех! Заражённые делят приз.")
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "supply_drop", name = "Сброс припасов", kind = "auto", duration = 300,
    -- Самолёт сбрасывает 5 ящиков; кто первым донёс ящик в хаб —
    -- inventory.add("supply") + $8,000.
    setup = function(st)
        local ps = pois()
        st.data.crates = {}
        for i, c in ipairs(ps.supply) do
            st.data.crates[i] = { x = c.x, y = c.y, z = c.z, taken = false, carrier = nil }
        end
        local all = players.all()
        for i = 1, #all do
            vehicles.spawn(all[i].id, "plane", ps.sky.x, ps.sky.y, ps.sky.z)
        end
        players.broadcast("[EVENT] Самолёт сбросил 5 ящиков! Донесите первый в дом Джейсона.")
    end,
    update = function(st, player, x, y, z)
        local hx, hy, hz = get_hub()
        for _, crate in ipairs(st.data.crates or {}) do
            if crate.carrier == player.id then
                if dist(x, y, z, hx, hy, hz) <= 10.0 then
                    crate.taken = true
                    crate.carrier = nil
                    pcall(inventory.add, player.uid, "supply", "Ящик припасов", 1)
                    local got = reward_for(player.uid, player.id, 8000)
                    players.notify(player.id, "Припасы доставлены",
                        "Ящик в хабе! Награда: $" .. got)
                    players.broadcast("[EVENT] " .. player.name ..
                        " первым донёс ящик в хаб! (+$" .. got .. ")")
                    finish_event("supply_done", player.id)
                    return
                end
            elseif not crate.taken and not crate.carrier and
                   dist(x, y, z, crate.x, crate.y, crate.z) <= 8.0 then
                crate.carrier = player.id
                players.chat(player.id, "[EVENT] Вы подобрали ящик — несите в дом Джейсона!")
            end
        end
    end,
    finish = function(_st, reason, _winner)
        if reason == "timeout" then
            players.broadcast("[EVENT] Время вышло — ящики остались на карте.")
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "blackout", name = "Блэкаут", kind = "auto", duration = 240,
    changes_world = true,
    -- world.set_time(0,0) + погода night; найти 3 фонаря-пропа и принести в хаб.
    setup = function(st)
        local ps = pois()
        st.data.lamps = {}
        st.data.delivered = 0
        for i, l in ipairs(ps.lantern) do
            st.data.lamps[i] = { x = l.x, y = l.y, z = l.z, taken = false, carrier = nil }
        end
        pcall(world.set_time, 0, 0)
        pcall(world.set_weather, "night")
        players.broadcast("[EVENT] БЛЭКАУТ! Найдите 3 фонаря и отнесите их в дом Джейсона.")
    end,
    update = function(st, player, x, y, z)
        local hx, hy, hz = get_hub()
        for _, lamp in ipairs(st.data.lamps or {}) do
            if lamp.carrier == player.id then
                if dist(x, y, z, hx, hy, hz) <= 10.0 then
                    lamp.taken = true
                    lamp.carrier = nil
                    st.data.delivered = st.data.delivered + 1
                    local got = reward_for(player.uid, player.id, 3000)
                    players.notify(player.id, "Фонарь доставлен",
                        "Доставлено " .. st.data.delivered .. "/3. Награда: $" .. got)
                    if st.data.delivered >= 3 then
                        finish_event("blackout_done", nil)
                    end
                    return
                end
            elseif not lamp.taken and not lamp.carrier and
                   dist(x, y, z, lamp.x, lamp.y, lamp.z) <= 8.0 then
                lamp.carrier = player.id
                players.chat(player.id, "[EVENT] Фонарь в руках — несите в хаб!")
            end
        end
    end,
    finish = function(st, _reason, _winner)
        players.broadcast("[EVENT] Блэкаут окончен: доставлено фонарей " ..
            tostring(st.data.delivered or 0) .. "/3. Свет возвращается.")
        return nil
    end,
}

-- ------------------------------ Хаос-ивенты за донат (§4.4 п.13–19) ----------
-- Запуск: только /event у admin+ или вебхук доната /eventwebhook <token> <name>.
-- В очередь авто-ивентов НЕ ставятся.
EVENTS[#EVENTS + 1] = {
    id = "meteor_rain", name = "Метеоритный дождь", kind = "chaos", duration = 120,
    -- 20 падающих «метеоритов» (взрыв-синк через аддон) за 2 мин; выжившие — $10,000.
    setup = function(st)
        st.data.meteor_t = 0
        st.data.meteors = 0
        players.broadcast("[EVENT] НЕБО ГОРИТ: метеоритный дождь! Продержитесь 2 минуты.")
    end,
    on_tick = function(st, dt)
        st.data.meteor_t = st.data.meteor_t + dt
        if st.data.meteor_t >= 6000 then
            st.data.meteor_t = st.data.meteor_t - 6000
            st.data.meteors = st.data.meteors + 1
            players.broadcast("[EVENT] Метеорит #" .. st.data.meteors ..
                " упал рядом с игроками!")
        end
    end,
    finish = function(_st, reason, _winner)
        if reason == "timeout" then
            local all = players.all()
            for i = 1, #all do
                local got = reward_for(all[i].uid, all[i].id, 10000)
                players.notify(all[i].id, "Выживание", "Метеоритный дождь: $" .. got)
            end
            players.broadcast("[EVENT] Выжившие при метеоритном дожде: по $" .. 10000)
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "slippery_roads", name = "Скользкие дороги", kind = "chaos", duration = 180,
    changes_world = true,
    -- Эмуляция (§4.4 п.14): дождь + ночь, фоновый трафик отключён (синк аддоном).
    setup = function(_st)
        pcall(world.set_weather, "rain")
        pcall(world.set_time, 0, 0)
        players.broadcast("[EVENTFLAG] traffic_off on")
        players.broadcast("[EVENT] Скользкие дороги: дождь, ночь, пустые улицы. Удачи!")
    end,
    finish = function(_st, _reason, _winner)
        players.broadcast("[EVENTFLAG] traffic_off off")
        players.broadcast("[EVENT] Дороги снова сухие — скользящий режим выключен.")
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "low_gravity", name = "Низкая гравитация", kind = "chaos", duration = 180,
    -- Синк world_gravity-флага аддоном для всех клиентов (§4.4 п.15).
    setup = function(_st)
        players.broadcast("[EVENTFLAG] lowgrav on")
        players.broadcast("[EVENT] Гравитация снижена — прыгайте выше домов!")
    end,
    finish = function(_st, _reason, _winner)
        players.broadcast("[EVENTFLAG] lowgrav off")
        players.broadcast("[EVENT] Гравитация нормализована.")
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "car_explosions", name = "Случайный взрыв авто", kind = "chaos", duration = 150,
    -- Каждые 30 с 1 случайное авто игрока детонирует (аддон-действие);
    -- выжившие получают утешительные $2,000.
    setup = function(st)
        st.data.boom_t = 0
        st.data.booms = 0
        players.broadcast("[EVENT] ВНИМАНИЕ: на дорогах заминированные авто! Каждые 30 с что-то взорвётся.")
    end,
    on_tick = function(st, dt)
        st.data.boom_t = st.data.boom_t + dt
        if st.data.boom_t >= 30000 then
            st.data.boom_t = st.data.boom_t - 30000
            local all = players.all()
            if #all > 0 then
                local victim = all[math.random(#all)]
                st.data.booms = st.data.booms + 1
                players.chat(victim.id, "[EVENT] Ваша машина детонировала!")
                players.broadcast("[EVENT] Взрыв #" .. st.data.booms ..
                    ": авто игрока " .. victim.name .. " уничтожено!")
            end
        end
    end,
    finish = function(_st, reason, _winner)
        if reason == "timeout" then
            local all = players.all()
            for i = 1, #all do
                local got = reward_for(all[i].uid, all[i].id, 2000)
                players.notify(all[i].id, "Утешительный приз", "Выжившие: $" .. got)
            end
            players.broadcast("[EVENT] Взрывы окончились: выжившим по $" .. 2000)
        end
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "supercarsforall", name = "Раздача суперкаров всем", kind = "chaos", duration = 300,
    -- vehicles.spawn каждому рандомный суперкар на 5 мин (в гараж НЕ пишется).
    setup = function(st)
        st.data.models = {}
        local all = players.all()
        for i = 1, #all do
            local model = SUPER_CARS[math.random(#SUPER_CARS)]
            st.data.models[all[i].id] = model
            vehicles.spawn(all[i].id, model,
                all[i].x or 0, all[i].y or 0, all[i].z or 0)
        end
        players.broadcast("[EVENT] Дарим суперкары! Катайтесь 5 минут — потом они исчезнут.")
    end,
    finish = function(_st, _reason, _winner)
        players.broadcast("[EVENT] Суперкары исчезли — в гаражи не записаны, как и договаривались.")
        return nil
    end,
}

EVENTS[#EVENTS + 1] = {
    id = "storm", name = "Шторм и гроза", kind = "chaos", duration = 240,
    changes_world = true,
    -- world.set_weather("storm") + гром; на каждый гром — вспышка-взрыв вдали.
    setup = function(st)
        st.data.thunder_t = 0
        pcall(world.set_weather, "storm")
        players.broadcast("[EVENT] ШТОРМ: атмосфера для RP-стрима — держитесь подальше от окон!")
    end,
    on_tick = function(st, dt)
        st.data.thunder_t = st.data.thunder_t + dt
        if st.data.thunder_t >= 15000 then
            st.data.thunder_t = st.data.thunder_t - 15000
            players.broadcast("[EVENT] Гром! Вдалеке вспыхнул световой разряд.")
        end
    end,
    finish = function(_st, _reason, _winner)
        players.broadcast("[EVENT] Шторм утих — небо проясняется.")
        return nil
    end,
}

-- ------------------------------ Сборка реестра --------------------------------
for _, def in ipairs(EVENTS) do
    EVENTS_BY_ID[def.id] = def
    if def.kind == "auto" then
        AUTO_EVENTS[#AUTO_EVENTS + 1] = def
    end
end

local function pick_auto_event()
    return AUTO_EVENTS[math.random(#AUTO_EVENTS)]
end

-- Таймер следующего авто-ивента: random(15..20 мин) (§4.4).
local function random_gap()
    return GAP_MIN_MS + math.random(GAP_MAX_MS - GAP_MIN_MS)
end

-- ------------------------------ Диспетчер (§4.4 «Механика») -------------------
-- Таймер идёт только при ≥MIN_PLAYERS онлайн; за TEASE_MS — тизер
-- (скрыт от /streammode); при нуле — старт выбранного ивента.
local function online_count()
    return #players.all()
end

-- ------------------------------ Очередь force (adminq API / донат) ------------
-- leonida-core кладёт сюда {id, ts} из админ-команд API (/admin/action event);
-- диспетчер снимает по одному элементу и запускает ивент через start_event.
-- При активном ивенте элемент не теряется — повторная попытка на следующем тике.
local function handle_force_queue()
    local q = db.get(NS_STATE, "force")
    if type(q) ~= "table" or #q == 0 then
        return 0
    end
    if active then
        return 0 -- ивент идёт: очередь ждёт, элемент не теряется
    end
    local item = table.remove(q, 1)
    db.set(NS_STATE, "force", q)
    if type(item) ~= "table" or item.id == nil then
        return 0
    end
    local ok, err = start_event(tostring(item.id), "api")
    if not ok then
        server.log("[events] force-ивент отклонён: " .. tostring(err))
    end
    return ok and 1 or 0
end

local function handle_tick(dt_ms)
    dt_ms = tonumber(dt_ms) or 0
    -- Очередь force (adminq API / донат-ивент) обрабатывается ДО паузы «мало
    -- игроков»: админ-запуск должен срабатывать всегда (ручной запуск как /event).
    handle_force_queue()
    if active then
        active.elapsed = active.elapsed + dt_ms
        if active.def.on_tick then
            local ok, err = pcall(active.def.on_tick, active, dt_ms)
            if not ok then
                server.log("[events] on_tick error (" .. active.id .. "): " .. tostring(err))
            end
        end
        if active and active.elapsed >= active.def.duration * 1000 then
            finish_event("timeout", nil)
            next_in_ms = random_gap()
            teaser_pick, teaser_on = nil, false
        end
        return
    end
    if next_in_ms == nil then
        next_in_ms = random_gap()
    end
    if online_count() < MIN_PLAYERS then
        return -- таймер на паузе: мало игроков
    end
    next_in_ms = next_in_ms - dt_ms
    if next_in_ms <= TEASE_MS and not teaser_on then
        teaser_on = true
        teaser_pick = teaser_pick or pick_auto_event()
        event_chat("[EVENT] Через минуту: " .. teaser_pick.name, true)
    end
    if next_in_ms <= 0 then
        local def = teaser_pick or pick_auto_event()
        teaser_pick, teaser_on = nil, false
        next_in_ms = random_gap()
        if online_count() >= MIN_PLAYERS then
            start_event(def.id, "auto")
        end
    end
end

-- ------------------------------ Хуки сервера ----------------------------------
local function handle_player_join(player, _is_new)
    if active then
        players.chat(player.id, "[EVENT] Сейчас идёт: " .. active.name ..
            " (ещё ~" .. math.max(active.def.duration - math.floor(active.elapsed / 1000), 0) ..
            "с). Подробности — в общем чате.")
    end
end

local function handle_player_move(player, x, y, z, _heading)
    if not active then return end
    active.data.pos = active.data.pos or {}
    active.data.pos[player.id] = { x, y, z }
    if active.def.update then
        local ok, err = pcall(active.def.update, active, player, x, y, z)
        if not ok then
            server.log("[events] update error (" .. active.id .. "): " .. tostring(err))
        end
    end
end

local function handle_player_death(player, killer_id)
    if active and active.def.on_death then
        local ok, err = pcall(active.def.on_death, active, player, killer_id)
        if not ok then
            server.log("[events] on_death error (" .. active.id .. "): " .. tostring(err))
        end
    end
end

local function handle_player_leave(player, _reason)
    if not active then return end
    if active.data.pos then active.data.pos[player.id] = nil end
    -- Дерби: ушедший игрок выбывает (переиспользуем on_death-логику).
    if active.def.id == "derby" and active.def.on_death then
        pcall(active.def.on_death, active, player, nil)
        if not active then return end  -- on_death мог завершить ивент
    end
    -- Заражение: если ушёл заражённый — выбираем нового; если никого — финиш.
    if active.def.id == "infected" and active.data.infected and
       active.data.infected[player.id] then
        active.data.infected[player.id] = nil
        local inf = 0
        for _, v in pairs(active.data.infected) do
            if v then inf = inf + 1 end
        end
        if inf == 0 then
            finish_event("infected_left", nil)
        else
            local all = players.all()
            local candidates = {}
            for i = 1, #all do
                if all[i].id ~= player.id and not active.data.infected[all[i].id] then
                    candidates[#candidates + 1] = all[i]
                end
            end
            if #candidates > 0 then
                local nxt = candidates[math.random(#candidates)]
                active.data.infected[nxt.id] = true
                players.broadcast("[EVENT] Заражённый вышел — новый [INF]: " .. nxt.name)
            end
        end
    end
end
-- ------------------------------ Роли (общий KV с leonida-core) -----------------
local NS_ROLES = "leonida_roles"
local ROLE_LEVELS = { player = 0, vip = 1, moder = 2, admin = 3, creator = 4 }

local function role_level(uid)
    local r = db.get(NS_ROLES, uid) or "player"
    return ROLE_LEVELS[r] or 1
end

local function is_admin(player)
    return role_level(player.uid) >= ROLE_LEVELS.admin
end

-- ------------------------------ Команды (§4.4) --------------------------------
local commands_table = {}
local COMMAND_USAGES = {}

-- /event <id> — ручной запуск ЛЮБОГО ивента (admin+; хаос включительно).
COMMAND_USAGES.event = "Запустить ивент: /event <id> (список — /eventlist)"
commands_table.event = function(player, args)
    if not is_admin(player) then
        players.chat(player.id, "Команда недоступна: нужна роль admin+."); return
    end
    local id = args and args[1]
    if not id then
        players.chat(player.id, "Использование: /event <id> (список — /eventlist)"); return
    end
    if active then
        players.chat(player.id, "Ивент уже идёт: " .. active.name); return
    end
    local ok, err = start_event(id, "admin:" .. tostring(player.name))
    if not ok then
        players.chat(player.id, "Не удалось запустить ивент: " .. tostring(err))
    end
end

-- /eventlist — каталог ивентов + текущее состояние диспетчера (всем).
COMMAND_USAGES.eventlist = "Список ивентов и текущий статус: /eventlist"
commands_table.eventlist = function(player, _args)
    local lines = { "LeonidaNet events v" .. VERSION .. " (" .. #EVENTS .. " шт.):" }
    for _, def in ipairs(EVENTS) do
        local mark = (active and active.id == def.id) and "  [АКТИВЕН]" or ""
        lines[#lines + 1] = "  " .. def.id .. " — " .. def.name ..
            " (" .. def.duration .. "с, " .. def.kind .. ")" .. mark
    end
    if active then
        local left = math.max(active.def.duration - math.floor(active.elapsed / 1000), 0)
        lines[#lines + 1] = "Сейчас идёт: " .. active.name .. ", осталось ~" .. left .. "с"
    elseif next_in_ms then
        lines[#lines + 1] = "Следующий авто-ивент через ~" .. math.ceil(next_in_ms / 1000) .. "с"
    end
    players.chat(player.id, table.concat(lines, "\n"))
end

-- /eventstop — досрочно остановить текущий ивент (admin+).
COMMAND_USAGES.eventstop = "Остановить текущий ивент: /eventstop"
commands_table.eventstop = function(player, _args)
    if not is_admin(player) then
        players.chat(player.id, "Команда недоступна: нужна роль admin+."); return
    end
    if not active then
        players.chat(player.id, "Сейчас нет активного ивента."); return
    end
    finish_event("admin_stop", nil)
    next_in_ms = random_gap()
    teaser_pick, teaser_on = nil, false
end

-- /eventwebhook <token> <name> — запуск ивента внешним ботом донатов
-- (tools/donate_webhook.py, DonationAlerts → сервер как игрок-клиент).
-- Токен регистрируется первым вызовом admin+ и хранится в KV events:webhook_token.
COMMAND_USAGES.eventwebhook = "(системная) /eventwebhook <token> <id>"
commands_table.eventwebhook = function(player, args)
    local token, name = args and args[1], args and args[2]
    if not token or not name then
        players.chat(player.id, "Использование: /eventwebhook <token> <id ивента>"); return
    end
    local saved = db.get(NS_STATE, "webhook_token")
    if not saved or saved == "" or saved == false then
        if not is_admin(player) then
            players.chat(player.id, "Токен вебхука не зарегистрирован на сервере."); return
        end
        db.set(NS_STATE, "webhook_token", token)
        players.chat(player.id, "Токен вебхука зарегистрирован.")
    elseif token ~= saved then
        players.chat(player.id, "Неверный токен вебхука."); return
    end
    if active then
        players.chat(player.id, "Ивент уже идёт: " .. active.name); return
    end
    local ok, err = start_event(name, "webhook")
    if not ok then
        players.chat(player.id, "Не удалось запустить ивент: " .. tostring(err))
    end
end

-- ------------------------------ Экспорт модуля --------------------------------
local Events = {
    version = VERSION,
    namespaces = { state = NS_STATE, pois = NS_POIS, stream = NS_STREAM,
                   hubs = NS_HUBS, roles = NS_ROLES },
    balance = { min_players = MIN_PLAYERS, gap_min_ms = GAP_MIN_MS,
                gap_max_ms = GAP_MAX_MS, teaser_ms = TEASE_MS,
                daily_cap = DAILY_REWARD_CAP, log_limit = LOG_LIMIT },
    events = EVENTS, by_id = EVENTS_BY_ID, auto = AUTO_EVENTS,
    -- ядро логики (прямые вызовы в тестах)
    start_event = start_event, finish_event = finish_event,
    reward_for = reward_for, event_chat = event_chat,
    random_gap = random_gap, pick_auto_event = pick_auto_event,
    role_level = role_level, is_admin = is_admin,
    handle_force_queue = handle_force_queue,
    -- обработчики событий сервера
    on_player_join = handle_player_join,
    on_player_leave = handle_player_leave,
    on_player_move = handle_player_move,
    on_player_death = handle_player_death,
    on_tick = handle_tick,
    -- команды
    commands = commands_table,
    command_usages = COMMAND_USAGES,
    -- тест-хуки диспетчера
    get_active = function() return active end,
    get_next_in_ms = function() return next_in_ms end,
    set_next_in_ms = function(v) next_in_ms = v end,
    get_teaser = function() return teaser_pick, teaser_on end,
    reset_state = function()
        active, next_in_ms, teaser_pick, teaser_on = nil, nil, nil, false
    end,
}

if __LEONIDA_TEST_MODE then
    return Events
end

-- ------------------------------ Боевая проводка -------------------------------
for name, fn in pairs(commands_table) do
    commands.register(name, COMMAND_USAGES[name] or ("/" .. name), fn)
end

on("playerJoin", handle_player_join)
on("playerLeave", handle_player_leave)
on("playerMove", handle_player_move)
on("playerDeath", handle_player_death)
on("tick", handle_tick)

local cmd_count = 0
for _ in pairs(commands_table) do cmd_count = cmd_count + 1 end
server.log("[leonida-events] Загружен v" .. VERSION ..
    " (ивентов: " .. #EVENTS .. ", команд: " .. cmd_count .. ")")