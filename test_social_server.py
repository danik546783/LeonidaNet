import secrets
import sqlite3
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
from deploy_vps.social_server import APIError, Handler, Social, TTL, ThreadingHTTPServer, digest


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
