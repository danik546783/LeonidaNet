"""Юнит-тесты HTTP Admin API (deploy_vps/relay_monitor.py).

Проверяют защиту от подбора токена (rate-limit), лимит тела запроса (413),
строгую валидацию типов и защиту роли creator. DB_path подменяется на tmp,
ADMIN_TOKEN_PATH — на временный файл; сетевые пробы не запускаются.
"""
from __future__ import annotations

import importlib.util
import json
import sqlite3
import time
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[1]
MONITOR_PATH = REPO_ROOT / "deploy_vps" / "relay_monitor.py"


def _load_monitor(tmp_path, monkeypatch):
    """Загрузить relay_monitor.py как модуль с изолированными путями."""
    token_file = tmp_path / "admin_token.sha256"
    token_file.write_text("a" * 64, encoding="utf-8")
    monkeypatch.setenv("LEONIDA_ADMIN_TOKEN", str(token_file))
    spec = importlib.util.spec_from_file_location("relay_monitor_mod", MONITOR_PATH)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    mod.DATA_DIR = str(tmp_path)
    mod.DB_PATH = str(tmp_path / "menyoo_server.db")
    mod.ADMIN_TOKEN_PATH = str(token_file)
    # Сброс состояния rate-limit между тестами
    with mod._AUTH_LOCK:
        mod._AUTH_FAILS.clear()
    return mod


@pytest.fixture()
def mon(tmp_path, monkeypatch):
    return _load_monitor(tmp_path, monkeypatch)


@pytest.fixture()
def db(mon):
    con = sqlite3.connect(mon.DB_PATH)
    con.execute(
        "CREATE TABLE IF NOT EXISTS server_kv "
        "(namespace TEXT, key TEXT, value_json TEXT, updated_at INTEGER, "
        "PRIMARY KEY (namespace, key))"
    )
    con.execute(
        "CREATE TABLE IF NOT EXISTS players "
        "(player_uid TEXT PRIMARY KEY, display_name TEXT, role TEXT, "
        "cash INTEGER, banned INTEGER, last_seen INTEGER)"
    )
    con.execute(
        "INSERT OR REPLACE INTO players VALUES ('u1', 'Tester', 'player', 0, 0, 0)"
    )
    con.commit()
    con.close()
    # Возвращаем открытое соединение для прямых kv-тестов (с Row-фабрикой,
    # как в db_open() продакшена).
    con2 = sqlite3.connect(mon.DB_PATH)
    con2.row_factory = sqlite3.Row
    return con2


def test_uid_rejects_empty(mon):
    ok, msg = mon.queue_admin_action({"action": "kick", "target": ""})
    assert not ok
    assert "uid" in msg.lower()


def test_uid_rejects_nonpositive_int(mon, db):
    ok, _ = mon.queue_admin_action({"action": "kick", "target": "0"})
    assert not ok
    ok, _ = mon.queue_admin_action({"action": "kick", "target": "-5"})
    assert not ok


def test_uid_rejects_control_chars(mon):
    ok, _ = mon.queue_admin_action({"action": "kick", "target": "u1\ninjected"})
    assert not ok


def test_setrole_creator_blocked(mon, db):
    ok, msg = mon.queue_admin_action(
        {"action": "setrole", "target": "u1", "role": "creator"}
    )
    assert not ok
    assert "creator" in msg.lower()


def test_givecash_amount_range(mon, db):
    ok, _ = mon.queue_admin_action({"action": "givecash", "target": "u1", "amount": 0})
    assert not ok
    ok, _ = mon.queue_admin_action({"action": "givecash", "target": "u1", "amount": -100})
    assert not ok
    ok, _ = mon.queue_admin_action(
        {"action": "givecash", "target": "u1", "amount": 10_000_001}
    )
    assert not ok
    ok, _ = mon.queue_admin_action({"action": "givecash", "target": "u1", "amount": 1})
    assert ok
    ok, _ = mon.queue_admin_action(
        {"action": "givecash", "target": "u1", "amount": 10_000_000}
    )
    assert ok


def test_vip_days_range(mon, db):
    ok, _ = mon.queue_admin_action({"action": "vip", "target": "u1", "days": 0})
    assert not ok
    ok, _ = mon.queue_admin_action({"action": "vip", "target": "u1", "days": 400})
    assert not ok
    ok, _ = mon.queue_admin_action({"action": "vip", "target": "u1", "days": 30})
    assert ok


def test_auth_rate_limit_blocks(mon):
    ip = "9.9.9.9"
    for _ in range(mon.AUTH_MAX_FAILS):
        mon._auth_note_fail(ip)
    remaining = mon._auth_block_remaining(ip)
    assert remaining > 0
    # Счётчик неудач не растёт бесконечно во время блока
    for _ in range(10):
        mon._auth_note_fail(ip)
    assert mon._auth_block_remaining(ip) > 0
    # Успешная авторизация снимает блок
    mon._auth_reset(ip)
    assert mon._auth_block_remaining(ip) == 0


def test_auth_window_expires(mon):
    ip = "8.8.8.8"
    mon._auth_note_fail(ip, now=1000.0)
    mon._auth_note_fail(ip, now=1000.0)
    # Позже окна — старые записи игнорируются
    assert mon._auth_block_remaining(ip, now=1000.0 + mon.AUTH_WINDOW + 1) == 0


def test_queue_item_has_uid_and_target(mon, db):
    """Контракт с server.lua: элемент очереди содержит uid И target (legacy)."""
    ok, _ = mon.queue_admin_action({"action": "kick", "target": "u1", "reason": "t"})
    assert ok
    con = sqlite3.connect(mon.DB_PATH)
    try:
        row = con.execute(
            "SELECT value_json FROM server_kv WHERE namespace='leonida_adminq' AND key='list'"
        ).fetchone()
    finally:
        con.close()
    assert row is not None
    item = json.loads(row[0])[-1]
    assert item["uid"] == "u1"
    assert item["target"] == "u1"
    assert item["action"] == "kick"


def test_auth_uses_constant_time(mon):
    """load_admin_hash и _token сравниваются через hmac.compare_digest."""
    import inspect
    src = inspect.getsource(mon)
    assert "hmac.compare_digest" in src


def test_kv_put_roundtrip(mon, db):
    mon.kv_put(db, "ns", "k", {"a": 1})
    assert mon.kv_get(db, "ns", "k") == {"a": 1}
    # Идемпотентный upsert
    mon.kv_put(db, "ns", "k", {"a": 2})
    assert mon.kv_get(db, "ns", "k") == {"a": 2}


def test_max_body_constant(mon):
    assert mon.MAX_BODY == 4096


def test_read_json_rejects_oversize(mon):
    class FakeHandler:
        headers = {"Content-Length": str(mon.MAX_BODY + 1)}
        rfile = None
    h = FakeHandler()
    result = mon.ApiHandler._read_json(h)
    assert result is mon._TOO_LARGE


def test_normalize_hwid_strict(mon):
    assert mon.normalize_hwid("A" * 32) == ("a" * 32)
    assert mon.normalize_hwid("zzzz") == ""
    assert mon.normalize_hwid(None) == ""
    assert mon.normalize_hwid(12345) == ""