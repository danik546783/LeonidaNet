"""Friends and creator registry views for the launcher."""
from datetime import datetime
from pathlib import Path
import tkinter as tk
from tkinter import ttk

import customtkinter as ctk

import game
import social_client as api
from connection import OFFLINE


TRANSLATIONS = {
    "👥 Friends": "👥 Друзья", "Friends": "Друзья", "📊 Statistics": "📊 Статистика",
    "Statistics": "Статистика", "Invite code": "Код приглашения",
    "Invalid invite code": "Неверный код приглашения", "Invalid friend code": "Неверный код приглашения",
    "Send request": "Отправить заявку",
    "Incoming requests": "Входящие заявки", "Accept": "Принять", "Join": "Присоединиться",
    "No incoming requests": "Нет входящих заявок", "No friends yet": "Список друзей пуст",
    "offline": "Не в сети", "in_launcher": "В лаунчере", "in_game": "В игре",
    "Registered": "Регистрации", "Online now": "В сети", "In game": "В игре", "Hours played": "Часы игры",
    "Search players": "Поиск игроков", "Registered at": "Регистрация", "Last seen": "Был в сети",
    "Share current room": "Поделиться текущей комнатой", "Enter your six-character room code": "Введите шестизначный код комнаты",
    "Launch a relay game first": "Сначала запустите игру на релейном сервере",
    "Status": "Статус", "Connecting…": "Подключение…", "Request sent": "Заявка отправлена",
    "Account unavailable": "Аккаунт недоступен", "Refreshing…": "Обновление…"
}


class SocialView:
    def __init__(self, app):
        self.app = app
        self.presence = api.Presence()
        self.enabled = False
        self.pending = False
        self.creator_pending = False
        self.authorized_key = ""
        self.registry = []
        self.friend_code = tk.StringVar(app)
        self.search = tk.StringVar(app)
        self.search.trace_add("write", lambda *_: self.render_registry())
        page = app.pages["friends"]
        page.grid_columnconfigure(1, weight=1)
        for i, (caption, variable) in enumerate((("Player nickname", app.nickname), ("Invite code", self.friend_code))):
            app.label(page, caption).grid(row=i, column=0, padx=10, pady=6, sticky="w")
            entry = ctk.CTkEntry(page, textvariable=variable, state="readonly", fg_color="#09090F")
            entry.grid(row=i, column=1, padx=4, sticky="ew")
            if i:
                app.button(page, "Copy", lambda v=variable: self.copy(v.get()), width=68).grid(row=i, column=3, padx=5)
        self.target = ctk.CTkEntry(page, placeholder_text="LN-XXXXXX / AD-0000")
        self.target.grid(row=4, column=0, columnspan=2, sticky="ew", padx=10, pady=8)
        app.button(page, "Send request", lambda: self.action(api.friend_request, self.target.get())).grid(
            row=4, column=2, columnspan=2, padx=4)
        self.message = app.label(page, "Connecting…", 12)
        self.message.grid(row=5, column=0, columnspan=4, sticky="w", padx=10)
        self.listing = ctk.CTkFrame(page, fg_color="transparent")
        self.listing.grid(row=6, column=0, columnspan=4, sticky="ew", padx=10, pady=8)

        room_row = ctk.CTkFrame(page, fg_color="transparent")
        room_row.grid(row=7, column=0, columnspan=4, sticky="w", padx=10, pady=8)
        self.room = ctk.CTkEntry(room_row, width=110, placeholder_text="ABC-123")
        self.room.pack(side="left", padx=(0, 6))
        app.button(room_row, "Share current room", self.share_room).pack(side="left")

    def share_room(self):
        code = game.room_code(self.room.get().strip())
        if not code:
            self.app.set_text(self.message, "Enter your six-character room code")
        elif self.presence.share_room(code):
            self.room.delete(0, "end")
            self.app.set_text(self.message, code)
        else:
            self.app.set_text(self.message, "Launch a relay game first")

    current_key = staticmethod(api.creator_key)

    def copy(self, value):
        if value:
            self.app.clipboard_clear()
            self.app.clipboard_append(value)

    def start(self):
        self.enabled = True
        self.sync()
        self.tick()

    def sync(self):
        if self.enabled and self.app.settings["nickname"]:
            folder = self.app.folder.get()
            runner = ""
            if folder:
                root = Path(folder)
                if (root / "bin/larp.exe").is_file() or (root / "larp.exe").is_file():
                    runner = "Larp"
                elif any((root / n).is_file() for n in game.VODKA):
                    runner = "Vodka"
            self.presence.update(self.app.settings["nickname"], runner)

    def tick(self):
        self.verify_creator()
        self.refresh()
        self.app.after(30000, self.tick)

    def verify_creator(self):
        key = api.creator_key()
        if self.authorized_key and self.authorized_key != key:
            self.set_creator("")
        if not key or self.creator_pending:
            return
        self.creator_pending = True

        def done(valid):
            self.creator_pending = False
            self.set_creator(key if valid and key == api.creator_key() else "")

        self.app.worker(lambda: api._call(api.DEFAULT_URL, "/creator/verify", {}, creator_key=key).get("authorized"),
                        done, lambda _: done(False))

    def set_creator(self, key):
        app = self.app
        if key == self.authorized_key:
            return
        self.authorized_key = key
        if not key:
            if app.active_page == "stats":
                app.navigate("friends")
            app.navigation.pop("stats").destroy()
            app.pages.pop("stats").destroy()
            self.registry = []
            return
        app.add_stats_navigation()
        page = app.pages["stats"]
        summary = ctk.CTkFrame(page, fg_color="transparent")
        summary.pack(fill="x", padx=6, pady=8)
        self.metrics = []
        for i, title in enumerate(("Registered", "Online now", "In game", "Hours played")):
            summary.grid_columnconfigure(i, weight=1, uniform="metric")
            card = ctk.CTkFrame(summary, fg_color="#161426", border_width=1, border_color="#2A2540")
            card.grid(row=0, column=i, padx=3, sticky="ew")
            app.label(card, title, 13).pack()
            value = app.label(card, "—", 22, bold=True)
            value.pack()
            self.metrics.append(value)
        self.runners = app.label(page, "")
        self.runners.pack(anchor="w", padx=10)
        app.label(page, "Search players").pack(anchor="w", padx=10)
        search = ctk.CTkEntry(page, textvariable=self.search)
        search.pack(fill="x", padx=10, pady=4)

        style = ttk.Style(page)
        style.configure("Registry.Treeview", background="#161426", fieldbackground="#161426",
                        foreground="#F5F2FA", rowheight=27)
        cols = ("Player nickname", "Invite code", "Registered at", "Last seen", "Hours played", "Status")
        table = tk.Frame(page, bg="#161426")
        table.pack(fill="both", expand=True, padx=10, pady=8)
        self.table = ttk.Treeview(table, columns=cols, show="headings", style="Registry.Treeview")
        for col in cols:
            self.table.column(col, width=98, minwidth=60, stretch=True)
        scroll = ttk.Scrollbar(table, command=self.table.yview)
        scroll.pack(side="right", fill="y")
        self.table.configure(yscrollcommand=scroll.set)
        self.table.pack(fill="both", expand=True)
        self.render_registry()

    def render_registry(self):
        if not self.authorized_key:
            return
        for col in self.table["columns"]:
            self.table.heading(col, text=self.app.tr(col))
        self.table.delete(*self.table.get_children())
        term = self.search.get().strip().casefold()
        for row in self.registry:
            if term in (row["nickname"] + " " + row["friend_code"]).casefold():
                dates = [datetime.fromtimestamp(row[k]).strftime("%Y-%m-%d %H:%M") for k in ("registered_at", "last_seen")]
                self.table.insert("", "end", values=(row["nickname"], row["friend_code"], *dates,
                                                     f'{row["hours_played"]:.2f}', self.app.tr(row["status"])))

    def refresh(self):
        if not self.enabled:
            return
        if self.authorized_key and self.authorized_key != api.creator_key():
            self.set_creator("")
        with self.presence.lock:
            account = self.presence.account
            problem = self.presence.problem
        self.friend_code.set(account.get("friend_code", ""))
        page = self.app.active_page
        if self.pending or page not in ("friends", "stats"):
            return
        if page == "friends" and not account:
            if self.app.offline_name and not self.app.settings["nickname"]:
                problem = OFFLINE
            self.app.set_text(self.message, problem or "Connecting…")
            if not problem:
                self.app.after(2000, self.retry_account)
            return
        self.pending = True
        key = self.authorized_key

        def done(data):
            self.pending = False
            if page != self.app.active_page:
                self.refresh()
                return
            if page == "friends":
                self.app.set_text(self.message, "")
                self.render_friends(data)
            elif key == api.creator_key() and key == self.authorized_key and key:
                summary = data["summary"]
                for label, value in zip(self.metrics, (summary["registered"], summary["in_launcher"] + summary["in_game"],
                                                       summary["in_game"], f'{summary["hours_played"]:.2f}')):
                    label.configure(text=value)
                self.runners.configure(text="   ·   ".join(f"{r}  {n}" for r, n in summary["runners"].items()))
                self.registry = data["players"]
                self.render_registry()

        def failed(message):
            self.pending = False
            if page == "stats" and self.authorized_key:
                self.set_creator("")
            self.app.set_text(self.message, str(message))
        self.app.worker(lambda: api.stats(key) if page == "stats" else api.friends(account), done, failed)

    def retry_account(self):
        if self.app.active_page == "friends" and not self.friend_code.get():
            self.refresh()

    def action(self, fn, code):
        with self.presence.lock:
            account = self.presence.account
            problem = self.presence.problem
        if not account:
            if self.app.offline_name and not self.app.settings["nickname"]:
                problem = OFFLINE
            self.app.set_text(self.message, problem or "Account unavailable")
            return
        def done(_):
            self.target.delete(0, "end")
            self.refresh()
            self.app.show("Request sent" if fn is api.friend_request else "✓")
        self.app.worker(lambda: fn(account, code.strip().upper()), done,
                        lambda msg: self.app.set_text(self.message, msg))

    def render_friends(self, data):
        app = self.app
        for child in self.listing.winfo_children():
            child.destroy()
        for group, heading, empty in (("incoming", "Incoming requests", "No incoming requests"),
                                      ("friends", "Friends", "No friends yet")):
            app.label(self.listing, heading, 17, bold=True).pack(anchor="w", pady=6)
            if not data[group]:
                app.label(self.listing, empty, 13).pack(anchor="w")
            for player in data[group]:
                row = ctk.CTkFrame(self.listing, fg_color="#161426")
                row.pack(fill="x", pady=2)
                text = player["nickname"] + "   " + player["friend_code"]
                if group == "incoming":
                    action = app.button(row, "Accept", lambda c=player["friend_code"]: self.action(api.accept_friend, c))
                else:
                    text += "   " + app.tr(player["status"])
                    if player["server"]:
                        text += f'   #{player["server"]}   {player["room"]}'
                    action = app.button(row, "Join", lambda p=player: self.join(p))
                    if not player["server"] or not player["room"]:
                        action.configure(state="disabled")
                app.label(row, text, 13).pack(side="left", padx=8)
                action.pack(side="right", padx=4, pady=4)

    def join(self, player):
        relay = next((r for r in self.app.relays if r.host == game.HOST and r.port == 27018 + player["server"]), None)
        code = game.room_code(player["room"])
        if relay and code:
            self.app.play(relay, room=code)
