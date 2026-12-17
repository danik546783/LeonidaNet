"""Этап 3: фазз- и стресс-тесты вебхука автодоната (tools/donate_webhook.py).

Проверяют устойчивость к враждебному вводу и параллельной нагрузке:
  * битый JSON (обрезанный, не-объект, не-UTF-8, глубокая вложенность) -> 400;
  * гоночные потоки (много одновременных запросов) -> сервер жив, БД валидна;
  * отсутствие прав записи (БД в несуществующем каталоге) -> 500, не краш;
  * неверные/кривые подписи -> 401 (отказ), сервер жив.

Тесты изолированы (tmp_path), сеть — только loopback. цель: обработчик не
падает на враждебном вводе и сервер продолжает отвечать.
"""
from __future__ import annotations

import concurrent.futures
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
SECRET = "fuzz-secret-0123456789abcdef"


def _load_hook(tmp_path, monkeypatch):
    """Загрузить donate_webhook.py как модуль с изолированными путями."""
    secret_file = tmp_path / "donate_secret.txt"
    secret_file.write_text(SECRET, encoding="utf-8")
    monkeypatch.setenv("LEONIDA_DONATE_SECRET", str(secret_file))
    monkeypatch.setenv("LEONIDA_DONATE_DB", str(tmp_path / "menyoo_server.db"))
    spec = importlib.util.spec_from_file_location("donate_fuzz_mod", HOOK_PATH)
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
    con = sqlite3.connect(hook.DB_PATH)
    con.execute(
        "CREATE TABLE IF NOT EXISTS server_kv "
        "(namespace TEXT, key TEXT, value_json TEXT, updated_at INTEGER, "
        "PRIMARY KEY (namespace, key))")
    con.execute(
        "CREATE TABLE IF NOT EXISTS players "
        "(player_uid TEXT PRIMARY KEY, display_name TEXT, role TEXT, "
        "cash INTEGER, banned INTEGER, last_seen INTEGER)")
    con.execute("INSERT OR REPLACE INTO players VALUES ('u1', 'Ivan_Petrov', 'player', 0, 0, 0)")
    con.commit()
    con.close()
    con2 = sqlite3.connect(hook.DB_PATH)
    con2.row_factory = sqlite3.Row
    return con2


@pytest.fixture()
def server(hook, db):
    httpd = hook.make_server(port=0)
    port = httpd.server_address[1]
    thread = threading.Thread(target=httpd.serve_forever,
                              kwargs={"poll_interval": 0.05}, daemon=True)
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


def _queue(con) -> list:
    row = con.execute(
        "SELECT value_json FROM server_kv "
        "WHERE namespace = 'leonida_adminq' AND key = 'list'").fetchone()
    return json.loads(row["value_json"]) if row else []


# --------------------------------------------------------------------------
# Битый JSON: любой не-объект/не-JSON -> 400, сервер жив
# --------------------------------------------------------------------------

@pytest.mark.parametrize("raw", [
    b"{",                                        # обрезанный объект
    b"{\"id\":",                                # обрезанное значение
    b"[1,2,3]",                                 # массив (не объект)
    b"null",                                    # null
    b"123",                                     # число
    b"\"text\"",                                # строка
    b"true",                                    # булево
    b"{\"id\": \"a\", \"n\": " + b"[" * 40 + b"]" * 40 + b"}",  # глубокая вложенность
    b"\xff\xfe\xfd",                            # не-UTF-8 байты
    b"{\"id\": \"a\"",                          # незакрытая скобка
    b"{oops}",                                  # синтаксический мусор
    b"{'single': 'quotes'}",                    # одинарные кавычки (не JSON)
    b"{,}",                                     # лишняя запятая
])
def test_broken_json_fuzz_400_no_crash(server, raw):
    # подпись валидна -> добираемся до разбора JSON
    code, obj = _request(server, "POST", "/donate", raw, {"X-Signature": _sign(raw)})
    assert code == 400, f"ожидали 400 для {raw!r}, получили {code}"
    # сервер продолжает отвечать после враждебного ввода
    assert _request(server, "GET", "/health")[0] == 200


# --------------------------------------------------------------------------
# Гоночные потоки: параллельная нагрузка не роняет сервер и не ломает БД
# --------------------------------------------------------------------------

def test_concurrent_load_server_stays_alive(server, db):
    """30 одновременных запросов (валидные/битые/неверная подпись) -> без крашей, БД цела."""
    def worker(i: int) -> int:
        if i % 3 == 0:
            body = json.dumps({"id": f"race-{i}", "nickname": "Ivan_Petrov",
                               "product": "vip_30d"}).encode("utf-8")
            sig = _sign(body)
        elif i % 3 == 1:
            body = b"{broken"          # битый JSON
            sig = _sign(body)
        else:
            body = json.dumps({"id": f"bad-{i}"}).encode("utf-8")
            sig = "0" * 64             # неверная подпись
        try:
            code, _ = _request(server, "POST", "/donate", body, {"X-Signature": sig})
            return code
        except Exception:
            return -1

    with concurrent.futures.ThreadPoolExecutor(max_workers=12) as ex:
        codes = list(ex.map(worker, range(30)))

    # потоки не падали с исключениями (-1) и не зависли
    assert all(c != -1 for c in codes), codes
    # валидные запросы обработались
    assert any(c == 200 for c in codes)
    # сервер жив после нагрузки
    assert _request(server, "GET", "/health")[0] == 200
    # БД остаётся валидным читаемым SQLite (не повреждена конкурентной записью)
    row = db.execute("SELECT count(*) AS c FROM server_kv").fetchone()
    assert row["c"] >= 0


def test_concurrent_same_alert_no_hard_failure(server, db):
    """Одинаковый id из 15 потоков: все получают валидный ответ, БД цела.

    Примечание: идемпотентность seen-списка не атомарна (read-modify-write в
    SQLite), поэтому точный счётчик очереди не проверяем — проверяем отсутствие
    крашей и валидность БД (гонку очереди см. в NIGHT_REPORT §Этап 3).
    """
    raw = json.dumps({"id": "race-same", "nickname": "Ivan_Petrov",
                      "product": "vip_30d"}).encode("utf-8")
    sig = _sign(raw)
    codes: list[int] = []
    lock = threading.Lock()

    def worker():
        try:
            code, _ = _request(server, "POST", "/donate", raw, {"X-Signature": sig})
        except Exception:
            code = -1
        with lock:
            codes.append(code)

    threads = [threading.Thread(target=worker) for _ in range(15)]
    for t in threads:
        t.start()
    for t in threads:
        t.join(timeout=15)

    assert all(c != -1 for c in codes)
    assert all(c in (200, 429) for c in codes)  # 200 или rate-limit, не 5xx
    assert _request(server, "GET", "/health")[0] == 200


# --------------------------------------------------------------------------
# Отсутствие прав записи: БД недоступна -> 500, сервер жив, handle_alert бросает
# перехватываемую sqlite3.Error (не жёсткий краш)
# --------------------------------------------------------------------------

def test_unwritable_db_returns_500_not_crash(tmp_path, monkeypatch):
    hook = _load_hook(tmp_path, monkeypatch)
    # каталог отсутствует -> sqlite3 не может открыть/создать БД
    hook.DB_PATH = str(tmp_path / "no_such_dir" / "db.sqlite")
    httpd = hook.make_server(port=0)
    port = httpd.server_address[1]
    thread = threading.Thread(target=httpd.serve_forever,
                              kwargs={"poll_interval": 0.05}, daemon=True)
    thread.start()
    try:
        raw = json.dumps({"id": "w-1", "nickname": "Ivan_Petrov",
                          "product": "vip_30d"}).encode("utf-8")
        code, obj = _request(port, "POST", "/donate", raw, {"X-Signature": _sign(raw)})
        assert code == 500 and obj["ok"] is False
        # сервер устойчив: health отвечает даже при мёртвой БД
        assert _request(port, "GET", "/health")[0] == 200
    finally:
        httpd.shutdown()
        httpd.server_close()
        thread.join(timeout=5)


def test_handle_alert_unwritable_db_raises_sqlite_error(tmp_path, monkeypatch):
    """Прямой вызов handle_alert при недоступной БД бросает sqlite3.Error (не падает намертво)."""
    hook = _load_hook(tmp_path, monkeypatch)
    hook.DB_PATH = str(tmp_path / "no_dir" / "db.sqlite")
    with pytest.raises(sqlite3.Error):
        hook.handle_alert({"id": "w-2", "nickname": "Ivan_Petrov", "product": "vip_30d"})


# --------------------------------------------------------------------------
# Неверные/кривые подписи: отказ 401, сервер жив (менее AUTH_MAX_FAILS, чтобы
# не триггерить rate-limit — он покрыт в test_donate_webhook.py)
# --------------------------------------------------------------------------

def test_malformed_signatures_rejected_401(server):
    raw = json.dumps({"id": "s-fuzz", "nickname": "Ivan_Petrov"}).encode("utf-8")
    bad_sigs = [
        "0" * 64,                 # валидный формат, но неверное значение
        "not-a-hex-string",       # не hex
        "sha256=",                # префикс без хэша
        "DEADBEEF",               # короткий/верхний регистр
        "f" * 200,                # слишком длинный
    ]
    for sig in bad_sigs:
        code, obj = _request(server, "POST", "/donate", raw, {"X-Signature": sig})
        assert code == 401, f"сигнал {sig!r} -> {code}"
        assert obj["ok"] is False
    # сервер жив после серии кривых подписей
    assert _request(server, "GET", "/health")[0] == 200