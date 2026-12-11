"""LeonidaNet social JSON API. One SQLite transaction per request."""
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import secrets
import sqlite3
import ssl
import time
from contextlib import closing

TTL = 75
RENAME_INTERVAL = 86400
STAFF = {"creator", "admin", "owner", "moderator", "mod", "dev", "staff", "system", "leonidanet"}


class APIError(Exception):
    def __init__(self, status, message, **details):
        super().__init__(message)
        self.status = status
        self.details = details


def digest(secret):
    return hashlib.sha256(secret.encode("utf-8")).hexdigest()


class Social:
    def __init__(self, database, creator_hash, clock=time.time):
        self.database = database
        self.creator_hash = creator_hash
        self.clock = clock
        with closing(sqlite3.connect(database)) as db, db:
            db.executescript("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS config (name TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS players (
                    friend_code TEXT PRIMARY KEY, token_hash TEXT UNIQUE NOT NULL, nickname TEXT NOT NULL,
                    registered_at INTEGER NOT NULL, last_seen INTEGER NOT NULL, played_seconds INTEGER DEFAULT 0,
                    status TEXT DEFAULT 'offline', server INTEGER, room TEXT DEFAULT '', runner TEXT DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS links (
                    a TEXT NOT NULL, b TEXT NOT NULL, sender TEXT NOT NULL, accepted INTEGER DEFAULT 0,
                    PRIMARY KEY (a,b), CHECK(a<b)
                );
            """)
            db.execute("BEGIN IMMEDIATE")
            if "last_nickname_change_at" not in {row[1] for row in db.execute("PRAGMA table_info(players)")}:
                db.execute("ALTER TABLE players ADD COLUMN last_nickname_change_at INTEGER")
                db.execute("UPDATE players SET last_nickname_change_at=registered_at")
                # Preserve accounts and links. Oldest registration wins each legacy collision.
                seen = set()
                for code, name in db.execute("SELECT friend_code,nickname FROM players ORDER BY registered_at,rowid").fetchall():
                    if name.lower() in seen:
                        replacement = "Player_" + code
                        while db.execute("SELECT 1 FROM players WHERE LOWER(nickname)=LOWER(?)", (replacement,)).fetchone():
                            replacement = "Player_" + secrets.token_hex(6)
                        db.execute("UPDATE players SET nickname=?,last_nickname_change_at=NULL WHERE friend_code=?",
                                   (replacement, code))
                    seen.add(name.lower())
            db.execute("CREATE UNIQUE INDEX IF NOT EXISTS players_nickname_unique ON players(LOWER(nickname))")
            db.execute("INSERT OR IGNORE INTO config VALUES ('enrollment_key',?)", (secrets.token_hex(32),))
            self.enrollment_key = bytes.fromhex(db.execute("SELECT value FROM config WHERE name='enrollment_key'").fetchone()[0])

    def creator(self, key):
        return bool(key and self.creator_hash and hmac.compare_digest(self.creator_hash, digest(key)))

    def nickname(self, value, creator):
        if not isinstance(value, str) or not 1 <= len(value) <= 23:
            raise APIError(400, "Invalid nickname")
        tagged = value.lower().startswith(("[admin]", "[owner]", "[creator]"))
        if (tagged or value.lower() in STAFF) and not creator:
            raise APIError(403, "Creator key required")
        if not re.fullmatch(r"[a-zA-Z0-9_\[\]-]+", value) and not (
                tagged and re.fullmatch(r"\[(admin|creator|owner)\] [a-z0-9_\[\]-]+", value, re.I | re.ASCII)):
            raise APIError(400, "Invalid nickname")
        return value

    @staticmethod
    def change_name(db, me, name, now):
        if name == me["nickname"]:
            return
        if db.execute("SELECT 1 FROM players WHERE LOWER(nickname)=LOWER(?) AND friend_code<>?",
                      (name, me["friend_code"])).fetchone():
            raise APIError(409, "Nickname already taken")
        previous = me["last_nickname_change_at"]
        if previous is not None and now < previous + RENAME_INTERVAL:
            raise APIError(429, "Nickname change on cooldown", remaining_seconds=previous + RENAME_INTERVAL - now)
        db.execute("UPDATE players SET nickname=?,last_nickname_change_at=? WHERE friend_code=?",
                   (name, now, me["friend_code"]))

    def request(self, route, data, token="", key=""):
        with closing(sqlite3.connect(self.database, timeout=5)) as db, db:
            db.row_factory = sqlite3.Row
            db.execute("BEGIN IMMEDIATE")
            now = int(self.clock())
            if route in ("/stats", "/creator/verify"):
                if not self.creator(key):
                    raise APIError(403, "Creator key required")
                return {"authorized": True} if route == "/creator/verify" else self.stats(db, now, data)
            if route == "/register":
                # A persistent random enrollment nonce makes response loss safe to retry.
                seed = data.get("enrollment")
                if not isinstance(seed, str) or not re.fullmatch("[0-9a-f]{64}", seed):
                    raise APIError(400, "Invalid enrollment")
                token = hmac.new(self.enrollment_key, seed.encode(), "sha256").hexdigest()
                name = self.nickname(data.get("nickname"), self.creator(key))
                row = db.execute("SELECT * FROM players WHERE token_hash=?", (digest(token),)).fetchone()
                if row:
                    self.change_name(db, row, name, now)
                    code = row["friend_code"]
                else:
                    if db.execute("SELECT 1 FROM players WHERE LOWER(nickname)=LOWER(?)", (name,)).fetchone():
                        raise APIError(409, "Nickname already taken")
                    while True:
                        code = "LN-" + "".join(secrets.choice("ABCDEFGHJKLMNPQRSTUVWXYZ23456789") for _ in range(6))
                        if db.execute("INSERT INTO players(friend_code,token_hash,nickname,registered_at,last_seen,last_nickname_change_at) "
                                      "VALUES (?,?,?,?,?,?) ON CONFLICT(friend_code) DO NOTHING",
                                      (code, digest(token), name, now, now, now)).rowcount:
                            break
                return {"account_token": token, "friend_code": code, "nickname": name}
            me = db.execute("SELECT * FROM players WHERE token_hash=?", (digest(token),)).fetchone()
            if not token or me is None:
                raise APIError(401, "Unknown account")
            code = me["friend_code"]
            if route == "/nickname":
                name = self.nickname(data.get("nickname"), self.creator(key))
                self.change_name(db, me, name, now)
                return {"nickname": name}
            if route == "/heartbeat":
                if "nickname" in data:  # Older launchers also submit renames through presence.
                    self.change_name(db, me, self.nickname(data["nickname"], self.creator(key)), now)
                state, server = data.get("status"), data.get("server")
                room, runner = data.get("room", ""), data.get("runner", "")
                if (state not in ("offline", "in_launcher", "in_game") or runner not in ("", "Vodka", "Larp")
                        or server is not None and (type(server) is not int or server not in (1, 2, 3))
                        or not isinstance(room, str) or room and not re.fullmatch("[A-Z0-9]{6}", room)):
                    raise APIError(400, "Invalid presence")
                elapsed = now - me["last_seen"]
                played = elapsed if me["status"] == "in_game" and 0 <= elapsed <= TTL else 0
                db.execute("UPDATE players SET status=?,server=?,room=?,runner=?,last_seen=?,"
                           "played_seconds=played_seconds+? WHERE friend_code=?",
                           (state, server if state == "in_game" else None,
                            room if state == "in_game" and server else "", runner, now, played, code))
                return {"friend_code": code}
            if route == "/friends":
                rows = db.execute("SELECT p.*, l.accepted, l.sender FROM links l JOIN players p "
                                  "ON p.friend_code=CASE WHEN l.a=? THEN l.b ELSE l.a END "
                                  "WHERE l.a=? OR l.b=? ORDER BY p.nickname COLLATE NOCASE", (code, code, code))
                result = {"friends": [], "incoming": []}
                for row in rows:
                    if row["accepted"]:
                        result["friends"].append(self.presence(row, now))
                    elif row["sender"] != code:
                        result["incoming"].append({k: row[k] for k in ("friend_code", "nickname")})
                return result
            if route in ("/friends/request", "/friends/accept"):
                other = data.get("friend_code")
                if not isinstance(other, str) or not re.fullmatch(r"LN-[A-Z0-9]{6}|AD-[A-Z0-9]{4,6}", other) or other == code:
                    raise APIError(400, "Invalid invite code")
                if not db.execute("SELECT 1 FROM players WHERE friend_code=?", (other,)).fetchone():
                    raise APIError(404, "Player not found")
                pair = tuple(sorted((code, other)))
                if route.endswith("/request"):
                    db.execute("INSERT OR IGNORE INTO links(a,b,sender) VALUES (?,?,?)", (*pair, code))
                elif not db.execute("UPDATE links SET accepted=1 WHERE a=? AND b=? AND sender=?",
                                    (*pair, other)).rowcount:
                    raise APIError(404, "No incoming request")
                return {"ok": True}
            raise APIError(404, "Unknown endpoint")

    @staticmethod
    def presence(row, now):
        active = now - row["last_seen"] <= TTL
        state = row["status"] if active else "offline"
        return dict(nickname=row["nickname"], friend_code=row["friend_code"], status=state,
                    server=row["server"] if state == "in_game" else None,
                    room=row["room"] if state == "in_game" else "", runner=row["runner"])

    def stats(self, db, now, data):
        query = data.get("search", "")
        if not isinstance(query, str):
            raise APIError(400, "Invalid search")
        summary = dict(registered=0, in_launcher=0, in_game=0, played_seconds=0, runners={"Vodka": 0, "Larp": 0})
        players = []
        for row in db.execute("SELECT * FROM players ORDER BY nickname COLLATE NOCASE"):
            entry = self.presence(row, now)
            seconds = row["played_seconds"]
            summary["registered"] += 1
            if entry["status"] != "offline":
                summary[entry["status"]] += 1
            if entry["runner"]:
                summary["runners"][entry["runner"]] += 1
            summary["played_seconds"] += seconds
            if query.casefold() in (entry["nickname"] + " " + entry["friend_code"]).casefold():
                players.append(dict(entry, registered_at=row["registered_at"], last_seen=row["last_seen"],
                                    hours_played=seconds / 3600))
        summary["hours_played"] = summary["played_seconds"] / 3600
        return {"summary": summary, "players": players}


class Handler(BaseHTTPRequestHandler):
    def setup(self):
        super().setup()
        self.connection.settimeout(8)

    def do_POST(self):
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= 4096:
                raise APIError(400, "Invalid request size")
            data = json.loads(self.rfile.read(length))
            if not isinstance(data, dict):
                raise APIError(400, "Expected JSON object")
            auth = self.headers.get("Authorization", "")
            token = auth[7:] if auth.startswith("Bearer ") else ""
            result = self.server.social.request(self.path, data, token, self.headers.get("X-Creator-Key", ""))
            status = 200
        except APIError as exc:
            status, result = exc.status, {"error": str(exc), **exc.details}
        except (ValueError, RecursionError):
            status, result = 400, {"error": "Invalid JSON"}
        except sqlite3.Error:
            status, result = 503, {"error": "Database unavailable"}
        body = json.dumps(result).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


if __name__ == "__main__":
    credentials = Path(os.environ["CREDENTIALS_DIRECTORY"])
    service = Social(Path(os.environ["STATE_DIRECTORY"]) / "social.sqlite3",
                     (credentials / "creator.sha256").read_text().strip())
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain(credentials / "fullchain.pem", credentials / "privkey.pem")
    class Server(ThreadingHTTPServer):
        def finish_request(self, request, client_address):
            request.settimeout(8)
            try:
                with tls.wrap_socket(request, server_side=True) as secure:
                    super().finish_request(secure, client_address)
            except (ssl.SSLError, OSError):
                pass
    with Server(("0.0.0.0", 27025), Handler) as httpd:
        httpd.social = service
        httpd.serve_forever()
