"""Phase 5/6/7: Telegram bot tests — commands, strict creator gate, beta auto-claim,
polling, inline menu navigation, direct payment buttons, logo banner, setMyCommands."""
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
from deploy_vps.tg_bot import CREATOR_DAYS, dispatch, handle_update, load_settings, poll_forever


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
        self.assertIn("10 ₽", buy)
        self.assertIn("49 ₽/мес", buy)
        self.assertIn("99 ₽/мес", buy)
        self.assertIn("осталось 50/50", buy)
        self.assertIn("https://www.donationalerts.com/r/djkidxd", buy)
        self.assertEqual(dispatch("/shop", 42, self.bot), buy)
        self.assertIn("F7", dispatch("/guide", 42, self.bot))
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
        chat_id, reply, markup, meta = handle_update(message, self.bot)
        self.assertEqual(chat_id, 42)
        self.assertIn("онлайн", reply)
        self.assertIsNone(markup)
        self.assertEqual(meta, {})
        start = handle_update({"message": {"text": "/start", "chat": {"id": 42}}}, self.bot)
        self.assertIsNotNone(start[2])
        self.assertIn("inline_keyboard", start[2])
        self.assertNotIn("photo", start[3])  # no logo on disk: text-card fallback
        callback = handle_update({"callback_query": {"id": "q1", "data": "buy",
                                                     "message": {"chat": {"id": 42},
                                                                 "message_id": 9}}}, self.bot)
        self.assertIn("10 ₽", callback[1])
        self.assertEqual(callback[3]["message_id"], 9)
        self.assertIsNone(handle_update({"message": {"text": "hello", "chat": {}}}, self.bot))
        self.assertIsNone(handle_update({"edited_message": {}}, self.bot))
        self.assertIsNone(handle_update({"callback_query": {"id": "q2", "data": "nope",
                                                            "message": {"chat": {"id": 42}}}},
                                        self.bot))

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
        self.assertEqual(len(sent), 1)
        self.assertEqual(sent[0][0], 42)
        self.assertIn("10 ₽", sent[0][1])

    def test_main_menu_markup_two_columns_and_creator_admin_row(self):
        text, markup = tg_bot.callback_response("menu:main", 42, self.bot)
        self.assertIn("главное меню", text)
        rows = json.loads(markup)["inline_keyboard"]
        self.assertEqual([[b["text"] for b in row] for row in rows[:3]], [
            ["📊 Онлайн серверов", "🔒 Создать комнату"],
            ["💎 Привилегии и цены", "👤 Мой статус"],
            ["📖 Как подключиться", "🌐 Открыть портал"]])
        self.assertEqual(rows[2][1]["url"], tg_bot.PORTAL_URL)
        self.assertFalse(any(b.get("callback_data") == "menu:admin"
                             for row in rows for b in row))
        creator_rows = json.loads(tg_bot.callback_response("menu:main", 777, self.bot)[1])
        self.assertEqual(creator_rows["inline_keyboard"][-1],
                         [{"text": "🛠 Админ-панель", "callback_data": "menu:admin"}])

    def test_callback_navigation_status_room_me_guide_admin(self):
        self.metrics(27019, {1: ["ABC123", self.now - 1]})
        text, markup = tg_bot.callback_response("menu:status", 42, self.bot)
        self.assertIn("PvP (27019): 1", text)
        self.assertEqual(json.loads(markup)["inline_keyboard"], [[tg_bot.BACK_BUTTON]])
        text, markup = tg_bot.callback_response("menu:room", 42, self.bot)
        self.assertIn("27022", text)
        data = [b["callback_data"] for row in json.loads(markup)["inline_keyboard"]
                for b in row]
        self.assertEqual(data, ["room:create", "tier:private", "menu:main"])
        text, _ = tg_bot.callback_response("room:create", 42, self.bot)
        self.assertIn("169.40.37.158:27022", text)
        self.assertIn("/me", tg_bot.callback_response("menu:me", 42, self.bot)[0])
        self.assertIn("F7", tg_bot.callback_response("menu:guide", 42, self.bot)[0])
        self.assertIn("только создателю", tg_bot.callback_response("menu:admin", 500, self.bot)[0])
        self.assertIn("Сводка за 24 часа", tg_bot.callback_response("menu:admin", 777, self.bot)[0])


    def test_shop_screen_and_beta_card(self):
        text, markup = tg_bot.callback_response("menu:shop", 42, self.bot)
        buttons = {b["callback_data"]: b["text"]
                   for row in json.loads(markup)["inline_keyboard"] for b in row
                   if "callback_data" in b}
        self.assertEqual(buttons["tier:beta"], "🧪 Бета-тестер — Бесплатно (осталось 50/50)")
        self.assertEqual(buttons["tier:private"], "🔑 Комната 3–5 игроков — 10 ₽")
        self.assertEqual(buttons["tier:vip"], "⭐ VIP — 49 ₽/мес")
        self.assertEqual(buttons["tier:moderator"], "🛡 Модератор — 99 ₽/мес")
        self.assertIn("menu:main", buttons)
        text, markup = tg_bot.callback_response("tier:beta", 42, self.bot)
        self.assertIn("осталось 50 из 50", text)
        self.assertIn("/me", text)
        data = [b["callback_data"] for row in json.loads(markup)["inline_keyboard"]
                for b in row]
        self.assertEqual(data, ["menu:shop", "menu:main"])

    def test_tier_cards_direct_payment_buttons(self):
        cards = (("private", "10 ₽", "💳 Оплатить 10 ₽ (DonationAlerts)"),
                 ("vip", "49 ₽/мес", "💳 Оплатить 49 ₽ (DonationAlerts)"),
                 ("moderator", "99 ₽/мес", "💳 Оплатить 99 ₽ (DonationAlerts)"))
        for tier, price, pay_text in cards:
            text, markup = tg_bot.callback_response(f"tier:{tier}", 42, self.bot)
            self.assertIn(price, text)
            self.assertIn("LN-XXXXXX", text)
            self.assertIn(tg_bot.DONATION_URL, text)
            urls = {b["url"]: b["text"] for row in json.loads(markup)["inline_keyboard"]
                    for b in row if "url" in b}
            self.assertEqual(urls[tg_bot.DONATION_URL], pay_text)
            self.assertEqual(urls[tg_bot.SUPPORT_URL], "💬 Купить через @nok01101")
            data = [b["callback_data"] for row in json.loads(markup)["inline_keyboard"]
                    for b in row if "callback_data" in b]
            self.assertEqual(data, ["menu:shop", "menu:main"])

    def test_set_my_commands_payload(self):
        calls = []
        with patch.object(tg_bot, "api_call",
                          lambda token, method, payload=None, timeout=30:
                          calls.append((method, payload)) or {}):
            tg_bot.set_my_commands("token")
        method, payload = calls[0]
        self.assertEqual(method, "setMyCommands")
        self.assertEqual([c["command"] for c in json.loads(payload["commands"])],
                         ["start", "status", "room", "shop", "me", "guide"])

    def test_send_photo_url_payload(self):
        calls = []
        with patch.object(tg_bot, "api_call",
                          lambda token, method, payload=None, timeout=30:
                          calls.append((method, payload)) or {}):
            tg_bot.send_photo("t", 42, "https://example.com/logo.png", caption="hi")
        self.assertEqual(calls[0][0], "sendPhoto")
        self.assertEqual(calls[0][1]["photo"], "https://example.com/logo.png")
        self.assertEqual(calls[0][1]["caption"], "hi")


    def test_poll_answers_callback_edits_and_falls_back(self):
        stop = threading.Event()
        answered, edited, sent = [], [], []

        def fake_get_updates(offset, timeout=25):
            stop.set()
            return [{"update_id": 1, "callback_query": {"id": "cq", "data": "menu:main",
                     "message": {"chat": {"id": 42}, "message_id": 5}}}]

        poll_forever("token", self.bot, get_updates=fake_get_updates,
                     send=lambda chat_id, text, markup=None: sent.append((chat_id, text)),
                     answer=answered.append,
                     edit=lambda chat_id, message_id, text, markup=None:
                          edited.append((chat_id, message_id)),
                     sleep=lambda seconds: None, stop_event=stop)
        self.assertEqual(answered, ["cq"])  # spinner stops immediately
        self.assertEqual(edited, [(42, 5)])  # in-place edit keeps the chat clean
        self.assertEqual(sent, [])

        # A failing edit (stale message) must fall back to a fresh sendMessage.
        stop.clear()
        sent.clear()

        def broken_edit(chat_id, message_id, text, markup=None):
            raise RuntimeError("message is not modified")

        poll_forever("token", self.bot, get_updates=fake_get_updates,
                     send=lambda chat_id, text, markup=None: sent.append((chat_id, text)),
                     answer=lambda query_id: None, edit=broken_edit,
                     sleep=lambda seconds: None, stop_event=stop)
        self.assertEqual(len(sent), 1)

    def test_start_logo_photo_and_text_fallback(self):
        stop = threading.Event()
        photos, sent = [], []

        def fake_get_updates(offset, timeout=25):
            stop.set()
            return [{"update_id": 2, "message": {"text": "/start", "chat": {"id": 42}}}]

        def run_poll(photo=None):
            poll_forever("token", self.bot, get_updates=fake_get_updates,
                         send=lambda chat_id, text, markup=None: sent.append((chat_id, text)),
                         answer=lambda query_id: None, photo=photo,
                         sleep=lambda seconds: None, stop_event=stop)

        run_poll()  # no logo file anywhere: clean branded text card
        self.assertEqual(len(sent), 1)
        self.assertIsNone(self.bot.photo_source())
        (self.relays / "logo.png").write_bytes(b"\x89PNG fake")
        self.assertTrue(self.bot.photo_source().endswith("logo.png"))
        stop.clear()
        run_poll(photo=lambda chat_id, source, text, markup=None:
                 photos.append((chat_id, source, text)))
        self.assertEqual(len(photos), 1)
        self.assertEqual(photos[0][0], 42)
        self.assertIn("LeonidaNet", photos[0][2])  # branded welcome caption on the logo
        with patch.dict(os.environ, {"BOT_LOGO_URL": "https://example.com/logo.png"}):
            self.assertEqual(self.bot.photo_source(), "https://example.com/logo.png")


if __name__ == "__main__":
    unittest.main()