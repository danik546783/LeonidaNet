"""tests/test_leonida_events.py — юнит-тесты Lua-логики resources/leonida-events.

Запускают НАСТОЯЩИЙ server.lua через lupa (Lua 5.4) с теми же заглушками API,
что и test_leonida_core (on/players/db/commands/world/vehicles/inventory/server).

Запуск:
  python -m pytest tests/test_leonida_events.py
(lupa ставится в .pytest_deps — так же, как pytest; см. AGENTS.md)
"""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / ".pytest_deps"))
sys.path.insert(0, str(ROOT / "tests"))

try:
    from lupa import lua54 as _lua54
except ImportError:  # pragma: no cover
    pytest.skip("lupa (Lua 5.4) не установлен в .pytest_deps", allow_module_level=True)

from test_leonida_core import STUB_PRELUDE, _lua_entries  # noqa: E402

SERVER_LUA = ROOT / "resources" / "leonida-events" / "server.lua"
RESOURCE_TOML = ROOT / "resources" / "leonida-events" / "resource.toml"

AUTO_IDS = {
    "hill_king", "sprint", "armored_truck", "cop_waves", "rare_car",
    "drift_king", "derby", "infected", "supply_drop", "blackout",
}
CHAOS_IDS = {
    "meteor_rain", "slippery_roads", "low_gravity", "car_explosions",
    "supercarsforall", "storm",
}

# Детерминированный набор POI (переопределяет DEFAULT_POIS через KV).
POIS = {
    "hill": [{"x": 10.0, "y": 20.0, "z": 30.0}],
    "sprint_start": {"x": 0.0, "y": 0.0, "z": 0.0},
    "sprint_waypoints": [
        {"x": 50.0, "y": 0.0, "z": 0.0},
        {"x": 100.0, "y": 0.0, "z": 0.0},
        {"x": 150.0, "y": 0.0, "z": 0.0},
    ],
    "sprint_finish": {"x": 150.0, "y": 0.0, "z": 0.0},
    "bank": {"x": -10.0, "y": -10.0, "z": 0.0},
    "drop": {"x": 200.0, "y": 0.0, "z": 0.0},
    "arena": {"x": 5.0, "y": 5.0, "z": 0.0},
    "district": {"x": 0.0, "y": 0.0, "z": 0.0},
    "sky": {"x": 0.0, "y": 0.0, "z": 300.0},
    "supply": [{"x": 30.0, "y": 0.0, "z": 0.0}],
    "lantern": [
        {"x": 40.0, "y": 0.0, "z": 0.0},
        {"x": 45.0, "y": 0.0, "z": 0.0},
        {"x": 50.0, "y": 0.0, "z": 0.0},
    ],
}
HUB = {"x": 0.0, "y": 0.0, "z": 0.0}


class EventsEnv:
    """Lua 5.4 runtime + заглушки API + загруженный модуль leonida-events."""

    def __init__(self, test_mode: bool = True, pois: bool = True, hub: bool = True):
        self.lua = _lua54.LuaRuntime()
        self.lua.execute(STUB_PRELUDE)
        g = self.lua.globals()
        g["_SRC"] = SERVER_LUA.read_text(encoding="utf-8")
        if test_mode:
            g["__LEONIDA_TEST_MODE"] = True
            self.ev = self.lua.eval('assert(load(_SRC, "server.lua"))()')
        else:
            self.lua.execute('assert(load(_SRC, "server.lua"))()')
            self.ev = None
        if pois:
            self.db_set("events_pois", "list", POIS)
        if hub:
            self.db_set("hubs", "jason_house", HUB)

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

    def teleports(self):
        return [(e["id"], e["x"], e["y"], e["z"]) for e in self.logs("teleports")]

    def spawns(self):
        return [(e["id"], e["model"]) for e in self.logs("spawns")]

    def weather(self):
        return [e["name"] for e in self.logs("weather")]

    def times(self):
        return [(e["h"], e["m"]) for e in self.logs("times")]

    def money(self, pid):
        m = self.stub().money[pid]
        return (m[1], m[2]) if m is not None else (0, 0)

    def lua_len(self, t):
        g = self.lua.globals()
        g["_L_T"] = t
        return self.lua.execute("return #_L_T")

    # --- хелперы ------------------------------------------------------------
    def _to_lua(self, v):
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

    def move(self, pid, x, y, z):
        self.ev.on_player_move(self.stub().players[pid], x, y, z, 0.0)

    def tick(self, dt_ms):
        self.ev.on_tick(dt_ms)

    def set_role(self, uid, role):
        self.db_set("leonida_roles", uid, role)

    def cmd(self, name, player, args):
        self.lua.globals()["_CMD_ARGS"] = self.lua.table_from(list(args))
        self.lua.globals()["_CMD_FN"] = self.ev.commands[name]
        self.lua.globals()["_CMD_PL"] = player
        self.lua.execute('_CMD_FN(_CMD_PL, _CMD_ARGS)')


@pytest.fixture()
def env():
    return EventsEnv()
# ---------------------------------------------------------------------------
# Ресурс, каталог и боевая проводка
# ---------------------------------------------------------------------------

def test_resource_toml_manifest():
    text = RESOURCE_TOML.read_text(encoding="utf-8")
    for key in ('name = "leonida-events"', 'entry = "server.lua"', "enabled = true"):
        assert key in text


def test_catalog_complete(env):
    ev = env.ev
    assert env.lua_len(ev.events) == 16
    assert env.lua_len(ev.auto) == 10
    ids = {d["id"] for d in _lua_entries(ev.events)}
    assert ids == AUTO_IDS | CHAOS_IDS
    for d in _lua_entries(ev.events):
        assert d["name"] and d["duration"] > 0
        assert d["kind"] in ("auto", "chaos")
    for cid in CHAOS_IDS:
        assert ev.by_id[cid]["kind"] == "chaos"
    for aid in AUTO_IDS:
        assert ev.by_id[aid]["kind"] == "auto"


def test_production_wiring():
    env = EventsEnv(test_mode=False)
    stub = env.stub()
    for event in ("playerJoin", "playerLeave", "playerMove", "playerDeath", "tick"):
        assert stub.events[event] is not None, f"событие {event} не зарегистрировано"
    registered = set(_lua_entries(stub.cmd_names))
    assert {"event", "eventlist", "eventstop", "eventwebhook"} <= registered
    t = stub.commands
    for name in ("event", "eventlist", "eventstop"):
        assert t[name].usage


# ---------------------------------------------------------------------------
# Диспетчер: таймер, тизер, gate по онлайну
# ---------------------------------------------------------------------------

def test_random_gap_and_pick(env):
    ev = env.ev
    lo, hi = ev.balance["gap_min_ms"], ev.balance["gap_max_ms"]
    assert (lo, hi) == (15 * 60 * 1000, 20 * 60 * 1000)
    for _ in range(30):
        gap = ev.random_gap()
        assert lo <= gap <= hi
        assert ev.pick_auto_event()["kind"] == "auto"


def test_dispatcher_gate_and_teaser(env):
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    ev.set_next_in_ms(300000)
    env.tick(60000)
    assert ev.get_active() is None            # gate: 1 игрок — таймер на паузе
    assert ev.get_next_in_ms() == 300000      # не тикает при <2 игроках
    env.add_player(2, "u2", "Oleg")
    ev.set_next_in_ms(65000)
    env.tick(10000)                            # next=55000 <= TEASE_MS(60000)
    tp, ton = ev.get_teaser()
    assert ton is True and tp is not None
    assert any("Через минуту" in c for _, c in env.chats())
    env.tick(56000)                            # next <= 0 -> старт
    assert ev.get_active() is not None
    log = _lua_entries(env.db_get("events", "log"))
    starts = [e for e in log if e["kind"] == "start"]
    assert starts and starts[-1]["extra"] == "auto"
    gap = ev.get_next_in_ms()
    assert ev.balance["gap_min_ms"] <= gap <= ev.balance["gap_max_ms"]


def test_dispatcher_teaser_streammode_hidden(env):
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    env.add_player(2, "u2", "Oleg")
    env.db_set("leonida_streammode", "u2", True)
    ev.set_next_in_ms(65000)
    env.tick(10000)
    teasers1 = [c for _, c in env.chats(1) if "Через минуту" in c]
    teasers2 = [c for _, c in env.chats(2) if "Через минуту" in c]
    assert len(teasers1) == 1
    assert teasers2 == []                      # streammode скрывает тизер


# ---------------------------------------------------------------------------
# Награды: дневной кэп $50,000/uid
# ---------------------------------------------------------------------------

def test_reward_daily_cap(env):
    env.add_player(1, "u1", "Ivan")
    g1 = env.ev.reward_for("u1", 1, 30000)
    g2 = env.ev.reward_for("u1", 1, 30000)
    g3 = env.ev.reward_for("u1", 1, 10000)
    assert (g1, g2, g3) == (30000, 20000, 0)
    assert env.money(1)[0] == 50000
    g4 = env.ev.reward_for("u2", 1, 5000)      # другой uid — свой лимит
    assert g4 == 5000


# ---------------------------------------------------------------------------
# Игровые ивенты
# ---------------------------------------------------------------------------

def test_start_unknown_and_double(env):
    ev = env.ev
    ok, err = ev.start_event("no_such_event", "test")
    assert ok is False and err == "unknown"
    env.add_player(1, "u1", "Ivan")
    ok, _ = ev.start_event("hill_king", "test")
    assert ok is True
    ok, err = ev.start_event("sprint", "test")
    assert ok is False and err == "already_active"


def test_hill_king_hold_60s(env):
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    env.add_player(2, "u2", "Oleg")
    ok, _ = ev.start_event("hill_king", "test")
    assert ok
    assert len(env.teleports()) == 2          # обоих на вершину
    for _ in range(60):
        env.move(1, 10.0, 20.0, 30.0)         # держимся на вершине
        env.tick(1000)
    assert ev.get_active() is None
    assert env.money(1)[0] == 10000
    assert any("Победитель: Ivan" in b for b in env.broadcasts())
    assert any(t == "Победа: Царь горы" for _, t, _ in env.notifies(1))


def test_sprint_waypoints_win(env):
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    env.add_player(2, "u2", "Oleg")
    env.ev.start_event("sprint", "test")
    assert len(env.spawns()) == 2             # sport каждому
    for x in (50.0, 100.0, 150.0):
        env.move(1, x, 0.0, 0.0)
    assert ev.get_active() is None            # финиш на 3-м waypoint'е
    assert env.money(1)[0] == 15000
    assert any("Победитель спринта: Ivan" in b for b in env.broadcasts())


def test_armored_truck_early_delivery(env):
    env.add_player(1, "u1", "Guard1")
    env.add_player(2, "u2", "Guard2")
    env.ev.start_event("armored_truck", "test")
    env.move(1, 200.0, 0.0, 0.0)              # охрана у точки сброса
    assert env.ev.get_active() is None        # truck_early
    assert env.money(1)[0] == 25000           # 50000 / 2 охранника
    assert env.money(2)[0] == 25000


def test_cop_waves_timeout_rewards(env):
    env.add_player(1, "u1", "Ivan")
    env.add_player(2, "u2", "Oleg")
    env.ev.start_event("cop_waves", "test")
    for _ in range(10):
        env.tick(30000)                       # 10 x 30s = 300s duration
    assert env.ev.get_active() is None
    assert env.money(1)[0] == 20000
    assert env.money(2)[0] == 20000
    assert any("Волна 6 копов" in b for b in env.broadcasts())


def test_derby_last_survivor(env):
    env.add_player(1, "u1", "Ivan")
    p2 = env.add_player(2, "u2", "Oleg")
    env.ev.start_event("derby", "test")
    env.ev.on_player_death(env.stub().players[1], None)
    assert env.ev.get_active() is None        # derby_last
    assert env.money(2)[0] == 12000
    assert any("выбыл из дерби" in b for b in env.broadcasts())


def test_derby_leave_counts_as_elimination(env):
    env.add_player(1, "u1", "Ivan")
    env.add_player(2, "u2", "Oleg")
    env.ev.start_event("derby", "test")
    p1 = env.stub().players[1]
    del env.stub().players[1]
    env.ev.on_player_leave(p1, "quit")
    assert env.ev.get_active() is None
    assert env.money(2)[0] == 12000


def test_infected_spread_and_last_clean_wins(env):
    env.add_player(1, "u1", "A")
    env.add_player(2, "u2", "B")
    env.add_player(3, "u3", "C")
    env.ev.start_event("infected", "test")
    st = env.ev.get_active()
    g = env.lua.globals()
    g["_ST_T"] = st
    # детерминизм: заражённый только pid 2
    env.lua.execute('_ST_T.data.infected = {}; _ST_T.data.infected[2] = true')
    env.move(2, 100.0, 0.0, 0.0)              # позиция заражённого
    env.move(3, 101.0, 0.0, 0.0)              # C касается -> заражается
    assert any("C заражён" in b for b in env.broadcasts())
    for _ in range(60):
        env.tick(1000)                        # 60с при 1 чистом -> infected_last
    assert env.ev.get_active() is None
    assert env.money(1)[0] == 10000           # последний нетронутый


def test_infected_all_ends_event(env):
    env.add_player(1, "u1", "A")
    env.add_player(2, "u2", "B")
    env.ev.start_event("infected", "test")
    st = env.ev.get_active()
    g = env.lua.globals()
    g["_ST_T"] = st
    env.lua.execute('_ST_T.data.infected = {}; _ST_T.data.infected[1] = true; _ST_T.data.infected[2] = true')
    env.tick(1000)                            # clean == 0 -> infected_all
    assert env.ev.get_active() is None
    assert any("Заразил всех" in b for b in env.broadcasts())


def test_supply_drop_carry_to_hub(env):
    env.add_player(1, "u1", "Ivan")
    env.add_player(2, "u2", "Oleg")
    env.ev.start_event("supply_drop", "test")
    assert len(env.spawns()) == 2             # plane каждому
    env.move(1, 30.0, 0.0, 0.0)               # подобрать ящик
    assert any("подобрали ящик" in c for _, c in env.chats(1))
    env.move(1, 0.0, 0.0, 0.0)                # донести в хаб
    assert env.ev.get_active() is None        # supply_done
    assert env.money(1)[0] == 8000


def test_blackout_three_lamps_and_restore(env):
    env.add_player(1, "u1", "Ivan")
    env.ev.start_event("blackout", "test")
    assert env.weather()[-1] == "night"       # changes_world
    assert env.times()[-1] == (0, 0)
    for lx in (40.0, 45.0, 50.0):
        env.move(1, lx, 0.0, 0.0)             # фонарь в руки
        env.move(1, 0.0, 0.0, 0.0)            # в хаб
    assert env.ev.get_active() is None        # blackout_done 3/3
    assert env.money(1)[0] == 9000            # 3 x 3000
    # восстановление мира из снапшота (дефолты: clear / 12:00)
    assert env.weather()[-1] == "clear"
    assert env.times()[-1] == (12, 0)


# ---------------------------------------------------------------------------
# Команды: /event, /eventlist, /eventstop, /eventwebhook
# ---------------------------------------------------------------------------

def test_event_command_admin_only(env):
    env.add_player(1, "u1", "Fan")
    env.cmd("event", env.stub().players[1], ["low_gravity"])
    assert any("admin" in c for _, c in env.chats(1))
    assert env.ev.get_active() is None
    env.set_role("u1", "admin")
    env.cmd("event", env.stub().players[1], ["low_gravity"])
    assert env.ev.get_active() is not None
    assert any("[EVENTFLAG] lowgrav on" in b for b in env.broadcasts())


def test_eventlist_shows_all_and_status(env):
    env.add_player(1, "u1", "Ivan")
    env.cmd("eventlist", env.stub().players[1], [])
    text = "\n".join(c for _, c in env.chats(1))
    for eid in AUTO_IDS | CHAOS_IDS:
        assert eid in text
    env.ev.start_event("storm", "test")
    env.cmd("eventlist", env.stub().players[1], [])
    text = env.chats(1)[-1][1]
    assert "[АКТИВЕН]" in text and "Сейчас идёт" in text


def test_eventstop_admin(env):
    env.add_player(1, "u1", "Fan")
    env.cmd("eventstop", env.stub().players[1], [])
    assert any("admin" in c for _, c in env.chats(1))   # не-admin отклонён
    env.set_role("u1", "admin")
    env.cmd("eventstop", env.stub().players[1], [])
    assert any("нет активного" in c for _, c in env.chats(1))
    env.ev.start_event("low_gravity", "test")
    env.cmd("eventstop", env.stub().players[1], [])
    assert env.ev.get_active() is None
    assert any("[EVENTFLAG] lowgrav off" in b for b in env.broadcasts())
    assert env.ev.get_next_in_ms() is not None  # таймер перезапущен


def test_webhook_token_flow(env):
    env.add_player(1, "u1", "Boss")
    env.add_player(2, "u2", "Fan")
    env.set_role("u1", "admin")
    admin = env.stub().players[1]
    fan = env.stub().players[2]
    # токен не зарегистрирован; не-admin отклонён
    env.cmd("eventwebhook", fan, ["tok", "storm"])
    assert any("не зарегистрирован" in c for _, c in env.chats(2))
    assert env.ev.get_active() is None
    # admin регистрирует токен и сразу запускает ивент
    env.cmd("eventwebhook", admin, ["tok123", "storm"])
    assert env.db_get("events", "webhook_token") == "tok123"
    assert env.ev.get_active()["id"] == "storm"
    env.cmd("eventstop", admin, [])
    # неверный токен
    env.cmd("eventwebhook", fan, ["wrong", "meteor_rain"])
    assert any("Неверный токен" in c for _, c in env.chats(2))
    assert env.ev.get_active() is None
    # верный токен — запуск без роли admin
    env.cmd("eventwebhook", fan, ["tok123", "meteor_rain"])
    assert env.ev.get_active()["id"] == "meteor_rain"


def test_chaos_not_in_auto_pool(env):
    ev = env.ev
    auto_ids = {d["id"] for d in _lua_entries(ev.auto)}
    assert auto_ids == AUTO_IDS
    assert not (auto_ids & CHAOS_IDS)


# ---------------------------------------------------------------------------
# Модуль 3: очередь events:force (adminq API / донат-ивент)
# ---------------------------------------------------------------------------

def test_force_queue_starts_event(env):
    """Элемент очереди force запускает ивент через тик диспетчера."""
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    env.db_set("events", "force", [{"id": "storm", "ts": 1}])
    env.tick(1000)
    assert ev.get_active() is not None and ev.get_active()["id"] == "storm"
    fq = env.db_get("events", "force")
    assert fq is None or env.lua_len(fq) == 0
    assert any("Стартовал ивент" in b for b in env.broadcasts())


def test_force_queue_waits_when_active_and_keeps_item(env):
    """Пока ивент идёт — очередь не трогается; после — запускается."""
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    env.db_set("events", "force", [{"id": "slippery_roads", "ts": 1}])
    ev.start_event("storm", "test")
    env.tick(1000)  # ивент активен — очередь ждёт
    assert ev.get_active()["id"] == "storm"
    q = env.db_get("events", "force")
    assert q and q[1]["id"] == "slippery_roads"
    ev.finish_event("timeout", None)
    env.tick(1000)  # следующий тик — очередь обрабатывается
    assert ev.get_active()["id"] == "slippery_roads"


def test_force_queue_bad_item_skipped(env):
    """Мусорный элемент (без id) отбрасывается, тик не падает."""
    ev = env.ev
    env.add_player(1, "u1", "Ivan")
    env.db_set("events", "force", [{"ts": 1}, "broken"])
    g = env.lua.globals()
    g["_FN"] = env.ev.handle_force_queue
    g["_R"] = None
    env.lua.execute("_R = _FN()")
    assert g["_R"] == 0
    assert env.ev.get_active() is None