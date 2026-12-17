#!/usr/bin/env python3
"""LeonidaNet relay monitor — health-лог + авто-restart 3 релеев + HTTP API.

Запускается как systemd-сервис (leonida-relay-monitor.service) на том же VPS.

Часть 1 — петля проб (как раньше): каждые PROBE_INTERVAL сек — MYRL v1 PING
(kind=14) на 127.0.0.1:27019/27020/27021; 3 подряд неудачные пробы ->
systemctl restart leonidanet-relay@<port>. Пиры НЕ регистрируются.

Часть 2 — HTTP API (LEONIDA_HTTP_PORT, дефолт 27026, bind 0.0.0.0):
  * GET  /status        — публично: {online, max_players, total, ts}. Онлайн
                         берётся из KV leonida_online.status (server.lua пишет
                         его раз в 5 с; устарел > ONLINE_FRESH_SECS -> online=0);
  * GET  /admin/players — Bearer-токен (sha256(token) == admin_token.sha256):
                         сводка (total/online/роли/баны) + список всех игроков
                         из SQLite (players + KV-неймспейсы server_kv);
  * POST /admin/action  — тот же токен: {action: kick|ban|unban|setrole|
                         givecash|vip|event, target|name|hwid,
                         reason|role|amount|days|id} -> очередь KV
                         leonida_adminq.list (server.lua исполняет в
                         ближайшем тике). Валидация строгая: uid 1..64
                         [A-Za-z0-9_-], роль creator защищена, amount
                         1..10_000_000, days 1..365, id из белого списка
                         ивентов; тело запроса не более MAX_BODY байт.
                         Rate-limit: 5 неудачных авторизаций за минуту с
                         одного IP -> блокировка на 10 минут (HTTP 429).
  * GET  /admin/backup  — тот же токен: горячий слепок SQLite (sqlite3
                         Connection.backup()) во временный файл и отдача его
                         как готового .db (Content-Disposition attachment);
  * POST /profile       — публично: {hwid, nickname, skin_id, weight, style} ->
                         KV leonida_hwprofile[hwid] (автологин аддона, §3.3).

Auth: заголовок `Authorization: Bearer <sha256-hex содержимого creator.key>` (новый
контракт лаунчера) либо legacy `X-Leonida-Token: <token>`; сервер сравнивает с
хэшем из /opt/leonidanet/admin_token.sha256 (hmac.compare_digest) — принимается
как прямое совпадение полученного значения с хэшем, так и sha256(token)==хэш.

Только stdlib. Python 3.8+.
"""
from __future__ import annotations

import base64
import hashlib
import hmac
import json
import os
import re
import shutil
import socket
import sqlite3
import struct
import subprocess
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORTS = (27019, 27020, 27021)
PROBE_TARGET = "127.0.0.1"
PROBE_INTERVAL = 2.0
PROBE_TIMEOUT = 0.7
# MYRL v1 PING: magic "MYRL" + ver=1 + kind=14 + payload_len=12 (u16 LE).
# Реальный menyoo-relay игнорирует не-протокольные пакеты, поэтому проба — валидный MYRL PING.
MYRL_PING_HEADER = b"MYRL" + bytes([1, 14]) + struct.pack("<H", 12)
LOG_PATH = os.environ.get("LEONIDA_RELAY_MONITOR_LOG", "/var/log/leonida-relay-monitor.log")
LOG_EVERY_SEC = 60
LOG_MAX_BYTES = 2 * 1024 * 1024
FAIL_RESTART_THRESHOLD = 3

# --- HTTP API (часть 2) ---
HTTP_PORT = int(os.environ.get("LEONIDA_HTTP_PORT", "27026"))
DATA_DIR = os.environ.get("LEONIDA_DATA_DIR", "/opt/leonidanet/data")
DB_PATH = os.path.join(DATA_DIR, "menyoo_server.db")
ADMIN_TOKEN_PATH = os.environ.get("LEONIDA_ADMIN_TOKEN", "/opt/leonidanet/admin_token.sha256")
MAX_PLAYERS = 25
ONLINE_FRESH_SECS = 15  # свежее leonida_online.status.ts -> online, иначе 0
ROLES = ("creator", "admin", "moder", "vip", "player")
ACTIONS = ("kick", "ban", "unban", "setrole", "givecash", "vip", "event")
_HWID_RE = re.compile(r"^[0-9a-f]{32}$")
# Строгий белый список символов для uid игрока (1..64).
_UID_RE = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
# Лимит тела POST-запроса (байты). Превышение -> 413 Payload Too Large.
MAX_BODY = 4096
# Rate-limit подбора токена: AUTH_MAX_FAILS неудач за AUTH_WINDOW сек с одного
# IP -> блокировка на AUTH_BLOCK_SECS сек (HTTP 429).
AUTH_MAX_FAILS = 5
AUTH_WINDOW = 60.0
AUTH_BLOCK_SECS = 600.0
# Границы givecash / vip.
GIVECASH_MIN = 1
GIVECASH_MAX = 10_000_000
VIP_DAYS_MIN = 1
VIP_DAYS_MAX = 365
# Белый список хаос-ивентов (id из resources/leonida-events/server.lua).
EVENT_IDS = frozenset({
    "hill_king", "sprint", "armored_truck", "cop_waves", "rare_car",
    "drift_king", "derby", "infected", "supply_drop", "blackout",
    "meteor_rain", "slippery_roads", "low_gravity", "car_explosions",
    "supercarsforall", "storm",
})
# Sentinel: тело запроса больше MAX_BODY (отличаем от невалидного JSON).
_TOO_LARGE = "__too_large__"

# Состояние rate-limit авторизации (IP -> список времён неудач, monotonic).
_AUTH_LOCK = threading.Lock()
_AUTH_FAILS: dict[str, list[float]] = {}


def _auth_note_fail(ip: str, now: float | None = None) -> None:
    """Отметить неудачную авторизацию с IP (окно AUTH_WINDOW)."""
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
    """Сбросить счётчик неудач после успешной авторизации."""
    with _AUTH_LOCK:
        _AUTH_FAILS.pop(ip, None)


def log(line: str) -> None:
    ts = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime())
    try:
        if os.path.exists(LOG_PATH) and os.path.getsize(LOG_PATH) > LOG_MAX_BYTES:
            with open(LOG_PATH, "rb") as f:
                tail = f.read(LOG_MAX_BYTES // 2)
            with open(LOG_PATH, "wb") as f:
                f.write(tail)
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(f"[{ts}] {line}\n")
    except OSError:
        pass


def probe(port: int, seq: int) -> float | None:
    """Вернуть RTT мс или None, если ответа не было."""
    # MYRL v1 PING: header + nonce u32 + client_ms u64 (LE); пиры не регистрируются
    payload = MYRL_PING_HEADER + struct.pack("<I", seq & 0xFFFFFFFF) + struct.pack(
        "<Q", int(time.time() * 1000)
    )
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.settimeout(PROBE_TIMEOUT)
            t0 = time.monotonic()
            s.sendto(payload, (PROBE_TARGET, port))
            s.recvfrom(2048)
            return (time.monotonic() - t0) * 1000.0
    except (socket.timeout, OSError):
        return None


def restart_service(port: int) -> None:
    unit = f"leonidanet-relay@{port}.service"
    log(f"ACTION restart {unit} (3 consecutive probe failures)")
    try:
        subprocess.run(["systemctl", "restart", unit], check=False,
                       capture_output=True, timeout=30)
    except (OSError, subprocess.TimeoutExpired) as exc:
        log(f"ACTION restart FAILED: {exc}")


# ============================ HTTP API (часть 2) ==============================


def sha256_hex(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def load_admin_hash() -> str:
    """sha256 от токена (содержимое creator.key); '' если файл не задан."""
    try:
        with open(ADMIN_TOKEN_PATH, encoding="utf-8") as f:
            return f.read().strip().lower()
    except OSError:
        return ""


def db_open() -> sqlite3.Connection:
    con = sqlite3.connect(DB_PATH, timeout=5)
    con.row_factory = sqlite3.Row
    return con


def kv_get(con: sqlite3.Connection, ns: str, key: str):
    """Значение server_kv по (namespace, key); None если нет.

    Схема menyoo-server (сверено с прод-БД 82.24.145.109, 16.12.2026):
    server_kv(namespace TEXT, key TEXT, value_json TEXT, updated_at INTEGER).
    """
    row = con.execute(
        "SELECT value_json FROM server_kv WHERE namespace = ? AND key = ?", (ns, key)
    ).fetchone()
    return json.loads(row["value_json"]) if row else None


def kv_put(con: sqlite3.Connection, ns: str, key: str, value) -> None:
    """Атомарный upsert в server_kv (колонка created_at в схеме нет)."""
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


def read_online(con: sqlite3.Connection) -> dict:
    """Онлайн из KV leonida_online.status (пишет server.lua раз в 5 с)."""
    st = kv_get(con, "leonida_online", "status") or {}
    ts = int(st.get("ts") or 0)
    fresh = ts > 0 and (int(time.time()) - ts) <= ONLINE_FRESH_SECS
    return {
        "online": int(st.get("count") or 0) if fresh else 0,
        "max_players": MAX_PLAYERS,
        "ts": ts,
        "fresh": fresh,
    }


def _player_row(con: sqlite3.Connection, row: sqlite3.Row, online_uids: dict,
                banned_hwids: frozenset) -> dict:
    # Схема players (прод-БД): player_uid, display_name, role, last_seen,
    # banned (0/1), cash — колонки native; hwid/варны/скин — из KV-профиля.
    uid = row["player_uid"]
    prof = kv_get(con, "leonida_profiles", uid) or {}
    econ = kv_get(con, "leonida_economy", uid) or {}
    play = kv_get(con, "leonida_playtime", uid) or {}
    hwid = (prof.get("hwid") or "").strip().lower()
    return {
        "uid": uid,
        "name": row["display_name"],
        "hwid": hwid,
        "online": uid in online_uids,
        "last_seen": int(row["last_seen"] or 0),
        "role": row["role"] if row["role"] in ROLES else "player",
        "balance": int(econ.get("cash") or row["cash"] or 0),
        "play_sec": int(play.get("sec") or play.get("total") or 0),
        "warns": int(prof.get("warns") or 0),
        "skin_id": int(prof.get("skin_id") or 0),
        "banned": hwid in banned_hwids or int(row["banned"] or 0) == 1,
    }


def build_admin_payload() -> dict:
    """GET /admin/players: сводка + список всех игроков (SQLite + KV)."""
    con = db_open()
    try:
        onl = read_online(con)
        online_uids = {}
        st = kv_get(con, "leonida_online", "status") or {}
        if onl["fresh"]:
            for p in st.get("players") or []:
                online_uids[str(p.get("uid"))] = p
        rows = con.execute(
            "SELECT player_uid, display_name, role, cash, banned, last_seen "
            "FROM players ORDER BY display_name COLLATE NOCASE"
        ).fetchall()
        # Баны по HWID: неймспейс 'hwid_bans' (key = hwid) — как NS_HWID_BAN в server.lua.
        ban_rows = con.execute(
            "SELECT key FROM server_kv WHERE namespace = 'hwid_bans'"
        ).fetchall()
        banned_hwids = frozenset((r["key"] or "").strip().lower() for r in ban_rows)
        players = [_player_row(con, r, online_uids, banned_hwids) for r in rows]
        roles = {r: 0 for r in ROLES}
        for p in players:
            roles[p["role"]] = roles.get(p["role"], 0) + 1
        return {
            "ok": True,
            "ts": int(time.time()),
            "summary": {
                "total": len(players),
                "online": onl["online"],
                "max_players": MAX_PLAYERS,
                "roles": roles,
                "banned_hwids": len(banned_hwids),
            },
            "online_players": [online_uids[u] for u in online_uids],
            "players": players,
        }
    finally:
        con.close()


def normalize_hwid(hwid) -> str:
    """GUID с дефисами/заглавными -> 32 нижних hex; '' если не подходит."""
    if not isinstance(hwid, str):
        return ""
    h = hwid.replace("-", "").strip().lower()
    return h if _HWID_RE.match(h) else ""


def find_player_uid(con: sqlite3.Connection, body: dict):
    """target(uid) | name | hwid -> player_uid-строка или None."""
    if body.get("target"):
        row = con.execute(
            "SELECT player_uid FROM players WHERE player_uid = ?", (str(body["target"]),)
        ).fetchone()
        if row:
            return row["player_uid"]
    if body.get("name"):
        row = con.execute(
            "SELECT player_uid FROM players WHERE display_name = ? COLLATE NOCASE",
            (str(body["name"]),),
        ).fetchone()
        if row:
            return row["player_uid"]
    hwid = normalize_hwid(body.get("hwid"))
    if hwid:
        # Неймспейс hwid_registry — как NS_HWID_REG в leonida-core server.lua.
        row = con.execute(
            "SELECT key FROM server_kv WHERE namespace = 'hwid_registry' "
            "AND value_json IN (?, ?)",
            (hwid, json.dumps(hwid)),
        ).fetchone()
        if row:
            return row["key"]
    return None


def queue_admin_action(body: dict) -> tuple[bool, str]:
    """POST /admin/action -> очередь KV leonida_adminq.list (тик server.lua).

    Строгая валидация: uid 1..64 [A-Za-z0-9_-], роль creator защищена,
    amount 1..GIVECASH_MAX, days 1..VIP_DAYS_MAX, id ивента из EVENT_IDS.
    """
    action = str(body.get("action") or "").strip().lower()
    if action not in ACTIONS:
        return False, f"unknown action: {action}"
    item = {"action": action, "ts": int(time.time())}

    # --- валидация uid (кроме unban, который работает по hwid) ---
    if action != "unban":
        tgt = body.get("target")
        if tgt is None or not str(tgt).strip():
            return False, "uid required (target/name/hwid)"
        tgt_s = str(tgt).strip()
        if not _UID_RE.match(tgt_s):
            return False, "invalid uid format (1..64 of [A-Za-z0-9_-])"

    con = db_open()
    try:
        if action == "unban":
            hwid = normalize_hwid(body.get("hwid"))
            if not hwid:
                return False, "unban requires hwid (32 hex / GUID)"
            item["hwid"] = hwid
        else:
            uid = find_player_uid(con, body)
            if not uid:
                return False, "player not found (target/name/hwid)"
            item["uid"] = uid
            # target — дублирующий ключ: старый server.lua читает cmd.target.
            item["target"] = uid
            row = con.execute(
                "SELECT display_name FROM players WHERE player_uid = ?", (uid,)
            ).fetchone()
            item["name"] = row["display_name"] if row else ""

        if action == "kick":
            item["reason"] = str(body.get("reason") or "Admin kick")[:200]
        elif action == "ban":
            item["reason"] = str(body.get("reason") or "Admin ban")[:200]
        elif action == "setrole":
            role = str(body.get("role") or "").strip().lower()
            if role not in ROLES:
                return False, f"invalid role: {role}"
            # Защита роли creator: назначить/снять creator через API запрещено.
            if role == "creator":
                return False, "creator role is protected (cannot be set via API)"
            item["role"] = role
        elif action == "givecash":
            try:
                amount = int(body.get("amount") or 0)
            except (TypeError, ValueError):
                return False, "amount must be an integer"
            if not (GIVECASH_MIN <= amount <= GIVECASH_MAX):
                return False, f"amount must be {GIVECASH_MIN}..{GIVECASH_MAX}"
            item["amount"] = amount
        elif action == "vip":
            try:
                days = int(body.get("days") or 0)
            except (TypeError, ValueError):
                return False, "days must be an integer"
            if not (VIP_DAYS_MIN <= days <= VIP_DAYS_MAX):
                return False, f"days must be {VIP_DAYS_MIN}..{VIP_DAYS_MAX}"
            item["days"] = days
        elif action == "event":
            eid = str(body.get("id") or "").strip().lower()
            if eid not in EVENT_IDS:
                return False, f"unknown event id: {eid}"
            item["id"] = eid

        q = kv_get(con, "leonida_adminq", "list") or []
        if not isinstance(q, list):
            q = []
        q.append(item)
        kv_put(con, "leonida_adminq", "list", q[-64:])  # хвост не более 64
        log(f"ACTION queued: {json.dumps(item, ensure_ascii=False)}")
        return True, "queued"
    finally:
        con.close()


def make_db_backup() -> str:
    """Горячий слепок SQLite во временный файл (sqlite3.Connection.backup()).

    Безопасен при работающем menyoo-server (WAL): snapshot согласован,
    временный файл удаляется вызывающей стороной после отдачи.
    """
    fd, tmp_path = tempfile.mkstemp(prefix="leonida-backup-", suffix=".db")
    os.close(fd)
    src = db_open()
    try:
        dst = sqlite3.connect(tmp_path)
        try:
            src.backup(dst)
        finally:
            dst.close()
    finally:
        src.close()
    return tmp_path


def save_hw_profile(body: dict) -> tuple[bool, str]:
    """POST /profile: внешность аддона по HWID (автологин при входе, §3.3)."""
    hwid = normalize_hwid(body.get("hwid"))
    if not hwid:
        return False, "invalid hwid"
    prof = {"ts": int(time.time())}
    nick = str(body.get("nickname") or "").strip()
    if 3 <= len(nick) <= 24:
        prof["nickname"] = nick
    for key, lo, hi in (
        ("skin_id", 1, 350),
        ("weight", 1, 5),
        ("style", 1, 5),
    ):
        try:
            v = int(body.get(key))
        except (TypeError, ValueError):
            continue
        if lo <= v <= hi:
            prof[key] = v
    if len(prof) == 1:  # только ts — нечего сохранять
        return False, "no valid fields"
    con = db_open()
    try:
        kv_put(con, "leonida_hwprofile", hwid, prof)
        return True, "saved"
    finally:
        con.close()


class ApiHandler(BaseHTTPRequestHandler):
    server_version = "LeonidaNet/0.2"

    def log_message(self, fmt, *args):  # тихо: всё важное идёт в log()
        pass

    def _send(self, code: int, obj) -> None:
        body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.end_headers()
        self.wfile.write(body)

    def _token(self) -> str:
        auth = self.headers.get("Authorization", "")
        if auth.startswith("Bearer "):
            return auth[7:].strip()
        return (self.headers.get("X-Leonida-Token") or "").strip()

    def _auth_ok(self) -> bool:
        ip = self.client_address[0]
        # Rate-limit: если IP заблокирован после серии неудач — отказ сразу.
        if _auth_block_remaining(ip) > 0:
            return False
        expected = load_admin_hash()
        if not expected:
            return False
        token = self._token()
        if not token:
            _auth_note_fail(ip)
            return False
        # Новый контракт: лаунчер шлёт sha256-hex содержимого creator.key напрямую.
        # Legacy: сервер сам хеширует полученный токен. Принимается любой из вариантов.
        token_l = token.strip().lower()
        ok = hmac.compare_digest(token_l, expected) or hmac.compare_digest(
            sha256_hex(token.encode("utf-8")), expected
        )
        if ok:
            _auth_reset(ip)
        else:
            _auth_note_fail(ip)
        return ok

    def _admin_gate(self):
        """Единая точка проверки admin-эндпоинтов.

        Возвращает None, если доступ разрешён; иначе (code, obj) для отправки.
        429 — IP заблокирован rate-limit'ом; 403 — неверный токен.
        """
        ip = self.client_address[0]
        remaining = _auth_block_remaining(ip)
        if remaining > 0:
            return 429, {
                "ok": False,
                "error": "too many failed attempts",
                "retry_after": remaining,
            }
        if not self._auth_ok():
            return 403, {"ok": False, "error": "forbidden"}
        return None

    def _read_json(self):
        try:
            length = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            length = 0
        if length <= 0:
            return None
        if length > MAX_BODY:
            return _TOO_LARGE
        try:
            data = json.loads(self.rfile.read(length).decode("utf-8"))
            return data if isinstance(data, dict) else None
        except (ValueError, UnicodeDecodeError):
            return None

    def do_GET(self):
        path = self.path.split("?", 1)[0].rstrip("/") or "/"
        if path == "/status":
            try:
                con = db_open()
                try:
                    info = read_online(con)
                    total = con.execute(
                        "SELECT COUNT(*) AS c FROM players"
                    ).fetchone()["c"]
                finally:
                    con.close()
                self._send(200, {
                    "ok": True,
                    "online": info["online"],
                    "max_players": info["max_players"],
                    "total": int(total),
                    "ts": info["ts"],
                })
            except sqlite3.Error as exc:
                self._send(500, {"ok": False, "error": str(exc)})
        elif path == "/admin/players":
            gate = self._admin_gate()
            if gate is not None:
                self._send(gate[0], gate[1])
                return
            try:
                self._send(200, build_admin_payload())
            except sqlite3.Error as exc:
                self._send(500, {"ok": False, "error": str(exc)})
        elif path == "/admin/backup":
            gate = self._admin_gate()
            if gate is not None:
                self._send(gate[0], gate[1])
                return
            tmp_path = None
            try:
                tmp_path = make_db_backup()
                size = os.path.getsize(tmp_path)
                fname = f"server_backup_{time.strftime('%Y%m%d-%H%M%S')}.db"
                log(f"ACTION /admin/backup отдаю слепок {size} байт -> {fname}")
                self.send_response(200)
                self.send_header("Content-Type", "application/x-sqlite3")
                self.send_header("Content-Disposition", f'attachment; filename="{fname}"')
                self.send_header("Content-Length", str(size))
                self.end_headers()
                with open(tmp_path, "rb") as f:
                    shutil.copyfileobj(f, self.wfile)
            except (sqlite3.Error, OSError) as exc:
                log(f"ACTION /admin/backup ОШИБКА: {exc}")
                try:
                    self._send(500, {"ok": False, "error": str(exc)})
                except (BrokenPipeError, ConnectionResetError):
                    pass
            finally:
                if tmp_path:
                    try:
                        os.unlink(tmp_path)
                    except OSError:
                        pass
        else:
            self._send(404, {"ok": False, "error": "not found"})

    def do_POST(self):
        path = self.path.split("?", 1)[0].rstrip("/") or "/"
        body = self._read_json()
        if body is _TOO_LARGE:
            self._send(413, {"ok": False, "error": "payload too large"})
            return
        if body is None:
            self._send(400, {"ok": False, "error": "invalid json body"})
            return
        if path == "/admin/action":
            gate = self._admin_gate()
            if gate is not None:
                self._send(gate[0], gate[1])
                return
            try:
                ok, msg = queue_admin_action(body)
            except sqlite3.Error as exc:
                self._send(500, {"ok": False, "error": str(exc)})
                return
            self._send(200 if ok else 400, {"ok": ok, "message": msg})
        elif path == "/profile":
            try:
                ok, msg = save_hw_profile(body)
            except sqlite3.Error as exc:
                self._send(500, {"ok": False, "error": str(exc)})
                return
            self._send(200 if ok else 400, {"ok": ok, "message": msg})
        else:
            self._send(404, {"ok": False, "error": "not found"})


def serve_http() -> None:
    try:
        srv = ThreadingHTTPServer(("0.0.0.0", HTTP_PORT), ApiHandler)
        srv.daemon_threads = True
        srv.serve_forever()
    except OSError as exc:
        log(f"HTTP API failed to bind {HTTP_PORT}: {exc}")


def main() -> None:
    http_thread = threading.Thread(target=serve_http, daemon=True,
                                   name="leonida-http")
    http_thread.start()
    log(f"HTTP API started on 0.0.0.0:{HTTP_PORT} (db={DB_PATH})")
    log(f"monitor started (ports={','.join(map(str, PORTS))}, "
        f"interval={PROBE_INTERVAL}s)")
    seq = 0
    fails = {p: 0 for p in PORTS}
    window: dict[int, list[float]] = {p: [] for p in PORTS}
    last_summary = 0.0
    while True:
        now = time.time()
        for port in PORTS:
            seq += 1
            rtt = probe(port, seq)
            if rtt is None:
                fails[port] += 1
                if fails[port] >= FAIL_RESTART_THRESHOLD:
                    restart_service(port)
                    fails[port] = 0
            else:
                fails[port] = 0
                window[port].append(rtt)
        if now - last_summary >= LOG_EVERY_SEC:
            last_summary = now
            parts = []
            for port in PORTS:
                rs = window[port]
                if rs:
                    parts.append(
                        f"{port}:ok n={len(rs)} avg={sum(rs)/len(rs):.1f}ms "
                        f"max={max(rs):.1f}ms"
                    )
                else:
                    parts.append(f"{port}:DOWN")
                window[port] = []
            log("summary " + " | ".join(parts))
        time.sleep(PROBE_INTERVAL)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        log("monitor stopped")