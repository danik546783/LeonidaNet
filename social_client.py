"""Small non-blocking client for the LeonidaNet social service."""
import json
import os
import tempfile
import threading
import re
import secrets
from pathlib import Path
from urllib import error, request

import psutil
import game
from connection import OFFLINE, transfer

DEFAULT_URL = "https://169.40.37.158:27025"
ACCOUNT_FILE = game.PREFERENCES.with_name("account.key")


class SocialError(RuntimeError):
    pass


class NoRedirect(request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def creator_key():
    try:
        key = game.PREFERENCES.with_name("creator.key").read_text(encoding="ascii").strip()
    except (OSError, UnicodeError):
        return ""
    return key if re.fullmatch(r"[A-Za-z0-9_-]{32,128}", key) else ""


def _call(url, endpoint, payload, token="", creator_key=""):
    body = json.dumps(payload).encode()
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if creator_key:
        headers["X-Creator-Key"] = creator_key
    try:
        with transfer(request.build_opener(NoRedirect).open, request.Request(url.rstrip("/") + endpoint, data=body,
                      headers=headers, method="POST"), timeout=5) as response:
            result = json.loads(transfer(response.read))
    except error.HTTPError as exc:
        with exc:
            try:
                details = json.loads(transfer(exc.read, 4096))
                message = details.get("error")
            except (OSError, ValueError, AttributeError):
                details, message = {}, None
        if endpoint in ("/register", "/nickname") and exc.code == 409:
            message = "Этот ник уже занят другим игроком"
        if endpoint in ("/register", "/nickname") and exc.code == 429:
            seconds = details.get("remaining_seconds")
            if type(seconds) is int and seconds >= 0:
                hours, minutes = divmod((seconds + 59) // 60, 60)
                message = f"Сменить ник можно 1 раз в 24 часа (осталось: {hours:02}:{minutes:02})"
        raise SocialError(message or f"HTTP {exc.code}") from exc
    except OSError as exc:
        raise ConnectionError(OFFLINE) from exc
    except ValueError as exc:
        raise SocialError("Некорректный ответ социального сервера.") from exc
    if not isinstance(result, dict) or "error" in result:
        raise SocialError(result.get("error", "Social service error") if isinstance(result, dict) else "Invalid response")
    return result


def load_account(path=ACCOUNT_FILE):
    if not path.exists():
        return {}
    value = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(value, dict) or not re.fullmatch("[0-9a-f]{64}", str(value.get("enrollment", ""))):
        raise SocialError("Invalid account.key")
    return value


def register(nickname, url=DEFAULT_URL, path=None, creator_key="", *, confirm=False):
    path = path or game.PREFERENCES.with_name("account.key")
    path.parent.mkdir(parents=True, exist_ok=True)
    if not path.exists():
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
            tmp.write(json.dumps({"enrollment": secrets.token_hex(32)}).encode())
        try:
            os.link(tmp.name, path)
        except FileExistsError:
            pass
        finally:
            os.unlink(tmp.name)
    account = load_account(path)
    if not account.get("account_token"):
        result = _call(url, "/register", {"nickname": nickname, "enrollment": account["enrollment"]},
                       creator_key=creator_key)
        account.update(account_token=result["account_token"], friend_code=result["friend_code"])
        game.atomic_write(path, json.dumps(account).encode())
    elif confirm:
        result = _call(url, "/nickname", {"nickname": nickname}, account["account_token"], creator_key)
    if confirm and result.get("nickname") != nickname:
        raise SocialError("Сервер не подтвердил ник.")
    return dict(account, nickname=nickname)


def heartbeat(account, status, server=None, room="", runner="", url=DEFAULT_URL, creator_key=""):
    return _call(url, "/heartbeat", {"status": status,
                                     "server": server, "room": room, "runner": runner},
                 account.get("account_token", ""), creator_key)


def confirm_nickname(name, url=DEFAULT_URL, path=None):
    register(name, url, path, creator_key=creator_key(), confirm=True)


def friends(account, url=DEFAULT_URL):
    return _call(url, "/friends", {}, account.get("account_token", ""))


def friend_request(account, code, url=DEFAULT_URL):
    return _call(url, "/friends/request", {"friend_code": code}, account.get("account_token", ""))


def accept_friend(account, code, url=DEFAULT_URL):
    return _call(url, "/friends/accept", {"friend_code": code}, account.get("account_token", ""))


def stats(creator_key, search="", url=DEFAULT_URL):
    return _call(url, "/stats", {"search": search}, creator_key=creator_key)

class Presence:
    """One writer owns the account and continues reporting while the launched process lives."""
    def __init__(self):
        self.lock = threading.Lock()
        self.wake = threading.Event()
        self.closed = False
        self.process = None
        self.session = (None, "", "")
        self.folder = None
        self.name = ""
        self.runner = ""
        self.account = {}
        self.problem = ""
        self.thread = None

    def update(self, name, runner):
        with self.lock:
            self.name, self.runner = name, runner
        if self.thread is None:
            self.thread = threading.Thread(target=self.run, name="social-presence", daemon=False)
            self.thread.start()
        self.wake.set()

    def launched(self, process, server, room, runner, folder):
        with self.lock:
            self.process, self.session = process, (server, room, runner)
            self.folder = folder
        self.wake.set()

    def share_room(self, code):
        with self.lock:
            server, _, runner = self.session
            if not server or not self.playing():
                return False
            self.session = server, code, runner
        self.wake.set()
        return True

    def close(self):
        with self.lock:
            self.closed = True
        self.wake.set()

    def playing(self):
        if self.process is None:
            return False
        if self.process.poll() is None:
            return True
        # Some Windows runner scripts hand off to a child executable and exit.
        names = {name.lower() for name in (*game.GAME_NAMES, "larp.exe", "vodka.exe", game.VODKA_LAUNCHER)}
        for proc in psutil.process_iter(["name", "exe"]):
            exe = proc.info["exe"]
            if exe and (proc.info["name"] or "").lower() in names and Path(exe).is_relative_to(self.folder):
                return True
        self.process = None
        return False

    def run(self):
        while True:
            self.wake.clear()
            with self.lock:
                playing = self.playing()
                name, closed = self.name, self.closed
                server, room, runner = self.session if playing else (None, "", self.runner)
            status = "in_game" if playing else "offline" if closed else "in_launcher"
            try:
                key = creator_key()
                account = register(name, creator_key=key)
                heartbeat(account, status, server, room, runner, creator_key=key)
                with self.lock:
                    self.account, self.problem = account, ""
            except (OSError, ValueError, SocialError, KeyError) as exc:
                with self.lock:
                    self.problem = str(exc)
            if closed and not playing:
                return
            self.wake.wait(30)
