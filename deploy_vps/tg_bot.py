"""Lightweight LeonidaNet Telegram bot — standard library only.

Player commands (everyone): /start /help /status /room /me /buy.
Creator commands (strictly str(chat_id) == str(TELEGRAM_CHAT_ID)):
    /admin /grant /revoke /ban /unban.

Configuration: TELEGRAM_BOT_TOKEN and TELEGRAM_CHAT_ID come from the process
environment or /etc/leonidanet-notify.env (the legacy TG_BOT_TOKEN / TG_CHAT_ID
keys are honoured for compatibility with the notifier). An empty
TELEGRAM_BOT_TOKEN disables the bot with a clean exit code 0.
"""
import json
import os
import re
import secrets
import sqlite3
import sys
import time
import traceback
import urllib.error
import urllib.parse
import urllib.request
from contextlib import closing
from pathlib import Path

HOST = "169.40.37.158"
PRIVATE_PORT = 27022
PORTAL_URL = "https://danik546783.github.io/LeonidaNet/"
DONATION_URL = "https://www.donationalerts.com/r/djkidxd"
SERVERS = {27019: "PvP", 27020: "Сюжетка", 27021: "Песочница",
           27022: "Приватные комнаты (2–5 игроков)"}
PEER_TIMEOUT = 25
ROOM_TTL = 86400
DAY_SECONDS = 86400
CREATOR_DAYS = 36500  # permanent lifetime of the priceless creator tier
ROOM_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
GRANT_TIERS = ("private", "vip", "moderator", "beta", "creator")
BETA_LIMIT = 50  # first 50 players get the cosmetic beta tier for free
BETA_BADGE = "[БЕТА-ТЕСТЕР]"
PERMANENT_TIERS = ("creator", "beta")
TIER_LABELS = {"creator": "Создатель", "moderator": "Модератор", "vip": "VIP",
               "private": "Приват (комнаты 3–5)", "beta": "Бета-тестер"}
CREATOR_COMMANDS = frozenset({"admin", "grant", "revoke", "ban", "unban"})
IP_HASH_RE = re.compile(r"[0-9a-f]{64}")
WELCOME = (
    "Добро пожаловать в LeonidaNet! 🎮\n"
    "Четыре живых ко-оп сервера GTA VI: PvP, Сюжетка, Песочница и приватные комнаты.\n\n"
    f"Портал: {PORTAL_URL}\n\n"
    "Команды:\n"
    "/status — онлайн на всех четырёх серверах\n"
    "/room [2–5] — бесплатная комната на 2 игроков (порт 27022)\n"
    "/me <ник или LN-код> — ваш тариф и срок действия\n"
    "/buy — цены и оплата (DonationAlerts)"
)
WELCOME_MARKUP = json.dumps({"inline_keyboard": [
    [{"text": "🌐 Открыть портал", "url": PORTAL_URL}],
    [{"text": "📊 Онлайн", "callback_data": "status"},
     {"text": "🚪 Комната", "callback_data": "room"},
     {"text": "💎 Тарифы", "callback_data": "buy"}],
]})
BUY_TEXT = (
    "💎 Тарифы LeonidaNet — сниженные цены:\n"
    "• Комната 3–5 игроков — 10 ₽\n"
    "• VIP — 49 ₽/мес\n"
    "• Модератор — 99 ₽/мес\n\n"
    f"Оплата: {DONATION_URL}\n"
    "Вопросы и выдача: @nok01101\n"
    "Тариф «Создатель» бесценен и не продаётся."
)


def load_settings(env_path=None):
    """(token, creator_chat_id) from env first, then the shared KEY=VALUE file."""
    path = Path(env_path or os.environ.get("LEONIDA_NOTIFY_ENV", "/etc/leonidanet-notify.env"))
    settings = {}
    try:
        for line in path.read_text().splitlines():
            if "=" in line and not line.startswith("#"):
                key, value = line.split("=", 1)
                settings[key.strip()] = value.strip()
    except OSError:
        pass
    token = (os.environ.get("TELEGRAM_BOT_TOKEN", "")
             or settings.get("TELEGRAM_BOT_TOKEN", "") or settings.get("TG_BOT_TOKEN", ""))
    chat = (os.environ.get("TELEGRAM_CHAT_ID", "")
            or settings.get("TELEGRAM_CHAT_ID", "") or settings.get("TG_CHAT_ID", ""))
    return token.strip(), str(chat).strip()


def api_call(token, method, payload=None, timeout=30):
    """One Telegram Bot API call; raises RuntimeError on a non-ok envelope."""
    data = urllib.parse.urlencode(payload or {}).encode()
    request = urllib.request.Request(f"https://api.telegram.org/bot{token}/{method}", data=data)
    with urllib.request.urlopen(request, timeout=timeout) as response:
        result = json.load(response)
    if not result.get("ok"):
        raise RuntimeError(result.get("description", "Telegram API error"))
    return result.get("result")


def get_updates(token, offset=0, timeout=25):
    return api_call(token, "getUpdates", {"offset": offset, "timeout": timeout},
                    timeout=timeout + 10)


def send_message(token, chat_id, text, reply_markup=None):
    payload = {"chat_id": chat_id, "text": text}
    if reply_markup:
        payload["reply_markup"] = reply_markup
    return api_call(token, "sendMessage", payload)


class Bot:
    """Pure command logic; database, relay snapshots and clock are injectable."""

    def __init__(self, database=None, relay_dir=None, creator_id="", telemetry_db=None,
                 clock=time.time):
        self.database = Path(database or os.environ.get(
            "LEONIDA_SOCIAL_DB", "/var/lib/leonidanet-social/social.sqlite3"))
        self.relay_dir = Path(relay_dir or os.environ.get("LEONIDA_RELAY_DIR", "/opt/leonidanet"))
        self.telemetry_db = Path(telemetry_db or os.environ.get(
            "LEONIDA_TELEMETRY_DB", "/var/lib/leonidanet-telemetry/telemetry.sqlite3"))
        self.creator_id = str(creator_id).strip()
        self.clock = clock

    def is_creator(self, chat_id):
        """Strict creator check: exact string match against TELEGRAM_CHAT_ID."""
        return bool(self.creator_id) and str(chat_id) == self.creator_id

    @staticmethod
    def ensure_beta_claims(db):
        """Create beta_claims on databases that predate Phase 6."""
        db.execute("CREATE TABLE IF NOT EXISTS beta_claims ("
                   "player_key TEXT PRIMARY KEY, slot_number INTEGER NOT NULL UNIQUE, "
                   "claimed_at INTEGER NOT NULL)")

    def beta_slots(self, db):
        return db.execute("SELECT COUNT(*) FROM beta_claims").fetchone()[0]

    def claim_beta(self, db, player_key, now):
        """Auto-grant the free cosmetic beta tier to the next slot (<= BETA_LIMIT), once per player."""
        self.ensure_beta_claims(db)
        if db.execute("SELECT 1 FROM entitlements WHERE player_key=? AND expires_at>?",
                      (player_key, now)).fetchone():
            return None
        if db.execute("SELECT 1 FROM beta_claims WHERE player_key=?", (player_key,)).fetchone():
            return None
        slot = db.execute("SELECT COALESCE(MAX(slot_number), 0) + 1 FROM beta_claims").fetchone()[0]
        if slot > BETA_LIMIT:
            return None
        db.execute("INSERT INTO beta_claims(player_key, slot_number, claimed_at) VALUES (?,?,?)",
                   (player_key, slot, now))
        db.execute("INSERT INTO entitlements(player_key, tier, port, granted_at, expires_at, granted_by) "
                   "VALUES (?, 'beta', ?, ?, ?, 'auto_beta') ON CONFLICT(player_key) DO UPDATE SET "
                   "tier='beta', port=excluded.port, expires_at=excluded.expires_at, granted_by='auto_beta'",
                   (player_key, PRIVATE_PORT, now, now + CREATOR_DAYS * DAY_SECONDS))
        return slot

    def online(self):
        """Fresh peer counts per relay port from the 2 s snapshot files."""
        now = int(self.clock())
        counts = {}
        for port in SERVERS:
            try:
                peers = json.loads((self.relay_dir / f"relay-{port}.metrics").read_text())
            except (OSError, ValueError):
                peers = {}
            total = 0
            for code, seen in peers.values():
                if isinstance(code, str) and 0 <= now - seen < PEER_TIMEOUT:
                    total += 1
            counts[port] = total
        return counts

    def welcome(self):
        return WELCOME

    def status_text(self):
        counts = self.online()
        lines = ["📊 LeonidaNet — онлайн по серверам:"]
        lines += [f"• {mode} ({port}): {counts[port]}" for port, mode in SERVERS.items()]
        return "\n".join(lines)

    def room(self, chat_id, size=2):
        if type(size) is not int or not 2 <= size <= 5:
            return "Комнаты бывают на 2–5 игроков. Используйте /room, /room 3 … /room 5."
        creator = self.is_creator(chat_id)
        owner = f"tg:{chat_id}"
        now = int(self.clock())
        with closing(sqlite3.connect(self.database)) as db, db:
            if not creator:
                if size != 2:
                    return ("Бесплатно доступна только комната на 2 игроков. Комнаты 3–5 игроков — 10 ₽ "
                            f"({PORTAL_URL}) или привилегия VIP/Модератор/Приват/Бета/Создатель.")
                active = db.execute("SELECT code FROM private_rooms WHERE owner_id=? AND expires_at>? LIMIT 1",
                                    (owner, now)).fetchone()
                if active:
                    return (f"У вас уже есть активная бесплатная комната {active[0]} "
                            "(не больше одной на пользователя). Дождитесь истечения или купите тариф.")
            for _ in range(64):
                code = "".join(secrets.choice(ROOM_ALPHABET) for _ in range(6))
                if db.execute("INSERT INTO private_rooms(code, owner_id, creator_ip_hash, max_players, "
                              "created_at, expires_at) VALUES (?,?,?,?,?,?) ON CONFLICT(code) DO NOTHING",
                              (code, owner, owner, size, now, now + ROOM_TTL)).rowcount:
                    break
            else:
                return "Не удалось выделить код комнаты, повторите позже."
        until = time.strftime("%d.%m.%Y %H:%M", time.localtime(now + ROOM_TTL))
        return (f"Комната {code} на {size} игроков: {HOST}:{PRIVATE_PORT} {code}\n"
                f"Активна до {until}. Подключение: F7 → Online, адрес и код комнаты.")

    def find_player(self, db, value):
        return db.execute("SELECT friend_code, nickname FROM players WHERE friend_code=? COLLATE NOCASE "
                          "OR LOWER(nickname)=LOWER(?)", (value, value)).fetchone()

    def me(self, value):
        value = value.strip()
        if not value:
            return "Формат: /me <ник или LN-код>"
        now = int(self.clock())
        with closing(sqlite3.connect(self.database)) as db, db:
            db.execute("PRAGMA busy_timeout=5000")
            row = self.find_player(db, value)
            if row is None:
                return (f"Игрок «{value}» не найден. Зарегистрируйтесь на портале {PORTAL_URL} "
                        "или проверьте ник.")
            slot = self.claim_beta(db, row[0], now)
            ent = db.execute("SELECT tier, expires_at FROM entitlements WHERE player_key=? AND expires_at>?",
                             (row[0], now)).fetchone()
            claimed = db.execute("SELECT slot_number FROM beta_claims WHERE player_key=?",
                                 (row[0],)).fetchone()
            used = self.beta_slots(db)
        slot_number = claimed[0] if claimed else slot
        tail = (f" • Бета-слоты: {used}/{BETA_LIMIT} "
                + (f"(осталось {BETA_LIMIT - used})" if used < BETA_LIMIT else "(набор закрыт)"))
        if not ent:
            return (f"Ник {row[1]} ({row[0]}): без привилегий. Тарифы и цены — /buy{tail}")
        days = -(-(ent[1] - now) // DAY_SECONDS)
        label = TIER_LABELS.get(ent[0], ent[0])
        badge = ""
        if ent[0] == "creator":
            badge = " [СОЗДАТЕЛЬ]"
        elif ent[0] == "beta":
            badge = f" {BETA_BADGE}" + (f" (слот #{slot_number})" if slot_number else "")
        until = time.strftime("%d.%m.%Y", time.localtime(ent[1]))
        return (f"Ник {row[1]} ({row[0]}): тариф {label}{badge}, активен ещё {days} дн. "
                f"(до {until}).{tail}")

    def telemetry_counts(self):
        """Unique players and peak online from the read-only telemetry database."""
        now = int(self.clock())
        if not self.telemetry_db.exists():
            return 0, 0, 0
        try:
            with closing(sqlite3.connect(self.telemetry_db.as_uri() + "?mode=ro", uri=True,
                                         timeout=2)) as tele:
                unique_24h = tele.execute("SELECT COUNT(DISTINCT ip_hash) FROM sessions WHERE started_at>=?",
                                          (now - DAY_SECONDS,)).fetchone()[0]
                unique_total = tele.execute("SELECT COUNT(DISTINCT ip_hash) FROM sessions").fetchone()[0]
                peak = tele.execute("SELECT COALESCE(MAX(peak_online), 0) FROM daily_stats").fetchone()[0]
        except sqlite3.Error:
            return 0, 0, 0
        return unique_24h, unique_total, peak

    def admin(self):
        now = int(self.clock())
        counts = self.online()
        lines = ["🛠 Сводка за 24 часа:"]
        lines += [f"• Онлайн {mode} ({port}): {counts[port]}" for port, mode in SERVERS.items()]
        unique_24h, unique_total, peak = self.telemetry_counts()
        lines.append(f"• Уникальных игроков за 24 ч: {unique_24h}")
        lines.append(f"• Уникальных игроков всего: {unique_total}")
        lines.append(f"• Пик онлайна: {peak}")
        with closing(sqlite3.connect(self.database)) as db:
            privileges = db.execute("SELECT COUNT(*) FROM entitlements WHERE expires_at>?",
                                    (now,)).fetchone()[0]
            rooms = db.execute("SELECT COUNT(*) FROM private_rooms WHERE expires_at>?",
                               (now,)).fetchone()[0]
            donations = db.execute("SELECT COUNT(*) FROM processed_donations WHERE processed_at>=?",
                                   (now - DAY_SECONDS,)).fetchone()[0]
            self.ensure_beta_claims(db)
            betas = db.execute("SELECT COUNT(*) FROM beta_claims").fetchone()[0]
        lines.append(f"• Активных привилегий: {privileges}")
        lines.append(f"• Бета-тестеров: {betas} / {BETA_LIMIT}")
        lines.append(f"• Активных приватных комнат: {rooms}")
        lines.append(f"• Обработано донатов за 24 ч: {donations}")
        return "\n".join(lines)

    def grant(self, player, tier, days=None):
        if tier not in GRANT_TIERS:
            return f"Доступные тарифы: {'/'.join(GRANT_TIERS)}."
        if days is None:
            days = CREATOR_DAYS if tier in PERMANENT_TIERS else 30
        max_days = CREATOR_DAYS if tier in PERMANENT_TIERS else 365
        if type(days) is not int or not 1 <= days <= max_days:
            return f"Некорректное число дней: целое от 1 до {max_days}."
        now = int(self.clock())
        with closing(sqlite3.connect(self.database)) as db, db:
            row = self.find_player(db, player)
            if row is None:
                return f"Игрок «{player}» не найден. Проверьте ник или LN-код."
            expires = now + days * DAY_SECONDS
            # beta (like private) unlocks the 10 ₽ 3–5 player rooms on 27022.
            port = PRIVATE_PORT if tier in ("private", "beta") else None
            db.execute("INSERT INTO entitlements(player_key, tier, port, granted_at, expires_at, granted_by) "
                       "VALUES (?,?,?,?,?,'creator') ON CONFLICT(player_key) DO UPDATE SET "
                       "tier=excluded.tier, port=excluded.port, expires_at=MAX(entitlements.expires_at, excluded.expires_at)",
                       (row[0], tier, port, now, expires))
        until = time.strftime("%d.%m.%Y", time.localtime(expires))
        return f"Выдано «{TIER_LABELS.get(tier, tier)}» для {row[1]} ({row[0]}) до {until}."

    def revoke(self, player):
        with closing(sqlite3.connect(self.database)) as db, db:
            row = self.find_player(db, player)
            if row is None:
                return f"Игрок «{player}» не найден."
            if not db.execute("DELETE FROM entitlements WHERE player_key=?", (row[0],)).rowcount:
                return f"У игрока {row[1]} ({row[0]}) нет привилегии."
        return f"Привилегия снята: {row[1]} ({row[0]})."

    def ban(self, ip_hash, hours=24, reason=""):
        if not IP_HASH_RE.fullmatch(ip_hash or ""):
            return "Формат: /ban <ip_hash SHA-256> [часы] [причина]."
        if type(hours) is not int or not 1 <= hours <= 8760:
            return "Некорректное число часов: целое от 1 до 8760."
        now = int(self.clock())
        expires = now + hours * 3600
        with closing(sqlite3.connect(self.database)) as db, db:
            db.execute("INSERT INTO bans(ip_hash, reason, created_at, expires_at) VALUES (?,?,?,?) "
                       "ON CONFLICT(ip_hash) DO UPDATE SET "
                       "expires_at=MAX(bans.expires_at, excluded.expires_at), reason=excluded.reason",
                       (ip_hash, reason[:200], now, expires))
        until = time.strftime("%d.%m.%Y %H:%M", time.localtime(expires))
        return f"Бан {ip_hash[:8]}… до {until}." + (f" Причина: {reason}" if reason else "")

    def unban(self, ip_hash):
        if not IP_HASH_RE.fullmatch(ip_hash or ""):
            return "Формат: /unban <ip_hash SHA-256>."
        with closing(sqlite3.connect(self.database)) as db, db:
            if not db.execute("DELETE FROM bans WHERE ip_hash=?", (ip_hash,)).rowcount:
                return f"Бан {ip_hash[:8]}… не найден."
        return f"Бан {ip_hash[:8]}… снят."


def parse_command(text):
    """('/status', ['args']) for a slash command, otherwise None."""
    if not text.startswith("/"):
        return None
    parts = text.split()
    return parts[0][1:].split("@")[0].lower(), parts[1:]


def dispatch(text, chat_id, bot):
    """Route one message text; returns the reply string or None to stay silent.

    Creator commands are strictly limited to str(chat_id) == str(TELEGRAM_CHAT_ID).
    """
    parsed = parse_command(text)
    if parsed is None:
        return None
    name, args = parsed
    try:
        if name in ("start", "help"):
            return bot.welcome()
        if name == "status":
            return bot.status_text()
        if name == "buy":
            return BUY_TEXT
        if name == "room":
            size = 2
            if args:
                if not re.fullmatch(r"\d{1}", args[0]):
                    return "Формат: /room [2–5]."
                size = int(args[0])
            return bot.room(chat_id, size)
        if name == "me":
            return bot.me(" ".join(args))
        if name in CREATOR_COMMANDS:
            if not bot.is_creator(chat_id):
                return "Эта команда доступна только создателю проекта (TELEGRAM_CHAT_ID)."
            if name == "admin":
                return bot.admin()
            if name == "grant":
                if len(args) < 2:
                    return "Формат: /grant <ник или LN-код> <private|vip|moderator|beta|creator> [дни]."
                days = None
                if len(args) > 2:
                    if not re.fullmatch(r"\d{1,5}", args[2]):
                        return "Некорректное число дней."
                    days = int(args[2])
                return bot.grant(args[0], args[1].lower(), days)
            if name == "revoke":
                if not args:
                    return "Формат: /revoke <ник или LN-код>."
                return bot.revoke(args[0])
            if name == "ban":
                if not args:
                    return "Формат: /ban <ip_hash> [часы] [причина]."
                hours = 24
                if len(args) > 1:
                    if not re.fullmatch(r"\d{1,4}", args[1]):
                        return "Некорректное число часов."
                    hours = int(args[1])
                return bot.ban(args[0], hours, " ".join(args[2:]))
            return bot.unban(args[0] if args else "")
        return f"Неизвестная команда /{name}. Список команд — /help"
    except sqlite3.Error:
        traceback.print_exc()  # never swallow DB failures silently: log the full traceback
        return "Сервис привилегий временно недоступен. Попробуйте позже."
    except ValueError:
        traceback.print_exc()
        return "Некорректные аргументы команды. Список команд — /help"


def handle_update(update, bot):
    """Extract (chat_id, reply, reply_markup) from a Telegram update, or None."""
    if "message" in update:
        source = update["message"]
        text = (source.get("text") or "").strip()
        chat_id = (source.get("chat") or {}).get("id")
    elif "callback_query" in update:
        query = update["callback_query"]
        text = "/" + (query.get("data") or "").lstrip("/")
        chat_id = (query.get("message") or {}).get("chat", {}).get("id")
    else:
        return None
    if chat_id is None:
        return None
    reply = dispatch(text, chat_id, bot)
    if reply is None:
        return None
    parsed = parse_command(text)
    markup = WELCOME_MARKUP if parsed and parsed[0] in ("start", "help") else None
    return chat_id, reply, markup


def poll_forever(token, bot, get_updates=None, send=None, answer=None, sleep=time.sleep,
                 stop_event=None, max_backoff=60):
    """Long-polling (getUpdates timeout=25) with exponential backoff on errors."""
    get_updates = get_updates or (lambda offset, timeout=25:
                                  api_call(token, "getUpdates", {"offset": offset, "timeout": timeout},
                                           timeout + 10))
    send = send or (lambda chat_id, text, markup=None:
                    send_message(token, chat_id, text, markup))
    answer = answer or (lambda query_id: api_call(token, "answerCallbackQuery",
                                                  {"callback_query_id": query_id}))
    offset = 0
    backoff = 1
    while stop_event is None or not stop_event.is_set():
        try:
            updates = get_updates(offset, 25)
            backoff = 1
            for update in updates or []:
                offset = max(offset, int(update.get("update_id", 0)) + 1)
                result = handle_update(update, bot)
                if "callback_query" in update:
                    try:
                        answer(update["callback_query"].get("id", ""))
                    except Exception:
                        pass
                if result is not None:
                    send(*result)
        except (OSError, urllib.error.URLError, ValueError, RuntimeError, sqlite3.Error):
            sleep(backoff)
            backoff = min(backoff * 2, max_backoff)


def main():
    token, creator_id = load_settings()
    if not token:
        print("TELEGRAM_BOT_TOKEN пуст — Telegram-бот отключён.", file=sys.stderr)
        return 0
    print(f"LeonidaNet Telegram bot запущен (создатель настроен: {'да' if creator_id else 'нет'}).",
          file=sys.stderr)
    poll_forever(token, Bot(creator_id=creator_id))
    return 0


if __name__ == "__main__":
    sys.exit(main())