import hashlib
import json
import secrets
import sqlite3
import urllib.error
import urllib.request
from contextlib import closing
import tempfile
import threading
import unittest
from contextlib import ExitStack
from pathlib import Path
from unittest.mock import Mock, patch

import game
import launcher
import social_client as client
from deploy_vps.social_server import (BETA_BADGE, BETA_LIMIT, DONATION_TIERS, TIERS, ROOM_TIERS,
                                      allowed_tiers, APIError, CREATOR_LIMIT, Handler, Social, TTL,
                                      ThreadingHTTPServer, digest, donation_tier,
                                      donation_worker, parse_donation_player, process_donation)


class SocialTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        self.now = 100
        self.key = secrets.token_hex(32)
        self.api = Social(self.root / "db", digest(self.key), lambda: self.now)

    def enroll(self, name):
        return self.api.request("/register", {"nickname": name, "enrollment": secrets.token_hex(32)})

    def test_registration_retry_and_identity(self):
        seed = dict(nickname="QA", enrollment=secrets.token_hex(32))
        a = self.api.request("/register", seed)
        self.assertEqual(self.api.request("/register", seed), a)
        b = self.enroll("QA2")
        self.assertNotEqual(a["friend_code"], b["friend_code"])
        self.assertNotEqual(a["account_token"], b["account_token"])
        with self.assertRaises(APIError):
            self.enroll("Admin")

    def test_presence_totals_and_timeout(self):
        a = self.enroll("QA")
        beat = dict(nickname="QA", status="in_game", server=2, room="012345", runner="Larp")
        for t in (100, 130, 130, 160):
            self.now = t
            self.api.request("/heartbeat", beat, a["account_token"])
        result = self.api.request("/stats", {}, key=self.key)
        self.assertEqual(result["summary"]["played_seconds"], 60)
        self.assertEqual(result["summary"]["in_game"], 1)
        self.assertEqual(result["summary"]["runners"]["Larp"], 1)
        self.now += TTL + 2
        p = self.api.request("/stats", {}, key=self.key)["players"][0]
        self.assertEqual((p["status"], p["room"], p["server"]), ("offline", "", None))
        self.api.request("/heartbeat", dict(beat, status="in_launcher"), a["account_token"])
        result = self.api.request("/stats", {"search": "nobody"}, key=self.key)
        self.assertEqual(result["summary"]["in_launcher"], 1)
        self.assertEqual(result["summary"]["played_seconds"], 60)
        self.assertEqual(result["players"], [])

    def test_conflicts_cooldown_and_legacy_heartbeat(self):
        seed = dict(nickname="Alpha", enrollment=secrets.token_hex(32))
        account = self.api.request("/register", seed)
        token = account["account_token"]
        self.enroll("Bravo")
        with self.assertRaises(APIError) as conflict:
            self.enroll("aLPHa")
        self.assertEqual(conflict.exception.status, 409)
        with self.assertRaises(APIError) as conflict:
            self.api.request("/nickname", {"nickname": "bravo"}, token)
        self.assertEqual(conflict.exception.status, 409)
        self.now += 86399
        self.api.request("/nickname", {"nickname": "Alpha"}, token)
        for route, data in (("/nickname", {"nickname": "alpha"}), ("/register", dict(seed, nickname="Next")),
                            ("/heartbeat", dict(nickname="Next", status="in_launcher"))):
            with self.assertRaises(APIError) as cooldown:
                self.api.request(route, data, token)
            self.assertEqual(cooldown.exception.status, 429)
            self.assertEqual(cooldown.exception.details["remaining_seconds"], 1)
        self.now += 1
        self.api.request("/nickname", {"nickname": "Next"}, token)
        self.api.request("/heartbeat", {"status": "in_launcher"}, token)
        self.enroll("ALPHA")
        with self.assertRaises(APIError) as cooldown:
            self.api.request("/nickname", {"nickname": "Third"}, token)
        self.assertEqual(cooldown.exception.details["remaining_seconds"], 86400)

    def test_migration_preserves_accounts_and_releases_duplicate(self):
        first, second = self.enroll("Alpha"), self.enroll("Other")
        with closing(sqlite3.connect(self.api.database)) as db, db:
            db.execute("DROP INDEX players_nickname_unique")
            db.execute("ALTER TABLE players DROP COLUMN last_nickname_change_at")
            db.execute("UPDATE players SET nickname='ALPHA' WHERE friend_code=?", (second["friend_code"],))
        for _ in range(2):
            Social(self.api.database, digest(self.key))
        self.api.request("/nickname", {"nickname": "Alpha"}, first["account_token"])
        self.api.request("/nickname", {"nickname": "Unique"}, second["account_token"])

    def test_reserved_invite_code(self):
        a, b = self.enroll("One"), self.enroll("Two")
        for account in (a, b):
            self.assertRegex(account["friend_code"], r"^LN-[A-Z2-9]{6}$")
        with closing(sqlite3.connect(self.api.database)) as db, db:
            db.execute("UPDATE players SET friend_code='AD-0000' WHERE friend_code=?", (b["friend_code"],))
        for code in ("LN-0000", "AD-000", "AD-1234567", "AD-12_4"):
            with self.assertRaisesRegex(APIError, "Invalid invite code"):
                self.api.request("/friends/request", {"friend_code": code}, a["account_token"])
        self.api.request("/friends/request", {"friend_code": "AD-0000"}, a["account_token"])
        self.api.request("/friends/accept", {"friend_code": a["friend_code"]}, b["account_token"])
        self.assertEqual(self.api.request("/friends", {}, a["account_token"])["friends"][0]["friend_code"], "AD-0000")

    def test_friends_two_sided_and_private(self):
        a, b = self.enroll("One"), self.enroll("Two")
        ta, tb = a["account_token"], b["account_token"]
        target = {"friend_code": b["friend_code"]}
        self.api.request("/friends/request", target, ta)
        self.assertFalse(self.api.request("/friends", {}, ta)["friends"])
        with self.assertRaises(APIError):
            self.api.request("/friends/accept", target, ta)
        incoming = self.api.request("/friends", {}, tb)["incoming"]
        self.assertEqual(incoming, [{"friend_code": a["friend_code"], "nickname": "One"}])
        self.api.request("/friends/accept", incoming[0], tb)
        self.api.request("/heartbeat", dict(nickname="Two", status="in_game", server=2, room="ABC123"), tb)
        p = self.api.request("/friends", {}, ta)["friends"][0]
        self.assertEqual((p["server"], p["room"]), (2, "ABC123"))
        self.assertNotIn("account_token", p)
        self.assertEqual(len(self.api.request("/friends", {}, tb)["friends"]), 1)

    def test_authorization_and_local_key(self):
        account = self.enroll("Normal")
        for bad in ("", "wrong", digest(self.key), account["account_token"]):
            with self.assertRaises(APIError) as err:
                self.api.request("/stats", {}, account["account_token"], bad)
            self.assertEqual(err.exception.status, 403)
        with self.assertRaises(APIError):
            self.api.request("/friends", {}, key=self.key)
        self.assertTrue(self.api.request("/creator/verify", {}, key=self.key)["authorized"])

    def test_http_client_round_trip_and_persistence(self):
        with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            server.social = self.api
            thread = threading.Thread(target=server.serve_forever)
            thread.start()
            try:
                url = f"http://127.0.0.1:{server.server_port}"
                path = self.root / "account.key"
                account = client.register("QA", url, path)
                self.assertEqual(account, client.register("QA", url, path))
                client.confirm_nickname("QA", url, path)
                with self.assertRaisesRegex(client.SocialError, "Этот ник уже занят другим игроком"):
                    client.confirm_nickname("qa", url, self.root / "other.key")
                with self.assertRaisesRegex(client.SocialError, "осталось: 24:00"):
                    client.confirm_nickname("Changed", url, path)
                client.heartbeat(account, "in_launcher", url=url)
                self.assertEqual(client.stats(self.key, url=url)["summary"]["in_launcher"], 1)
                with self.assertRaises(client.SocialError):
                    client.stats(account["account_token"], url=url)
            finally:
                server.shutdown()
                thread.join()

    def test_heartbeat_continues_after_game_closes_launcher(self):
        presence = client.Presence()
        proc = Mock()
        proc.poll.return_value = None
        presence.launched(proc, 2, "012345", "Vodka", self.root)
        self.assertTrue(presence.share_room("ABC123"))
        presence.close()
        sent = []

        def heartbeat(account, state, server, room, runner, **kwargs):
            sent.append((state, server, room, runner))
            proc.poll.return_value = 0
            presence.wake.set()

        with patch.object(client, "register", return_value={"nickname": "QA"}), patch.object(
                client, "heartbeat", heartbeat), patch.object(client.psutil, "process_iter", return_value=[]):
            presence.run()
        self.assertEqual(sent, [("in_game", 2, "ABC123", "Vodka"), ("offline", None, "", "")])

    def test_join_uses_friends_room_with_multiple_rooms_on_relay(self):
        with patch.object(game, "PREFERENCES", self.root / "prefs.json"):
            app = launcher.Launcher(dict(game.preferences(), nickname="QA"), start_services=False)
            try:
                relay = app.relays[1]
                selected = game.Game(self.root, self.root / "vodka.exe")
                player = dict(status="in_game", server=2, room="222222")
                with patch.object(client, "confirm_nickname"), patch.object(app, "selected", return_value=selected), patch.object(
                        game, "needs_data", return_value=False), patch.object(app, "operation") as launch, patch.object(
                        app, "active_code", return_value="111111"):
                    app.social.join(player)
                launch.assert_called_once()
                self.assertEqual(app.clipboard_get(), "222222")
                self.assertEqual(app.preferred_relay(), relay)
            finally:
                app.close()

    def test_statistics_tab_requires_verified_key(self):
        with patch.object(game, "PREFERENCES", self.root / "prefs.json"):
            app = launcher.Launcher(dict(game.preferences(), nickname="QA"), start_services=False)
            try:
                keyfile = self.root / "creator.key"
                def worker(work, done, failed):
                    try:
                        result = work()
                    except APIError as exc:
                        failed(str(exc))
                    else:
                        done(result)
                def call(url, path, body, creator_key):
                    return self.api.request(path, body, key=creator_key)
                with patch.object(app, "worker", worker), patch.object(client, "_call", call):
                    for key in (None, "", secrets.token_hex(32), self.key, None):
                        if key is None:
                            keyfile.unlink(missing_ok=True)
                        else:
                            keyfile.write_text(key)
                        app.social.verify_creator()
                        self.assertEqual("stats" in app.navigation, key == self.key)
                        self.assertIn("friends", app.pages)
                        if key == self.key:
                            app.navigate("stats")
                self.assertEqual(app.active_page, "friends")
            finally:
                app.close()

class PortalApiTests(unittest.TestCase):
    """Stage 2: public portal API, creator dashboard endpoints, entitlements and bans."""

    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        self.now = 1_000_000
        self.key = secrets.token_hex(32)
        self.relay_dir = self.root / "relays"
        self.relay_dir.mkdir()
        self.telemetry_db = self.root / "telemetry.sqlite3"
        self.api = Social(self.root / "db", digest(self.key), lambda: self.now, salt=b"unit-salt",
                          telemetry_db=self.telemetry_db, relay_dir=self.relay_dir)

    def enroll(self, name):
        return self.api.request("/register", {"nickname": name, "enrollment": secrets.token_hex(32)})

    def metrics(self, port, peers):
        (self.relay_dir / f"relay-{port}.metrics").write_text(json.dumps(peers))

    def seed_telemetry(self, sessions=(), rooms=(), peaks=()):
        with closing(sqlite3.connect(self.telemetry_db)) as db, db:
            db.executescript("""
                CREATE TABLE sessions(id INTEGER PRIMARY KEY, peer_id INTEGER NOT NULL, ip_hash TEXT NOT NULL,
                    port INTEGER NOT NULL, room TEXT NOT NULL, started_at REAL NOT NULL, ended_at REAL);
                CREATE TABLE rooms(port INTEGER NOT NULL, code TEXT NOT NULL, name TEXT DEFAULT '',
                    host_name TEXT DEFAULT '', flags INTEGER DEFAULT 0, max_players INTEGER DEFAULT 0,
                    peak_players INTEGER DEFAULT 0, first_seen REAL, last_seen REAL, PRIMARY KEY(port, code));
                CREATE TABLE daily_stats(day INTEGER NOT NULL, port INTEGER NOT NULL, peak_online INTEGER DEFAULT 0,
                    unique_peers INTEGER DEFAULT 0, PRIMARY KEY(day, port));
            """)
            db.executemany("INSERT INTO sessions(peer_id,ip_hash,port,room,started_at,ended_at) VALUES (?,?,?,?,?,?)",
                           sessions)
            db.executemany("INSERT INTO rooms(port,code,name,max_players,first_seen,last_seen) VALUES (?,?,?,?,?,?)",
                           rooms)
            db.executemany("INSERT INTO daily_stats(day,port,peak_online,unique_peers) VALUES (?,?,?,?)", peaks)

    def test_api_status_modes_rooms_and_expiry(self):
        self.metrics(27019, {1: ["ABC123", self.now - 1], 2: ["ABC123", self.now - 2],
                             3: ["OLD999", self.now - 30]})
        self.seed_telemetry(rooms=[(27019, "ABC123", "Arena 24/7", 8, self.now - 10, self.now - 1)])
        result = self.api.api_status()
        self.assertEqual(result["host"], "169.40.37.158")
        self.assertEqual([s["mode"] for s in result["servers"]],
                         ["PvP", "Сюжетка", "Песочница", "Приватные комнаты (2–5 игроков)"])
        pvp = result["servers"][0]
        self.assertEqual((pvp["players"], pvp["max_players"]), (2, 15))
        self.assertEqual(pvp["rooms"], [{"code": "ABC123", "name": "Arena 24/7", "players": 2, "max_players": 8}])
        self.assertEqual(result["servers"][1]["rooms"], [])

    def test_api_entitlement_lookup_and_expiry(self):
        account = self.enroll("Alpha")
        grant = self.api.request("/creator/vip/grant", {"player": "Alpha", "tier": "vip", "days": 30},
                                 key=self.key, ip="127.0.0.1")
        self.assertEqual((grant["tier"], grant["expires_at"]), ("vip", self.now + 30 * 86400))
        by_nick = self.api.api_entitlement({"player": ["Alpha"]})
        self.assertEqual((by_nick["found"], by_nick["tier"], by_nick["days_left"]), (True, "vip", 30))
        self.assertEqual(self.api.api_entitlement({"player": [account["friend_code"]]}), by_nick)
        self.assertEqual(self.api.api_entitlement({"player": ["ghost"]}), {"found": False})
        self.now += 31 * 86400
        # Phase 6: an expired tier frees the player — the first-50 beta auto-grant kicks in.
        expired = self.api.api_entitlement({"player": ["Alpha"]})
        self.assertEqual((expired["found"], expired["tier"], expired["days_left"]), (True, "beta", 36500))
        self.assertTrue(expired["beta_claimed"])
        self.api.request("/creator/vip/revoke", {"player": "Alpha"}, key=self.key, ip="127.0.0.1")
        # The claimed beta seat is never reused: after revoke the player stays without a tier.
        self.assertEqual(self.api.api_entitlement({"player": ["Alpha"]})["tier"], None)

    def test_private_room_free_two_players_and_ip_spam_limit(self):
        first = self.api.request("/api/private-room/create", {"max_players": 2}, ip="10.0.0.1")
        self.assertEqual(first["addr"], "169.40.37.158:27022")
        self.assertEqual((first["max_players"], first["paid"], first["expires_at"]), (2, False, self.now + 86400))
        self.assertRegex(first["code"], r"^[A-Z2-9]{6}$")
        second = self.api.request("/api/private-room/create", {}, ip="10.0.0.2")
        self.assertNotEqual(first["code"], second["code"])
        with self.assertRaises(APIError) as limit:
            self.api.request("/api/private-room/create", {"max_players": 2}, ip="10.0.0.1")
        self.assertEqual(limit.exception.status, 429)
        with self.assertRaises(APIError) as bad:
            self.api.request("/api/private-room/create", {"max_players": 6}, ip="10.0.0.3")
        self.assertEqual(bad.exception.status, 400)

    def test_private_room_paid_tiers_need_entitlement(self):
        account = self.enroll("Alpha")
        with self.assertRaises(APIError) as missing:
            self.api.request("/api/private-room/create", {"max_players": 4}, ip="10.0.0.4")
        self.assertEqual(missing.exception.status, 403)
        # Phase 6: a registered player without any tier auto-claims a free beta seat (first 50).
        auto = self.api.request("/api/private-room/create", {"max_players": 3, "player": "Alpha"}, ip="10.0.0.5")
        self.assertEqual((auto["max_players"], auto["paid"]), (3, True))
        self.assertEqual(self.api.api_entitlement({"player": ["Alpha"]})["tier"], "beta")
        self.api.request("/creator/vip/grant", {"player": "Alpha", "tier": "vip", "days": 30},
                         key=self.key, ip="127.0.0.1")
        room = self.api.request("/api/private-room/create", {"max_players": 5, "player": "Alpha"}, ip="10.0.0.6")
        self.assertEqual((room["max_players"], room["paid"]), (5, True))
        with closing(sqlite3.connect(self.api.database)) as db:
            row = db.execute("SELECT owner_id, creator_ip_hash, max_players FROM private_rooms WHERE code=?",
                             (room["code"],)).fetchone()
        self.assertEqual(row[0], account["friend_code"])
        self.assertEqual(len(row[1]), 64)  # salted hash only, never the raw IP
        self.assertEqual(row[2], 5)

    def test_creator_rooms_summary_and_public_status_hides_codes(self):
        self.api.request("/api/private-room/create", {"max_players": 2}, ip="10.0.0.7")
        self.metrics(27022, {1: ["AAAAAA", self.now - 1], 2: ["BBBBBB", self.now - 2]})
        summary = self.api.request("/creator/rooms", {}, key=self.key, ip="127.0.0.1")
        self.assertEqual(len(summary["active"]), 1)
        self.assertEqual((summary["active"][0]["max_players"], summary["active"][0]["current"]), (2, 0))
        status = self.api.api_status()
        private = status["servers"][-1]
        self.assertEqual(private["port"], 27022)
        self.assertEqual(private["rooms"], [])
        self.assertTrue(private["rooms_hidden"])
        self.assertEqual((private["players"], private["active_rooms"]), (2, 2))

    def test_private_tier_binds_port_27022_and_validation(self):
        self.enroll("Alpha")
        grant = self.api.request("/creator/vip/grant", {"player": "Alpha", "tier": "private"},
                                 key=self.key, ip="127.0.0.1")
        with closing(sqlite3.connect(self.api.database)) as db:
            row = db.execute("SELECT tier, port FROM entitlements WHERE player_key=?",
                             (grant["player"],)).fetchone()
        self.assertEqual(row, ("private", 27022))
        for bad in ({"player": "Alpha", "tier": "admin"}, {"player": "Alpha", "tier": "vip", "days": 0},
                    {"player": "ghost", "tier": "vip"}, {"player": 5, "tier": "vip"}):
            with self.assertRaises(APIError):
                self.api.request("/creator/vip/grant", bad, key=self.key, ip="127.0.0.1")
        with self.assertRaises(APIError) as missing:
            self.api.request("/creator/vip/revoke", {"player": "ghost"}, key=self.key, ip="127.0.0.1")
        self.assertEqual(missing.exception.status, 404)

    def test_creator_overview_and_registry(self):
        self.enroll("Alpha")
        self.enroll("Bravo")
        self.seed_telemetry(
            sessions=[(1, "hash-a", 27019, "ABC123", self.now - 3600, self.now),
                      (2, "hash-b", 27020, "DEF456", self.now - 7200, None),
                      (3, "hash-a", 27021, "GHI789", self.now - 90000, self.now - 80000)],
            peaks=[(self.now // 86400, 27019, 7, 2)])
        overview = self.api.request("/creator/overview", {}, key=self.key, ip="127.0.0.1")
        self.assertEqual((overview["unique_24h"], overview["unique_total"], overview["peak_online"]), (2, 2, 7))
        self.assertAlmostEqual(overview["playtime_hours"], (3600 + 7200 + 10000) / 3600, places=2)
        registry = self.api.request("/creator/players", {"search": "alp"}, key=self.key, ip="127.0.0.1")
        self.assertEqual([p["nickname"] for p in registry["players"]], ["Alpha"])
        self.assertEqual(registry["relay_peers"], [])
        full = self.api.request("/creator/players", {}, key=self.key, ip="127.0.0.1")
        self.assertEqual(full["total"], 2)
        self.assertEqual([p["label"] for p in full["relay_peers"]], ["peer#hash-a", "peer#hash-b"])
        self.assertEqual(full["relay_peers"][0]["sessions"], 2)
        self.assertEqual(full["relay_peers"][0]["hours_played"], round(13600 / 3600, 2))
    def test_ban_add_remove_stores_salted_hash_only(self):
        result = self.api.request("/creator/ban/add", {"ip": "8.8.8.8", "reason": "grief"},
                                  key=self.key, ip="127.0.0.1")
        self.assertEqual(result["expires_at"], self.now + 86400)
        with closing(sqlite3.connect(self.api.database)) as db:
            rows = db.execute("SELECT ip_hash, reason, expires_at FROM bans").fetchall()
        self.assertEqual(rows[0][0], hashlib.sha256(b"unit-salt" + b"8.8.8.8").hexdigest())
        self.assertNotIn("8.8.8.8", str(rows))
        for bad in ({"ip": "not-an-ip"}, {"ip": "8.8.8.8", "hours": 0}):
            with self.assertRaises(APIError):
                self.api.request("/creator/ban/add", bad, key=self.key, ip="127.0.0.1")
        self.assertTrue(self.api.request("/creator/ban/remove", {"ip": "8.8.8.8"},
                                         key=self.key, ip="127.0.0.1")["removed"])
        with self.assertRaises(APIError) as gone:
            self.api.request("/creator/ban/remove", {"ip": "8.8.8.8"}, key=self.key, ip="127.0.0.1")
        self.assertEqual(gone.exception.status, 404)

    def test_creator_routes_need_key_and_are_rate_limited(self):
        for route in ("/creator/overview", "/creator/players", "/creator/vip/grant",
                      "/creator/vip/revoke", "/creator/ban/add", "/creator/ban/remove"):
            with self.assertRaises(APIError) as err:
                self.api.request(route, {}, ip="127.0.0.1")
            self.assertEqual(err.exception.status, 403)
        for _ in range(CREATOR_LIMIT):
            self.api.request("/creator/overview", {}, key=self.key, ip="9.9.9.9")
        with self.assertRaises(APIError) as err:
            self.api.request("/creator/overview", {}, key=self.key, ip="9.9.9.9")
        self.assertEqual(err.exception.status, 429)
    def test_http_portal_round_trip_with_cors(self):
        self.metrics(27019, {1: ["ABC123", self.now - 1]})
        self.enroll("Alpha")
        self.api.request("/creator/vip/grant", {"player": "Alpha", "tier": "moderator"},
                         key=self.key, ip="127.0.0.1")
        with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            server.social = self.api
            thread = threading.Thread(target=server.serve_forever)
            thread.start()
            try:
                base = f"http://127.0.0.1:{server.server_port}"
                with urllib.request.urlopen(base + "/api/status") as response:
                    self.assertEqual(response.headers["Access-Control-Allow-Origin"], "*")
                    status = json.loads(response.read())
                self.assertEqual(status["servers"][0]["players"], 1)
                with urllib.request.urlopen(base + "/api/entitlement?player=Alpha") as response:
                    self.assertEqual(json.loads(response.read())["tier"], "moderator")
                request = urllib.request.Request(base + "/creator/overview", data=json.dumps({}).encode(),
                                                 headers={"X-Creator-Key": self.key})
                with urllib.request.urlopen(request) as response:
                    self.assertEqual(json.loads(response.read())["active_entitlements"], 1)
                try:
                    urllib.request.urlopen(urllib.request.Request(
                        base + "/creator/overview", data=json.dumps({}).encode(),
                        headers={"X-Creator-Key": "wrong"}))
                    self.fail("creator route must reject a wrong key")
                except urllib.error.HTTPError as err:
                    self.assertEqual(err.code, 403)
            finally:
                server.shutdown()
                thread.join()

    def test_cors_preflight_and_cross_origin_headers(self):
        """GitHub Pages calls the API cross-origin: OPTIONS preflight + real responses carry CORS."""
        with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            server.social = self.api
            thread = threading.Thread(target=server.serve_forever)
            thread.start()
            try:
                base = f"http://127.0.0.1:{server.server_port}"
                for path in ("/api/status", "/creator/overview"):
                    with urllib.request.urlopen(urllib.request.Request(base + path, method="OPTIONS")) as response:
                        self.assertEqual(response.status, 204)
                        self.assertEqual(response.headers["Access-Control-Allow-Origin"], "*")
                        self.assertEqual(response.headers["Access-Control-Allow-Headers"],
                                             "Content-Type, X-Creator-Key")
                request = urllib.request.Request(base + "/creator/overview", data=json.dumps({}).encode(),
                                                 headers={"X-Creator-Key": self.key})
                with urllib.request.urlopen(request) as response:
                    self.assertEqual(json.loads(response.read())["active_entitlements"], 0)
                    self.assertEqual(response.headers["Access-Control-Allow-Origin"], "*")
            finally:
                server.shutdown()
                thread.join()


class DonationAlertsTests(unittest.TestCase):
    """Phase 4: DonationAlerts auto-grant worker — tier mapping, parsing, dedup."""

    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        self.now = 1_000_000
        self.key = secrets.token_hex(32)
        self.api = Social(self.root / "db", digest(self.key), lambda: self.now, salt=b"unit-salt",
                          telemetry_db=self.root / "telemetry.sqlite3", relay_dir=self.root)

    def enroll(self, name):
        return self.api.request("/register", {"nickname": name, "enrollment": secrets.token_hex(32)})

    def test_tier_mapping_rub_thresholds(self):
        self.assertEqual((donation_tier(9), donation_tier(10)), (None, "private"))
        self.assertEqual((donation_tier(48), donation_tier(49)), ("private", "vip"))
        self.assertEqual((donation_tier(98), donation_tier(99)), ("vip", "moderator"))
        self.assertEqual(donation_tier(500), "moderator")

    def test_player_parsing_from_message_and_username(self):
        self.assertEqual(parse_donation_player({"message": "мой код ln-ab23cd спасибо"}), "LN-AB23CD")
        self.assertEqual(parse_donation_player({"message": "привет", "username": "Alpha"}), "Alpha")
        self.assertEqual(parse_donation_player({"username": "LN-K2M9ZP"}), "LN-K2M9ZP")
        self.assertIsNone(parse_donation_player({"message": "просто донат!"}))
        self.assertIsNone(parse_donation_player({}))

    def test_grant_extend_and_deduplication(self):
        code = self.enroll("Alpha")["friend_code"]
        sent = []
        first = {"id": 101, "amount": "49.00", "message": code}
        result = process_donation(self.api, first, notify=sent.append)
        self.assertEqual((result["tier"], result["player_id"]), ("vip", code))
        self.assertEqual(len(sent), 1)
        self.assertIsNone(process_donation(self.api, first, notify=sent.append))  # duplicate id
        self.assertEqual(len(sent), 1)
        self.assertEqual(self.api.api_entitlement({"player": [code]})["tier"], "vip")
        # A later donation extends the active entitlement (the grant keeps MAX(expires_at)).
        self.now += 10 * 86400
        second = {"id": 102, "amount": 99, "username": "Alpha"}
        result = process_donation(self.api, second, notify=sent.append)
        self.assertEqual((result["tier"], result["player_id"]), ("moderator", code))
        entitlement = self.api.api_entitlement({"player": [code]})
        self.assertEqual((entitlement["tier"], entitlement["expires_at"]), ("moderator", self.now + 30 * 86400))
        self.assertEqual(len(sent), 2)
        # Below 10 ₽ grants nothing but is still recorded exactly once.
        small = {"id": 103, "amount": 5, "message": "спасибо"}
        self.assertEqual(process_donation(self.api, small, notify=sent.append)["tier"], None)
        self.assertIsNone(process_donation(self.api, small, notify=sent.append))
        self.assertEqual(len(sent), 2)
        with closing(sqlite3.connect(self.api.database)) as db:
            rows = db.execute("SELECT donation_id, player_id, tier FROM processed_donations "
                              "ORDER BY donation_id").fetchall()
        self.assertEqual(rows, [("101", code, "vip"), ("102", code, "moderator"), ("103", "", None)])

    def test_unknown_player_and_worker_loop(self):
        self.enroll("Alpha")
        stop = threading.Event()
        polls = []

        def fetch():
            polls.append(len(polls) + 1)
            if len(polls) >= 2:
                stop.set()
            return [{"id": 7, "amount": 10, "message": "LN-NOBODY"}]

        donation_worker(self.api, "token", interval=0, stop_event=stop, fetch=fetch,
                        notify=lambda message: None)
        self.assertEqual(len(polls), 2)  # loop ran twice, then observed the stop event
        with closing(sqlite3.connect(self.api.database)) as db:
            self.assertEqual(db.execute("SELECT COUNT(*) FROM processed_donations").fetchone()[0], 1)
        self.assertFalse(self.api.api_entitlement({"player": ["LN-NOBODY"]})["found"])


class CreatorTierTests(unittest.TestCase):
    """Phase 5: the priceless "creator" tier — grant, unlimited rooms, badges, donations."""

    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        self.now = 1_000_000
        self.key = secrets.token_hex(32)
        self.relay_dir = self.root / "relays"
        self.relay_dir.mkdir()
        self.api = Social(self.root / "db", digest(self.key), lambda: self.now, salt=b"unit-salt",
                          telemetry_db=self.root / "telemetry.sqlite3", relay_dir=self.relay_dir)

    def enroll(self, name):
        return self.api.request("/register", {"nickname": name, "enrollment": secrets.token_hex(32)})

    def test_creator_grant_defaults_and_validation(self):
        self.enroll("Boss")
        grant = self.api.request("/creator/vip/grant", {"player": "Boss", "tier": "creator"},
                                 key=self.key, ip="127.0.0.1")
        self.assertEqual(grant["tier"], "creator")
        self.assertEqual(grant["expires_at"], self.now + 36500 * 86400)
        # An explicit day count is honoured too, but 366+ days only fits the creator tier.
        self.api.request("/creator/vip/revoke", {"player": "Boss"}, key=self.key, ip="127.0.0.1")
        self.api.request("/creator/vip/grant", {"player": "Boss", "tier": "creator", "days": 400},
                         key=self.key, ip="127.0.0.1")
        self.assertEqual(self.api.api_entitlement({"player": ["Boss"]})["expires_at"],
                         self.now + 400 * 86400)
        with self.assertRaises(APIError):
            self.api.request("/creator/vip/grant", {"player": "Boss", "tier": "vip", "days": 400},
                             key=self.key, ip="127.0.0.1")

    def test_creator_unlimited_rooms_bypass_ip_limit(self):
        self.enroll("Boss")
        self.api.request("/creator/vip/grant", {"player": "Boss", "tier": "creator"},
                         key=self.key, ip="127.0.0.1")
        codes = set()
        for _ in range(4):  # a plain IP is capped at one free room per IP; the creator is not
            room = self.api.request("/api/private-room/create", {"max_players": 2, "player": "Boss"},
                                    ip="10.9.9.9")
            self.assertEqual((room["max_players"], room["paid"]), (2, False))
            codes.add(room["code"])
        self.assertEqual(len(codes), 4)
        five = self.api.request("/api/private-room/create", {"max_players": 5, "player": "Boss"},
                                ip="10.9.9.9")
        self.assertEqual((five["max_players"], five["paid"]), (5, True))

    def test_creator_badge_in_entitlement_response(self):
        account = self.enroll("Boss")
        self.api.request("/creator/vip/grant", {"player": "Boss", "tier": "creator"},
                         key=self.key, ip="127.0.0.1")
        result = self.api.api_entitlement({"player": [account["friend_code"]]})
        self.assertEqual((result["tier"], result["badge"], result["days_left"]),
                         ("creator", "[СОЗДАТЕЛЬ]", 36500))
        vip = self.enroll("Ordinary")
        self.api.request("/creator/vip/grant", {"player": "Ordinary", "tier": "vip"},
                         key=self.key, ip="127.0.0.1")
        self.assertIsNone(self.api.api_entitlement({"player": ["Ordinary"]})["badge"])

    def test_donation_never_grants_creator(self):
        account = self.enroll("Boss")
        with patch("deploy_vps.social_server.DONATION_TIERS", ((99, "moderator"), (49, "vip"),
                                                               (10, "private"))):
            result = process_donation(self.api, {"id": 900, "amount": 9999, "message": account["friend_code"]},
                                      notify=lambda message: None)
        self.assertEqual(result["tier"], "moderator")
        self.assertEqual(self.api.api_entitlement({"player": [account["friend_code"]]})["tier"], "moderator")
        # donation_tier never maps any amount onto the priceless tier.
        for amount in (0, 10, 49, 99, 1_000_000):
            self.assertNotEqual(donation_tier(amount), "creator")


class BetaTierTests(unittest.TestCase):
    """Phase 6: the free cosmetic "beta" tier — first 50 players, then creator-only."""

    LEGACY_DDL = ("CREATE TABLE entitlements (player_key TEXT PRIMARY KEY, tier TEXT NOT NULL "
                  "CHECK(tier IN ('vip','moderator','private')), port INTEGER, granted_at INTEGER NOT NULL, "
                  "expires_at INTEGER NOT NULL, granted_by TEXT DEFAULT 'creator')")

    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        self.now = 1_000_000
        self.key = secrets.token_hex(32)
        self.relay_dir = self.root / "relays"
        self.relay_dir.mkdir()
        self.api = Social(self.root / "db", digest(self.key), lambda: self.now, salt=b"unit-salt",
                          telemetry_db=self.root / "telemetry.sqlite3", relay_dir=self.relay_dir)

    def enroll(self, name):
        return self.api.request("/register", {"nickname": name, "enrollment": secrets.token_hex(32)})

    def test_tier_lists_and_donation_guard(self):
        self.assertEqual(BETA_LIMIT, 50)
        self.assertIn("beta", TIERS)
        self.assertIn("beta", ROOM_TIERS)  # beta unlocks the 10 ₽ 3–5 player rooms on 27022
        self.assertEqual(allowed_tiers("CREATE TABLE x (tier TEXT)"), [])
        # DonationAlerts can never map any amount onto beta or the priceless creator tier.
        donated = {tier for _, tier in DONATION_TIERS}
        self.assertFalse(donated & {"beta", "creator"})
        for amount in (0, 10, 49, 99, 1_000_000):
            self.assertNotIn(donation_tier(amount), ("beta", "creator"))

    def test_auto_claim_first_fifty_and_idempotent(self):
        for index in range(50):
            account = self.enroll("Beta%02d" % index)
            result = self.api.api_entitlement({"player": [account["friend_code"]]})
            self.assertEqual(result["tier"], "beta", index)
            self.assertEqual(result["beta_slot"], index + 1)
            self.assertTrue(result["beta_claimed"])
            self.assertEqual(result["beta_limit"], 50)
            self.assertEqual(result["badge"], BETA_BADGE)
            self.assertEqual(result["days_left"], 36500)
        # A second lookup keeps the very same slot: claims are idempotent per player.
        first = self.api.api_entitlement({"player": ["Beta00"]})
        self.assertEqual((first["tier"], first["beta_slot"]), ("beta", 1))
        with closing(sqlite3.connect(self.api.database)) as db:
            rows = db.execute("SELECT tier, port, granted_by FROM entitlements").fetchall()
            self.assertEqual(db.execute("SELECT COUNT(*) FROM beta_claims").fetchone()[0], 50)
        self.assertEqual({row[0] for row in rows}, {"beta"})
        self.assertEqual({row[2] for row in rows}, {"auto_beta"})
        self.assertTrue(all(row[1] == 27022 for row in rows))  # beta = the 10 ₽ room port
        status = self.api.api_status()
        self.assertEqual((status["beta_claimed"], status["beta_limit"]), (50, 50))

    def test_player_51_rejected_but_creator_can_grant(self):
        for index in range(50):
            code = self.enroll("Fill%02d" % index)["friend_code"]
            self.api.api_entitlement({"player": [code]})
        late = self.enroll("Late")
        result = self.api.api_entitlement({"player": [late["friend_code"]]})
        self.assertIsNone(result["tier"])  # 50/50: the auto-grant is closed
        self.assertFalse(result["beta_claimed"])
        self.assertIsNone(result["beta_slot"])
        self.assertIsNone(result["badge"])
        grant = self.api.request("/creator/vip/grant", {"player": "Late", "tier": "beta"},
                                 key=self.key, ip="127.0.0.1")
        self.assertEqual(grant["tier"], "beta")
        self.assertEqual(grant["expires_at"], self.now + 36500 * 86400)  # default: permanent
        after = self.api.api_entitlement({"player": [late["friend_code"]]})
        self.assertEqual((after["tier"], after["badge"], after["beta_claimed"]),
                         ("beta", BETA_BADGE, False))  # manual grants never consume a slot
        with closing(sqlite3.connect(self.api.database)) as db:
            granted_by = db.execute("SELECT granted_by FROM entitlements WHERE player_key=?",
                                    (late["friend_code"],)).fetchone()[0]
        self.assertEqual(granted_by, "creator")
        self.assertEqual(self.api.api_status()["beta_claimed"], 50)

    def test_beta_unlocks_rooms_without_powers(self):
        self.enroll("Racer")
        room = self.api.request("/api/private-room/create", {"max_players": 5, "player": "Racer"},
                                ip="10.1.1.1")
        self.assertEqual((room["max_players"], room["paid"]), (5, True))
        self.assertIn("27022", room["addr"])
        self.assertEqual(self.api.api_entitlement({"player": ["Racer"]})["tier"], "beta")
        # beta is strictly cosmetic + rooms: no creator/admin powers whatsoever.
        with self.assertRaises(APIError) as forbidden:
            self.api.request("/creator/overview", {}, key="", ip="127.0.0.1")
        self.assertEqual(forbidden.exception.status, 403)
        with self.assertRaises(APIError) as nope:
            self.api.request("/creator/vip/grant", {"player": "Racer", "tier": "vip"},
                             key="wrong-key", ip="127.0.0.1")
        self.assertEqual(nope.exception.status, 403)
        # Beta rooms are unlimited: a second 3–5 player room on another IP still works.
        again = self.api.request("/api/private-room/create", {"max_players": 3, "player": "Racer"},
                                 ip="10.1.1.2")
        self.assertEqual((again["max_players"], again["paid"]), (3, True))

    def test_concurrent_claims_never_exceed_fifty(self):
        codes = [self.enroll("Race%02d" % index)["friend_code"] for index in range(60)]
        errors = []
        barrier = threading.Barrier(6)

        def worker(chunk):
            try:
                barrier.wait()
                for code in chunk:
                    self.api.api_entitlement({"player": [code]})
            except Exception as exc:  # surfaced through the assert below
                errors.append(exc)

        threads = [threading.Thread(target=worker, args=(codes[index::6],)) for index in range(6)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()
        self.assertEqual(errors, [])
        self.assertEqual(self.api.api_status()["beta_claimed"], 50)
        with closing(sqlite3.connect(self.api.database)) as db:
            slots = [row[0] for row in db.execute("SELECT slot_number FROM beta_claims "
                                                  "ORDER BY slot_number")]
        self.assertEqual(slots, list(range(1, 51)))  # strictly monotonic, never exceeded

    def test_legacy_four_tier_schema_migrates(self):
        legacy = self.root / "legacy.sqlite3"
        with closing(sqlite3.connect(legacy)) as db, db:
            db.executescript(self.LEGACY_DDL
                             + "; INSERT INTO entitlements VALUES ('LN-OLD001','vip',NULL,1,2,'donation');")
        # The legacy DDL hides the word 'creator' inside granted_by — the detector must parse the
        # tier IN (...) clause only, or the CHECK constraint would never be widened.
        self.assertEqual(allowed_tiers(self.LEGACY_DDL), ["vip", "moderator", "private"])
        api = Social(legacy, digest(self.key), lambda: self.now, salt=b"unit-salt",
                     telemetry_db=self.root / "telemetry.sqlite3", relay_dir=self.relay_dir)
        with closing(sqlite3.connect(legacy)) as db:
            schema = db.execute("SELECT sql FROM sqlite_master WHERE type='table' "
                                "AND name='entitlements'").fetchone()[0]
            rows = db.execute("SELECT player_key, tier, port, granted_at, expires_at, granted_by "
                              "FROM entitlements").fetchall()
        self.assertEqual(set(allowed_tiers(schema)),
                         {"vip", "moderator", "private", "beta", "creator"})
        self.assertEqual(rows, [("LN-OLD001", "vip", None, 1, 2, "donation")])
        # After the migration both new tiers insert cleanly on the legacy database.
        api.request("/register", {"nickname": "Migrated", "enrollment": secrets.token_hex(32)})
        for tier in ("creator", "beta"):
            granted = api.request("/creator/vip/grant", {"player": "Migrated", "tier": tier},
                                  key=self.key, ip="127.0.0.1")
            self.assertEqual(granted["tier"], tier)


if __name__ == "__main__":
    unittest.main()
