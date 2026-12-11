"""Poll local relay snapshots and the social database for creator alerts."""

import json
import sqlite3
import time
import urllib.error
import urllib.parse
import urllib.request
from collections import Counter
from contextlib import closing
from pathlib import Path

ENV = Path("/etc/leonidanet-notify.env")
DATABASE = Path("/var/lib/leonidanet-social/social.sqlite3")
STATE = Path("/var/lib/leonidanet-notify/state.json")
RELAYS = Path(__file__).resolve().parent


def send_message(token, chat, message):
    data = urllib.parse.urlencode({"chat_id": chat, "text": message}).encode()
    try:
        with urllib.request.urlopen(f"https://api.telegram.org/bot{token}/sendMessage",
                                    data=data, timeout=10) as response:
            if json.load(response).get("ok"):
                return
    except (OSError, ValueError, urllib.error.URLError):
        pass
    raise RuntimeError("Telegram delivery failed")


def poll(env=ENV, database=DATABASE, state_path=STATE, relays=RELAYS,
         send=send_message, clock=time.time):
    try:
        settings = dict(line.split("=", 1) for line in env.read_text().splitlines()
                        if "=" in line and not line.startswith("#"))
    except FileNotFoundError:
        return
    token = settings.get("TG_BOT_TOKEN", "").strip()
    chat = settings.get("TG_CHAT_ID", "").strip()
    if not token or not chat:
        return
    try:
        state = json.loads(state_path.read_text())
    except FileNotFoundError:
        state = {"milestone": 0, "servers": {}}

    def save():
        temporary = state_path.with_suffix(".tmp")
        temporary.write_text(json.dumps(state))
        temporary.replace(state_path)

    now = clock()
    for number, port in enumerate(range(27019, 27022), 1):
        last = state["servers"].get(str(number))
        if last is not None and now - last < 3600:
            continue
        try:
            peers = json.loads((relays / f"relay-{port}.metrics").read_text())
        except FileNotFoundError:
            continue
        counts = Counter(room for room, seen in peers.values() if 0 <= now - seen < 25)
        rooms = [f"{room} ({count})" for room, count in sorted(counts.items()) if count >= 2]
        if rooms:
            send(token, chat, f"Сервер №{number}. Комнаты и число игроков: " + ", ".join(rooms))
            state["servers"][str(number)] = now
            save()

    with closing(sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)) as db:
        total, = db.execute("SELECT COUNT(*) FROM players").fetchone()
    for milestone in range(state["milestone"] + 10, total + 1, 10):
        send(token, chat, f"В LeonidaNet зарегистрировались {milestone} игроков!")
        state["milestone"] = milestone
        save()


if __name__ == "__main__":
    poll()
