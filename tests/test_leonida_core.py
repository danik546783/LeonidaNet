"""tests/test_leonida_core.py — юнит-тесты Lua 5.4-логики ресурса resources/leonida-core.

Запускают НАСТОЯЩИЙ server.lua через lupa (Lua 5.4) с заглушками API
(on/players/db/commands/world/vehicles/inventory/server) по синтаксису из
_ref_repos/menyoo-dx12/docs/LUA_SCRIPTING.md.

Запуск:
  python -m pytest tests/test_leonida_core.py
(lupa ставится в .pytest_deps — так же, как pytest; см. AGENTS.md)
"""

from __future__ import annotations

import sys
import time
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / ".pytest_deps"))

try:
    from lupa import lua54 as _lua54
except ImportError:  # pragma: no cover
    pytest.skip("lupa (Lua 5.4) не установлен в .pytest_deps", allow_module_level=True)

SERVER_LUA = ROOT / "resources" / "leonida-core" / "server.lua"
RESOURCE_TOML = ROOT / "resources" / "leonida-core" / "resource.toml"

HEX_HWID = "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6"
HEX_HWID_2 = "0123456789abcdef0123456789abcdef"

# ---------------------------------------------------------------------------
# Заглушки API menyoo-server (in-memory db/players/commands + журналы вызовов)
# ---------------------------------------------------------------------------

STUB_PRELUDE = r"""
_T = {}

_STUB = {
    events = {},
    commands = {},
    cmd_names = {},
    db = {},
    players = {},
    money = {},
    logs = {
        chats = {}, notifies = {}, broadcasts = {}, kicks = {}, bans = {},
        teleports = {}, spawns = {}, server = {}, weather = {}, times = {},
    },
}

function _T.push(list, entry) list[#list + 1] = entry end

-- Вызов Lua-функции со всеми возвращаемыми значениями -> массив.
function _T.call(fn, ...)
    return { fn(...) }
end

function on(event, fn) _STUB.events[event] = fn end

players = {
    all = function()
        local t = {}
        for _, p in pairs(_STUB.players) do t[#t + 1] = p end
        table.sort(t, function(a, b) return a.id < b.id end)
        return t
    end,
    get = function(id) return _STUB.players[id] end,
    notify = function(id, title, body)
        _T.push(_STUB.logs.notifies, { id = id, title = title, body = body })
    end,
    chat = function(id, text)
        _T.push(_STUB.logs.chats, { id = id, text = text })
    end,
    broadcast = function(text)
        _T.push(_STUB.logs.broadcasts, { text = text })
    end,
    teleport = function(id, x, y, z)
        _T.push(_STUB.logs.teleports, { id = id, x = x, y = y, z = z })
    end,
    get_money = function(id)
        local m = _STUB.money[id]
        if m then return m[1], m[2] end
        return 0, 0
    end,
    set_money = function(id, cash, bank) _STUB.money[id] = { cash, bank } end,
    give_money = function(id, delta)
        local m = _STUB.money[id] or { 0, 0 }
        m[1] = m[1] + delta
        _STUB.money[id] = m
    end,
    kick = function(id, reason)
        _T.push(_STUB.logs.kicks, { id = id, reason = reason })
        _STUB.players[id] = nil
    end,
    ban = function(id, reason)
        _T.push(_STUB.logs.bans, { id = id, reason = reason })
        _STUB.players[id] = nil
    end,
}

db = {
    get = function(ns, key)
        local t = _STUB.db[ns]
        if not t then return nil end
        return t[key]
    end,
    set = function(ns, key, value)
        _STUB.db[ns] = _STUB.db[ns] or {}
        _STUB.db[ns][key] = value
    end,
}

commands = {
    register = function(name, usage, fn)
        _STUB.commands[name] = { usage = usage, fn = fn }
        _STUB.cmd_names[#_STUB.cmd_names + 1] = name
    end,
    list = function()
        local t = {}
        for name, e in pairs(_STUB.commands) do
            t[#t + 1] = { name = name, usage = e.usage }
        end
        return t
    end,
}

local WEATHER_OK = {
    clear = 1, extrasunny = 2, clouds = 3, overcast = 4,
    rain = 5, thunder = 6, foggy = 7, snow = 8, storm = 9, night = 10,
    clearing = 11, xmas = 12, snowlight = 13,
}

world = {
    set_weather = function(name)
        local idx = WEATHER_OK[name]
        if not idx then error("unknown weather: " .. tostring(name)) end
        _T.push(_STUB.logs.weather, { name = name, idx = idx })
        return idx
    end,
    set_time = function(h, m)
        _T.push(_STUB.logs.times, { h = h, m = m })
        return h, m
    end,
}

vehicles = {
    spawn = function(id, model, x, y, z, heading)
        _T.push(_STUB.logs.spawns,
            { id = id, model = model, x = x, y = y, z = z, heading = heading })
    end,
    list = function(_uid) return {} end,
    give = function(_uid, model, plate)
        return { veh_uid = "veh-1", plate = plate or "LN-001", model_hash = model }
    end,
}

inventory = {
    list = function(_uid) return {} end,
    count = function(_uid, _item) return 0 end,
    add = function(_uid, _item, _label, qty) return qty end,
    remove = function(_uid, _item, _qty) return false end,
}

server = {
    log = function(msg) _T.push(_STUB.logs.server, { msg = msg }) end,
    info = function()
        return { name = "test", max_players = 8, player_count = 0, version = "test" }
    end,
}
"""

# ---------------------------------------------------------------------------
# Обвязка тестового окружения
# ---------------------------------------------------------------------------

class Env:
    """Lua 5.4 runtime + заглушки API + загруженный Core (тест-режим)."""

    def __init__(self, test_mode: bool = True):
        self.lua = _lua54.LuaRuntime()
        self.lua.execute(STUB_PRELUDE)
        g = self.lua.globals()
        g["_SRC"] = SERVER_LUA.read_text(encoding="utf-8")
        if test_mode:
            g["__LEONIDA_TEST_MODE"] = True
            self.core = self.lua.eval('assert(load(_SRC, "server.lua"))()')
        else:
            self.lua.execute('assert(load(_SRC, "server.lua"))()')
            self.core = None

    # --- доступ к заглушкам -------------------------------------------------
    def stub(self):
        return self.lua.globals()["_STUB"]

    def logs(self, name):
        return _lua_entries(self.stub().logs[name])

    def chats(self, pid=None):
        out = [(e["id"], e["text"]) for e in self.logs("chats")]
        return [x for x in out if pid is None or x[0] == pid]

    def kicks(self):
        return [(e["id"], e["reason"]) for e in self.logs("kicks")]

    def bans(self):
        return [(e["id"], e["reason"]) for e in self.logs("bans")]

    def teleports(self, pid=None):
        out = [(e["id"], e["x"], e["y"], e["z"]) for e in self.logs("teleports")]
        return [x for x in out if pid is None or x[0] == pid]

    def spawns(self):
        return [(e["id"], e["model"]) for e in self.logs("spawns")]

# --- хелперы ------------------------------------------------------------
    def _wstate(self):
        """Прямой доступ к Lua-таблице weather_state (мутируется in place)."""
        if not hasattr(self, "_wst"):
            self._wst = self.lua.eval("_CORE.weather_state")
        return self._wst

    def wset(self, key, value):
        self._wstate()[key] = value

    def wget(self, key):
        return self._wstate()[key]

    @staticmethod
    def _is_tablelike(v):
        return isinstance(v, dict)

    def _to_lua(self, v):
        """Рекурсивная конвертация dict/list в Lua-таблицы (для db_set)."""
        if isinstance(v, dict):
            t = self.lua.eval("{}")
            for k, val in v.items():
                t[k] = self._to_lua(val)
            return t
        if isinstance(v, (list, tuple)):
            t = self.lua.eval("{}")
            for i, val in enumerate(v, 1):
                t[i] = self._to_lua(val)
            return t
        return v

    def db_set(self, ns, key, value):
        g = self.lua.globals()
        g["_A_NS"], g["_A_KEY"], g["_A_VAL"] = ns, key, self._to_lua(value)
        self.lua.execute(
            '_STUB.db[_A_NS] = _STUB.db[_A_NS] or {}; _STUB.db[_A_NS][_A_KEY] = _A_VAL'
        )

    def db_get(self, ns, key):
        t = self.stub().db[ns]
        return t[key] if t is not None else None

    def add_player(self, pid, uid, name, x=0.0, y=0.0, z=0.0):
        p = self.lua.table_from({"id": pid, "uid": uid, "name": name,
                                 "x": x, "y": y, "z": z})
        self.stub().players[pid] = p
        return p

    def join(self, pid, uid, name, is_new=False, x=0.0, y=0.0, z=0.0):
        p = self.add_player(pid, uid, name, x, y, z)
        self.core.on_player_join(p, is_new)
        return p

    def set_role(self, uid, role):
        self.db_set(self.core.namespaces["roles"], uid, role)

    def cmd(self, name, player, args):
        lua_args = self.lua.table_from(list(args))
        self.lua.globals()["_CMD_ARGS"] = lua_args
        fn = self.core.commands[name]
        self.lua.globals()["_CMD_FN"] = fn
        self.lua.globals()["_CMD_PL"] = player
        self.lua.execute('_CMD_FN(_CMD_PL, _CMD_ARGS)')

    def lua_core(self):
        """Сделать Core доступным как глобальная Lua-переменная _CORE."""
        self.lua.globals()["_CORE"] = self.core
        return self.lua.eval("_CORE")

    def online_rec(self, pid):
        return self.core.online_cache[pid]


def _lua_entries(t):
    out, i = [], 1
    while True:
        v = t[i]
        if v is None:
            break
        out.append(v)
        i += 1
    return out


@pytest.fixture()
def env():
    return Env()

# ---------------------------------------------------------------------------
# Ресурс и боевая проводка
# ---------------------------------------------------------------------------

def test_resource_toml_manifest():
    text = RESOURCE_TOML.read_text(encoding="utf-8")
    for key in ('name = "leonida-core"', 'entry = "server.lua"', "enabled = true"):
        assert key in text


def test_production_wiring_registers_events_and_commands():
    env = Env(test_mode=False)
    stub = env.stub()
    for event in ("playerJoin", "playerLeave", "playerMove", "chatMessage",
                  "playerDeath", "tick"):
        assert stub.events[event] is not None, f"событие {event} не зарегистрировано"
    registered = set(_lua_entries(stub.cmd_names))
    expected_cmds = {
        "help", "auth", "skin", "car", "tp_hub", "report", "pay", "balance",
        "money", "tp", "spectate", "warn", "kick", "mute", "freeze", "ban",
        "weather", "time", "givecash", "setrole", "vanish", "streammode",
        "votekick", "yes", "no", "testall",
        "duel", "accept_duel", "duel_cancel", "savecar", "mycar", "achievements",
        "snow", "forecast",
    }
    assert expected_cmds <= registered
    # usage-строки у всех ожидаемых команд непустые
    t = stub.commands
    for name in expected_cmds:
        assert t[name].usage


# ---------------------------------------------------------------------------
# Роли и HWID-античит
# ---------------------------------------------------------------------------

def test_role_levels_and_lookup(env):
    assert env.core.role_level("player") == 0
    assert env.core.role_level("vip") == 1
    assert env.core.role_level("moder") == 2
    assert env.core.role_level("admin") == 3
    assert env.core.role_level("creator") == 4
    assert env.core.role_level("unknown") == 0
    assert env.core.get_role("u-1") == "player"
    env.set_role("u-1", "moder")
    assert env.core.get_role("u-1") == "moder"
    p = env.lua.table_from({"id": 1, "uid": "u-1"})
    assert env.core.has_level(p, "moder")
    assert not env.core.has_level(p, "admin")


def test_hwid_ban_and_duplicate(env):
    hwid = HEX_HWID
    p1 = env.add_player(1, "u-1", "Jason_V")
    ok, err = env.core.verify_auth(p1, hwid, "tok")
    assert ok and err == "ok"
    assert env.db_get(env.core.namespaces["hwid_reg"], hwid) == "u-1"
    # дубликат HWID на другом uid — отклонён
    p2 = env.add_player(2, "u-2", "Tommy_C")
    ok, err = env.core.verify_auth(p2, HEX_HWID_2, "tok")
    assert ok and err == "ok"
    ok, err = env.core.verify_auth(env.add_player(3, "u-3", "Other_G"), hwid, "tok")
    assert not ok and err == "duplicate"
    # бан по HWID блокирует даже владельца
    env.db_set(env.core.namespaces["hwid_ban"], hwid, {"reason": "cheat"})
    ok, err = env.core.verify_auth(p1, hwid, "tok")
    assert not ok and err == "banned"


def test_hwid_guid_normalized(env):
    """HWID лаунчера — MachineGuid с дефисами: нормализуется в 32 hex (AGENTS §4.0)."""
    guid = "C3E06CA1-1F02-4DB6-AE92-EDA6F58CB2C4"
    canon = "c3e06ca11f024db6ae92eda6f58cb2c4"
    assert env.core.validate_hwid(guid) is True
    p1 = env.add_player(1, "u-1", "Jason_V")
    ok, err = env.core.verify_auth(p1, guid, "tok")
    assert ok and err == "ok"
    assert env.db_get(env.core.namespaces["hwid_reg"], canon) == "u-1"
    # тот же HWID (в любом регистре/с дефисами) на том же uid — не дубликат
    ok, err = env.core.verify_auth(env.add_player(2, "u-1", "Jason_V"), guid, "tok")
    assert ok and err == "ok"
    # другой uid с тем же HWID — duplicate
    ok, err = env.core.verify_auth(env.add_player(3, "u-3", "Tommy_C"), guid, "tok")
    assert not ok and err == "duplicate"


def test_join_applies_hwprofile_appearance(env):
    """Аддон пишет внешнийность в leonida_hwprofile по HWID — join применяет skin/weight/style."""
    ns = env.core.namespaces
    env.db_set(ns["profiles"], "u-1", {"hwid": HEX_HWID})
    env.db_set(ns["hwprofile"], HEX_HWID,
               {"nickname": "Jason_V", "skin_id": 81, "weight": 4, "style": 2})
    env.core.on_player_join(env.add_player(1, "u-1", "Jason_V"), False)
    prof = env.db_get(ns["profiles"], "u-1")
    assert prof["skin_id"] == 81 and prof["weight"] == 4 and prof["style"] == 2
    # skin вне группы роли (81 — civilian, player может) — для vip тоже ок;
    # эксклюзив (1) игроку не применяется
    env.db_set(ns["profiles"], "u-2", {"hwid": HEX_HWID_2})
    env.db_set(ns["hwprofile"], HEX_HWID_2, {"skin_id": 1, "weight": 3, "style": 3})
    env.core.on_player_join(env.add_player(2, "u-2", "Tommy_C"), False)
    prof2 = env.db_get(ns["profiles"], "u-2")
    assert prof2["skin_id"] is None


def test_tick_exports_online_status(env):
    """Каждые 5 с тик пишет leonida_online.status для VPS API (HTTP /status)."""
    ns = env.core.namespaces
    env.join(1, "u-1", "Jason_V")
    for _ in range(4):
        env.core.on_tick(1000)  # 4 с — ещё рано
    assert env.db_get(ns["online"], "status") is None
    env.core.on_tick(1000)      # 5-я секунда — экспорт
    st = env.db_get(ns["online"], "status")
    assert st is not None and st["count"] == 1
    assert st["players"][1]["uid"] == "u-1" and st["players"][1]["name"] == "Jason_V"


def test_zero_hwid_reserved_for_creator(env):
    """Нулевой HWID (32 нуля; бейдж «00000000») зарезервирован строго за creator."""
    zero = env.core.zero_hwid
    assert zero == "0" * 32
    assert env.core.validate_hwid(zero) is True
    # обычный игрок с нулевым HWID — отказ zero_hwid (на клиенте — кик)
    p = env.add_player(1, "u-1", "Jason_V")
    ok, err = env.core.verify_auth(p, zero, "tok")
    assert not ok and err == "zero_hwid"
    # creator — проходит (uid прописан в leonida_roles при деплое на VPS)
    env.set_role("u-1", "creator")
    ok, err = env.core.verify_auth(p, zero, "tok")
    assert ok and err == "ok"
    # вход игрока с нулевым HWID в профиле без прав создателя — кик при join
    env.set_role("u-2", "player")
    env.db_set(env.core.namespaces["profiles"], "u-2", {"hwid": zero})
    env.core.on_player_join(env.add_player(2, "u-2", "Tommy_C"), False)
    assert env.kicks() and "00000000" in env.kicks()[0][1]


def test_token_verify_flag(env):
    env.set_role("u-1", "player")
    ns = env.core.namespaces
    env.db_set(ns["cfg"], "token_verify_enabled", True)
    env.db_set(ns["api_token"], "u-1", "good-token")
    p = env.add_player(1, "u-1", "Jason_V")
    ok, err = env.core.verify_auth(p, HEX_HWID, "bad-token")
    assert not ok and err == "bad_token"
    ok, err = env.core.verify_auth(p, HEX_HWID, "good-token")
    assert ok and err == "ok"


def test_nickname_rules(env):
    assert env.core.validate_nickname("Jason_Stirling")
    assert not env.core.validate_nickname("Jo")            # короткий
    assert not env.core.validate_nickname("a" * 25)       # длинный
    assert not env.core.validate_nickname("Иван_П")       # не латиница
    assert env.core.is_reserved_name("Admin1", "player")
    assert env.core.is_reserved_name("creator_x", "moder")
    assert not env.core.is_reserved_name("Admin1", "admin")


def test_join_kicks_bad_nickname(env):
    p = env.add_player(1, "u-1", "bad nick!")
    env.core.on_player_join(p, False)
    kicks = env.kicks()
    assert len(kicks) == 1 and kicks[0][0] == 1
    assert env.online_rec(1) is None


def test_join_kicks_hwid_banned(env):
    ns = env.core.namespaces
    env.db_set(ns["profiles"], "u-1", {"hwid": HEX_HWID})
    env.db_set(ns["hwid_ban"], HEX_HWID, {"reason": "cheat"})
    env.core.on_player_join(env.add_player(1, "u-1", "Jason_V"), False)
    kicks = env.kicks()
    assert kicks and "HWID" in kicks[0][1]
    assert env.online_rec(1) is None

# ---------------------------------------------------------------------------
# Позиция и телепорты
# ---------------------------------------------------------------------------

def test_valid_coord_guard(env):
    assert env.core.valid_coord(1.0, 2.0, 3.0)
    assert not env.core.valid_coord(float("nan"), 0, 0)
    assert not env.core.valid_coord(1e9, 0, 0)
    assert not env.core.valid_coord("x", 0, 0)


def test_first_join_teleports_to_hub(env):
    env.db_set(env.core.namespaces["hubs"], "jason_house",
               {"x": 111.0, "y": 222.0, "z": 33.0})
    env.core.on_player_join(env.add_player(1, "u-1", "Jason_V", 5.0, 6.0, 7.0), True)
    tps = env.teleports(1)
    assert tps == [(1, 111.0, 222.0, 33.0)]
    # стартовые $5000 как freeroam-core (+$2500 ежедневный бонус первого входа)
    assert env.lua.eval('players.get_money(1)')[0] == 7500


def test_rejoin_restores_last_position(env):
    ns = env.core.namespaces
    env.db_set(ns["pos"], "u-1", {"x": 10.0, "y": 20.0, "z": 30.0, "heading": 90.0})
    env.core.on_player_join(env.add_player(1, "u-1", "Jason_V"), False)
    assert env.teleports(1) == [(1, 10.0, 20.0, 30.0)]


def test_leave_saves_position(env):
    env.join(1, "u-1", "Jason_V", x=1.5, y=2.5, z=3.5)
    env.core.on_player_leave(env.lua.globals()["players"].get(1), "quit")
    saved = env.db_get(env.core.namespaces["pos"], "u-1")
    assert (saved["x"], saved["y"], saved["z"]) == (1.5, 2.5, 3.5)
    assert env.online_rec(1) is None


def test_tick_autosave_accumulates(env):
    env.join(1, "u-1", "Jason_V", x=8.0, y=9.0, z=1.0)
    # 59 секунд тиков — ещё не сохраняем
    for _ in range(59):
        env.core.on_tick(1000)
    assert env.db_get(env.core.namespaces["pos"], "u-1") is None
    # один тик переполняет накопитель
    env.core.on_tick(2000)
    saved = env.db_get(env.core.namespaces["pos"], "u-1")
    assert saved and saved["x"] == 8.0


def test_move_anticheat_invalid_coords_teleports_home(env):
    env.db_set(env.core.namespaces["hubs"], "jason_house",
               {"x": 50.0, "y": 60.0, "z": 70.0})
    p = env.join(1, "u-1", "Jason_V")
    env.core.on_player_move(p, 1e9, 0, 0, 0)
    tps = env.teleports(1)
    assert tps[-1] == (1, 50.0, 60.0, 70.0)
    logs = [e["msg"] for e in env.logs("server")]
    assert any("anticheat" in m for m in logs)


def test_move_freeze_pins_position(env):
    env.join(1, "u-1", "Jason_V", x=5.0, y=5.0, z=5.0)
    env.db_set(env.core.namespaces["freeze"], "u-1",
               {"x": 1.0, "y": 2.0, "z": 3.0})
    p = env.lua.globals()["players"].get(1)
    env.core.on_player_move(p, 99.0, 99.0, 99.0, 0)
    assert env.teleports(1)[-1] == (1, 1.0, 2.0, 3.0)

# ---------------------------------------------------------------------------
# Скины и кулдаун транспорта
# ---------------------------------------------------------------------------

def test_skin_matrix(env):
    v = env.core.validate_skin
    # 81-350 — гражданские (player); 1 — эксклюзив (creator).
    ok, group, err = v("player", 81)
    assert ok and group == "civilian" and err == "ok"
    ok, group, _ = v("player", 30)
    assert not ok and group == "vip"
    ok, group, _ = v("player", 1)
    assert not ok and group == "exclusive"
    # Кумулятивная матрица: vip может и VIP-пак (26-80), и гражданских.
    ok, _, _ = v("vip", 50)
    assert ok
    ok, _, _ = v("vip", 100)
    assert ok
    ok, group, _ = v("vip", 50)
    assert group == "vip"
    ok, group, _ = v("moder", 15)
    assert ok and group == "gov"
    ok, group, _ = v("admin", 5)
    assert ok and group == "swat"
    ok, group, _ = v("creator", 1)
    assert ok and group == "exclusive"
    ok, group, err = v("creator", 999)
    assert not ok and err == "unknown"
    # admin не может эксклюзив (ID 1), creator может.
    ok, _, _ = v("admin", 1)
    assert not ok
    ok, _, _ = v("creator", 1)
    assert ok


def test_skin_command_persists(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("skin", p, ["30"])  # роль player → VIP-пак (26-80) запрещён
    assert env.db_get(env.core.namespaces["profiles"], "u-1") is None
    env.set_role("u-1", "vip")
    env.cmd("skin", p, ["50"])
    prof = env.db_get(env.core.namespaces["profiles"], "u-1")
    assert prof and prof["skin_id"] == 50 and prof["skin_group"] == "vip"


def test_weight_style_presets(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("weight", p, ["9"])  # вне диапазона 1-5 → отклонено
    assert env.db_get(env.core.namespaces["profiles"], "u-1") is None
    env.cmd("style", p, ["3"])
    prof = env.db_get(env.core.namespaces["profiles"], "u-1")
    assert prof and prof["cloth_style"] == 3
    env.cmd("weight", p, ["2"])
    prof = env.db_get(env.core.namespaces["profiles"], "u-1")
    assert prof and prof["weight"] == 2 and prof["cloth_style"] == 3


def test_car_pool_and_cooldown(env):
    pool = _lua_entries(env.core.car_pool_for("player"))
    assert "motorcycle" in pool and "supersport" not in pool
    vip_pool = _lua_entries(env.core.car_pool_for("vip"))
    assert "supersport" in vip_pool
    assert env.core.car_pool_for("admin") is None
    assert env.core.car_cooldown_secs == 300


def test_car_spawn_limits(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("car", p, [])
    assert env.spawns() == [(1, "motorcycle")]
    # лимит 1 авто — повторный спавн отклонён
    env.cmd("car", p, [])
    assert len(env.spawns()) == 1
    # кулдаун 5 минут
    chats = [t for _, t in env.chats() if "Кулдаун" in t or "лимит" in t]
    assert chats
    # admin спавнит что угодно и без кулдауна
    env.set_role("u-2", "admin")
    p2 = env.join(2, "u-2", "Mike_T")
    env.cmd("car", p2, ["tanker"])
    assert env.spawns()[-1] == (2, "tanker")
    env.cmd("car", p2, [])
    assert len(env.spawns()) == 3

# ---------------------------------------------------------------------------
# Модерация и creator-команды
# ---------------------------------------------------------------------------

def test_moder_permissions_gating(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("tp", p, ["2"])
    env.cmd("kick", p, ["2"])
    assert not env.kicks()
    env.cmd("warn", p, ["2", "spam"])
    chats = [t for _, t in env.chats()]
    assert any("Недостаточно прав" in t for t in chats)


def test_warn_counts_and_ban_flow(env):
    mod = env.join(1, "u-1", "Mike_T", )
    env.set_role("u-1", "moder")
    victim = env.join(2, "u-2", "Jason_V")
    env.cmd("warn", mod, ["2", "spam"])
    env.cmd("warn", mod, ["2", "spam"])
    assert env.db_get(env.core.namespaces["warn"], "u-2") == 2
    # mute
    env.cmd("mute", mod, ["2", "10"])
    mute = env.db_get(env.core.namespaces["mute"], "u-2")
    assert isinstance(mute, int) and mute > 0
    # muted chat скрыт
    env.lua.globals()["players"][2] = victim
    assert env.core.on_chat_message(victim, "hi") is False
    # admin ban по uid + hwid
    env.set_role("u-1", "admin")
    env.cmd("ban", mod, ["u-2", HEX_HWID, "cheat"])
    bans = env.bans()
    assert bans and bans[0][0] == 2
    assert env.db_get(env.core.namespaces["hwid_ban"], HEX_HWID) is not None
    # позиция жертвы сохранена перед баном
    assert env.db_get(env.core.namespaces["pos"], "u-2") is not None


def test_creator_commands(env):
    cr = env.join(1, "u-1", "Jason_V")
    env.set_role("u-1", "creator")
    # setrole
    env.cmd("setrole", cr, ["u-2", "vip"])
    assert env.db_get(env.core.namespaces["roles"], "u-2") == "vip"
    env.cmd("setrole", cr, ["u-2", "superadmin"])
    assert env.db_get(env.core.namespaces["roles"], "u-2") == "vip"
    # vanish (toggle)
    env.cmd("vanish", cr, [])
    assert env.db_get(env.core.namespaces["vanish"], "u-1") is True
    env.cmd("vanish", cr, [])
    assert env.db_get(env.core.namespaces["vanish"], "u-1") is False
    # streammode скрывает служебные сообщения
    env.cmd("streammode", cr, [])
    assert env.db_get(env.core.namespaces["stream"], "u-1") is True
    # новый игрок заходит — его join-broadcast не должен дойти до u-1 (streammode)
    other = env.add_player(2, "u-2", "Tommy_C")
    env.core.on_player_join(other, False)
    to_cr = [t for pid, t in env.chats() if pid == 1]
    assert not any("Tommy_C зашёл" in t for t in to_cr)
    # non-creator заблокирован
    env.set_role("u-3", "player")
    p3 = env.join(3, "u-3", "Tommy_C")
    env.cmd("setrole", p3, ["u-1", "admin"])
    assert env.db_get(env.core.namespaces["roles"], "u-1") == "creator"


def test_streammode_hides_service_broadcasts(env):
    ns = env.core.namespaces
    env.db_set(ns["stream"], "u-2", True)
    p1 = env.join(1, "u-1", "Jason_V")   # join → broadcast "зашёл"
    p2 = env.add_player(2, "u-2", "Tommy_C")
    env.core.on_player_join(p2, False)   # broadcast должен дойти только до 1
    joins = [(pid, t) for pid, t in env.chats() if "зашёл" in t]
    # u-2 со streammode не получил служебное сообщение (ни о себе, ни о других)
    assert len(joins) == 2
    assert all(pid == 1 for pid, _ in joins)


def test_weather_and_time_admin(env):
    admin = env.join(1, "u-1", "Mike_T")
    env.set_role("u-1", "admin")
    env.cmd("weather", admin, ["rain"])
    env.cmd("time", admin, ["18"])
    env.cmd("weather", admin, ["badweather"])
    env.cmd("time", admin, ["25"])
    weather = [(e["name"], e["idx"]) for e in env.logs("weather")]
    assert weather == [("rain", 5), ("rain", 5)]  # badweather не применялся
    times = [(e["h"], e["m"]) for e in env.logs("times")]
    # apply_weather всегда пишет текущие часы (12:00 по умолчанию), затем /time 18
    assert times[-1] == (18, 0) and times[0] == (12, 0)
    assert env.core.weather_state.hour == 18 and env.core.weather_state.minute == 0


def test_weather_broadcast_line_format(env):
    """Протокольная строка WEATHER <type> <hour> <minute> рассылается всем."""
    env.lua_core()
    admin = env.join(1, "u-1", "Mike_T")
    env.set_role("u-1", "admin")
    env.cmd("weather", admin, ["storm"])  # неизвестный тип — Usage, без записи
    env.lua.execute('_CORE.weather_state.hour, _CORE.weather_state.minute = 7, 5')
    env.lua.execute('_CORE.apply_weather(true)')
    lines = [e["text"] for e in env.logs("broadcasts")]
    assert lines and lines[-1] == "WEATHER EXTRASUNNY 7 5"


def test_snow_toggles_xmas(env):
    """/snow: XMAS <-> EXTRASUNNY, цикл Frozen в зимнем режиме, права admin+."""
    env.lua_core()
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("snow", p, [])
    assert "Недостаточно прав" in [t for _, t in env.chats(pid=1)][-1]
    env.set_role("u-1", "admin")
    env.cmd("snow", p, [])
    names = [(e["name"], e["idx"]) for e in env.logs("weather")]
    assert ("xmas", 12) in names
    # winter-флаг читается через прямой доступ к Lua-таблице
    assert env.wget("winter") is True
    assert env.wget("wtype") == "XMAS"
    assert env.lua.eval('_CORE.current_weather_name()') == "XMAS"
    # повторный вызов — возврат к циклу (EXTRASUNNY)
    env.cmd("snow", p, [])
    assert env.wget("winter") is False
    assert env.wget("wtype") is None
    names = [(e["name"], e["idx"]) for e in env.logs("weather")]
    assert names[-1] == ("extrasunny", 2)


def test_weather_cycle_every_15_minutes(env):
    """handle_tick: смена погоды каждые 15 мин по циклу, в зимнем режиме — нет."""
    env.lua_core()
    env.wset("time_acc", 0)
    env.wset("weather_acc", 0)
    env.wset("idx", 1)
    env.wset("hour", 12); env.wset("minute", 0)
    env.join(1, "u-1", "Jason_V")
    # 15 минут тиков без зимы -> следующая погода CLEAR
    env.core.on_tick(15 * 60 * 1000)
    assert env.wget("idx") == 2
    bcast = [e["text"] for e in env.logs("broadcasts")]
    # за 15 мин игровые часы тоже ушли вперёд (1 час = 2 мин реальных),
    # поэтому проверяем только тип погоды в протокольной строке
    assert any(t.startswith("WEATHER CLEAR ") for t in bcast)
    # зима — цикл стоит, даже если прошло 15 минут
    env.wset("winter", True); env.wset("wtype", "XMAS")
    env.wset("weather_acc", 0)
    env.core.on_tick(15 * 60 * 1000)
    assert env.wget("idx") == 2


def test_game_time_1_hour_per_2_minutes(env):
    """1 игровой час = 2 реальные минуты: 120 с тиков -> +1 игровой час."""
    env.lua_core()
    env.wset("time_acc", 0)
    env.wset("hour", 12); env.wset("minute", 30)
    env.wset("winter", False)
    env.join(1, "u-1", "Jason_V")
    env.wset("time_acc", 0)
    env.wset("hour", 12); env.wset("minute", 30)
    env.core.on_tick(120 * 1000)
    assert env.wget("hour") == 13
    assert env.wget("minute") == 30
    # перенос через полночь: 23:50 + 60 с (30 игровых минут) -> 0:20
    env.wset("hour", 23); env.wset("minute", 50)
    env.wset("time_acc", 0)
    env.core.on_tick(60 * 1000)
    assert env.wget("hour") == 0
    assert env.wget("minute") == 20
    # time_acc сбрасывается после каждого тика игровых минут
    assert env.wget("time_acc") < 2000


def test_time_command_bounds_and_forecast(env):
    """/time <0-23> (admin), /forecast — текущая погода и следующий этап."""
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("time", p, ["10"])
    assert "Недостаточно прав" in [t for _, t in env.chats(pid=1)][-1]
    env.set_role("u-1", "admin")
    env.cmd("time", p, ["10"])
    assert env.core.weather_state.hour == 10 and env.core.weather_state.minute == 0
    env.cmd("time", p, ["-1"])
    env.cmd("time", p, ["24"])
    env.cmd("time", p, ["10.5"])
    assert env.core.weather_state.hour == 10  # невалидные не изменили
    env.cmd("forecast", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "[forecast]" in text and "EXTRASUNNY" in text and "CLEAR" in text


def test_weather_state_persistence(env):
    """load_weather_state восстанавливает idx/часы/зиму из KV; мусор игнорируется."""
    env.lua_core()
    ns = env.core.weather_ns
    env.db_set(ns, "state", {"idx": 4, "hour": 20, "minute": 15,
                             "winter": True, "wtype": "SNOWLIGHT"})
    env.lua.execute("_CORE.load_weather_state()")
    assert env.wget("idx") == 4
    assert env.wget("hour") == 20
    assert env.wget("minute") == 15
    assert env.wget("winter") is True
    assert env.wget("wtype") == "SNOWLIGHT"
    # зимний тип-мусор выключает зиму
    env.db_set(ns, "state", {"idx": 2, "hour": 8, "minute": 0,
                             "winter": True, "wtype": "tornado"})
    env.lua.execute("_CORE.load_weather_state()")
    assert env.wget("winter") is False
    assert env.wget("wtype") is None
    assert env.wget("idx") == 2
    # не-таблица в KV — состояние не меняется (idx сохранился)
    env.db_set(ns, "state", "garbage")
    env.lua.execute("_CORE.load_weather_state()")
    assert env.wget("idx") == 2


def test_weather_parse_and_time_helpers(env):
    """parse_weather_arg и advance_game_time — граничные случаи."""
    env.lua_core()
    assert env.lua.eval('_CORE.parse_weather_arg("xMas")') == "XMAS"
    assert env.lua.eval('_CORE.parse_weather_arg("clearing")') == "CLEARING"
    assert env.lua.eval('_CORE.parse_weather_arg("tornado")') is None
    assert env.lua.eval('_CORE.parse_weather_arg(42)') is None
    # 1 игровая минута = 2 реальных секунды: 23:59 + 120с (60 игровых мин) -> 0:59
    env.lua.execute("_H, _M = _CORE.advance_game_time(23, 59, 120)")
    assert env.lua.eval("_H") == 0 and env.lua.eval("_M") == 59
    # 3600с = 1800 игровых минут = 30 игровых часов -> перенос на 1 день + 6 часов
    env.lua.execute("_H, _M = _CORE.advance_game_time(0, 0, 3600)")
    assert env.lua.eval("_H") == 6 and env.lua.eval("_M") == 0


def test_report_flow(env):
    p1 = env.join(1, "u-1", "Jason_V")
    p2 = env.join(2, "u-2", "Tommy_T")
    env.set_role("u-2", "moder")  #staff_broadcast уходит модерации
    env.cmd("report", p1, ["Tommy_T", "griefing spam"])
    reports = env.db_get(env.core.namespaces["reports"], "list")
    assert len(reports) == 1
    assert reports[1]["target"] == "Tommy_T"
    assert reports[1]["reason"] == "griefing spam"
    staff = [t for pid, t in env.chats() if "[REPORT]" in t]
    assert staff and env.chats()  # модератор получил жалобу


def test_help_lists_role_commands(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("help", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "/help" in text and "/car" in text
    assert "/setrole" not in text          # player не видит creator-команды
    env.set_role("u-1", "creator")
    env.cmd("help", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "/setrole" in text and "/vanish" in text


# ---------------------------------------------------------------------------
# Экономика: персистентность баланса в KV leonida_economy (§4.5)
# ---------------------------------------------------------------------------

def test_balance_saved_on_leave(env):
    env.join(1, "u-1", "Jason_V", is_new=True)           # старт $5000 + daily $2500 = $7500
    env.lua.eval('players.give_money(1, 2500)')         # → $10000
    env.core.on_player_leave(env.lua.globals()["players"].get(1), "quit")
    saved = env.db_get(env.core.namespaces["econ"], "u-1")
    assert saved and saved["cash"] == 10000 and saved["bank"] == 0
    assert saved["ts"] > 0


def test_rejoin_restores_balance_not_start_cash(env):
    ns = env.core.namespaces
    env.db_set(ns["econ"], "u-1", {"cash": 12345, "bank": 777, "ts": 1})
    env.core.on_player_join(env.add_player(1, "u-1", "Jason_V"), False)
    cash, bank = env.lua.eval('players.get_money(1)')
    assert (cash, bank) == (14845, 777)   # 12345 + daily $2500 (не стартовые $5000)


def test_new_player_gets_start_cash(env):
    env.core.on_player_join(env.add_player(1, "u-1", "Jason_V"), True)
    cash, _ = env.lua.eval('players.get_money(1)')
    assert cash == env.core.start_cash + 2500 == 7500  # $5000 старт + $2500 daily bonus


def test_tick_saves_balances_periodically(env):
    env.join(1, "u-1", "Jason_V", is_new=True)   # $5000 + daily $2500 = $7500
    env.lua.eval('players.give_money(1, 100)')   # $7600
    for _ in range(59):
        env.core.on_tick(1000)
    # econ уже записан daily-бонусом при join; проверяем что cash растёт верно
    env.core.on_tick(2000)
    saved = env.db_get(env.core.namespaces["econ"], "u-1")
    assert saved and saved["cash"] == 7600


def test_pay_persists_both_balances(env):
    p1 = env.join(1, "u-1", "Jason_V")
    env.join(2, "u-2", "Tommy_C")
    env.set_role("u-1", "vip")
    env.lua.eval('players.set_money(1, 9000, 0)')
    env.lua.eval('players.set_money(2, 1000, 0)')
    env.cmd("pay", p1, ["2", "3000"])
    econ = env.core.namespaces["econ"]
    assert env.db_get(econ, "u-1")["cash"] == 6000
    assert env.db_get(econ, "u-2")["cash"] == 4000


def test_kick_and_ban_persist_balance(env):
    mod = env.join(1, "u-1", "Mike_T")
    env.set_role("u-1", "moder")
    victim = env.join(2, "u-2", "Jason_V")
    env.lua.eval('players.set_money(2, 4242, 0)')
    env.cmd("kick", mod, ["2", "afk"])
    assert env.db_get(env.core.namespaces["econ"], "u-2")["cash"] == 4242
    env.set_role("u-1", "admin")
    env.join(2, "u-2", "Jason_V")
    env.lua.eval('players.set_money(2, 8888, 0)')
    env.cmd("ban", mod, ["u-2", HEX_HWID, "cheat"])
    assert env.db_get(env.core.namespaces["econ"], "u-2")["cash"] == 8888


def test_givecash_persists_balance(env):
    admin = env.join(1, "u-1", "Mike_T")
    env.set_role("u-1", "admin")
    env.join(2, "u-2", "Jason_V")
    env.lua.eval('players.set_money(2, 500, 0)')
    env.cmd("givecash", admin, ["2", "1500"])
    assert env.db_get(env.core.namespaces["econ"], "u-2")["cash"] == 2000


# ---------------------------------------------------------------------------
# Защита сумм (sanitize_amount) и антифлуд чата (§1.2 security)
# ---------------------------------------------------------------------------

def test_sanitize_amount_bounds(env):
    sa = env.core.sanitize_amount
    assert sa(1) == 1
    assert sa(env.core.max_amount) == env.core.max_amount   # 10_000_000 — ок
    assert sa(0) is None            # ноль отклонён
    assert sa(-5) is None           # отрицательные отклонены
    assert sa(env.core.max_amount + 1) is None   # сверх капа
    assert sa(3.7) == 3             # дробные — вниз
    assert sa("abc") is None        # не-число
    assert sa(None) is None
    assert sa("1e309") is None      # переполнение в +inf
    assert sa(float("inf")) is None
    assert sa(float("nan")) is None
    assert env.core.max_amount == 10_000_000


def test_pay_and_givecash_reject_bad_amounts(env):
    admin = env.join(1, "u-1", "Mike_T")
    env.set_role("u-1", "admin")
    env.join(2, "u-2", "Jason_V")
    env.lua.eval('players.set_money(2, 500, 0)')
    # givecash с переполненной/отрицательной суммой — отклонён, баланс не меняется
    env.cmd("givecash", admin, ["2", "1e309"])
    env.cmd("givecash", admin, ["2", "-100"])
    env.cmd("givecash", admin, ["2", "0"])
    # econ может быть записан daily-бонусом при join, но cash остаётся 500
    cash, _ = env.lua.eval('players.get_money(2)')
    assert cash == 500


def test_chat_flood_cooldown(env):
    p = env.join(1, "u-1", "Jason_V")
    assert env.core.on_chat_message(p, "hello") is True    # первое — проходит
    assert env.core.on_chat_message(p, "spam") is False   # флуд — отклонён
    # после истечения кулдауна (порог 1.5 с) — снова проходит
    env.core.chat_cd[1] = int(time.time()) - 2
    assert env.core.on_chat_message(p, "ok") is True


def test_chat_cd_cleanup_on_leave(env):
    p = env.join(1, "u-1", "Jason_V")
    env.core.on_chat_message(p, "hi")
    assert env.core.chat_cd[1] is not None
    env.core.on_player_leave(env.lua.globals()["players"].get(1), "quit")
    assert env.core.chat_cd[1] is None    # состояние очищено при выходе


def test_balance_and_money_commands(env):
    p = env.join(1, "u-1", "Jason_V")
    env.lua.eval('players.set_money(1, 3100, 200)')
    env.cmd("balance", p, [])
    env.cmd("money", p, [])
    chats = [t for _, t in env.chats(pid=1)]
    assert any("$3100" in t and "банк: $200" in t for t in chats)
    assert any("В KV:" in t for t in chats)   # money показывает KV-статус


# ---------------------------------------------------------------------------
# VoteKick (§6.3): /votekick + /yes /no
# ---------------------------------------------------------------------------

def _join3(env, staff_uid=None):
    p1 = env.join(1, "u-1", "Jason_V")
    p2 = env.join(2, "u-2", "Tommy_C")
    p3 = env.join(3, "u-3", "Mike_T")
    if staff_uid:
        env.set_role(staff_uid, "moder")
    return p1, p2, p3


def test_votekick_requires_min_online(env):
    env.join(1, "u-1", "Jason_V")
    env.join(2, "u-2", "Tommy_C")  # всего 2 онлайн — голосование недоступно
    p1 = env.lua.globals()["players"].get(1)
    env.cmd("votekick", p1, ["2"])
    chats = [t for _, t in env.chats(pid=1)]
    assert any(">=3" in t for t in chats)
    assert env.core.get_vote() is None


def test_votekick_staff_protected_and_self_blocked(env):
    p1, p2, p3 = _join3(env, staff_uid="u-3")
    env.cmd("votekick", p1, ["3"])
    assert any("защищены" in t for _, t in env.chats(pid=1))
    env.cmd("votekick", p1, ["1"])
    assert any("против себя" in t for _, t in env.chats(pid=1))
    assert env.core.get_vote() is None


def test_votekick_cooldown_blocks_repeat(env):
    p1, p2, _ = _join3(env)
    env.db_set(env.core.namespaces["votecd"], "u-1", int(time.time()))
    env.cmd("votekick", p1, ["2"])
    assert any("Кулдаун" in t for _, t in env.chats(pid=1))
    assert env.core.get_vote() is None


def test_votekick_pass_kicks_target(env):
    p1, p2, p3 = _join3(env)
    env.lua.eval('players.set_money(2, 777, 0)')
    env.cmd("votekick", p1, ["2"])
    vote = env.core.get_vote()
    assert vote is not None and vote["target_id"] == 2
    env.cmd("yes", p3, [])  # 2/3 «за» > 60 % -> кик
    kicks = env.kicks()
    assert kicks and kicks[0][0] == 2
    assert env.core.get_vote() is None
    # позиция и баланс цели сохранены перед киком
    assert env.db_get(env.core.namespaces["econ"], "u-2")["cash"] == 777
    assert any("[VOTEKICK]" in t for _, t in env.chats())


def test_votekick_expired_window_rejected(env):
    p1, p2, p3 = _join3(env)
    env.cmd("votekick", p1, ["2"])
    vote = env.core.get_vote()
    vote["expires_at"] = 0  # окно истекло
    env.core.on_tick(1000)  # тик финализирует истёкшее голосование
    assert env.core.get_vote() is None
    assert not env.kicks()  # 1/3 «за» (только инициатор) — отклонено
    assert any("отклонено" in t for _, t in env.chats())


def test_votekick_double_vote_and_no_active(env):
    p1, p2, p3 = _join3(env)
    env.core.cast_vote(p1, True)  # нет активного — не падает
    assert any("нет активного" in t for _, t in env.chats(pid=1))
    env.cmd("votekick", p1, ["2"])
    env.cmd("no", p3, [])   # «против» — кик не проходит (1/3 «за»)
    env.cmd("yes", p3, [])  # повторный голос отклонён
    chats = [t for _, t in env.chats(pid=3)]
    assert any("уже голосовали" in t for t in chats)


# ---------------------------------------------------------------------------
# Playtime / last_seen
# ---------------------------------------------------------------------------

def test_playtime_and_last_seen(env):
    ns = env.core.namespaces
    env.join(1, "u-1", "Jason_V")
    for _ in range(59):
        env.core.on_tick(1000)
    assert env.db_get(ns["playtime"], "u-1") is None  # ещё не сохраняли
    env.core.on_tick(1000)  # 60-я секунда — персист
    pt = env.db_get(ns["playtime"], "u-1")
    assert pt is not None and pt >= 59
    ls = env.db_get(ns["lastseen"], "u-1")
    assert isinstance(ls, int) and ls > 0
    # выход — остаток сессии дописывается (без двойного счёта base_play)
    env.core.on_player_leave(env.lua.globals()["players"].get(1), "quit")
    pt2 = env.db_get(ns["playtime"], "u-1")
    assert pt2 >= pt
    # повторный вход: base_play подхватывается из KV
    env.join(1, "u-1", "Jason_V", is_new=False)
    rec = env.online_rec(1)
    assert rec["base_play"] == pt2


# ---------------------------------------------------------------------------
# Привязка ник↔HWID (кулдаун по роли)
# ---------------------------------------------------------------------------

def test_nickname_rebind_cooldowns(env):
    ns = env.core.namespaces
    assert env.core.nickbind_cooldown_secs("creator") == 0
    assert env.core.nickbind_cooldown_secs("player") == 7 * 86400
    assert env.core.nickbind_cooldown_secs("vip") == 86400
    assert env.core.nickbind_cooldown_secs("moder") == 86400
    # нет привязки — смена разрешена; то же имя — всегда
    assert env.core.can_rebind_name("u-x", "New_Name")
    env.db_set(ns["nickbind"], "u-1", {"name": "Old_Name", "ts": int(time.time())})
    assert env.core.can_rebind_name("u-1", "Old_Name")
    assert not env.core.can_rebind_name("u-1", "New_Name")   # player — 7 дней
    env.set_role("u-1", "creator")
    assert env.core.can_rebind_name("u-1", "New_Name")       # creator — всегда
    env.set_role("u-1", "vip")
    assert not env.core.can_rebind_name("u-1", "New_Name")   # vip — 24 ч
    # после кулдауна — разрешено
    env.db_set(ns["nickbind"], "u-1",
               {"name": "Old_Name", "ts": int(time.time()) - 86401})
    assert env.core.can_rebind_name("u-1", "New_Name")


def test_join_kicks_frequent_rename(env):
    ns = env.core.namespaces
    env.db_set(ns["nickbind"], "u-1", {"name": "Old_Name", "ts": int(time.time())})
    env.core.on_player_join(env.add_player(1, "u-1", "New_Name"), False)
    kicks = env.kicks()
    assert kicks and "кулдаун" in kicks[0][1].lower()
    assert env.online_rec(1) is None


def test_bind_name_on_join(env):
    ns = env.core.namespaces
    env.join(1, "u-1", "Jason_V")
    rec = env.db_get(ns["nickbind"], "u-1")
    assert rec is not None and rec["name"] == "Jason_V" and rec["ts"] > 0


# ---------------------------------------------------------------------------
# Очередь админ-команд (мост VPS API -> сервер)
# ---------------------------------------------------------------------------

def _run_adminq(env):
    g = env.lua.globals()
    g["_FN"] = env.core.process_admin_queue
    return g["_FN"]()


def test_admin_queue_setrole_givecash_kick(env):
    ns = env.core.namespaces
    p2 = env.join(2, "u-2", "Tommy_C")   # join даёт daily +2500 к балансу
    env.db_set(ns["adminq"], "list", [
        {"action": "setrole", "target": "u-2", "role": "vip"},
        {"action": "givecash", "target": "u-2", "amount": 1000},
        {"action": "kick", "target": "u-2", "reason": "test"},
    ])
    assert _run_adminq(env) == 3
    assert env.db_get(ns["roles"], "u-2") == "vip"
    # 2500 (daily bonus) + 1000 (givecash) = 3500
    assert env.db_get(ns["econ"], "u-2")["cash"] == 3500
    kicks = env.kicks()
    assert kicks and kicks[0][0] == 2 and "test" in kicks[0][1]
    # очередь очищена после выполнения
    assert _run_adminq(env) == 0


def test_admin_queue_ban_unban(env):
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["hwid_ban"], HEX_HWID, {"reason": "cheat"})
    env.db_set(ns["adminq"], "list", [{"action": "unban", "hwid": HEX_HWID}])
    assert _run_adminq(env) == 1
    assert not env.db_get(ns["hwid_ban"], HEX_HWID)
    # неизвестное действие игнорируется
    env.db_set(ns["adminq"], "list", [{"action": "explode"}])
    assert _run_adminq(env) == 0


def test_admin_queue_setrole_invalid_role_ignored(env):
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "setrole", "target": "u-2", "role": "root"}])
    assert _run_adminq(env) == 0
    assert env.db_get(ns["roles"], "u-2") is None


# ---------------------------------------------------------------------------
# Модуль 3: adminq vip/event/say + uid-контракт API + VIP TTL
# ---------------------------------------------------------------------------

def test_admin_queue_uid_contract_kick(env):
    """relay_monitor пишет {uid=...}; сервер обязан читать cmd.uid (не только target)."""
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "kick", "uid": "u-2", "reason": "api"}])
    assert _run_adminq(env) == 1
    kicks = env.kicks()
    assert kicks and kicks[0][0] == 2


def test_admin_queue_vip_by_uid_ttl(env):
    """vip через uid-контракт: роль + leonida_vipuntil (TTL), чат игроку."""
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "vip", "uid": "u-2", "days": 30}])
    assert _run_adminq(env) == 1
    assert env.db_get(ns["roles"], "u-2") == "vip"
    rec = env.db_get(ns["vip_until"], "u-2")
    assert rec and rec["until_ts"] > 0
    # VIP-чат игроку на следующий тик... проверка через chat-записи join-периода
    msgs = [t for _, t in env.chats(pid=2)]
    assert any("VIP" in m for m in msgs)


def test_admin_queue_vip_invalid_days_ignored(env):
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "vip", "uid": "u-2", "days": 0}])
    env.db_set(ns["adminq"], "list", [{"action": "vip", "uid": "u-2", "days": 366}])
    assert _run_adminq(env) == 0
    assert env.db_get(ns["roles"], "u-2") is None


def test_admin_queue_vip_expires_by_ttl(env):
    """get_role лениво исткает VIP по leonida_vipuntil."""
    ns = env.core.namespaces
    env.set_role("u-9", "vip")
    env.db_set(ns["vip_until"], "u-9", {"until_ts": 1})  # дедлайн в прошлом
    assert env.core.get_role("u-9") == "player"
    assert env.db_get(ns["roles"], "u-9") == "player"


def test_admin_queue_event_enqueues_force(env):
    """event -> очередь events:force (общая с leonida-events), хвост 8."""
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "event", "uid": "u-2", "id": "storm"}])
    assert _run_adminq(env) == 1
    q = env.db_get(ns["eventq"], "force")
    assert q and q[1]["id"] == "storm"
    # пустой/неверный id отклоняется
    env.db_set(ns["adminq"], "list", [{"action": "event", "uid": "u-2", "id": ""}])
    assert _run_adminq(env) == 0


def test_admin_queue_say_broadcast(env):
    """say -> broadcast с префиксом [DONATE], санитайз \r\n, обрезка 200."""
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "say", "text": "Привет\r\nмир"}])
    assert _run_adminq(env) == 1
    bc = [e["text"] for e in env.logs("broadcasts")]
    assert bc and "[DONATE]" in bc[-1] and "\r" not in bc[-1] and "\n" not in bc[-1]
    # пустой текст не считается выполненным
    env.db_set(ns["adminq"], "list", [{"action": "say", "text": "  \r\n "}])
    assert _run_adminq(env) == 0


def test_admin_queue_givecash_uid_and_target(env):
    """givecash: uid-контракт API и legacy target дают одинаковый результат."""
    ns = env.core.namespaces
    env.join(2, "u-2", "Tommy_C")
    env.db_set(ns["adminq"], "list", [{"action": "givecash", "uid": "u-2", "amount": 700}])
    assert _run_adminq(env) == 1
    # 2500 (daily) + 700 (uid) = 3200
    assert env.db_get(ns["econ"], "u-2")["cash"] == 3200
    env.db_set(ns["adminq"], "list", [{"action": "givecash", "target": "u-2", "amount": 300}])
    assert _run_adminq(env) == 1
    assert env.db_get(ns["econ"], "u-2")["cash"] == 3500


# ---------------------------------------------------------------------------
# /testall — самопроверка ядра
# ---------------------------------------------------------------------------

def test_testall_selfcheck_passes(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("testall", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "[testall]" in text
    assert "Провал" not in text  # все проверки ядра зелёные
    # Извлекаем количество пройденных проверок из строки "[testall] N/M проверок"
    import re
    m = re.search(r'\[testall\] (\d+)/(\d+) проверок пройдено', text)
    assert m, f"Формат [testall] не найден: {text!r}"
    passed, total = int(m.group(1)), int(m.group(2))
    assert passed == total, f"{passed}/{total} — есть провалы"

# ---------------------------------------------------------------------------
# Модуль 2: дуэли / гараж / daily streak / достижения / АФК-кик
# ---------------------------------------------------------------------------

def _duel_ids(env):
    """Список id активных дуэлей (через Lua-итератор pairs)."""
    g = env.lua.globals()
    g["_CORE"] = env.core
    env.lua.execute(
        "local ids = {} for k in pairs(_CORE.get_duels()) do ids[#ids + 1] = k end"
        " _DUEL_IDS = ids")
    return _lua_entries(env.lua.eval("_DUEL_IDS"))


def _msk_day(offset_days=0):
    """Индекс календарных суток по МСК (UTC+3), как в grant_daily_bonus."""
    return int((time.time() + 3 * 3600) // 86400) + offset_days


def test_duel_flow_accept_and_leave_win(env):
    """Полный цикл: вызов -> принятие (ставка+first_duel) -> выход проигравшего."""
    p1 = env.join(1, "u-1", "Jason_V")
    p2 = env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.lua.eval('players.set_money(2, 10000, 0)')
    env.cmd("duel", p1, ["2", "1000"])
    assert _duel_ids(env) == [1]
    env.cmd("accept_duel", p2, ["1"])
    # Ставка списана у обоих + достижение first_duel ($5,000) каждому
    assert env.lua.eval('players.get_money(1)')[0] == 10000 - 1000 + 5000
    assert env.lua.eval('players.get_money(2)')[0] == 10000 - 1000 + 5000
    ach1 = env.db_get(env.core.namespaces["ach"], "u-1")
    assert ach1["duels"] == 1 and ach1["claimed_first_duel"] is True
    # p2 выходит => проигравший; p1 получает банк 2000 - 5% (100) = 1900
    p2lua = env.lua.globals()["players"].get(2)
    env.core.on_player_leave(p2lua, "quit")
    assert env.lua.eval('players.get_money(1)')[0] == 14000 + 1900 + 2500  # банк-комиссия + first_blood ($2,500)
    ach1 = env.db_get(env.core.namespaces["ach"], "u-1")
    assert ach1["wins"] == 1 and ach1["first_blood"] == 1
    assert ach1["earned"] == 1900
    assert _duel_ids(env) == []


def test_duel_double_accept_rejected(env):
    """Второе принятие той же дуэли отклоняется, деньги не списываются."""
    p1 = env.join(1, "u-1", "Jason_V")
    p2 = env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.lua.eval('players.set_money(2, 10000, 0)')
    env.cmd("duel", p1, ["2", "500"])
    env.cmd("accept_duel", p2, ["1"])
    cash_before = env.lua.eval('players.get_money(2)')[0]
    env.cmd("accept_duel", p2, ["1"])
    assert env.lua.eval('players.get_money(2)')[0] == cash_before
    assert any("уже принята" in t for _, t in env.chats(pid=2))


def test_duel_expired_and_wrong_target(env):
    """Чужой игрок не принимает чужой вызов; истёкшая дуэль удаляется тиком."""
    p1 = env.join(1, "u-1", "Jason_V")
    p2 = env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.cmd("duel", p1, ["2", "500"])
    g = env.lua.globals()
    g["_CORE"] = env.core
    env.lua.execute(
        "for k, v in pairs(_CORE.get_duels()) do v.expires_at = os.time() - 1 end")
    env.cmd("accept_duel", p1, ["1"])  # p1 — инициатор, не цель
    assert any("не ваш вызов" in t for _, t in env.chats(pid=1))
    env.core.on_tick(1000)
    assert _duel_ids(env) == []
    env.cmd("accept_duel", p2, ["1"])
    assert any("не найдена" in t for _, t in env.chats(pid=2))


def test_duel_amount_bounds_and_self(env):
    """Нулевые/отрицательные/переполненные ставки и самовызов отклоняются."""
    p1 = env.join(1, "u-1", "Jason_V")
    env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.cmd("duel", p1, ["2", "0"])
    env.cmd("duel", p1, ["2", "-5"])
    env.cmd("duel", p1, ["2", "1e309"])
    chats = [t for _, t in env.chats(pid=1)]
    assert sum(1 for t in chats if "Ставка" in t) == 3
    env.cmd("duel", p1, ["1", "100"])
    assert any("самого себя" in t for _, t in env.chats(pid=1))
    env.lua.eval('players.set_money(1, 50, 0)')
    env.cmd("duel", p1, ["2", "500"])
    assert any("Недостаточно средств" in t for _, t in env.chats(pid=1))


def test_player_death_resolves_duel(env):
    """Смерть проигравшего в дуэли — тот же исход, что и выход (банк-комиссия)."""
    p1 = env.join(1, "u-1", "Jason_V")
    p2 = env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.lua.eval('players.set_money(2, 10000, 0)')
    env.cmd("duel", p1, ["2", "1000"])
    env.cmd("accept_duel", p2, ["1"])
    p2lua = env.lua.globals()["players"].get(2)
    env.core.on_player_death(p2lua, 0)
    assert env.lua.eval('players.get_money(1)')[0] == 14000 + 1900 + 2500  # банк-комиссия + first_blood
    assert _duel_ids(env) == []
    # Повторная смерть без активной дуэли — без изменений баланса
    env.core.on_player_death(p2lua, 0)
    assert env.lua.eval('players.get_money(1)')[0] == 18400  # 14000 + 1900 + 2500 (first_blood)


def test_garage_save_and_summon_with_cooldown(env):
    """/savecar сохраняет модель /car; /mycar вызывает с кулдауном 180 с."""
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("car", p, [])
    model = env.spawns()[0][1]
    env.cmd("savecar", p, ["1"])
    garage = env.db_get(env.core.namespaces["garage"], "u-1")
    assert garage["slot1"] == model
    env.cmd("savecar", p, ["3"])
    assert any("Usage" in t for _, t in env.chats(pid=1))
    env.cmd("mycar", p, ["2"])
    assert any("пуст" in t for _, t in env.chats(pid=1))
    env.cmd("mycar", p, ["1"])
    assert len(env.spawns()) == 2
    env.cmd("mycar", p, ["1"])  # кулдаун — повторный вызов блокируется
    assert len(env.spawns()) == 2
    assert any("Кулдаун /mycar" in t for _, t in env.chats(pid=1))


def test_daily_bonus_grant_repeat_and_vip(env):
    """День 1 $2,500; повтор в тот же день — nil; день 2 — $5,000; VIP день 7 x2."""
    env.join(1, "u-1", "Jason_V")
    g = env.lua.globals()
    g["_FN"] = env.core.grant_daily_bonus
    ns = env.core.namespaces
    assert env.lua.eval('_FN(1, "u-9", "player")') == 2500
    assert env.lua.eval('_FN(1, "u-9", "player")') is None  # повтор — отклонён
    env.db_set(ns["daily"], "u-9", {"last_day": _msk_day(-1), "streak": 1})
    assert env.lua.eval('_FN(1, "u-9", "player")') == 5000
    # VIP, серия 6 -> день 7: $25,000 x2 = $50,000 + достижение daily_7
    env.db_set(ns["daily"], "u-10", {"last_day": _msk_day(-1), "streak": 6})
    assert env.lua.eval('_FN(2, "u-10", "vip")') == 50000
    ach = env.db_get(ns["ach"], "u-10")
    assert ach["streak"] == 7 and ach["claimed_daily_7"] is True


def test_achievements_command_shows_progress(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("achievements", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "[achievements]" in text
    assert "Первая дуэль" in text and "$5000" in text
    assert "0/1" in text  # прогресс по незачисленному достижению
    assert "Ветеран 10 часов" in text and "$50000" in text


def test_afk_kick_rules(env):
    """АФК-кик: только при >=20 онлайн, простой >15 мин, иммунитет moder+."""
    core = env.core
    old = int(time.time()) - 1000
    idle = env.lua.table_from({"role": "player", "last_move": old,
                               "joined_at": old})
    assert core.should_afk_kick(idle, 20) is True
    assert core.should_afk_kick(idle, 19) is False  # мало онлайна — не кикаем
    staff = env.lua.table_from({"role": "admin", "last_move": old})
    assert core.should_afk_kick(staff, 25) is False  # иммунитет модерации
    fresh = env.lua.table_from({"role": "player", "last_move": int(time.time())})
    assert core.should_afk_kick(fresh, 25) is False
    assert core.should_afk_kick(None, 25) is False


def test_event_winner_queue_grants_achievement(env):
    """Очередь leonida_ach_events: выдача event_winner и опустошение очереди."""
    env.join(1, "u-1", "Jason_V", is_new=True)
    ns = env.core.namespaces
    env.db_set(ns["achev"], "list", [{"uid": "u-1", "amount": 1000}])
    g = env.lua.globals()
    g["_FN"] = env.core.process_event_winner_queue
    assert env.lua.eval("_FN()") == 1
    ach = env.db_get(ns["ach"], "u-1")
    assert ach["event_winner"] == 1 and ach["claimed_event_winner"] is True
    # 5000 (старт) + 2500 (daily) + 25000 (event_winner) = 32500
    assert env.lua.eval('players.get_money(1)')[0] == 32500
    assert env.lua.eval("_FN()") == 0  # очередь опустошена


def test_veteran_hours_achievement_on_leave(env):
    """10+ часов суммарного онлайна -> достижение «Ветеран 10 часов» ($50,000)."""
    env.join(1, "u-1", "Jason_V", is_new=True)
    rec = env.online_rec(1)
    rec["base_play"] = 10 * 3600 + 60
    p1 = env.lua.globals()["players"].get(1)
    env.core.on_player_leave(p1, "quit")
    ach = env.db_get(env.core.namespaces["ach"], "u-1")
    assert ach["hours"] == 10
    assert ach["claimed_veteran_10h"] is True
    # 5000 (старт) + 2500 (daily) + 50000 (награда) = 57500
    assert env.lua.eval('players.get_money(1)')[0] == 57500


# ---------------------------------------------------------------------------
# Этап 2: экономика и граничные случаи (отрицательные числа, пустые аргументы,
# выход игрока) — /duel, /savecar, /mycar, Daily Streak, 8 достижений.
# ---------------------------------------------------------------------------

def test_duel_edge_args_safe(env):
    """/duel: пустые аргументы, цель без ставки, отрицательная/нечисловая ставка.

    Все варианты безопасны: Usage/«Ставка», дуэль не создаётся, деньги не списаны.
    """
    p1 = env.join(1, "u-1", "Jason_V")
    env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.cmd("duel", p1, [])            # пустые аргументы -> Usage
    env.cmd("duel", p1, ["2"])         # цель без ставки -> «Ставка»
    env.cmd("duel", p1, ["2", "-500"]) # отрицательная ставка -> «Ставка»
    env.cmd("duel", p1, ["2", "abc"])  # не-числовая ставка -> «Ставка»
    assert _duel_ids(env) == []        # ни одна дуэль не создана
    chats = [t for _, t in env.chats(pid=1)]
    assert sum(1 for t in chats if "Usage" in t) == 1
    assert sum(1 for t in chats if "Ставка" in t) == 3
    # вызов не списывает ставку — баланс не изменился
    assert env.lua.eval('players.get_money(1)')[0] == 10000


def test_duel_challenger_leave_before_accept(env):
    """Инициатор выходит до принятия: денег не списано, выплат нет, дуэль истечкает."""
    env.lua_core()
    p1 = env.join(1, "u-1", "Jason_V")
    env.join(2, "u-2", "Tommy_C")
    env.lua.eval('players.set_money(1, 10000, 0)')
    env.lua.eval('players.set_money(2, 10000, 0)')
    env.cmd("duel", p1, ["2", "500"])
    assert _duel_ids(env) == [1]
    # инициатор выходит — дуэль НЕ принята, resolve_duel_defeat её пропускает
    p1lua = env.lua.globals()["players"].get(1)
    env.core.on_player_leave(p1lua, "quit")
    # никто ничего не получил (ставка не списывалась, выплаты не было)
    assert env.lua.eval('players.get_money(2)')[0] == 10000
    assert _duel_ids(env) == [1]  # всё ещё в таблице (не принята)
    # принудительное истечение -> тикочистка
    env.lua.execute(
        "for k, v in pairs(_CORE.get_duels()) do v.expires_at = os.time() - 1 end")
    env.core.on_tick(1000)
    assert _duel_ids(env) == []


def test_garage_edge_args_safe(env):
    """/savecar и /mycar: пустой, отрицательный, не-числовой слот -> Usage, без краша."""
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("savecar", p, [])       # пустой слот
    env.cmd("mycar", p, [])         # пустой слот
    env.cmd("savecar", p, ["-1"])   # отрицательный
    env.cmd("mycar", p, ["-2"])     # отрицательный
    env.cmd("savecar", p, ["abc"])  # не-числовой
    env.cmd("mycar", p, ["xyz"])    # не-числовой
    chats = [t for _, t in env.chats(pid=1)]
    assert sum(1 for t in chats if "Usage: /savecar" in t) == 3
    assert sum(1 for t in chats if "Usage: /mycar" in t) == 3
    # гараж не записивался (невалидные слоты отброшены до db.set)
    assert env.db_get(env.core.namespaces["garage"], "u-1") is None


def test_daily_streak_gap_and_consecutive(env):
    """Daily Streak (сброс 00:00 МСК): подряд +1 день, разрыв >=2 дней -> день 1."""
    env.join(1, "u-1", "Jason_V")
    ns = env.core.namespaces
    g = env.lua.globals()
    g["_FN"] = env.core.grant_daily_bonus
    # подряд: вчера streak=3 -> сегодня день 4 = DAILY_REWARDS[4] = $10000
    env.db_set(ns["daily"], "u-c", {"last_day": _msk_day(-1), "streak": 3})
    assert env.lua.eval('_FN(1, "u-c", "player")') == 10000
    # разрыв 3 дня: streak=5 сбрасывается к дню 1 = $2500
    env.db_set(ns["daily"], "u-g", {"last_day": _msk_day(-3), "streak": 5})
    assert env.lua.eval('_FN(1, "u-g", "player")') == 2500
    # впервые (last_day=nil) -> день 1 = $2500
    assert env.lua.eval('_FN(1, "u-n", "player")') == 2500


def test_achievements_count_and_safe_values(env):
    """Ровно 8 достижений; отрицательный/нулевой прирост не срабатывает и не падает."""
    env.lua_core()
    # ровно 8 достижений в реестре
    assert env.lua.eval("#_CORE.achievements") == 8
    g = env.lua.globals()
    g["_FN"] = env.core.check_achievements
    # отрицательный прирост duels=-5: first_duel (need=1) не срабатывает
    env.lua.execute('_AW = #_CORE.check_achievements("u-neg", "duels", -5)')
    assert env.lua.eval("_AW") == 0
    # нулевой прирост тоже не срабатывает
    env.lua.execute('_AW = #_CORE.check_achievements("u-zero", "duels", 0)')
    assert env.lua.eval("_AW") == 0
    # положительный прирост duels=1 срабатывает (first_duel)
    env.lua.execute('_AW = #_CORE.check_achievements("u-pos", "duels", 1)')
    assert env.lua.eval("_AW") == 1
    # set_ach_stat с отрицательным значением безопасен (порог не достигнут)
    g["_SET"] = env.core.set_ach_stat
    env.lua.execute('_AW = #_CORE.set_ach_stat("u-setneg", "hours", -10)')
    assert env.lua.eval("_AW") == 0
