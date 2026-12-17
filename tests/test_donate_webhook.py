"""Юнит-тесты вебхука автодоната (tools/donate_webhook.py).

Проверяют разбор продуктов, идемпотентность, контракт очереди adminq
(uid + target), отложенные выдачи, HMAC-подпись, лимит тела и rate-limit
неудачных подписей. БД и секрет подменяются на временные (tmp_path),
сеть — только loopback.
"""
from __future__ import annotations

import hashlib
import hmac
import importlib.util
import json
import sqlite3
import threading
import http.client
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[1]
HOOK_PATH = REPO_ROOT / "tools" / "donate_webhook.py"
SECRET = "test-secret-0123456789"


def _load_hook(tmp_path, monkeypatch):
    """Загрузить donate_webhook.py как модуль с изолированными путями."""
    secret_file = tmp_path / "donate_secret.txt"
    secret_file.write_text(SECRET, encoding="utf-8")
    monkeypatch.setenv("LEONIDA_DONATE_SECRET", str(secret_file))
    monkeypatch.setenv("LEONIDA_DONATE_DB", str(tmp_path / "menyoo_server.db"))
    spec = importlib.util.spec_from_file_location("donate_hook_mod", HOOK_PATH)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    mod.SECRET_PATH = str(secret_file)
    mod.DB_PATH = str(tmp_path / "menyoo_server.db")
    with mod._AUTH_LOCK:
        mod._AUTH_FAILS.clear()
    return mod


@pytest.fixture()
def hook(tmp_path, monkeypatch):
    return _load_hook(tmp_path, monkeypatch)


@pytest.fixture()
def db(hook):
    """Схема прод-БД menyoo-server: server_kv + players."""
    con = sqlite3.connect(hook.DB_PATH)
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
        "INSERT OR REPLACE INTO players VALUES ('u1', 'Ivan_Petrov', 'player', 0, 0, 0)"
    )
    con.commit()
    con.close()
    con2 = sqlite3.connect(hook.DB_PATH)
    con2.row_factory = sqlite3.Row
    return con2


def _alert(**kw) -> dict:
    body = {"id": "alert-1", "nickname": "Ivan_Petrov", "amount": 500,
            "currency": "RUB", "message": ""}
    body.update(kw)
    return body


def _queue(con) -> list:
    row = con.execute(
        "SELECT value_json FROM server_kv "
        "WHERE namespace = 'leonida_adminq' AND key = 'list'"
    ).fetchone()
    return json.loads(row["value_json"]) if row else []


# --------------------------------------------------------------------------
# Разбор продукта
# --------------------------------------------------------------------------

@pytest.mark.parametrize("product,days", [
    ("vip_30d", "30"), ("vip_90d", "90"), ("vip_180d", "180"),
    ("VIP_90D", "90"), (" skin_pack ", "30"),
])
def test_parse_vip_products(hook, product, days):
    assert hook.parse_product({"product": product}) == ("vip", days)


def test_parse_hashtag_from_message(hook):
    assert hook.parse_product({"message": "спасибо! #vip30"}) == ("none", "")
    assert hook.parse_product({"message": "даешь #chaos:storm"}) == ("event", "storm")
    assert hook.parse_product({"message": "#event:low_gravity"}) == (
        "event", "low_gravity")


def test_parse_product_priority_over_tag(hook):
    body = {"product": "vip_30d", "message": "#chaos:storm"}
    assert hook.parse_product(body) == ("vip", "30")


def test_parse_stream_bonus_and_unknown(hook):
    assert hook.parse_product({"product": "stream_bonus"})[0] == "say"
    assert hook.parse_product({}) == ("none", "")
    assert hook.parse_product({"product": "nope"}) == ("none", "")


def test_parse_hashtag_without_colon_suffix(hook):
    # #vip30 — не является продуктом (ключи: vip_30d), поэтому none
    assert hook.parse_product({"message": "just #vip"}) == ("none", "")


# --------------------------------------------------------------------------
# Валидация аргументов
# --------------------------------------------------------------------------

def test_validate_vip_days_bounds(hook):
    assert hook._validate("vip", "1") == "1"
    assert hook._validate("vip", "365") == "365"
    with pytest.raises(hook.AlertError):
        hook._validate("vip", "0")
    with pytest.raises(hook.AlertError):
        hook._validate("vip", "366")
    with pytest.raises(hook.AlertError):
        hook._validate("vip", "abc")


def test_validate_event_whitelist(hook):
    assert hook._validate("event", " STORM ") == "storm"
    with pytest.raises(hook.AlertError):
        hook._validate("event", "nuclear_war")


def test_validate_say_sanitizes(hook):
    text = hook._validate("say", "  привет\r\nмир  ")
    assert text == "привет  мир"
    assert "\n" not in text and "\r" not in text
    assert len(hook._validate("say", "x" * 500)) == 200



# --------------------------------------------------------------------------
# handle_alert: валидация алерта
# --------------------------------------------------------------------------

def test_alert_id_required(hook, db):
    code, obj = hook.handle_alert({"nickname": "Ivan_Petrov"})
    assert code == 400 and "id" in obj["error"]


def test_alert_id_invalid_chars(hook, db):
    code, obj = hook.handle_alert(_alert(id="alert 1"))
    assert code == 400 and "invalid alert id" in obj["error"]


def test_nickname_required(hook, db):
    code, obj = hook.handle_alert({"id": "a1", "nickname": "   "})
    assert code == 400 and "nickname" in obj["error"]


def test_bad_event_id_rejected(hook, db):
    code, obj = hook.handle_alert(_alert(product="chaos:doomsday"))
    assert code == 400 and "unknown event id" in obj["error"]
    assert _queue(db) == []


def test_vip_180d_accepted(hook, db):
    code, obj = hook.handle_alert(_alert(id="v180", product="vip_180d"))
    assert code == 200 and obj["action"] == "vip"
    assert _queue(db)[0]["days"] == 180


# --------------------------------------------------------------------------
# handle_alert: выдача в очередь adminq
# --------------------------------------------------------------------------

def test_vip_queues_uid_and_target(hook, db):
    code, obj = hook.handle_alert(_alert(id="vip-1", product="vip_30d"))
    assert code == 200 and obj["action"] == "vip"
    q = _queue(db)
    assert len(q) == 1
    item = q[0]
    assert item["action"] == "vip"
    assert item["uid"] == "u1" and item["target"] == "u1"
    assert item["days"] == 30
    assert item["name"] == "Ivan_Petrov"
    assert isinstance(item["ts"], int)


def test_event_from_hashtag_queues(hook, db):
    code, obj = hook.handle_alert(_alert(id="ev-1", message="#chaos:storm"))
    assert code == 200 and obj["action"] == "event"
    item = _queue(db)[0]
    assert item["action"] == "event" and item["id"] == "storm"
    assert item["uid"] == "u1" and item["target"] == "u1"


def test_say_queues_sanitized_text(hook, db):
    code, obj = hook.handle_alert(_alert(id="say-1", product="stream_bonus"))
    assert code == 200 and obj["action"] == "say"
    item = _queue(db)[0]
    assert item["action"] == "say" and item["text"]


def test_duplicate_alert_is_idempotent(hook, db):
    first = hook.handle_alert(_alert(id="dup-1", product="vip_30d"))
    second = hook.handle_alert(_alert(id="dup-1", product="vip_30d"))
    assert first[0] == 200 and second[0] == 200
    assert second[1]["duplicate"] is True
    assert len(_queue(db)) == 1


def test_unknown_product_audits_without_queue(hook, db):
    code, obj = hook.handle_alert(_alert(id="unk-1", product="mystery"))
    assert code == 200 and obj["action"] == "none"
    assert _queue(db) == []
    row = db.execute(
        "SELECT value_json FROM server_kv "
        "WHERE namespace = 'leonida_donate' AND key = 'log'"
    ).fetchone()
    assert json.loads(row["value_json"])[0]["action"] == "none"


def test_unknown_nickname_goes_pending(hook, db):
    code, obj = hook.handle_alert(_alert(id="pend-1", nickname="Ghost",
                                         product="vip_90d"))
    assert code == 200 and obj["action"] == "pending"
    assert _queue(db) == []
    row = db.execute(
        "SELECT value_json FROM server_kv "
        "WHERE namespace = 'leonida_donate' AND key = 'pending'"
    ).fetchone()
    pend = json.loads(row["value_json"])
    assert pend[0]["nick"] == "Ghost" and pend[0]["kind"] == "vip"


def test_nickname_match_is_case_insensitive(hook, db):
    code, obj = hook.handle_alert(_alert(id="ci-1", nickname="ivan_petrov",
                                         product="vip_30d"))
    assert code == 200 and obj["action"] == "vip"
    assert _queue(db)[0]["uid"] == "u1"


# --------------------------------------------------------------------------
# reconcile_pending
# --------------------------------------------------------------------------

def test_reconcile_issues_when_player_appears(hook, db):
    hook.handle_alert(_alert(id="pend-2", nickname="Late", product="vip_30d"))
    assert hook.reconcile_pending() == 0  # игрока ещё нет
    db.execute("INSERT INTO players VALUES ('u2', 'Late', 'player', 0, 0, 0)")
    db.commit()
    assert hook.reconcile_pending() == 1
    q = _queue(db)
    assert q[-1]["uid"] == "u2" and q[-1]["days"] == 30
    row = db.execute(
        "SELECT value_json FROM server_kv "
        "WHERE namespace = 'leonida_donate' AND key = 'pending'"
    ).fetchone()
    assert json.loads(row["value_json"]) == []


def test_reconcile_skips_broken_entries(hook, db):
    hook.kv_put(db, "leonida_donate", "pending", [
        {"kind": "nope", "arg": "x", "nick": "Ivan_Petrov"},
        "garbage",
        {"kind": "event", "arg": "unknown_event", "nick": "Ivan_Petrov"},
    ])
    assert hook.reconcile_pending() == 0
    assert _queue(db) == []


# --------------------------------------------------------------------------
# HTTP-слой: подпись, лимиты, rate-limit (только loopback)
# --------------------------------------------------------------------------

@pytest.fixture()
def server(hook, db):
    httpd = hook.make_server(port=0)
    port = httpd.server_address[1]
    thread = threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.05},
                              daemon=True)
    thread.start()
    try:
        yield port
    finally:
        httpd.shutdown()
        httpd.server_close()
        thread.join(timeout=5)


def _sign(raw: bytes) -> str:
    return hmac.new(SECRET.encode("utf-8"), raw, hashlib.sha256).hexdigest()


def _request(port: int, method: str, path: str, body: bytes | None = None,
             headers: dict | None = None) -> tuple[int, dict]:
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
    try:
        hdrs = dict(headers or {})
        if body is not None:
            hdrs.setdefault("Content-Type", "application/json")
        conn.request(method, path, body=body, headers=hdrs)
        resp = conn.getresponse()
        payload = resp.read()
        try:
            obj = json.loads(payload.decode("utf-8")) if payload else {}
        except ValueError:
            obj = {}
        return resp.status, obj
    finally:
        conn.close()


def test_health(server):
    code, obj = _request(server, "GET", "/health")
    assert code == 200 and obj["ok"] is True and obj["service"] == "donate"


def test_unknown_path_404(server):
    assert _request(server, "GET", "/nope")[0] == 404
    assert _request(server, "POST", "/other", b"{}")[0] == 404


def test_valid_signature_queues(server, db):
    raw = json.dumps(_alert(id="http-1", product="vip_30d")).encode("utf-8")
    code, obj = _request(server, "POST", "/donate", raw,
                         {"X-Signature": _sign(raw)})
    assert code == 200 and obj["action"] == "vip"
    assert _queue(db)[0]["days"] == 30


def test_signature_with_sha256_prefix(server):
    raw = json.dumps(_alert(id="http-2", product="vip_30d")).encode("utf-8")
    code, obj = _request(server, "POST", "/donate", raw,
                         {"X-Signature": "sha256=" + _sign(raw)})
    assert code == 200 and obj["action"] == "vip"


def test_missing_signature_401(server):
    raw = json.dumps(_alert(id="http-3")).encode("utf-8")
    code, obj = _request(server, "POST", "/donate", raw)
    assert code == 401 and obj["ok"] is False


def test_wrong_signature_401(server):
    raw = json.dumps(_alert(id="http-4")).encode("utf-8")
    code, _ = _request(server, "POST", "/donate", raw,
                       {"X-Signature": "0" * 64})
    assert code == 401


def test_bad_signature_rate_limit_429(server, hook):
    raw = json.dumps(_alert(id="http-5")).encode("utf-8")
    for _ in range(hook.AUTH_MAX_FAILS):
        assert _request(server, "POST", "/donate", raw,
                        {"X-Signature": "0" * 64})[0] == 401
    code, obj = _request(server, "POST", "/donate", raw,
                         {"X-Signature": "0" * 64})
    assert code == 429 and obj["retry_after"] > 0


def test_payload_too_large_413(server, hook):
    big = b"{" + b"a" * (hook.MAX_BODY + 10) + b"}"
    code, obj = _request(server, "POST", "/donate", big,
                         {"X-Signature": _sign(big)})
    assert code == 413 and "large" in obj["error"]


def test_empty_body_400(server):
    code, obj = _request(server, "POST", "/donate", b"",
                         {"Content-Length": "0"})
    assert code == 400 and "empty" in obj["error"]


def test_invalid_json_400(server):
    raw = b"not-json"
    code, obj = _request(server, "POST", "/donate", raw,
                         {"X-Signature": _sign(raw)})
    assert code == 400 and "json" in obj["error"]


def test_json_array_400(server):
    raw = b'[1,2,3]'
    code, obj = _request(server, "POST", "/donate", raw,
                         {"X-Signature": _sign(raw)})
    assert code == 400 and "object" in obj["error"]

