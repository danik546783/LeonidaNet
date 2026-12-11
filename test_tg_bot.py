"""Phase 5/6: Telegram bot tests — commands, strict creator gate, beta auto-claim, polling."""
import json
import os
import secrets
import sqlite3
import tempfile
import threading
import unittest
from contextlib import ExitStack, closing
from pathlib import Path
from unittest.mock import patch

from deploy_vps import tg_bot
from deploy_vps.tg_bot import BUY_TEXT, CREATOR_DAYS, dispatch, handle_update, load_settings, poll_forever


class BotTests(unittest.TestCase):
    def setUp(self):
        stack = ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory()))
        self.now = 1_000_000.0
        self.db = self.root / "social.sqlite3"
        self.relays = self.root / "relays"
        self.relays.mkdir()
        with closing(sqlite3.connect(self.db)) as db, db:
            db.executescript("""
                CREATE TABLE players(friend_code TEXT PRIMARY KEY, nickname TEXT NOT NULL UNIQUE);
                CREATE TABLE entitlements(player_key TEXT PRIMARY KEY, tier TEXT NOT NULL,
                    port INTEGER, granted_at INTEGER, expires_at INTEGER,
                    granted_by TEXT DEFAULT 'creator');
                CREATE TABLE private_rooms(code TEXT PRIMARY KEY, owner_id TEXT, creator_ip_hash TEXT,
                    max_players INTEGER, created_at INTEGER, expires_at INTEGER);
                CREATE TABLE bans(ip_hash TEXT PRIMARY KEY, reason TEXT, created_at INTEGER, expires_at INTEGER);
                CREATE TABLE processed_donations(donation_id TEXT PRIMARY KEY, player_id TEXT, tier TEXT,
                    amount REAL, processed_at INTEGER);
                INSERT INTO players VALUES ('LN-BOSS01', 'Boss'), ('LN-VIP001', 'Viper');
            """)
        self.bot = tg_bot.Bot(database=self.db, relay_dir=self.relays, creator_id="777",
                              clock=lambda: self.now)

    def metrics(self, port, peers):
        (self.relays / f"relay-{port}.metrics").write_text(json.dumps(peers))

    def test_settings_prefer_env_and_legacy_keys(self):
        env_file = self.root / "notify.env"
        env_file.write_text("TG_BOT_TOKEN=file-token\nTG_CHAT_ID=555\n", encoding="utf-8")
        with patch.dict(os.environ, {}, clear=True):
            self.assertEqual(load_settings(env_file), ("file-token", "555"))
        env = {"TELEGRAM_BOT_TOKEN": "env-token", "TELEGRAM_CHAT_ID": "999"}
        with patch.dict(os.environ, env, clear=True):
            self.assertEqual(load_settings(env_file), ("env-token", "999"))

    def test_start_help_status_and_buy(self):
        welcome = dispatch("/start", 42, self.bot)
        self.assertIn("https://danik546783.github.io/LeonidaNet/", welcome)
        self.assertEqual(dispatch("/help", 42, self.bot), welcome)
        self.metrics(27019, {1: ["ABC123", self.now - 1], 2: ["OLD999", self.now - 90]})
        status = dispatch("/status@LeonidaBot", 42, self.bot)
        self.assertIn("PvP (27019): 1", status)
        self.assertIn("Приватные комнаты (2–5 игроков) (27022): 0", status)
        buy = dispatch("/buy", 42, self.bot)
        self.assertEqual(buy, BUY_TEXT)
        self.assertIn("10 ₽", buy)
        self.assertIn("https://www.donationalerts.com/r/djkidxd", buy)
        self.assertIsNone(dispatch("просто текст", 42, self.bot))
        self.assertIn("Неизвестная команда", dispatch("/nosuch", 42, self.bot))

    def test_room_free_limit_and_creator_unlimited(self):
        first = dispatch("/room", 100, self.bot)
        self.assertIn("169.40.37.158:27022", first)
        self.assertIn("на 2 игроков", first)
        again = dispatch("/room", 100, self.bot)
        self.assertIn("уже есть активная бесплатная комната", again)
        self.assertIn("10 ₽", dispatch("/room 5", 100, self.bot))  # paid room refused for strangers
        self.assertIn("на 5 игроков", dispatch("/room 5", 777, self.bot))  # creator gets any size
        self.assertIn("на 5 игроков", dispatch("/room 5", 777, self.bot))  # ... without a cap
        self.assertIn("Формат", dispatch("/room abc", 100, self.bot))

    def test_me_shows_tier_and_badge(self):
        with closing(sqlite3.connect(self.db)) as db, db:
            db.execute("INSERT INTO entitlements(player_key, tier, port, granted_at, expires_at) "
                       "VALUES ('LN-VIP001','vip',NULL,?,?)",
                       (self.now - 86400, self.now + 86400 * 9))
            db.execute("INSERT INTO entitlements(player_key, tier, port, granted_at, expires_at) "
                       "VALUES ('LN-BOSS01','creator',NULL,?,?)",
                       (self.now, self.now + CREATOR_DAYS * 86400))
        self.assertIn("VIP", dispatch("/me Viper", 1, self.bot))
        creator = dispatch("/me Boss", 1, self.bot)
        self.assertIn("[СОЗДАТЕЛЬ]", creator)
        self.assertIn("Создатель", creator)
        self.assertIn("не найден", dispatch("/me Ghost", 1, self.bot))
        self.assertIn("Формат", dispatch("/me", 1, self.bot))

    def test_creator_commands_strict_gate(self):
        ip_hash = "a" * 64
        for command in ("/admin", "/grant Viper vip", "/revoke Viper", "/ban " + ip_hash,
                        "/unban " + ip_hash):
            reply = dispatch(command, 500, self.bot)  # any stranger
            self.assertEqual(reply, "Эта команда доступна только создателю проекта (TELEGRAM_CHAT_ID).",
                             command)
        # Even when TELEGRAM_CHAT_ID is empty, no chat may act as the creator.
        self.bot.creator_id = ""
        self.assertIn("только создателю", dispatch("/admin", 777, self.bot))
        self.bot.creator_id = "777"
        summary = dispatch("/admin", 777, self.bot)
        self.assertIn("Сводка за 24 часа", summary)
        self.assertIn("Активных привилегий", summary)
        self.assertIn("Обработано донатов", summary)

    def test_grant_revoke_via_commands(self):
        granted = dispatch("/grant Viper moderator 90", 777, self.bot)
        self.assertIn("Модератор", granted)
        self.assertIn("Viper (LN-VIP001)", granted)
        me = dispatch("/me LN-VIP001", 1, self.bot)
        self.assertIn("Модератор", me)
        self.assertIn("90 дн", me)
        # A grant keeps the longest remaining expiry (MAX semantics), like the portal.
        self.assertIn("90 дн", dispatch("/me Viper", 1, self.bot))
        dispatch("/grant Viper vip 100", 777, self.bot)
        self.assertIn("VIP", dispatch("/me Viper", 1, self.bot))
        self.assertIn("100 дн", dispatch("/me Viper", 1, self.bot))
        # Default duration for vip and permanent creator.
        dispatch("/revoke Viper", 777, self.bot)
        dispatch("/grant Viper vip", 777, self.bot)
        self.assertIn("30 дн", dispatch("/me Viper", 1, self.bot))
        dispatch("/grant Viper creator", 777, self.bot)
        self.assertIn("Создатель", dispatch("/me Viper", 1, self.bot))
        self.assertIn("привилегия снята", dispatch("/revoke Viper", 777, self.bot).lower())
        self.assertIn("нет привилегии", dispatch("/revoke Viper", 777, self.bot))
        self.assertIn("не найден", dispatch("/grant Ghost vip", 777, self.bot))
        self.assertIn("Доступные тарифы", dispatch("/grant Viper boss", 777, self.bot))
        self.assertIn("Формат", dispatch("/grant Viper", 777, self.bot))

    def test_me_auto_claims_beta_slot(self):
        with closing(sqlite3.connect(self.db)) as db, db:
            db.execute("INSERT INTO players VALUES ('LN-BETA01', 'Newbie')")
        first = dispatch("/me Newbie", 1, self.bot)
        self.assertIn("[БЕТА-ТЕСТЕР]", first)
        self.assertIn("слот #1", first)
        self.assertIn("Бета-слоты: 1/50 (осталось 49)", first)
        again = dispatch("/me LN-BETA01", 1, self.bot)
        self.assertIn("слот #1", again)  # idempotent: the same seat is kept
        self.assertIn("36500 дн", again)

    def test_beta_limit_fifty_then_creator_only(self):
        with closing(sqlite3.connect(self.db)) as db, db:
            for index in range(50):
                db.execute("INSERT INTO players VALUES (?,?)", (f"LN-B{index:04d}", f"Bot{index}"))
            db.execute("INSERT INTO players VALUES ('LN-LATE01', 'Late')")
        for index in range(50):
            dispatch(f"/me Bot{index}", 1, self.bot)
        with closing(sqlite3.connect(self.db)) as db:
            self.assertEqual(db.execute("SELECT COUNT(*) FROM beta_claims").fetchone()[0], 50)
        late = dispatch("/me Late", 1, self.bot)
        self.assertIn("без привилегий", late)  # 50/50: the auto-grant is closed
        self.assertIn("набор закрыт", late)
        self.assertIn("только создателю", dispatch("/grant Late beta", 500, self.bot))
        self.assertIn("Бета-тестер", dispatch("/grant Late beta", 777, self.bot))
        me = dispatch("/me Late", 1, self.bot)
        self.assertIn("[БЕТА-ТЕСТЕР]", me)
        self.assertIn("36500 дн", me)  # creator default: permanent
        self.assertIn("Бета-тестеров: 50 / 50", dispatch("/admin", 777, self.bot))

    def test_ban_unban_via_commands(self):
        ip_hash = "ab" * 32
        banned = dispatch("/ban " + ip_hash + " 12 griefing", 777, self.bot)
        self.assertIn("Бан abababab…", banned)
        self.assertIn("Причина: griefing", banned)
        with closing(sqlite3.connect(self.db)) as db:
            expires = db.execute("SELECT expires_at FROM bans WHERE ip_hash=?", (ip_hash,)).fetchone()[0]
        self.assertEqual(expires, int(self.now) + 12 * 3600)
        self.assertIn("снят", dispatch("/unban " + ip_hash, 777, self.bot))
        self.assertIn("не найден", dispatch("/unban " + "cd" * 32, 777, self.bot))
        self.assertIn("Формат", dispatch("/ban notahash", 777, self.bot))
        self.assertIn("Формат", dispatch("/unban", 777, self.bot))

    def test_handle_update_shapes_and_markup(self):
        message = {"message": {"text": "/status", "chat": {"id": 42}}}
        chat_id, reply, markup = handle_update(message, self.bot)
        self.assertEqual(chat_id, 42)
        self.assertIn("онлайн", reply)
        self.assertIsNone(markup)
        start = handle_update({"message": {"text": "/start", "chat": {"id": 42}}}, self.bot)
        self.assertIsNotNone(start[2])
        self.assertIn("inline_keyboard", start[2])
        callback = handle_update({"callback_query": {"id": "q1", "data": "buy",
                                                     "message": {"chat": {"id": 42}}}}, self.bot)
        self.assertIn("10 ₽", callback[1])
        self.assertIsNone(handle_update({"message": {"text": "hello", "chat": {}}}, self.bot))
        self.assertIsNone(handle_update({"edited_message": {}}, self.bot))

    def test_poll_backoff_and_offsets(self):
        stop = threading.Event()
        sleeps = []
        polls = {"n": 0}
        sent = []

        def fake_get_updates(offset, timeout=25):
            polls["n"] += 1
            if polls["n"] in (1, 2):
                raise OSError("network down")
            stop.set()
            return [{"update_id": 11, "message": {"text": "/buy", "chat": {"id": 42}}}]

        poll_forever("token", self.bot, get_updates=fake_get_updates,
                     send=lambda chat_id, text, markup=None: sent.append((chat_id, text)),
                     answer=lambda query_id: None, sleep=sleeps.append, stop_event=stop)
        self.assertEqual(sleeps, [1, 2])  # exponential backoff, then reset on success
        self.assertEqual(sent, [(42, BUY_TEXT)])


if __name__ == "__main__":
    unittest.main()