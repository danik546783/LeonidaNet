"""tools/donate_webhook.py — HTTP-вебхук автодоната LeonidaNet (Модуль 3).

Endpoint: POST /donate (порт 27027/tcp по умолчанию). Принимает алерты
DonationAlerts-совместимого формата:

    {
      "id": "alert-123",                  # уникальный id алерта (идемпотентность)
      "nickname": "Ivan_Petrov",          # игровой ник донатера (как в игре)
      "amount": 500, "currency": "RUB",   # сумма/валюта (только для лога)
      "message": "#vip30",                # хэштег продукта (опционально)
      "product": "vip_30d"                # явный продукт (приоритетнее хэштега)
    }

Ответ: 200 {"ok": true, "action": "vip"|"event"|"say"|"pending"|"none"}.

Безопасность:
  * X-Signature: HMAC-SHA256(raw_body, secret) в hex; допускается префикс
    "sha256=". Секрет — /opt/leonidanet/donate_secret.txt (chmod 600).
    Сравнение через hmac.compare_digest; нет/неверно -> 401.
  * Тело > MAX_BODY (4096) -> 413; не-JSON -> 400; не-объект -> 400.
  * Rate-limit: AUTH_MAX_FAILS (5) неудачных подписей за AUTH_WINDOW (60 с) с
    одного IP -> блокировка AUTH_BLOCK_SECS (600 с) с HTTP 429. Контракт
    скопирован из deploy_vps/relay_monitor.py (те же константы).

Маппинг продуктов (product, иначе хэштег #tag из message):
  vip_30d | vip_90d | vip_180d -> adminq {"action":"vip","days":30|90|180}
  skin_pack                    -> vip 30 дней (косметика через VIP-доступ)
  chaos:<id> | event:<id>      -> adminq {"action":"event","id":<id>}
  stream_bonus                 -> adminq {"action":"say","text":...} (чат)
  прочее/пусто                 -> action "none" (только аудит-лог, без выдачи)

Игрок ищется по нику в таблице players (display_name, COLLATE NOCASE). Если
ник не найден — алерт откладывается в leonida_donate.pending и выдаётся, когда
игрок появится в БД (reconcile_pending()).

Хранение (SQLite menyoo-server, параметризованные запросы):
  leonida_adminq.list     — очередь админ-команд (читает server.lua тиком,
                            элементы ровно как у relay_monitor: uid + target);
  leonida_donate.seen    — хвост SEEN_TAIL id алертов (идемпотентность);
  leonida_donate.pending — хвост PENDING_TAIL отложенных выдач;
  leonida_donate.log     — хвост LOG_TAIL обработанных алертов (аудит).

Запуск: python3 tools/donate_webhook.py  (или systemd unit donate_webhook).
Env: LEONIDA_DONATE_PORT, LEONIDA_DONATE_DB, LEONIDA_DONATE_SECRET,
     LEONIDA_DATA_DIR.
"""
from __future__ import annotations

import hashlib
import hmac
import json
import os
import re
import sqlite3
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

# ---------------------------------------------------------------------------
# Конфигурация (переопределяется env-переменными; тесты используют env)
# ---------------------------------------------------------------------------
PORT = int(os.environ.get("LEONIDA_DONATE_PORT", "27027"))
DATA_DIR = os.environ.get("LEONIDA_DATA_DIR", "/opt/leonidanet/data")
DB_PATH = os.environ.get("LEONIDA_DONATE_DB", os.path.join(DATA_DIR, "menyoo_server.db"))
SECRET_PATH = os.environ.get(
    "LEONIDA_DONATE_SECRET", "/opt/leonidanet/donate_secret.txt"
)

MAX_BODY = 4096
SEEN_TAIL = 200
PENDING_TAIL = 64
LOG_TAIL = 50
QUEUE_TAIL = 64          # тот же хвост очереди, что у relay_monitor.py

# Границы VIP синхронизированы с server.lua (VIP_DAYS 1..365).
VIP_DAYS_MIN = 1
VIP_DAYS_MAX = 365

# Хэштеги/продукты VIP -> дни.
VIP_PRODUCTS = {"vip_30d": 30, "vip_90d": 90, "vip_180d": 180}

# Белый список хаос-ивентов (id из resources/leonida-events/server.lua).
EVENT_IDS = frozenset({
    "hill_king", "sprint", "armored_truck", "cop_waves", "rare_car",
    "drift_king", "derby", "infected", "supply_drop", "blackout",
    "meteor_rain", "slippery_roads", "low_gravity", "car_explosions",
    "supercarsforall", "storm",
})

# Rate-limit неудачных подписей: IP -> список времён (monotonic), затем
# блокировка на AUTH_BLOCK_SECS.
AUTH_MAX_FAILS = 5
AUTH_WINDOW = 60.0
AUTH_BLOCK_SECS = 600.0
# Период фоновой проверки отложенных донатов (nick ещё не в БД).
RECONCILE_SECS = 30.0

UID_RE = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
TAG_RE = re.compile(r"#([A-Za-z0-9_:]{1,32})")

_AUTH_LOCK = threading.Lock()
_AUTH_FAILS: dict[str, list[float]] = {}


def log(msg: str) -> None:
    ts = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime())
    print(f"[{ts}] [donate] {msg}", flush=True)


def _auth_note_fail(ip: str, now: float | None = None) -> None:
    """Отметить неудачную подпись с IP (окно AUTH_WINDOW)."""
    now = now if now is not None else time.monotonic()
    with _AUTH_LOCK:
        lst = _AUTH_FAILS.setdefault(ip, [])
        lst.append(now)
        cutoff = now - AUTH_WINDOW
        _AUTH_FAILS[ip] = [t for t in lst if t >= cutoff]


def _auth_block_remaining(ip: str, now: float | None = None) -> int:
    """Сколько секунд ещё блокировать IP (0 если не заблокирован)."""
    now = now if now is not None else time.monotonic()
    with _AUTH_LOCK:
        lst = _AUTH_FAILS.get(ip)
        if not lst:
            return 0
        recent = [t for t in lst if now - t < AUTH_WINDOW]
        _AUTH_FAILS[ip] = recent
        if len(recent) < AUTH_MAX_FAILS:
            return 0
        until = max(recent) + AUTH_BLOCK_SECS
        if now >= until:
            return 0
        return int(until - now)


def _auth_reset(ip: str) -> None:
    """Сбросить счётчик неудач после успешной подписи."""
    with _AUTH_LOCK:
        _AUTH_FAILS.pop(ip, None)



# ---------------------------------------------------------------------------
# SQLite / KV (схема menyoo-server: server_kv(namespace, key, value_json,
# updated_at) — колонки created_at нет)
# ---------------------------------------------------------------------------

def load_secret() -> str:
    """Секрет вебхука из файла; '' если файла нет/не читается."""
    try:
        with open(SECRET_PATH, encoding="utf-8") as f:
            return f.read().strip()
    except OSError:
        return ""


def db_open() -> sqlite3.Connection:
    con = sqlite3.connect(DB_PATH, timeout=5)
    con.row_factory = sqlite3.Row
    return con


def kv_get(con: sqlite3.Connection, ns: str, key: str):
    """Значение server_kv по (namespace, key); None если нет."""
    row = con.execute(
        "SELECT value_json FROM server_kv WHERE namespace = ? AND key = ?", (ns, key)
    ).fetchone()
    return json.loads(row["value_json"]) if row else None


def kv_put(con: sqlite3.Connection, ns: str, key: str, value) -> None:
    """Атомарный upsert в server_kv."""
    now = int(time.time())
    blob = json.dumps(value, ensure_ascii=False)
    con.execute(
        "INSERT INTO server_kv (namespace, key, value_json, updated_at) "
        "VALUES (?, ?, ?, ?) "
        "ON CONFLICT(namespace, key) DO UPDATE SET value_json = excluded.value_json, "
        "updated_at = excluded.updated_at",
        (ns, key, blob, now),
    )
    con.commit()


def kv_list(con: sqlite3.Connection, ns: str, key: str) -> list:
    """Хвост-список из KV; всегда list (мусор в KV не ломает обработчик)."""
    val = kv_get(con, ns, key)
    return val if isinstance(val, list) else []


def find_uid(con: sqlite3.Connection, nickname: str) -> str:
    """player_uid по нику (без учёта регистра); '' если игрок не найден."""
    nick = (nickname or "").strip()
    if not nick:
        return ""
    row = con.execute(
        "SELECT player_uid FROM players WHERE display_name = ? COLLATE NOCASE",
        (nick,),
    ).fetchone()
    if not row or not row["player_uid"]:
        return ""
    return str(row["player_uid"])


def display_name(con: sqlite3.Connection, uid: str) -> str:
    """Ник по uid (для аудита); '' если нет."""
    row = con.execute(
        "SELECT display_name FROM players WHERE player_uid = ?", (uid,)
    ).fetchone()
    return (row["display_name"] or "") if row else ""


# ---------------------------------------------------------------------------
# Разбор продукта и постановка в очередь adminq
# ---------------------------------------------------------------------------

def parse_product(body: dict) -> tuple[str, str]:
    """(kind, arg): kind in {vip, event, say, none}.

    product приоритетнее хэштега из message: ("vip","30") для vip_30d,
    ("event","storm"), ("say", текст), ("none", "").
    """
    product = str(body.get("product") or "").strip().lower()
    message = str(body.get("message") or "")
    if not product:
        m = TAG_RE.search(message)
        if m:
            product = m.group(1).strip().lower()
    if not product:
        return "none", ""
    if product in VIP_PRODUCTS:
        return "vip", str(VIP_PRODUCTS[product])
    if product == "skin_pack":
        return "vip", "30"
    if product.startswith("chaos:") or product.startswith("event:"):
        return "event", product.split(":", 1)[1].strip().lower()
    if product == "stream_bonus":
        return "say", "Потоковый бонус от донатера! Спасибо за поддержку проекта."
    return "none", ""


def queue_item(con: sqlite3.Connection, item: dict) -> None:
    """Добавить команду в leonida_adminq.list (хвост QUEUE_TAIL).

    Ключи uid и target дублируются: server.lua читает cmd.uid, старые сборки
    читают cmd.target — контракт relay_monitor.py сохранён.
    """
    q = kv_list(con, "leonida_adminq", "list")
    q.append(item)
    kv_put(con, "leonida_adminq", "list", q[-QUEUE_TAIL:])


def _audit(con: sqlite3.Connection, alert_id: str, action: str,
           extra: dict | None = None) -> None:
    """Запись в аудит-хвост leonida_donate.log."""
    items = kv_list(con, "leonida_donate", "log")
    entry = {"id": alert_id, "action": action, "ts": int(time.time())}
    if extra:
        entry.update(extra)
    items.append(entry)
    kv_put(con, "leonida_donate", "log", items[-LOG_TAIL:])


# ---------------------------------------------------------------------------
# Обработка алерта
# ---------------------------------------------------------------------------

class AlertError(Exception):
    """Ошибка валидации алерта -> HTTP 400."""


def _validate(kind: str, arg: str) -> str:
    """Проверить аргумент продукта; вернуть нормализованный или бросить AlertError."""
    if kind == "vip":
        try:
            days = int(arg)
        except (TypeError, ValueError):
            raise AlertError("vip days must be an integer")
        if not (VIP_DAYS_MIN <= days <= VIP_DAYS_MAX):
            raise AlertError(f"vip days must be {VIP_DAYS_MIN}..{VIP_DAYS_MAX}")
        return str(days)
    if kind == "event":
        eid = arg.strip().lower()
        if eid not in EVENT_IDS:
            raise AlertError(f"unknown event id: {eid}")
        return eid
    if kind == "say":
        text = arg.replace("\r", " ").replace("\n", " ").strip()[:200]
        if not text:
            raise AlertError("say text required")
        return text
    return ""


def _queue_for(con: sqlite3.Connection, kind: str, arg: str, uid: str,
               nick: str) -> dict:
    """Сформировать и поставить команду adminq для игрока uid."""
    ts = int(time.time())
    item = {"action": kind, "uid": uid, "target": uid,
            "name": nick or display_name(con, uid), "ts": ts}
    if kind == "vip":
        item["days"] = int(arg)
    elif kind == "event":
        item["id"] = arg
    elif kind == "say":
        item["text"] = arg
    queue_item(con, item)
    return item


def handle_alert(body: dict) -> tuple[int, dict]:
    """Обработать алерт доната. Возвращает (http_code, response_obj)."""
    alert_id = str(body.get("id") or "").strip()
    nickname = str(body.get("nickname") or body.get("username") or "").strip()[:64]
    if not alert_id:
        return 400, {"ok": False, "error": "alert id required"}
    if not UID_RE.match(alert_id):
        return 400, {"ok": False, "error": "invalid alert id (1..64 of [A-Za-z0-9_-])"}
    if not nickname:
        return 400, {"ok": False, "error": "nickname required"}

    kind, arg = parse_product(body)
    try:
        arg = _validate(kind, arg)
    except AlertError as exc:
        return 400, {"ok": False, "error": str(exc)}

    con = db_open()
    try:
        seen = kv_list(con, "leonida_donate", "seen")
        if alert_id in seen:
            return 200, {"ok": True, "duplicate": True, "action": "none",
                         "id": alert_id}
        seen.append(alert_id)
        kv_put(con, "leonida_donate", "seen", seen[-SEEN_TAIL:])

        if kind == "none":
            _audit(con, alert_id, "none",
                   {"product": str(body.get("product") or "")[:32],
                    "nick": nickname})
            log(f"alert {alert_id}: unknown product, nothing granted")
            return 200, {"ok": True, "action": "none", "id": alert_id}

        uid = find_uid(con, nickname)
        if not uid:
            pend = kv_list(con, "leonida_donate", "pending")
            pend.append({"id": alert_id, "nick": nickname, "kind": kind,
                         "arg": arg, "ts": int(time.time())})
            kv_put(con, "leonida_donate", "pending", pend[-PENDING_TAIL:])
            _audit(con, alert_id, "pending", {"nick": nickname, "kind": kind})
            log(f"alert {alert_id}: nickname '{nickname}' not in DB -> pending "
                f"{kind}:{arg}")
            return 200, {"ok": True, "action": "pending", "id": alert_id}

        item = _queue_for(con, kind, arg, uid, nickname)
        _audit(con, alert_id, kind, {"uid": uid, "nick": nickname, "arg": arg})
        log(f"alert {alert_id}: queued {json.dumps(item, ensure_ascii=False)}")
        return 200, {"ok": True, "action": kind, "id": alert_id}
    finally:
        con.close()


# ---------------------------------------------------------------------------
# HTTP-обработчик
# ---------------------------------------------------------------------------

def _expected_sig(raw: bytes) -> str:
    """HMAC-SHA256 hex от секрета; '' если секрет не задан."""
    secret = load_secret()
    if not secret:
        return ""
    return hmac.new(secret.encode("utf-8"), raw, hashlib.sha256).hexdigest()


class DonateHandler(BaseHTTPRequestHandler):
    server_version = "LeonidaNetDonate/0.1"
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):  # тихо: важное идёт в log()
        pass

    def _send(self, code: int, obj: dict) -> None:
        body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)
        # Нечитанное тело (413/400) не должно парситься как следующий запрос.
        self.close_connection = True
        try:
            self.wfile.flush()
        except OSError:
            pass

    def _signature_ok(self, raw: bytes) -> bool:
        expected = _expected_sig(raw)
        if not expected:
            return False
        sig = (self.headers.get("X-Signature")
               or self.headers.get("X-Leonida-Signature") or "").strip().lower()
        if sig.startswith("sha256="):
            sig = sig[len("sha256="):].strip()
        if not sig:
            return False
        return hmac.compare_digest(sig, expected)

    def do_GET(self):  # noqa: N802 (имя метода задаётся BaseHTTPRequestHandler)
        path = self.path.split("?", 1)[0].rstrip("/") or "/"
        if path == "/health":
            self._send(200, {"ok": True, "service": "donate",
                             "ts": int(time.time())})
            return
        self._send(404, {"ok": False, "error": "not found"})

    def do_POST(self):  # noqa: N802
        path = self.path.split("?", 1)[0].rstrip("/") or "/"
        if path != "/donate":
            self._send(404, {"ok": False, "error": "not found"})
            return

        ip = str(self.client_address[0])
        blocked = _auth_block_remaining(ip)
        if blocked > 0:
            self._send(429, {"ok": False, "error": "too many invalid signatures",
                             "retry_after": blocked})
            return

        try:
            length = int(self.headers.get("Content-Length") or 0)
        except (TypeError, ValueError):
            length = 0
        if length <= 0:
            self._send(400, {"ok": False, "error": "empty body"})
            return
        if length > MAX_BODY:
            self._send(413, {"ok": False, "error": "payload too large"})
            return

        raw = self.rfile.read(length)
        if not self._signature_ok(raw):
            _auth_note_fail(ip)
            log(f"401 invalid signature from {ip}")
            self._send(401, {"ok": False, "error": "invalid signature"})
            return
        _auth_reset(ip)

        try:
            body = json.loads(raw.decode("utf-8"))
        except (ValueError, UnicodeDecodeError):
            self._send(400, {"ok": False, "error": "invalid json"})
            return
        if not isinstance(body, dict):
            self._send(400, {"ok": False, "error": "json object required"})
            return

        try:
            code, obj = handle_alert(body)
        except sqlite3.Error as exc:
            log(f"db error: {exc}")
            self._send(500, {"ok": False, "error": "db error"})
            return
        self._send(code, obj)


def make_server(port: int | None = None,
                handler=DonateHandler) -> ThreadingHTTPServer:
    """Создать (но не запускать) HTTP-сервер; используется в тестах."""
    httpd = ThreadingHTTPServer(("0.0.0.0", port if port is not None else PORT),
                                handler)
    httpd.daemon_threads = True
    return httpd


def _reconcile_loop(stop: threading.Event) -> None:
    """Фоновый цикл выдачи отложенных донатов (каждые RECONCILE_SECS)."""
    while not stop.wait(RECONCILE_SECS):
        try:
            reconcile_pending()
        except sqlite3.Error as exc:
            log(f"reconcile db error: {exc}")
        except Exception as exc:  # noqa: BLE001 — поток не должен падать
            log(f"reconcile error: {exc!r}")


def main() -> int:
    if not load_secret():
        log(f"WARNING: секрет не найден ({SECRET_PATH}) — все POST получат 401")
    if not os.path.exists(DB_PATH):
        log(f"WARNING: БД не найдена ({DB_PATH}) — запросы получат 500")
    log(f"donate webhook слушает 0.0.0.0:{PORT} (db={DB_PATH})")
    httpd = make_server()
    stop = threading.Event()
    threading.Thread(target=_reconcile_loop, args=(stop,), daemon=True,
                     name="donate-reconcile").start()
    try:
        httpd.serve_forever(poll_interval=0.5)
    except KeyboardInterrupt:
        pass
    finally:
        stop.set()
        httpd.server_close()
    log("остановлен")
    return 0


def reconcile_pending() -> int:
    """Выдать отложенные алерты игрокам, появившимся в БД.

    Возвращает число выданных. Битые записи отбрасываются.
    """
    con = db_open()
    try:
        pend = kv_list(con, "leonida_donate", "pending")
        if not pend:
            return 0
        remaining: list = []
        issued = 0
        for item in pend:
            if not isinstance(item, dict):
                continue
            kind = str(item.get("kind") or "")
            if kind not in ("vip", "event", "say"):
                continue
            try:
                arg = _validate(kind, str(item.get("arg") or ""))
            except AlertError:
                continue
            nick = str(item.get("nick") or "")[:64]
            uid = find_uid(con, nick)
            if not uid:
                remaining.append(item)
                continue
            _queue_for(con, kind, arg, uid, nick)
            issued += 1
        if issued or len(remaining) != len(pend):
            kv_put(con, "leonida_donate", "pending", remaining[-PENDING_TAIL:])
        if issued:
            log(f"pending reconciled: issued={issued}, left={len(remaining)}")
        return issued
    finally:
        con.close()


if __name__ == "__main__":
    sys.exit(main())

