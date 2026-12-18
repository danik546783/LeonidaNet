"""tests/test_leonida_core.py — юнит-тесты Lua 5.4-логики ресурса resources/leonida-core.

Запускают НАСТОЯЩИЙ server.lua через lupa (Lua 5.4) с заглушками API
(on/players/db/commands/world/server) по синтаксису из
_ref_repos/menyoo-dx12/docs/LUA_SCRIPTING.md.

Ядро «чистого кооператива» (v0.3.0): HWID-авторизация, 5 ролей, /nick, /skin,
кик/бан/репорт, цикл погоды и времени суток. Экономика, дуэли, гаражи,
достижения, стрики и VoteKick из ядра УДАЛЕНЫ — отдельная проверка
test_removed_subsystems_absent это фиксирует.

Запуск:
  python -m pytest tests/test_leonida_core.py
(lupa ставится в .pytest_deps — так же, как pytest; см. AGENTS.md)
"""

from __future__ import annotations

import re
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
# Заглушки API menyoo-server (in-memory db/players + журналы вызовов)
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
            g["_CORE"] = self.core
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

    def broadcasts(self):
        return [e["text"] for e in self.logs("broadcasts")]

    def notifies(self, pid=None):
        out = [(e["id"], e["title"], e["body"]) for e in self.logs("notifies")]
        return [x for x in out if pid is None or x[0] == pid]

    def kicks(self):
        return [(e["id"], e["reason"]) for e in self.logs("kicks")]

    def bans(self):
        return [(e["id"], e["reason"]) for e in self.logs("bans")]

    def teleports(self, pid=None):
        out = [(e["id"], e["x"], e["y"], e["z"]) for e in self.logs("teleports")]
        return [x for x in out if pid is None or x[0] == pid]

    def server_logs(self):
        return [e["msg"] for e in self.logs("server")]

    def weather_calls(self):
        return [e["name"] for e in self.logs("weather")]

    def times(self):
        return [(e["h"], e["m"]) for e in self.logs("times")]

    # --- хелперы Lua-таблиц ---------------------------------------------------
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
        self.lua.globals()["_CMD_FN"] = self.core.commands[name]
        self.lua.globals()["_CMD_PL"] = player
        self.lua.execute('_CMD_FN(_CMD_PL, _CMD_ARGS)')

    def online_rec(self, pid):
        return self.core.online_cache[pid]

    def now(self):
        return int(self.lua.eval("os.time()"))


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


EXPECTED_CMDS = {
    "help", "auth", "skin", "nick", "report", "kick", "ban", "setrole",
    "weather", "snow", "forecast", "time", "testall",
}

REMOVED_CMDS = {
    # экономика
    "pay", "balance", "money", "givecash",
    # дуэли / гараж / достижения / стрики
    "duel", "accept_duel", "duel_cancel", "savecar", "mycar", "achievements",
    # votekick
    "votekick", "yes", "no",
    # прочее вырезанное
    "car", "tp_hub", "weight", "style", "tp", "spectate", "warn", "mute",
    "freeze", "vanish", "streammode",
}


def test_production_wiring_registers_events_and_commands():
    env = Env(test_mode=False)
    stub = env.stub()
    for event in ("playerJoin", "playerLeave", "playerMove", "chatMessage", "tick"):
        assert stub.events[event] is not None, f"событие {event} не зарегистрировано"
    # playerDeath больше не нужен (дуэли удалены из ядра)
    assert stub.events["playerDeath"] is None
    registered = set(_lua_entries(stub.cmd_names))
    assert registered == EXPECTED_CMDS, (
        f"набор команд отличается: лишние={registered - EXPECTED_CMDS}, "
        f"нет={EXPECTED_CMDS - registered}")
    # usage-строки у всех команд непустые
    t = stub.commands
    for name in EXPECTED_CMDS:
        assert t[name].usage


def test_removed_subsystems_absent(env):
    """Экономика/дуэли/гаражи/стрики/achievements/votekick полностью вырезаны."""
    core = env.core
    for name in REMOVED_CMDS:
        assert core.commands[name] is None, f"команда /{name} не должна रहить в ядре"
    ns = core.namespaces
    for gone in ("econ", "duels", "garage", "daily", "ach", "achev", "votecd",
                 "warn", "mute", "freeze", "vanish", "stream", "cars",
                 "playtime", "lastseen"):
        assert ns[gone] is None, f"KV-неймспейс {gone} не должен रहить в ядре"
    # больше никакой экономики
    assert core["start_cash"] is None
    assert core["max_amount"] is None
    assert core["sanitize_amount"] is None
    assert core["achievements"] is None
    assert core["get_duels"] is None
    assert core["grant_daily_bonus"] is None
    assert core["should_afk_kick"] is None


# ---------------------------------------------------------------------------
# Роли и HWID-античит
# ---------------------------------------------------------------------------

def test_role_levels_and_lookup(env):
    assert env.core.role_level("player") == 0
    assert env.core.role_level("vip") == 1
    assert env.core.role_level("moder") == 2
    assert env.core.role_level("admin") == 3
    assert env.core.role_level("creator") == 4
    assert env.core.role_level("nonexistent") == 0
    p = env.join(1, "u-1", "Jason_V")
    assert env.core.get_role("u-1") == "player"
    env.set_role("u-1", "moder")
    assert env.core.get_role("u-1") == "moder"
    assert env.core.has_level(p, "moder")
    assert not env.core.has_level(p, "admin")


def test_vip_role_expires_by_ttl(env):
    env.set_role("u-vip", "vip")
    env.db_set(env.core.namespaces["vip_until"], "u-vip", {"until_ts": 1})
    # дедлайн в прошлом -> роль тихо возвращается к player
    assert env.core.get_role("u-vip") == "player"
    assert env.db_get(env.core.namespaces["roles"], "u-vip") == "player"
    # активный дедлайн -> vip сохраняется
    env.set_role("u-vip", "vip")
    env.db_set(env.core.namespaces["vip_until"], "u-vip",
               {"until_ts": env.now() + 86400})
    assert env.core.get_role("u-vip") == "vip"


def test_hwid_ban_and_duplicate(env):
    core = env.core
    p = env.add_player(1, "u-1", "Jason_V")
    ok, err = core.verify_auth(p, HEX_HWID, "tok")
    assert ok and err == "ok"
    # тот же HWID на другом uid — дубликат
    p2 = env.add_player(2, "u-2", "Other_Guy")
    ok, err = core.verify_auth(p2, HEX_HWID, "tok")
    assert not ok and err == "duplicate"
    # бан по HWID
    env.db_set(core.namespaces["hwid_ban"], HEX_HWID_2, {"reason": "grief"})
    ok, err = core.verify_auth(p, HEX_HWID_2, "tok")
    assert not ok and err == "banned"
    # невалидный формат
    ok, err = core.verify_auth(p, "abcd", "tok")
    assert not ok and err == "bad_hwid"


def test_hwid_guid_normalized(env):
    core = env.core
    p = env.add_player(1, "u-1", "Jason_V")
    ok, _ = core.verify_auth(p, "C3E06CA1-1F02-4DB6-AE92-EDA6F58CB2C4", "tok")
    assert ok
    # канонический ключ KV — 32 нижних hex без дефисов
    assert env.db_get(core.namespaces["hwid_reg"],
                      "c3e06ca11f024db6ae92eda6f58cb2c4") == "u-1"


def test_zero_hwid_reserved_for_creator(env):
    core = env.core
    zero = core.zero_hwid
    assert zero == "0" * 32
    p = env.add_player(1, "u-1", "Jason_V")
    ok, err = core.verify_auth(p, zero, "tok")
    assert not ok and err == "zero_hwid"
    env.set_role("u-creator", "creator")
    c = env.add_player(2, "u-creator", "Creator")
    ok, err = core.verify_auth(c, zero, "tok")
    assert ok and err == "ok"


def test_token_verify_flag(env):
    core = env.core
    p = env.add_player(1, "u-1", "Jason_V")
    # флаг выключен — токен не сверяется
    ok, err = core.verify_auth(p, HEX_HWID, "whatever")
    assert ok and err == "ok"
    # флаг включён — сверяем с api_tokens
    env.db_set(core.namespaces["cfg"], "token_verify_enabled", True)
    ok, err = core.verify_auth(p, HEX_HWID, "wrong-token")
    assert not ok and err == "bad_token"
    env.db_set(core.namespaces["api_token"], "u-1", "good-token")
    ok, err = core.verify_auth(p, HEX_HWID, "good-token")
    assert ok and err == "ok"


def test_auth_command_ok_and_duplicate_kick(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("auth", p, [HEX_HWID, "tok"])
    assert any(t == "HWID привязан" for _, t, _ in env.notifies(pid=1))
    # второй игрок с тем же HWID — кик по дубликату
    p2 = env.join(2, "u-2", "Dup_Liard")
    env.cmd("auth", p2, [HEX_HWID, "tok"])
    assert env.kicks() and "duplicate" in env.kicks()[-1][1]


# ---------------------------------------------------------------------------
# Никнеймы, привязка ник↔HWID и /nick
# ---------------------------------------------------------------------------

def test_nickname_rules(env):
    v = env.core.validate_nickname
    assert v("Jason_Stirling") is True
    assert v("abc") is True
    assert v("a" * 24) is True
    assert v("a" * 25) is False
    assert v("ab") is False
    assert v("Иван_П") is False          # кириллица
    assert v("nick name") is False        # пробел
    assert v("nick-name") is False        # дефис
    assert v(None) is False
    assert env.core.is_reserved_name("Admin1", "player") is True
    assert env.core.is_reserved_name("creator_x", "vip") is True
    assert env.core.is_reserved_name("moder_man", "moder") is True
    assert env.core.is_reserved_name("Admin1", "admin") is False
    assert env.core.is_reserved_name("Jason", "player") is False


def test_join_kicks_bad_nickname(env):
    p = env.add_player(1, "u-1", "Иван_П")
    env.core.on_player_join(p, True)
    assert env.kicks() and "Nickname" in env.kicks()[-1][1]
    # зарезервированный ник
    p2 = env.add_player(2, "u-2", "Admin1")
    env.core.on_player_join(p2, True)
    assert len(env.kicks()) == 2 and "Зарезервированный" in env.kicks()[-1][1]


def test_nickbind_cooldowns(env):
    core = env.core
    assert core.nickbind_cooldown_secs("creator") == 0
    assert core.nickbind_cooldown_secs("player") == 7 * 86400
    assert core.nickbind_cooldown_secs("vip") == 86400
    assert core.nickbind_cooldown_secs("moder") == 86400
    assert core.nickbind_cooldown_secs("admin") == 86400
    # нет привязки — можно
    assert core.can_rebind_name("u-new", "Any_Name") is True
    # привязка свежая, роль player — кулдаун 7 дней
    ns = core.namespaces["nickbind"]
    env.db_set(ns, "u-1", {"name": "Old_Nick", "ts": env.now() - 100})
    assert core.can_rebind_name("u-1", "New_Nick") is False
    assert core.can_rebind_name("u-1", "Old_Nick") is True  # то же имя — ок
    # creator без ограничений
    env.set_role("u-c", "creator")
    env.db_set(ns, "u-c", {"name": "Old", "ts": env.now() - 1})
    assert core.can_rebind_name("u-c", "Brand_New") is True


def test_join_kicks_frequent_rename(env):
    ns = env.core.namespaces["nickbind"]
    env.db_set(ns, "u-1", {"name": "Old_Nick", "ts": env.now() - 100})
    p = env.add_player(1, "u-1", "New_Nick")
    env.core.on_player_join(p, True)
    assert env.kicks() and "кулдаун" in env.kicks()[-1][1]


def test_bind_name_on_join(env):
    p = env.join(1, "u-1", "Jason_V")
    rec = env.db_get(env.core.namespaces["nickbind"], "u-1")
    assert rec is not None and rec["name"] == "Jason_V"


def test_nick_command_success(env):
    # creator — кулдаун привязки 0, смена ника доступна сразу
    env.set_role("u-1", "creator")
    p = env.join(1, "u-1", "Old_Nick")
    env.cmd("nick", p, ["New_Nick"])
    assert p.name == "New_Nick"
    rec = env.online_rec(1)
    assert rec is not None and rec["name"] == "New_Nick"
    profile = env.db_get(env.core.namespaces["profiles"], "u-1")
    assert profile is not None and profile["nickname"] == "New_Nick"
    assert any("[nick] Old_Nick → New_Nick" in b for b in env.broadcasts())
    # привязка обновлена
    rec2 = env.db_get(env.core.namespaces["nickbind"], "u-1")
    assert rec2["name"] == "New_Nick"


def test_nick_command_rejects_bad(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("nick", p, [])
    assert any("Usage: /nick" in t for _, t in env.chats(pid=1))
    env.cmd("nick", p, ["Иван"])
    assert any("латиница" in t for _, t in env.chats(pid=1))
    env.cmd("nick", p, ["Admin1"])
    assert any("Зарезервированный" in t for _, t in env.chats(pid=1))
    env.cmd("nick", p, ["Jason_V"])
    assert any("уже этот ник" in t for _, t in env.chats(pid=1))
    # имя не изменилось
    assert p.name == "Jason_V"


def test_nick_command_cooldown_blocks(env):
    ns = env.core.namespaces["nickbind"]
    env.db_set(ns, "u-1", {"name": "Old_Nick", "ts": env.now() - 100})
    p = env.add_player(1, "u-1", "Old_Nick")
    env.cmd("nick", p, ["Sneaky_Name"])
    assert any("кулдаун" in t for _, t in env.chats(pid=1))
    assert p.name == "Old_Nick"


# ---------------------------------------------------------------------------
# Скины и выбор персонажа из лаунчера
# ---------------------------------------------------------------------------

def test_skin_matrix(env):
    v = env.core.validate_skin
    assert select0(v("player", 81)) == (True, "civilian")
    assert select0(v("player", 350)) == (True, "civilian")
    assert select0(v("player", 80))[0] is False       # vip-пак закрыт
    assert select0(v("vip", 80)) == (True, "vip")
    assert select0(v("vip", 25))[0] is False
    assert select0(v("moder", 25)) == (True, "gov")
    assert select0(v("admin", 10)) == (True, "swat")
    assert select0(v("admin", 1))[0] is False
    assert select0(v("creator", 1)) == (True, "exclusive")
    assert select0(v("player", 999)) == (False, None)  # unknown
    # каталог: 350 записей, группы по матрице
    groups = env.core.skin_groups
    assert groups[1] == "exclusive"
    assert groups[10] == "swat" and groups[11] == "gov"
    assert groups[25] == "gov" and groups[26] == "vip"
    assert groups[80] == "vip" and groups[81] == "civilian"
    assert groups[350] == "civilian"


def select0(result):
    """(ok, group) из многовозвратной Lua-функции."""
    ok, group = result[0], result[1]
    return ok, group


def test_skin_command_persists(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("skin", p, ["100"])
    profile = env.db_get(env.core.namespaces["profiles"], "u-1")
    assert profile is not None and profile["skin_id"] == 100
    assert profile["skin_group"] == "civilian"
    assert any("[skin] Jason_V → модель #100 (civilian)" in b
               for b in env.broadcasts())
    # чужая группа — отказ
    env.cmd("skin", p, ["5"])
    assert any("недоступен для роли player" in t for _, t in env.chats(pid=1))
    # неизвестный id
    env.cmd("skin", p, ["9999"])
    assert any("Неизвестный скин" in t for _, t in env.chats(pid=1))


def test_join_applies_hwprofile_skin(env):
    """Выбор персонажа в лаунчере: skin_id из hwid-профиля применяется на join."""
    core = env.core
    env.db_set(core.namespaces["hwprofile"], HEX_HWID, {"skin_id": 120})
    p = env.add_player(1, "u-1", "Jason_V")
    # привязываем HWID к профилю игрока
    env.db_set(core.namespaces["profiles"], "u-1", {"hwid": HEX_HWID})
    core.on_player_join(p, True)
    profile = env.db_get(core.namespaces["profiles"], "u-1")
    assert profile is not None and profile["skin_id"] == 120


def test_join_ignores_invalid_hwprofile_skin(env):
    core = env.core
    env.db_set(core.namespaces["hwprofile"], HEX_HWID, {"skin_id": 5})  # swat
    env.db_set(core.namespaces["profiles"], "u-1", {"hwid": HEX_HWID})
    p = env.add_player(1, "u-1", "Jason_V")
    core.on_player_join(p, True)
    profile = env.db_get(core.namespaces["profiles"], "u-1")
    # swat-скин для player не применён
    assert profile is None or profile["skin_id"] is None


# ---------------------------------------------------------------------------
# Позиция / спавн / античит координат
# ---------------------------------------------------------------------------

def test_valid_coord_guard(env):
    v = env.core.valid_coord
    assert v(1.0, 2.0, 3.0) is True
    assert v(1e9, 0, 0) is False
    assert v(0, 0, "x") is False
    nan = float("nan")
    assert v(nan, 0, 0) is False


def test_first_join_teleports_to_hub(env):
    env.db_set(env.core.namespaces["hubs"], "jason_house",
               {"x": 10.0, "y": 20.0, "z": 30.0})
    env.join(1, "u-1", "Jason_V")
    assert env.teleports(1) == [(1, 10.0, 20.0, 30.0)]


def test_rejoin_restores_last_position(env):
    env.db_set(env.core.namespaces["pos"], "u-1",
               {"x": 1.5, "y": 2.5, "z": 3.5, "heading": 0, "ts": env.now()})
    env.join(1, "u-1", "Jason_V")
    assert env.teleports(1) == [(1, 1.5, 2.5, 3.5)]


def test_leave_saves_position(env):
    p = env.add_player(1, "u-1", "Jason_V", x=7.0, y=8.0, z=9.0)
    env.core.online_cache[1] = {"uid": "u-1", "name": "Jason_V", "role": "player",
                                "x": 7.0, "y": 8.0, "z": 9.0, "heading": 0}
    env.core.on_player_leave(p, "quit")
    saved = env.db_get(env.core.namespaces["pos"], "u-1")
    assert saved is not None
    assert (saved["x"], saved["y"], saved["z"]) == (7.0, 8.0, 9.0)
    assert env.online_rec(1) is None


def test_tick_autosave_accumulates(env):
    p = env.add_player(1, "u-1", "Jason_V", x=1.0, y=2.0, z=3.0)
    env.core.online_cache[1] = {"uid": "u-1", "name": "Jason_V", "role": "player",
                                "x": 1.0, "y": 2.0, "z": 3.0, "heading": 0}
    env.core.on_tick(59_000)
    assert env.db_get(env.core.namespaces["pos"], "u-1") is None
    env.core.on_tick(1_000)
    assert env.db_get(env.core.namespaces["pos"], "u-1") is not None


def test_move_anticheat_invalid_coords_teleports_home(env):
    env.db_set(env.core.namespaces["hubs"], "jason_house",
               {"x": 1.0, "y": 2.0, "z": 3.0})
    p = env.join(1, "u-1", "Jason_V")
    env.core.on_player_move(p, 1e9, 0, 0, 0)
    assert env.teleports(1)[-1] == (1, 1.0, 2.0, 3.0)
    assert any("Некорректные координаты" in t for _, t in env.chats(pid=1))
    # валидные координаты обновляют кэш
    env.core.on_player_move(p, 10.0, 20.0, 30.0, 90)
    rec = env.online_rec(1)
    assert (rec.x, rec.y, rec.z) == (10.0, 20.0, 30.0)


# ---------------------------------------------------------------------------
# Чат: антифлуд
# ---------------------------------------------------------------------------

def test_chat_flood_cooldown(env):
    core = env.core
    p = env.join(1, "u-1", "Jason_V")
    assert core.on_chat_message(p, "первое") is True
    assert core.on_chat_message(p, "второе сразу") is False  # флуд
    # служебный /auth не показываем в общем чате
    p2 = env.join(2, "u-2", "Other_Guy")
    assert core.on_chat_message(p2, "/auth secret-token") is False


def test_chat_cd_cleanup_on_leave(env):
    core = env.core
    p = env.join(1, "u-1", "Jason_V")
    assert core.on_chat_message(p, "раз") is True
    assert core.chat_cd[1] is not None
    core.on_player_leave(p, "quit")
    assert core.chat_cd[1] is None


# ---------------------------------------------------------------------------
# Модерация: /kick, /ban, /report, /setrole
# ---------------------------------------------------------------------------

def test_kick_requires_moder(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("kick", p, ["2"])
    assert any("Недостаточно прав" in t for _, t in env.chats(pid=1))
    env.set_role("u-1", "moder")
    p2 = env.join(2, "u-2", "Bad_Guy")
    env.cmd("kick", p, ["2", "гриф"])
    assert env.kicks() and env.kicks()[-1] == (2, "гриф")


def test_kick_saves_position_before_kick(env):
    env.set_role("u-m", "moder")
    m = env.join(1, "u-m", "Moder_Man", x=1.0, y=2.0, z=3.0)
    v = env.add_player(2, "u-2", "Bad_Guy", x=4.0, y=5.0, z=6.0)
    env.core.online_cache[2] = {"uid": "u-2", "name": "Bad_Guy", "role": "player",
                                "x": 4.0, "y": 5.0, "z": 6.0, "heading": 0}
    env.cmd("kick", m, ["2"])
    saved = env.db_get(env.core.namespaces["pos"], "u-2")
    assert saved is not None and (saved["x"], saved["y"], saved["z"]) == (4.0, 5.0, 6.0)


def test_ban_requires_admin_and_bans_by_hwid(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("ban", p, ["u-2"])
    assert any("Недостаточно прав" in t for _, t in env.chats(pid=1))
    env.set_role("u-1", "admin")
    v = env.join(2, "u-2", "Bad_Guy")
    env.cmd("ban", p, ["u-2", HEX_HWID, "читер"])
    assert env.bans() and env.bans()[-1][0] == 2
    ban_rec = env.db_get(env.core.namespaces["hwid_ban"], HEX_HWID)
    assert ban_rec is not None and ban_rec["reason"] == "читер"


def test_report_flow(env):
    env.set_role("u-m", "moder")
    env.join(1, "u-m", "Mod_Man")
    p = env.join(2, "u-2", "Bad_Guy")
    env.cmd("report", p, ["Bad_Guy", "гриф", "на", "сервере"])
    reports = env.db_get(env.core.namespaces["reports"], "list")
    assert reports is not None and len(reports) == 1
    r = reports[1]
    assert r["target"] == "Bad_Guy" and r["reason"] == "гриф на сервере"
    # модерация получила жалобу, автор — подтверждение
    staff_chats = [t for pid, t in env.chats(pid=1)]
    assert any("[REPORT]" in t for t in staff_chats)
    assert any("Жалоба передана модерации" in t for _, t in env.chats(pid=2))
    # оффлайн-цель
    env.cmd("report", p, ["Ghost_Player", "причина"])
    assert any("оффлайн" in t for _, t in env.chats(pid=2))
    # usage
    env.cmd("report", p, [])
    assert any("Usage: /report" in t for _, t in env.chats(pid=2))


def test_setrole_creator_only(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("setrole", p, ["u-2", "admin"])
    assert any("Недостаточно прав" in t for _, t in env.chats(pid=1))
    env.set_role("u-1", "creator")
    p2 = env.add_player(1, "u-1", "Jason_V")
    env.core.on_player_join(p2, False)
    env.cmd("setrole", p2, ["u-2", "admin"])
    assert env.db_get(env.core.namespaces["roles"], "u-2") == "admin"
    # невалидная роль
    env.cmd("setrole", p2, ["u-3", "superuser"])
    assert env.db_get(env.core.namespaces["roles"], "u-3") is None
    assert any("Usage: /setrole" in t for _, t in env.chats(pid=1))


# ---------------------------------------------------------------------------
# Очередь админ-команд VPS API + заглушка ивентов + экспорт онлайна
# ---------------------------------------------------------------------------

def _run_adminq(env, cmds):
    env.db_set(env.core.namespaces["adminq"], "list", cmds)
    return env.core.process_admin_queue()


def test_admin_queue_setrole_kick_ban(env):
    v = env.join(1, "u-1", "Victim")
    m = env.join(2, "u-2", "Mod_Man")
    done = _run_adminq(env, [
        {"action": "setrole", "uid": "u-1", "role": "admin"},
        {"action": "kick", "uid": "u-2", "reason": "тест"},
    ])
    assert done == 2
    assert env.db_get(env.core.namespaces["roles"], "u-1") == "admin"
    assert env.kicks() and env.kicks()[-1] == (2, "тест")


def test_admin_queue_ban_unban(env):
    env.join(1, "u-1", "Bad_Guy")
    done = _run_adminq(env, [
        {"action": "ban", "uid": "u-1", "reason": "чит"},
        {"action": "unban", "hwid": HEX_HWID},
    ])
    assert done == 2
    assert env.bans() and env.bans()[-1][0] == 1
    assert not env.db_get(env.core.namespaces["hwid_ban"], HEX_HWID)


def test_admin_queue_invalid_role_ignored(env):
    done = _run_adminq(env, [{"action": "setrole", "uid": "u-1", "role": "root"}])
    assert done == 0
    assert env.db_get(env.core.namespaces["roles"], "u-1") is None


def test_admin_queue_uid_fallback_to_target(env):
    env.join(1, "u-1", "Target_Guy")
    done = _run_adminq(env, [{"action": "kick", "target": "u-1"}])
    assert done == 1
    assert env.kicks() and env.kicks()[-1][0] == 1


def test_admin_queue_vip_ttl_and_say(env):
    env.join(1, "u-1", "Donor")
    done = _run_adminq(env, [
        {"action": "vip", "uid": "u-1", "days": 7},
        {"action": "say", "text": "  спасибо за донат!  "},
    ])
    assert done == 2
    assert env.db_get(env.core.namespaces["roles"], "u-1") == "vip"
    vu = env.db_get(env.core.namespaces["vip_until"], "u-1")
    assert vu is not None and vu["until_ts"] > env.now()
    assert any(b == "[DONATE] спасибо за донат!" for b in env.broadcasts())
    # невалидные дни игнорируются
    done = _run_adminq(env, [{"action": "vip", "uid": "u-9", "days": 0}])
    assert done == 0


def test_admin_queue_givecash_removed(env):
    """Экономические действия из очереди удалены: givecash больше не выполняется."""
    env.join(1, "u-1", "Player_One")
    done = _run_adminq(env, [{"action": "givecash", "uid": "u-1", "amount": 100}])
    assert done == 0
    assert any("неизвестное действие: givecash" in m for m in env.server_logs())


def test_event_stub_enqueues_force(env):
    core = env.core
    assert core.enqueue_event("chaos_night") is True
    q = env.db_get(core.namespaces["eventq"], "force")
    assert q is not None and len(q) == 1 and q[1]["id"] == "chaos_night"
    assert core.enqueue_event("") is False
    # хвост очереди — 8 записей
    for i in range(10):
        core.enqueue_event(f"evt_{i}")
    q = env.db_get(core.namespaces["eventq"], "force")
    assert len(q) == 8
    assert core.event_tail == 8
    assert q[1]["id"] == "evt_2"
    # adminq event-действие пишет в ту же очередь
    _run_adminq(env, [{"action": "event", "id": "admin_evt"}])
    q = env.db_get(core.namespaces["eventq"], "force")
    assert len(q) == 8
    assert q[8]["id"] == "admin_evt"


def test_tick_exports_online_status(env):
    env.join(1, "u-1", "Jason_V")
    env.core.on_tick(5_000)
    status = env.db_get(env.core.namespaces["online"], "status")
    assert status is not None
    assert status["count"] == 1
    players_list = status["players"]
    assert players_list is not None and players_list[1]["uid"] == "u-1"
    assert players_list[1]["role"] == "player"


# ---------------------------------------------------------------------------
# Погода и игровое время (§4.6)
# ---------------------------------------------------------------------------

def test_weather_parse_and_time_helpers(env):
    core = env.core
    parse = core.parse_weather_arg
    assert parse("clear") == "CLEAR"
    assert parse("xMas") == "XMAS"
    assert parse("SNOWLIGHT") == "SNOWLIGHT"
    assert parse("tornado") is None
    assert parse(42) is None
    assert core.format_weather_line("XMAS", 7, 5) == "WEATHER XMAS 7 5"
    assert core.format_weather_line(None, 1, 2) == "WEATHER CLEAR 1 2"
    adv = core.advance_game_time
    assert adv(23, 59, 2) == (0, 0)       # 1 игровая минута = 2 реальных сек
    assert adv(12, 0, 120) == (13, 0)     # 120 реальных сек = 60 игровых минут
    assert adv(0, 0, 24 * 3600 + 120) == (1, 0)


def test_weather_command_admin_gating(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("weather", p, ["rain"])
    assert any("Недостаточно прав" in t for _, t in env.chats(pid=1))
    env.cmd("snow", p, [])
    assert any("Недостаточно прав" in t for _, t in env.chats(pid=1))
    env.cmd("time", p, ["5"])
    assert any("Недостаточно прав" in t for _, t in env.chats(pid=1))
    # /forecast доступен всем
    env.cmd("forecast", p, [])
    assert any("[forecast]" in t for _, t in env.chats(pid=1))


def test_weather_command_sets_state(env):
    env.set_role("u-1", "admin")
    p = env.join(1, "u-1", "Admin_Guy")
    env.cmd("weather", p, ["thunder"])
    assert env.wget("winter") is False
    assert env.core.current_weather_name() == "THUNDER"
    assert any("WEATHER THUNDER" in b for b in env.broadcasts())
    assert "thunder" in env.weather_calls()
    # невалидный тип
    env.cmd("weather", p, ["tornado"])
    assert any("Usage: /weather" in t for _, t in env.chats(pid=1))
    # зимний тип включает зимний режим
    env.cmd("weather", p, ["snowlight"])
    assert env.wget("winter") is True and env.wget("wtype") == "SNOWLIGHT"


def test_snow_toggles_xmas(env):
    env.set_role("u-1", "admin")
    p = env.join(1, "u-1", "Admin_Guy")
    env.cmd("snow", p, [])
    assert env.wget("winter") is True and env.wget("wtype") == "XMAS"
    assert any("Новогодний снег включён" in t for _, t in env.chats(pid=1))
    # повторный вызов выключает и возвращает цикл (EXTRASUNNY)
    env.cmd("snow", p, [])
    assert env.wget("winter") is False
    assert env.wget("idx") == 1
    assert env.core.current_weather_name() == "EXTRASUNNY"
    assert any("Снег выключен" in t for _, t in env.chats(pid=1))


def test_weather_cycle_every_15_minutes(env):
    env.join(1, "u-1", "Jason_V")
    env.wset("idx", 1)
    env.wset("weather_acc", 0)
    env.wset("winter", False)
    env.core.on_tick(15 * 60 * 1000)
    assert env.wget("idx") == 2  # CLEAR
    assert any("WEATHER CLEAR" in b for b in env.broadcasts())
    # на 7-м шаге цикла заворачиваем на 1
    env.wset("idx", 7)
    env.wset("weather_acc", 0)
    env.core.on_tick(15 * 60 * 1000)
    assert env.wget("idx") == 1


def test_winter_freezes_weather_cycle(env):
    env.join(1, "u-1", "Jason_V")
    env.wset("winter", True)
    env.wset("wtype", "XMAS")
    env.wset("idx", 3)
    env.wset("weather_acc", 0)
    env.core.on_tick(15 * 60 * 1000)
    # цикл Frozen: idx не меняется, погода остаётся XMAS
    assert env.wget("idx") == 3
    assert env.core.current_weather_name() == "XMAS"


def test_game_time_1_hour_per_2_minutes(env):
    env.join(1, "u-1", "Jason_V")
    env.wset("hour", 12)
    env.wset("minute", 0)
    env.wset("time_acc", 0)
    env.core.on_tick(2_000)   # 2 реальных секунды = 1 игровая минута
    assert env.wget("minute") == 1
    env.core.on_tick(58_000)  # +29 игровых минут
    assert env.wget("minute") == 30
    # world.set_time вызывался
    assert env.times()


def test_time_command_bounds_and_apply(env):
    env.set_role("u-1", "admin")
    p = env.join(1, "u-1", "Admin_Guy")
    env.cmd("time", p, ["25"])
    assert any("Usage: /time" in t for _, t in env.chats(pid=1))
    env.cmd("time", p, ["-1"])
    assert any("Usage: /time" in t for _, t in env.chats(pid=1))
    env.cmd("time", p, ["7"])
    assert env.wget("hour") == 7 and env.wget("minute") == 0
    assert any("[time] Игровое время → 07:00" in t for _, t in env.chats(pid=1))
    assert any("WEATHER" in b for b in env.broadcasts())


def test_forecast_lists_next_stage(env):
    p = env.join(1, "u-1", "Jason_V")
    env.wset("idx", 2)  # CLEAR
    env.wset("winter", False)
    env.cmd("forecast", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "[forecast]" in text and "CLEAR" in text and "CLOUDS" in text


def test_weather_state_persistence(env):
    core = env.core
    env.db_set(core.namespaces["weather"], "state",
               {"idx": 5, "hour": 3, "minute": 7, "winter": True, "wtype": "XMAS"})
    core.load_weather_state()
    ws = core.weather_state
    assert ws["idx"] == 5 and ws["hour"] == 3 and ws["minute"] == 7
    assert ws["winter"] is True and ws["wtype"] == "XMAS"
    # мусорный wtype при winter -> зимний режим сбрасывается
    env.db_set(core.namespaces["weather"], "state",
               {"idx": 1, "hour": 12, "minute": 0, "winter": True, "wtype": "tornado"})
    core.load_weather_state()
    assert ws["winter"] is False and ws["wtype"] is None


# ---------------------------------------------------------------------------
# /help и /testall
# ---------------------------------------------------------------------------

def test_help_lists_role_commands(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("help", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "LeonidaNet" in text and "роли player" in text
    for cmd in ("/help", "/skin", "/nick", "/report", "/testall", "/snow", "/forecast"):
        assert cmd in text
    assert "/kick" not in text       # player не видит модер-команды
    env.set_role("u-1", "admin")
    env.cmd("help", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "/kick" in text and "/ban" in text and "/weather" in text
    assert "/setrole" not in text    # admin не видит creator-команды


def test_testall_selfcheck_passes(env):
    p = env.join(1, "u-1", "Jason_V")
    env.cmd("testall", p, [])
    text = [t for _, t in env.chats(pid=1)][-1]
    assert "[testall]" in text
    assert "Провал" not in text  # все проверки ядра зелёные
    m = re.search(r'\[testall\] (\d+)/(\d+) проверок пройдено', text)
    assert m, f"Формат [testall] не найден: {text!r}"
    passed, total = int(m.group(1)), int(m.group(2))
    assert passed == total, f"{passed}/{total} — есть провалы"