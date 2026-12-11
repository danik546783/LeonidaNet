"""LeonidaNet social JSON API. One SQLite transaction per request."""
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import secrets
import socket
import sqlite3
import ssl
import threading
import time
import urllib.request
from contextlib import closing
from urllib.parse import parse_qs, urlparse

TTL = 75
RENAME_INTERVAL = 86400
STAFF = {"creator", "admin", "owner", "moderator", "mod", "dev", "staff", "system", "leonidanet"}
HOST = "169.40.37.158"
MODES = {27019: "PvP", 27020: "Сюжетка", 27021: "Песочница",
         27022: "Приватные комнаты (2–5 игроков)"}
PUBLIC_PORTS = (27019, 27020, 27021)
TIERS = ("vip", "moderator", "private", "beta", "creator")  # beta: cosmetic, first 50; creator: priceless, never sold
ROOM_TIERS = ("private", "vip", "moderator", "beta", "creator")
ENTITLEMENT_TIERS = ("vip", "moderator", "private", "beta", "creator")
BETA_LIMIT = 50  # first 50 players get "beta" for free; after that only the Creator grants it
BETA_BADGE = "[БЕТА-ТЕСТЕР]"
TIER_CHECK_RE = re.compile(r"tier\s+IN\s*\(([^)]*)\)", re.IGNORECASE)


def allowed_tiers(ddl):
    """Tiers listed by a legacy CHECK(tier IN (...)) clause; empty when absent."""
    match = TIER_CHECK_RE.search(ddl or "")
    return re.findall(r"'([^']*)'", match.group(1)) if match else []
PRIVATE_PORT = 27022
ROOM_TTL = 86400
FREE_ROOM_LIMIT = 1  # one free 2-player room per IP at a time (anti-spam); creators bypass it
CREATOR_DAYS = 36500  # "permanent" lifetime of the priceless creator tier
ROOM_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
DONATION_POLL_SECONDS = 20
DONATION_TTL_DAYS = 30
DONATIONALERTS_URL = "https://www.donationalerts.com/api/v1/alerts/donations"
DONATION_TIERS = ((99, "moderator"), (49, "vip"), (10, "private"))  # creator is priceless: never mapped from donations
LN_CODE_RE = re.compile(r"LN-[A-Z0-9]{6}", re.IGNORECASE)
NICKNAME_RE = re.compile(r"[a-zA-Z0-9_\[\]-]{1,24}")
CREATOR_LIMIT = 60
CREATOR_WINDOW = 60
BAN_DEFAULT_SECONDS = 86400
PEER_TIMEOUT = 25
CREATOR_ROUTES = frozenset({"/creator/overview", "/creator/players", "/creator/vip/grant",
                            "/creator/vip/revoke", "/creator/ban/add", "/creator/ban/remove"})


class APIError(Exception):
    def __init__(self, status, message, **details):
        super().__init__(message)
        self.status = status
        self.details = details


def digest(secret):
    return hashlib.sha256(secret.encode("utf-8")).hexdigest()


class Social:
    def __init__(self, database, creator_hash, clock=time.time, *, salt=None,
                 telemetry_db=None, relay_dir=None):
        self.database = database
        self.creator_hash = creator_hash
        self.clock = clock
        self.salt = self.resolve_salt(salt)
        self.telemetry_db = Path(telemetry_db or "/var/lib/leonidanet-telemetry/telemetry.sqlite3")
        self.relay_dir = Path(relay_dir or "/opt/leonidanet")
        self.rate_lock = threading.Lock()
        self.rate_hits = {}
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
                CREATE TABLE IF NOT EXISTS entitlements (
                    player_key TEXT PRIMARY KEY, tier TEXT NOT NULL CHECK(tier IN ('vip','moderator','private','beta','creator')),
                    port INTEGER, granted_at INTEGER NOT NULL, expires_at INTEGER NOT NULL,
                    granted_by TEXT DEFAULT 'creator'
                );
                CREATE TABLE IF NOT EXISTS beta_claims (
                    player_key TEXT PRIMARY KEY, slot_number INTEGER NOT NULL UNIQUE, claimed_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS bans (
                    ip_hash TEXT PRIMARY KEY, reason TEXT DEFAULT '', created_at REAL NOT NULL,
                    expires_at REAL NOT NULL, banned_by TEXT DEFAULT 'creator'
                );
                CREATE TABLE IF NOT EXISTS private_rooms (
                    code TEXT PRIMARY KEY, owner_id TEXT DEFAULT '', creator_ip_hash TEXT NOT NULL,
                    max_players INTEGER NOT NULL CHECK(max_players BETWEEN 2 AND 5),
                    created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS processed_donations (
                    donation_id TEXT PRIMARY KEY, player_id TEXT, tier TEXT, amount REAL, processed_at INTEGER
                );
            """)
            db.execute("PRAGMA busy_timeout=5000")
            schema = db.execute("SELECT sql FROM sqlite_master WHERE type='table' AND name='entitlements'").fetchone()[0]
            if schema and not set(ENTITLEMENT_TIERS) <= set(allowed_tiers(schema)):
                # Legacy databases predate "beta"/"creator": rebuild the CHECK constraint, keeping every row.
                # The test looks at the tier list only — "granted_by DEFAULT 'creator'" must not fool it.
                db.executescript("""
                    CREATE TABLE entitlements_v2 (
                        player_key TEXT PRIMARY KEY, tier TEXT NOT NULL CHECK(tier IN ('vip','moderator','private','beta','creator')),
                        port INTEGER, granted_at INTEGER NOT NULL, expires_at INTEGER NOT NULL,
                        granted_by TEXT DEFAULT 'creator'
                    );
                    INSERT INTO entitlements_v2 SELECT player_key, tier, port, granted_at, expires_at, granted_by
                    FROM entitlements;
                    DROP TABLE entitlements;
                    ALTER TABLE entitlements_v2 RENAME TO entitlements;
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

    @staticmethod
    def resolve_salt(value=None):
        """LEONIDA_SALT env override first, then the shared KEY=VALUE file."""
        if isinstance(value, str):
            value = value.encode("ascii", "ignore")
        if isinstance(value, bytes) and value:
            return bytes(value)
        text = os.environ.get("LEONIDA_SALT", "").strip()
        if not text:
            try:
                for line in Path(os.environ.get("LEONIDA_SALT_FILE",
                                                "/etc/leonidanet-telemetry.env")).read_text().splitlines():
                    if line.startswith("LEONIDA_SALT="):
                        text = line.split("=", 1)[1].strip()
                        break
            except OSError:
                pass
        return text.encode("ascii", "ignore") or None

    def throttle(self, ip):
        """Per-IP sliding window for creator endpoints; brute force must stay cheap to stop."""
        now = self.clock()
        with self.rate_lock:
            if len(self.rate_hits) > 4096:
                self.rate_hits = {key: hits for key, hits in self.rate_hits.items()
                                  if hits and now - hits[-1] < CREATOR_WINDOW}
            hits = [stamp for stamp in self.rate_hits.get(ip, ()) if now - stamp < CREATOR_WINDOW]
            if len(hits) >= CREATOR_LIMIT:
                raise APIError(429, "Too many requests")
            hits.append(now)
            self.rate_hits[ip] = hits

    def ip_hash(self, ip):
        if self.salt is None:
            raise APIError(500, "LEONIDA_SALT is not configured")
        return hashlib.sha256(self.salt + ip.encode("ascii")).hexdigest()

    def creator_action(self, route, db, data, now):
        if route == "/creator/overview":
            return self.overview(db, now)
        if route == "/creator/players":
            return self.registry(db, now, data)
        if route == "/creator/vip/grant":
            return self.grant(db, data, now)
        if route == "/creator/vip/revoke":
            return self.revoke(db, data)
        if route == "/creator/ban/add":
            return self.ban_add(db, data, now)
        return self.ban_remove(db, data)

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

    def connect(self):
        """Per-request connection: WAL, 5 s busy timeout and one transaction."""
        db = sqlite3.connect(self.database, timeout=5)
        db.row_factory = sqlite3.Row
        db.execute("PRAGMA busy_timeout=5000")
        return db

    def request(self, route, data, token="", key="", ip=""):
        with closing(self.connect()) as db, db:
            db.execute("BEGIN IMMEDIATE")
            now = int(self.clock())
            if route in ("/stats", "/creator/verify", "/creator/rooms"):
                if not self.creator(key):
                    raise APIError(403, "Creator key required")
                if route == "/creator/verify":
                    return {"authorized": True}
                if route == "/creator/rooms":
                    return self.private_summary(db)
                return self.stats(db, now, data)
            if route in CREATOR_ROUTES:
                self.throttle(ip)
                if not self.creator(key):
                    raise APIError(403, "Creator key required")
                return self.creator_action(route, db, data, now)
            if route == "/api/private-room/create":
                return self.private_room_create(db, data, ip, now)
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

    def private_summary(self, db):
        now = int(self.clock())
        counts = {}
        try:
            peers = json.loads((self.relay_dir / f"relay-{PRIVATE_PORT}.metrics").read_text())
        except (OSError, ValueError):
            peers = {}
        for code, seen in peers.values():
            if isinstance(code, str) and 0 <= now - seen < PEER_TIMEOUT:
                counts[code] = counts.get(code, 0) + 1
        rows = db.execute("SELECT code,owner_id,max_players,expires_at FROM private_rooms "
                          "WHERE expires_at>? ORDER BY expires_at", (now,)).fetchall()
        return {"active": [{"code": row["code"], "owner_id": row["owner_id"], "max_players": row["max_players"],
                            "current": counts.get(row["code"], 0), "expires_at": row["expires_at"]}
                           for row in rows]}

    def telemetry_connect(self):
        """Read-only telemetry access; a missing database simply yields no relay data."""
        if not self.telemetry_db.exists():
            return None
        try:
            return sqlite3.connect(self.telemetry_db.as_uri() + "?mode=ro", uri=True, timeout=2)
        except sqlite3.Error:
            return None

    def live(self, port, now):
        """Online count and public rooms for one relay port from its 2 s snapshot."""
        counts = {}
        try:
            peers = json.loads((self.relay_dir / f"relay-{port}.metrics").read_text())
        except (OSError, ValueError):
            peers = {}
        for code, seen in peers.values():
            if isinstance(code, str) and 0 <= now - seen < PEER_TIMEOUT:
                counts[code] = counts.get(code, 0) + 1
        meta = {}
        tele = self.telemetry_connect()
        if tele is not None:
            with closing(tele):
                for code, name, max_players in tele.execute(
                        "SELECT code, name, max_players FROM rooms WHERE port=?", (port,)):
                    meta[code] = (name, max_players)
        rooms = [{"code": code, "name": meta.get(code, ("", 0))[0], "players": count,
                  "max_players": meta.get(code, ("", 0))[1]}
                 for code, count in sorted(counts.items())]
        rooms = [] if port == PRIVATE_PORT else rooms
        return {"port": port, "mode": MODES[port], "players": sum(counts.values()),
                "max_players": 5 if port == PRIVATE_PORT else 15, "rooms": rooms,
                "active_rooms": len(counts) if port == PRIVATE_PORT else None,
                "rooms_hidden": port == PRIVATE_PORT}

    def api_status(self):
        now = int(self.clock())
        with closing(self.connect()) as db:
            beta_claimed = db.execute("SELECT COUNT(*) FROM beta_claims").fetchone()[0]
        # The private port is listed too: player count without room codes.
        return {"host": HOST, "updated_at": now, "beta_claimed": beta_claimed, "beta_limit": BETA_LIMIT,
                "servers": [self.live(port, now) for port in MODES]}

    def overview(self, db, now):
        relay_seconds = unique_24h = unique_total = peak = 0
        tele = self.telemetry_connect()
        if tele is not None:
            with closing(tele):
                relay_seconds, = tele.execute(
                    "SELECT COALESCE(SUM(COALESCE(ended_at, ?) - started_at), 0) FROM sessions",
                    (now,)).fetchone()
                unique_24h, = tele.execute("SELECT COUNT(DISTINCT ip_hash) FROM sessions WHERE started_at>=?",
                                           (now - BAN_DEFAULT_SECONDS,)).fetchone()
                unique_total, = tele.execute("SELECT COUNT(DISTINCT ip_hash) FROM sessions").fetchone()
                peak = tele.execute("SELECT COALESCE(MAX(peak_online), 0) FROM daily_stats").fetchone()[0]
        legacy_seconds, = db.execute("SELECT COALESCE(SUM(played_seconds), 0) FROM players").fetchone()
        beta_claimed = db.execute("SELECT COUNT(*) FROM beta_claims").fetchone()[0]
        return {"servers": [self.live(port, now) for port in MODES],
                "unique_24h": unique_24h, "unique_total": unique_total, "peak_online": peak,
                "playtime_hours": round((relay_seconds + legacy_seconds) / 3600, 2),
                "active_bans": db.execute("SELECT COUNT(*) FROM bans WHERE expires_at>?", (now,)).fetchone()[0],
                "beta_claimed": beta_claimed, "beta_limit": BETA_LIMIT,
                "active_entitlements": db.execute(
                    "SELECT COUNT(*) FROM entitlements WHERE expires_at>?", (now,)).fetchone()[0]}

    def registry(self, db, now, data):
        query = data.get("search", "")
        if not isinstance(query, str):
            raise APIError(400, "Invalid search")
        players = []
        for row in db.execute("SELECT * FROM players ORDER BY nickname COLLATE NOCASE"):
            ent = db.execute("SELECT tier, expires_at FROM entitlements WHERE player_key=? AND expires_at>?",
                             (row["friend_code"], now)).fetchone()
            entry = self.presence(row, now)
            entry.update(registered_at=row["registered_at"], last_seen=row["last_seen"],
                         hours_played=round(row["played_seconds"] / 3600, 2),
                         tier=ent["tier"] if ent else None, expires_at=ent["expires_at"] if ent else None)
            if not query or query.casefold() in (entry["nickname"] + " " + entry["friend_code"]).casefold():
                players.append(entry)
        peers = []
        tele = self.telemetry_connect()
        if tele is not None:
            with closing(tele):
                rows = tele.execute(
                    "SELECT ip_hash, COUNT(*), COALESCE(SUM(COALESCE(ended_at, ?) - started_at), 0), "
                    "MIN(started_at), MAX(COALESCE(ended_at, ?)), "
                    "GROUP_CONCAT(DISTINCT port) FROM sessions GROUP BY ip_hash ORDER BY 3 DESC", (now, now))
                for ip_hash, sessions, seconds, first, last, ports in rows:
                    label = "peer#" + ip_hash[:8]
                    if not query or query.casefold() in label.casefold():
                        peers.append({"ip_hash": ip_hash, "label": label, "sessions": sessions,
                                      "hours_played": round(seconds / 3600, 2), "first_seen": first,
                                      "last_seen": last, "ports": ports or ""})
        return {"players": players, "relay_peers": peers, "total": len(players)}

    def private_room_create(self, db, data, ip, now):
        max_players = data.get("max_players", 2)
        if type(max_players) is not int or not 2 <= max_players <= 5:
            raise APIError(400, "max_players должен быть целым числом от 2 до 5")
        owner_id = ""
        if max_players >= 3:
            player = data.get("player")
            if not isinstance(player, str) or not player.strip():
                raise APIError(403, "Комнаты на 3–5 игроков платные (10 ₽): укажите ник или LN-код, "
                                    "либо оплатите доступ VIP/Модератор/Приват/Создатель через @nok01101")
            row = self.find_player(db, player.strip())
            if row is None:
                raise APIError(403, "Игрок не найден: зарегистрируйтесь на портале и укажите свой ник "
                                    "или LN-код, либо оплатите доступ (10 ₽) через @nok01101")
            owner_id = row["friend_code"]
            self.claim_beta(db, owner_id, now)  # first 50 players get beta for free
            ent = db.execute("SELECT 1 FROM entitlements WHERE player_key=? AND tier IN (?,?,?,?,?) "
                             "AND expires_at>?", (owner_id, *ROOM_TIERS, now)).fetchone()
            if not ent:
                raise APIError(403, "Комнаты на 3–5 игроков требуют VIP/Модератор/Приват/Бета/Создатель (10 ₽): "
                                    "оплатите через @nok01101 или DonationAlerts")
        else:
            row = self.find_player(db, data.get("player", "")) if isinstance(data.get("player"), str) else None
            owner_id = row["friend_code"] if row else ""
            if not (owner_id and self.has_tier(db, owner_id, "creator", now)):
                active = db.execute("SELECT COUNT(*) FROM private_rooms WHERE creator_ip_hash=? AND expires_at>?",
                                    (self.ip_hash(ip), now)).fetchone()[0]
                if active >= FREE_ROOM_LIMIT:
                    raise APIError(429, f"Бесплатных комнат не больше {FREE_ROOM_LIMIT} одновременно с одного IP: "
                                        "дождитесь истечения или создайте комнату на 3–5 игроков")
        for _ in range(64):
            code = "".join(secrets.choice(ROOM_ALPHABET) for _ in range(6))
            if db.execute("INSERT INTO private_rooms(code, owner_id, creator_ip_hash, max_players, "
                          "created_at, expires_at) VALUES (?,?,?,?,?,?) ON CONFLICT(code) DO NOTHING",
                          (code, owner_id, self.ip_hash(ip), max_players, now, now + ROOM_TTL)).rowcount:
                break
        else:
            raise APIError(503, "Не удалось выделить код комнаты, повторите")
        expires = now + ROOM_TTL
        return {"code": code, "addr": f"{HOST}:{PRIVATE_PORT}", "max_players": max_players,
                "expires_at": expires, "paid": max_players >= 3}

    def find_player(self, db, value):
        if not isinstance(value, str) or not 1 <= len(value) <= 24:
            raise APIError(400, "Invalid player")
        return db.execute("SELECT friend_code, nickname FROM players WHERE friend_code=? COLLATE NOCASE "
                          "OR LOWER(nickname)=LOWER(?)", (value, value)).fetchone()

    @staticmethod
    def has_tier(db, player_key, tier, now):
        """True when the player holds an unexpired entitlement of exactly this tier."""
        return db.execute("SELECT 1 FROM entitlements WHERE player_key=? AND tier=? AND expires_at>?",
                          (player_key, tier, now)).fetchone() is not None

    def claim_beta(self, db, player_key, now):
        """Grant the cosmetic "beta" tier to the next free slot (<= BETA_LIMIT), once per player.

        Runs inside the caller's BEGIN IMMEDIATE transaction: the write lock plus the
        UNIQUE slot_number keeps slots 1..50 strictly monotonic, idempotent per player
        and never exceeded under concurrent requests. Returns the slot number, or None
        when the player already holds any tier, already claimed, or the 50 seats are
        taken (from then on only the Creator may grant beta).
        """
        if db.execute("SELECT 1 FROM entitlements WHERE player_key=? AND expires_at>?",
                      (player_key, now)).fetchone():
            return None  # already has a tier: creator/moderator/vip/private/beta
        if db.execute("SELECT 1 FROM beta_claims WHERE player_key=?", (player_key,)).fetchone():
            return None  # idempotent: a claimed seat is never reused
        slot = db.execute("SELECT COALESCE(MAX(slot_number), 0) + 1 FROM beta_claims").fetchone()[0]
        if slot > BETA_LIMIT:
            return None  # 50/50: only the Creator may grant beta from now on
        db.execute("INSERT INTO beta_claims(player_key, slot_number, claimed_at) VALUES (?,?,?)",
                   (player_key, slot, now))
        # beta unlocks the 10 ₽ 3–5 player rooms on 27022 and nothing else.
        db.execute("INSERT INTO entitlements(player_key, tier, port, granted_at, expires_at, granted_by) "
                   "VALUES (?, 'beta', ?, ?, ?, 'auto_beta') ON CONFLICT(player_key) DO UPDATE SET "
                   "tier='beta', port=excluded.port, expires_at=excluded.expires_at, granted_by='auto_beta'",
                   (player_key, PRIVATE_PORT, now, now + CREATOR_DAYS * BAN_DEFAULT_SECONDS))
        return slot

    def grant(self, db, data, now):
        tier = data.get("tier")
        days = data.get("days")
        if tier not in TIERS:
            raise APIError(400, "Invalid grant")
        if days is None:
            days = CREATOR_DAYS if tier in ("creator", "beta") else 30
        max_days = CREATOR_DAYS if tier in ("creator", "beta") else 365
        if not isinstance(days, int) or not 1 <= days <= max_days:
            raise APIError(400, "Invalid grant")
        row = self.find_player(db, data.get("player"))
        if row is None:
            raise APIError(404, "Player not found")
        expires = now + days * BAN_DEFAULT_SECONDS
        db.execute("INSERT INTO entitlements(player_key, tier, port, granted_at, expires_at) VALUES (?,?,?,?,?) "
                   "ON CONFLICT(player_key) DO UPDATE SET tier=excluded.tier, port=excluded.port, "
                   "expires_at=MAX(entitlements.expires_at, excluded.expires_at)",
                   (row["friend_code"], tier, PRIVATE_PORT if tier in ("private", "beta") else None,
                    now, expires))
        return {"player": row["friend_code"], "nickname": row["nickname"], "tier": tier, "expires_at": expires}

    def revoke(self, db, data):
        row = self.find_player(db, data.get("player"))
        if row is None:
            raise APIError(404, "Player not found")
        if not db.execute("DELETE FROM entitlements WHERE player_key=?", (row["friend_code"],)).rowcount:
            raise APIError(404, "No entitlement")
        return {"player": row["friend_code"], "revoked": True}

    def check_ip(self, data):
        ip = data.get("ip")
        if not isinstance(ip, str):
            raise APIError(400, "Invalid IP address")
        try:
            socket.inet_aton(ip)
        except OSError:
            raise APIError(400, "Invalid IP address")
        return ip

    def ban_add(self, db, data, now):
        ip = self.check_ip(data)
        hours = data.get("hours", BAN_DEFAULT_SECONDS // 3600)
        reason = data.get("reason", "")
        if not isinstance(hours, int) or not 1 <= hours <= 8760 or not isinstance(reason, str):
            raise APIError(400, "Invalid ban")
        expires = now + hours * 3600
        db.execute("INSERT INTO bans(ip_hash, reason, created_at, expires_at) VALUES (?,?,?,?) "
                   "ON CONFLICT(ip_hash) DO UPDATE SET "
                   "expires_at=MAX(bans.expires_at, excluded.expires_at), reason=excluded.reason",
                   (self.ip_hash(ip), reason[:200], now, expires))
        return {"ip": ip, "expires_at": expires}

    def ban_remove(self, db, data):
        ip = self.check_ip(data)
        if not db.execute("DELETE FROM bans WHERE ip_hash=?", (self.ip_hash(ip),)).rowcount:
            raise APIError(404, "No ban for this IP")
        return {"ip": ip, "removed": True}

    def api_entitlement(self, query):
        player = (query.get("player") or [""])[0]
        with closing(self.connect()) as db, db:
            # BEGIN IMMEDIATE serializes concurrent beta slot claims (write lock + UNIQUE slot).
            db.execute("BEGIN IMMEDIATE")
            row = self.find_player(db, player)
            if row is None:
                return {"found": False}
            now = int(self.clock())
            self.claim_beta(db, row["friend_code"], now)
            ent = db.execute("SELECT tier, expires_at FROM entitlements WHERE player_key=? AND expires_at>?",
                             (row["friend_code"], now)).fetchone()
            days = -(-(ent["expires_at"] - now) // BAN_DEFAULT_SECONDS) if ent else 0
            tier = ent["tier"] if ent else None
            slot = db.execute("SELECT slot_number FROM beta_claims WHERE player_key=?",
                              (row["friend_code"],)).fetchone()
            return {"found": True, "nickname": row["nickname"], "friend_code": row["friend_code"],
                    "tier": tier, "expires_at": ent["expires_at"] if ent else None,
                    "days_left": days, "beta_claimed": bool(slot), "beta_limit": BETA_LIMIT,
                    "beta_slot": slot["slot_number"] if slot else None,
                    "badge": "[СОЗДАТЕЛЬ]" if tier == "creator" else BETA_BADGE if tier == "beta" else None}


def donation_tier(amount):
    """Map a RUB donation to a tier: >=99 moderator, >=49 vip, >=10 private rooms."""
    for threshold, tier in DONATION_TIERS:
        if amount >= threshold:
            return tier
    return None


def parse_donation_player(donation):
    """LN-code or nickname from the donation message/username; None when absent."""
    for field in ("message", "username"):
        value = donation.get(field)
        if not isinstance(value, str):
            continue
        code = LN_CODE_RE.search(value)
        if code:
            return code.group(0).upper()
        value = value.strip()
        if value and NICKNAME_RE.fullmatch(value):
            return value
    return None


def fetch_donations(token, url=DONATIONALERTS_URL, timeout=10):
    """One DonationAlerts donations page (Bearer auth); tolerates {data:[...]} envelopes."""
    request = urllib.request.Request(url, headers={"Authorization": "Bearer " + token,
                                                   "Accept": "application/json"})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        payload = json.load(response)
    if isinstance(payload, dict):
        payload = payload.get("data", [])
    return [item for item in payload if isinstance(item, dict)] if isinstance(payload, list) else []


def donation_notify(message):
    """Best-effort creator alert through the shared Telegram notifier."""
    try:
        import tg_notify
        settings = dict(line.split("=", 1) for line in
                        Path(os.environ.get("LEONIDA_NOTIFY_ENV",
                                            "/etc/leonidanet-notify.env")).read_text().splitlines()
                        if "=" in line and not line.startswith("#"))
        token = settings.get("TG_BOT_TOKEN", "").strip()
        chat = settings.get("TG_CHAT_ID", "").strip()
        if token and chat:
            tg_notify.send_message(token, chat, message)
    except Exception:
        pass


def process_donation(social, donation, notify=None):
    """Grant the mapped tier for one DonationAlerts donation exactly once.

    Deduplicates on donation_id in processed_donations; the 30-day grant
    extends an active entitlement (Social.grant keeps MAX(expires_at)).
    Returns a summary dict, or None for duplicate/invalid donations.
    """
    donation_id = str(donation.get("id", "")).strip()
    if not donation_id:
        return None
    try:
        amount = float(donation.get("amount", 0))
    except (TypeError, ValueError):
        amount = 0.0
    tier = donation_tier(amount)
    player = parse_donation_player(donation)
    now = int(social.clock())
    with closing(sqlite3.connect(social.database, timeout=5)) as db, db:
        db.row_factory = sqlite3.Row
        if db.execute("SELECT 1 FROM processed_donations WHERE donation_id=?", (donation_id,)).fetchone():
            return None
        player_id, granted = "", None
        if tier and player:
            row = social.find_player(db, player)
            if row is not None:
                player_id = row["friend_code"]
                granted = social.grant(db, {"player": player, "tier": tier, "days": DONATION_TTL_DAYS}, now)
        db.execute("INSERT INTO processed_donations(donation_id, player_id, tier, amount, processed_at) "
                   "VALUES (?,?,?,?,?) ON CONFLICT(donation_id) DO NOTHING",
                   (donation_id, player_id, tier, amount, now))
    if granted and notify:
        notify(f"DonationAlerts: {amount:g} ₽ → тариф {tier} для {granted['nickname']} "
               f"({granted['player']}) до {time.strftime('%d.%m.%Y', time.localtime(granted['expires_at']))}")
    return {"donation_id": donation_id, "player_id": player_id, "tier": tier, "amount": amount}


def donationalerts_token():
    """DONATIONALERTS_TOKEN from the environment, the notify env file or systemd credentials."""
    token = os.environ.get("DONATIONALERTS_TOKEN", "").strip()
    if token:
        return token
    candidates = [Path(os.environ.get("LEONIDA_NOTIFY_ENV", "/etc/leonidanet-notify.env"))]
    credentials = os.environ.get("CREDENTIALS_DIRECTORY")
    if credentials:
        candidates.append(Path(credentials) / "leonidanet-notify.env")
    for path in candidates:
        try:
            for line in path.read_text().splitlines():
                if line.startswith("DONATIONALERTS_TOKEN="):
                    return line.split("=", 1)[1].strip()
        except OSError:
            continue
    return ""


def donation_worker(social, token, *, interval=DONATION_POLL_SECONDS, stop_event=None,
                    fetch=None, notify=None):
    """Poll DonationAlerts every interval seconds until the stop event is set."""
    fetch = fetch or (lambda: fetch_donations(token))
    notify = donation_notify if notify is None else notify
    while stop_event is None or not stop_event.is_set():
        try:
            for donation in fetch():
                try:
                    process_donation(social, donation, notify=notify)
                except (APIError, sqlite3.Error, ValueError):
                    continue
        except Exception:
            pass  # network hiccups must never kill the polling thread
        if stop_event is None:
            time.sleep(interval)
        else:
            stop_event.wait(interval)


class Handler(BaseHTTPRequestHandler):
    def setup(self):
        super().setup()
        self.connection.settimeout(8)

    def cors_enabled(self):
        """GitHub Pages (https://danik546783.github.io) calls the API cross-origin."""
        path = urlparse(self.path).path
        return path.startswith("/api/") or path.startswith("/creator/")

    def do_OPTIONS(self):
        if not self.cors_enabled():
            self.send_response(404)
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        self.send_response(204)
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type, X-Creator-Key")
        self.send_header("Access-Control-Max-Age", "86400")
        self.send_header("Content-Length", "0")
        self.end_headers()

    def do_GET(self):
        parsed = urlparse(self.path)
        cors = self.cors_enabled()
        try:
            if parsed.path == "/api/status":
                status, result = 200, self.server.social.api_status()
            elif parsed.path == "/api/entitlement":
                status, result = 200, self.server.social.api_entitlement(parse_qs(parsed.query))
            elif parsed.path in ("/", "/index.html"):
                status, result = self.static("index.html")
            elif parsed.path in ("/admin", "/admin.html"):
                status, result = self.static("admin.html")
            else:
                status, result = 404, {"error": "Unknown endpoint"}
        except APIError as exc:
            status, result = exc.status, {"error": str(exc), **exc.details}
        self.respond(status, result, cors)

    @staticmethod
    def static(name):
        try:
            return 200, (Path(__file__).resolve().parent / name).read_bytes()
        except OSError:
            return 404, {"error": "Not found"}

    def respond(self, status, result, cors=False):
        body = result if isinstance(result, bytes) else json.dumps(result).encode()
        self.send_response(status)
        self.send_header("Content-Type", "text/html; charset=utf-8" if isinstance(result, bytes)
                         else "application/json")
        self.send_header("Cache-Control", "no-store")
        if cors:
            self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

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
            result = self.server.social.request(self.path, data, token, self.headers.get("X-Creator-Key", ""),
                                                ip=self.client_address[0])
            status = 200
        except APIError as exc:
            status, result = exc.status, {"error": str(exc), **exc.details}
        except (ValueError, RecursionError):
            status, result = 400, {"error": "Invalid JSON"}
        except sqlite3.Error:
            status, result = 503, {"error": "Database unavailable"}
        self.respond(status, result, cors=self.cors_enabled())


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
        token = donationalerts_token()
        if token:
            threading.Thread(target=donation_worker, args=(service, token),
                             name="donationalerts", daemon=True).start()
        httpd.serve_forever()
