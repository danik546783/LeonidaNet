import json
import math
import os
import queue
import sys
import threading
import webbrowser
from pathlib import Path
from tkinter import Canvas, StringVar, TclError, filedialog, messagebox
from urllib.parse import urlsplit

import customtkinter as ctk
from PIL import Image, ImageDraw

import game
import installer
import network


BG, SURFACE, CARD, LINE = "#0d0b14", "#14101F", "#171224", "#3B2667"
TEXT, MUTED, ACCENT = "#FFF8FD", "#C5B7D5", "#FF2A85"
PURPLE, CYAN = "#9D4EDD", "#2de2a6"
GREEN, YELLOW, RED = "#58E893", "#FFCE67", "#FF807D"
INVITE = "Play GTA 6 Multiplayer with LeonidaNet Launcher! Download & updates: https://t.me/nok01101"


def label(parent, text, size=14, color=TEXT, bold=False, **kwargs):
    return ctk.CTkLabel(parent, text=text, text_color=color, anchor="w",
                        font=("Roboto", size, "bold" if bold else "normal"), **kwargs)


def button(parent, text, command, primary=False, **kwargs):
    return ctk.CTkButton(parent, text=text, command=command, height=37, corner_radius=8,
                         fg_color=ACCENT if primary else "#271C39",
                         hover_color="#FF559F" if primary else LINE,
                         text_color=BG if primary else TEXT, font=("Roboto", 14, "bold"), **kwargs)


def footer_icon(key):
    art = Image.new("RGBA", (96, 96))
    pen = ImageDraw.Draw(art)
    if key == "telegram_url":
        pen.polygon([(5, 43), (91, 10), (75, 86), (48, 65), (34, 79), (31, 55)], fill="#2AABEE")
        pen.polygon([(31, 55), (77, 25), (41, 60), (34, 79)], fill="#BCEBFF")
    elif key == "discord_url":
        pen.polygon([(8, 64), (14, 43), (24, 23), (38, 19), (41, 25), (55, 25),
                     (58, 19), (72, 23), (82, 43), (88, 64), (79, 74), (64, 80),
                     (57, 69), (39, 69), (32, 80), (17, 74)], fill="#5865F2")
        for x in (32, 62):
            pen.ellipse((x-6, 42, x+6, 58), fill="#FFFFFF")
        pen.arc((27, 44, 69, 65), 35, 145, fill="#CED4FF", width=4)
    else:
        pen.ellipse((7, 7, 89, 89), fill="#FFC65B")
        pen.ellipse((14, 14, 82, 82), fill="#482345")
        pen.ellipse((23, 29, 49, 55), fill=ACCENT)
        pen.ellipse((47, 29, 73, 55), fill=ACCENT)
        pen.polygon([(24, 47), (72, 47), (48, 70)], fill=ACCENT)
    return ctk.CTkImage(light_image=art, dark_image=art, size=(21, 21))


class Coast(Canvas):
    """A small, scalable line drawing for the launcher masthead."""

    def __init__(self, parent):
        super().__init__(parent, background=BG, highlightthickness=0, width=228, height=72)
        self.bind("<Configure>", self.draw)

    def draw(self, event):
        self.delete("all")
        x, y = event.width / 228, event.height / 72
        self.create_oval(141*x, 7*y, 178*x, 44*y, fill=ACCENT, outline="")
        for stripe in (27, 32, 37, 42):
            self.create_rectangle(140*x, stripe*y, 179*x, (stripe+1.5)*y, fill=BG, outline="")
        for i, color in enumerate((CYAN, "#48A9CC", "#7176D5", PURPLE, "#763CB1", "#592D89", LINE)):
            points = []
            for t in range(0, 229, 3):
                ridge = 15 * math.exp(-((t - 69) / 42) ** 2) + 10 * math.sin(t / 32)
                points.extend((t*x, (40 + 4*i - ridge * (1 - i/9))*y))
            self.create_line(*points, fill=color, width=1.5)


class Launcher(ctk.CTk):
    def __init__(self, settings, start_services=True):
        super().__init__()
        self.title("LeonidaNet — GTA VI Co-Op Launcher")
        self.iconbitmap(str(Path(__file__).with_name("leonida.ico")))
        self.configure(fg_color=BG)
        self.geometry("960x700")
        self.minsize(790, 560)
        self.settings = settings
        self.links = dict(game.FOOTER_URLS)
        self.events = queue.Queue()
        self.pending_save = None
        self.busy = False
        self.closing = False
        self.pings = {}
        self.status_pending = False
        self.servers_live = None
        self.invite_reset = None
        self.asset = None
        self.controls = []
        self.cards = {}
        self.nickname = StringVar(self, value=settings["nickname"])
        self.folder = StringVar(self, value=settings["game_folder"])
        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=1)
        scroll = ctk.CTkScrollableFrame(self, fg_color=BG, corner_radius=0,
                                        scrollbar_button_color=LINE)
        scroll.grid(row=0, column=0, sticky="nsew")
        scroll.grid_columnconfigure(0, weight=1)
        content = ctk.CTkFrame(scroll, fg_color=BG)
        content.grid(row=0, column=0, padx=(30, 20), pady=(18, 12), sticky="ew")
        content.grid_columnconfigure(0, weight=1)

        mast = ctk.CTkFrame(content, fg_color=BG)
        mast.grid(row=0, column=0, sticky="ew", pady=(0, 16))
        mast.grid_columnconfigure(0, weight=1)
        label(mast, "LeonidaNet", 38, bold=True).grid(row=0, column=0, sticky="w")
        label(mast, "GTA VI Co-Op Launcher", 16, CYAN).grid(row=1, column=0, sticky="w")
        Coast(mast).grid(row=0, column=1, rowspan=2, sticky="e")
        self.banner = ctk.CTkFrame(mast, fg_color="#25182F", border_color=LINE, border_width=1, corner_radius=8)
        self.banner.grid_columnconfigure(1, weight=1)
        ctk.CTkFrame(self.banner, width=3, height=1, fg_color=ACCENT, corner_radius=1).grid(
            row=0, column=0, sticky="ns", padx=(11, 0), pady=8)
        self.banner_text = label(self.banner, "", 14, TEXT, wraplength=660, justify="left")
        self.banner_text.grid(row=0, column=1, sticky="ew", padx=12, pady=6)

        shell = content
        self.tabs = ctk.CTkTabview(shell, fg_color=BG, anchor="w")
        self.tabs.grid(row=1, column=0, sticky="ew")
        content = self.tabs.add("Play")
        content.grid_columnconfigure(0, weight=1)
        self.build_page(self.tabs.add("Install Build"))
        profile = ctk.CTkFrame(content, fg_color=SURFACE, corner_radius=12)
        profile.grid(row=1, column=0, sticky="ew")
        profile.grid_columnconfigure(1, weight=1)
        label(profile, "Player nickname", 13, MUTED, True).grid(row=0, column=0, sticky="w", padx=16, pady=(11, 0))
        label(profile, "Game folder", 13, MUTED, True).grid(row=0, column=1, sticky="w", padx=4, pady=(11, 0))
        opts = dict(height=36, fg_color=BG, border_color=LINE, text_color=TEXT, corner_radius=7)
        self.name_input = ctk.CTkEntry(profile, textvariable=self.nickname, width=154, **opts)
        self.name_input.grid(row=1, column=0, padx=(16, 10), pady=(2, 14), sticky="ew")
        self.controls.append(self.name_input)
        self.folder_input = ctk.CTkEntry(profile, textvariable=self.folder, state="readonly", **opts)
        self.folder_input.grid(row=1, column=1, padx=4, pady=(2, 14), sticky="ew")
        browse = button(profile, "Browse…", self.browse, width=84)
        browse.grid(row=1, column=2, padx=(4, 8), pady=(2, 14))
        self.controls.append(browse)
        self.refresh_btn = button(profile, "↻  Refresh", self.refresh, width=100)
        self.refresh_btn.grid(row=1, column=3, padx=(0, 16), pady=(2, 14))
        choose_exe = button(profile, "Settings · Game executable…", self.choose_executable)
        choose_exe.grid(row=2, column=0, columnspan=2, padx=16, pady=(0, 10), sticky="w")
        self.controls.append(choose_exe)
        presets = ctk.CTkFrame(profile, fg_color="transparent")
        presets.grid(row=2, column=1, columnspan=3, sticky="e", padx=16, pady=(0, 10))
        label(presets, "Larp Preset:", 13, MUTED, True).pack(side="left", padx=(0, 8))
        selector = ctk.CTkSegmentedButton(presets, values=list(game.LARP_PRESETS.values()),
                                          command=self.change_preset, height=28)
        selector.set(game.LARP_PRESETS[self.settings.get("larp_preset", "series-s")])
        selector.pack(side="left")
        self.controls.append(selector)

        label(content, "Relay servers", 23, bold=True).grid(row=2, column=0, sticky="w", pady=(20, 7))
        servers = ctk.CTkFrame(content, fg_color=BG)
        servers.grid(row=3, column=0, sticky="ew")
        for i, port in enumerate(game.PORTS):
            servers.grid_columnconfigure(i, weight=1, uniform="server")
            panel = ctk.CTkFrame(servers, fg_color=CARD, corner_radius=12, border_width=1, border_color=LINE)
            panel.grid(row=0, column=i, padx=(0 if i == 0 else 6, 0 if i == 2 else 6), sticky="nsew")
            panel.grid_columnconfigure(0, weight=1)
            label(panel, f"Server #{i + 1}", 20, bold=True).grid(row=0, column=0, padx=16, pady=(13, 0), sticky="w")
            label(panel, f"{game.HOST}:{port}", 13, MUTED).grid(row=1, column=0, padx=16, sticky="w")
            status = label(panel, "●   Checking…", 14, MUTED, True)
            status.grid(row=2, column=0, padx=16, pady=(6, 5), sticky="w")
            play = button(panel, "Play", lambda p=port: self.play(p))
            play.grid(row=3, column=0, padx=16, pady=(2, 15), sticky="ew")
            self.controls.append(play)
            self.cards[port] = status
        label(content, "In Menyoo’s Online menu, keep “Proximity Traffic & NPC Sync” off. "
              "Version 3.3.7 controls it in-game.", 13, MUTED, wraplength=690).grid(
                  row=4, column=0, sticky="w", pady=(7, 0))

        label(content, "Tools", 22, bold=True).grid(row=5, column=0, sticky="w", pady=(14, 6))
        tools = ctk.CTkFrame(content, fg_color=SURFACE, corner_radius=12)
        tools.grid(row=6, column=0, sticky="ew")
        for i, (name, action) in enumerate((("Play Offline (With Mod)", self.play), ("Clear DX12 Cache", self.clear),
                                              ("Force Close GTA", self.force_close))):
            tools.grid_columnconfigure(i, weight=1, uniform="tool")
            control = button(tools, name, action, primary=(i == 0))
            control.grid(row=0, column=i, sticky="ew", padx=(12 if i == 0 else 5, 12 if i == 2 else 5), pady=12)
            self.controls.append(control)
        self.notice = label(shell, "Install Menyoo from Install Build, then play offline or choose a relay server.", 14, MUTED, wraplength=700)
        self.notice.grid(row=7, column=0, sticky="w", pady=(8, 0))
        self.progress = ctk.CTkProgressBar(shell, height=5, progress_color=CYAN)
        self.progress.grid(row=8, column=0, sticky="ew", pady=6)
        self.progress.set(0)
        local = button(content, "Use local ZIP or folder…", self.local_install)
        local.grid(row=9, column=0, sticky="w")
        self.controls.append(local)

        footer = ctk.CTkFrame(self, fg_color=SURFACE, corner_radius=0)
        footer.grid(row=1, column=0, sticky="ew")
        footer.grid_columnconfigure(0, weight=1)
        self.version = label(footer, f"v{network.VERSION}  ·  Checking for updates…", 13, MUTED)
        self.version.grid(row=0, column=0, sticky="w", padx=(28, 4), pady=11)
        self.update_btn = button(footer, "Update", self.update_launcher, primary=True)
        self.invite_btn = button(footer, "Copy Invite", self.copy_invite, width=96)
        self.invite_btn.grid(row=0, column=2, padx=4, pady=8)
        for i, title in enumerate(("Telegram", "Discord", "Donate")):
            key = title.lower() + "_url"
            button(footer, title, lambda k=key: self.open_link(k), width=104,
                   image=footer_icon(key), compound="left").grid(
                       row=0, column=i+3, padx=(4, 18 if title == "Donate" else 4), pady=8)
        self.nickname.trace_add("write", self.name_changed)
        self.protocol("WM_DELETE_WINDOW", self.close)
        self.after(40, self.drain)
        if start_services:
            self.after(50, self.start)

    def build_page(self, page):
        page.grid_columnconfigure(1, weight=1)
        self.build_config = {}
        self.runners = {}
        self.builds = {}
        self.runner_menu = ctk.CTkOptionMenu(page, values=["Loading…"], command=self.choose_runner)
        self.build_menu = ctk.CTkOptionMenu(page, values=["Loading…"])
        for row, (caption, menu) in enumerate((("Runner", self.runner_menu), ("Build", self.build_menu))):
            label(page, caption).grid(row=row, column=0, sticky="w", padx=10)
            menu.grid(row=row, column=1, sticky="ew", pady=6)
            self.controls.append(menu)
        self.install_folder = StringVar(self)
        self.data_folder = StringVar(self)
        for row, (caption, var) in enumerate((("Install folder", self.install_folder),
                                              ("GTA game data folder", self.data_folder)), 2):
            label(page, caption).grid(row=row, column=0, sticky="w", padx=10)
            ctk.CTkEntry(page, textvariable=var, state="readonly").grid(row=row, column=1, sticky="ew")
            browse = button(page, "Browse…", lambda v=var, c=caption: self.pick_directory(v, c))
            browse.grid(row=row, column=2, padx=8, pady=6)
            self.controls.append(browse)
        action = button(page, "Download & Install Build + Menyoo", self.install_build, primary=True)
        action.grid(row=4, column=0, columnspan=3, pady=12)
        self.controls.append(action)
        manifest = Path(__file__).with_name("manifest.json")
        if manifest.is_file():
            self.set_links(json.loads(manifest.read_text(encoding="utf-8-sig")))

    def choose_runner(self, title):
        self.builds = {" · ".join(filter(None, (b["version"], b.get("platform")))): b
                       for b in self.runners[title]["builds"]}
        self.build_menu.configure(values=list(self.builds))
        self.build_menu.set(next(iter(self.builds)))

    def pick_directory(self, var, caption):
        path = filedialog.askdirectory(parent=self, title=caption, mustexist=True)
        if path:
            var.set(path)

    def install_build(self):
        title = self.runner_menu.get()
        build = self.builds.get(self.build_menu.get())
        dest, data = self.install_folder.get(), self.data_folder.get()
        if not build or not dest or not data:
            self.error("Select a runner build, install folder and GTA game data folder.")
            return
        if not self.save():
            return
        args = (title, build, dest, data, self.settings["nickname"],
                self.settings.get("relay_port", game.PORTS[0]), self.settings["larp_preset"], self.build_config)

        def update(result):
            message, fraction = result
            self.show(message)
            self.progress.set(fraction)

        def ready(folder):
            self.settings.pop("executable", None)
            self.folder.set(str(folder))
            self.tabs.set("Play")
            if self.save():
                update((f"{title} and Menyoo installed. Choose a relay server to play.", 1))

        self.progress.set(0)
        self.operation(f"Downloading {title}…", lambda: installer.install_build(
            *args, lambda msg, pct: self.events.put((update, (msg, pct)))), ready)

    def start(self):
        self.refresh()
        self.worker(network.manifest, self.set_links, lambda _: None)
        self.worker(lambda: network.latest(self.settings["github_repo"]), self.checked_update,
                    lambda e: self.version.configure(text=f"v{network.VERSION}  ·  Update check unavailable"))
        if not self.folder.get():
            preset = self.settings.get("larp_preset", "series-s")
            self.worker(lambda: game.detect_game(preset), self.detected)
        if not game.PREFERENCES.exists():
            self.save()

    def set_links(self, config):
        self.links.update({key: config[key] for key in game.FOOTER_URLS if key in config})
        runners = {r["title"]: r for r in config.get("runners", [])
                   if r.get("title") in ("Larp", "Darner") and r.get("builds")}
        if runners:
            self.build_config = config
            self.runners = runners
            title = self.runner_menu.get()
            title = title if title in runners else next(iter(runners))
            self.runner_menu.configure(values=list(runners))
            self.runner_menu.set(title)
            self.choose_runner(title)

    def worker(self, work, done, failed=None):
        def run():
            try:
                self.events.put((done, work()))
            except Exception as error:
                self.events.put((failed or self.error, str(error)))
        threading.Thread(target=run, daemon=True).start()

    def drain(self):
        while not self.events.empty():
            callback, result = self.events.get_nowait()
            callback(result)
            if self.closing and not self.busy:
                return
        self.after(40, self.drain)

    def open_link(self, key):
        url = self.links.get(key)
        try:
            if not isinstance(url, str):
                raise ValueError("This community link is currently unavailable.")
            url = url.strip()
            parts = urlsplit(url)
            if parts.scheme != "https" or not parts.hostname or any(c.isspace() for c in url):
                raise ValueError("This community link is currently unavailable.")
            try:
                if webbrowser.open(url):
                    return
            except (OSError, webbrowser.Error):
                if os.name != "nt":
                    raise
            if os.name == "nt":
                os.startfile(url)
            else:
                raise webbrowser.Error("No default browser is available.")
        except (ValueError, OSError, webbrowser.Error) as error:
            self.error(str(error))

    def copy_invite(self):
        try:
            self.clipboard_clear()
            self.clipboard_append(INVITE)
        except TclError as error:
            self.error(f"Couldn’t copy the invite: {error}")
            return
        if self.invite_reset is not None:
            self.after_cancel(self.invite_reset)
        self.invite_btn.configure(text="Copied!")
        self.invite_reset = self.after(1600, self.reset_invite)

    def reset_invite(self):
        self.invite_reset = None
        self.invite_btn.configure(text="Copy Invite")

    def show(self, text, color=CYAN):
        self.notice.configure(text=text, text_color=color)

    def error(self, text):
        self.show(text, RED)

    def name_changed(self, *_):
        if self.pending_save:
            self.after_cancel(self.pending_save)
        self.pending_save = self.after(400, lambda: self.save(sync=True))

    def save(self, sync=False):
        if self.pending_save:
            self.after_cancel(self.pending_save)
            self.pending_save = None
        try:
            name = game.nickname(self.nickname.get())
            self.settings.update(nickname=name, game_folder=self.folder.get())
            game.save_preferences(self.settings)
            if sync and self.folder.get():
                selected = self.locate_game()
                if (selected.mod_dir / game.INI).is_file():
                    game.patch_coop(selected, name)
        except (OSError, ValueError) as error:
            self.error(str(error))
            return False
        return True

    def change_preset(self, label):
        self.settings["larp_preset"] = next(key for key, value in game.LARP_PRESETS.items() if value == label)
        try:
            game.save_preferences(self.settings)
        except OSError as exc:
            self.error(str(exc))

    def locate_game(self):
        return game.locate(self.folder.get(), self.settings.get("executable", ""),
                           self.settings.get("larp_preset", "series-s"))

    def detected(self, selected):
        if selected and not self.folder.get():
            self.folder.set(str(selected.folder))
            self.save()

    def browse(self):
        path = filedialog.askdirectory(parent=self, title="Select game or runner folder", mustexist=True)
        if path:
            try:
                selected = game.locate(path, preset=self.settings.get("larp_preset", "series-s"))
                self.settings.pop("executable", None)
                self.folder.set(str(selected.folder))
                self.progress.set(0)
                if self.save(sync=True):
                    self.show("Game folder saved.")
            except (OSError, ValueError) as error:
                self.error(str(error))

    def choose_executable(self):
        path = filedialog.askopenfilename(parent=self, title="Choose the Windows game executable",
                                          initialdir=self.folder.get() or None,
                                          filetypes=[("Game executable or script", ("*.exe", "*.cmd", "*.bat"))])
        if path:
            exe = Path(path).resolve()
            folder = Path(self.folder.get()).resolve() if self.folder.get() else exe.parent
            if not exe.is_relative_to(folder):
                folder = exe.parent
            try:
                selected = game.locate(folder, exe)
                self.folder.set(str(selected.folder))
                self.settings["executable"] = str(exe)
                self.progress.set(0)
                if self.save():
                    self.show(f"Play will start {exe.name}.")
            except (ValueError, OSError) as exc:
                self.error(str(exc))

    def refresh(self):
        if self.refresh_btn.cget("state") == "disabled":
            return
        self.pings.clear()
        self.status_pending = True
        self.refresh_btn.configure(state="disabled", text="Checking…")
        for card in self.cards.values():
            card.configure(text="●   Checking…", text_color=MUTED)
        self.worker(network.launch_status, self.received_status, lambda _: self.received_status(("", None)))
        report = lambda port, ms: self.events.put((self.ping_result, (port, ms)))
        self.worker(lambda: network.refresh(report), lambda _: None, self.ping_error)

    def received_status(self, result):
        banner, self.servers_live = result
        self.status_pending = False
        if banner:
            self.banner_text.configure(text=banner)
            self.banner.grid(row=2, column=0, columnspan=2, sticky="ew", pady=(10, 0))
        else:
            self.banner.grid_remove()
        for port, ms in self.pings.items():
            if ms is None:
                self.render_ping(port, ms)
        self.finish_refresh_if_ready()

    def ping_error(self, text):
        for port in self.cards.keys() - self.pings.keys():
            self.ping_result((port, None))
        self.error(text)

    def ping_result(self, result):
        port, ms = result
        self.pings[port] = ms
        if ms is not None or not self.status_pending:
            self.render_ping(port, ms)
        self.finish_refresh_if_ready()

    def render_ping(self, port, ms):
        if ms is None:
            text, color = ("Scheduled", YELLOW) if self.servers_live is False else ("Offline", RED)
        else:
            text = f"{ms:.1f} ms"
            color = RED if ms > 150 else (YELLOW if ms >= 80 else GREEN)
        self.cards[port].configure(text=f"●   {text}", text_color=color)

    def finish_refresh_if_ready(self):
        if not self.status_pending and len(self.pings) == len(self.cards):
            self.refresh_btn.configure(state="normal", text="↻  Refresh")

    def busy_state(self, busy):
        self.busy = busy
        for control in [*self.controls, self.update_btn]:
            control.configure(state="disabled" if busy else "normal")

    def operation(self, message, work, done):
        if self.busy:
            return
        self.busy_state(True)
        self.show(message, MUTED)

        def finish(callback, result):
            self.busy_state(False)
            if self.closing:
                self.destroy()
            else:
                callback(result)
        self.worker(work, lambda r: finish(done, r), lambda e: finish(self.error, e))

    def selected(self):
        try:
            return self.locate_game()
        except (ValueError, OSError) as exc:
            self.error(str(exc))
            return None

    def play(self, port=None):
        selected = self.selected()
        if selected:
            try:
                if game.needs_data(selected):
                    data = filedialog.askdirectory(parent=self, mustexist=True,
                        title="Select GTA game data folder containing game_scarlett_master.exe")
                    if not data:
                        return
                    game.configure_data(selected.folder, data)
            except (ValueError, OSError) as exc:
                self.error(str(exc))
                return
            if port is not None:
                self.settings["relay_port"] = port
            if not self.save():
                return
            name = self.settings["nickname"]
            message = ("Game started offline with Menyoo." if port is None else
                       f"Game started. Open F7 → Online to use Server #{game.PORTS.index(port)+1}.")
            self.operation("Preparing Menyoo…", lambda: game.launch(selected, name, port),
                           lambda _: self.show(message))

    def local_install(self):
        choice = messagebox.askyesnocancel("Local Menyoo install", "Choose Yes for a ZIP or No for an extracted folder.", parent=self)
        if choice is None:
            return
        path = (filedialog.askopenfilename(parent=self, filetypes=[("Menyoo archive", "*.zip")]) if choice
                else filedialog.askdirectory(parent=self, title="Folder containing dxgi.dll"))
        if path:
            self.reinstall(Path(path))

    def reinstall(self, local=None):
        selected = self.selected()
        if not selected or not self.save():
            return
        name = self.settings["nickname"]
        port = self.settings.get("relay_port", game.PORTS[0])
        self.progress.set(0)

        def report(update):
            message, fraction = update
            self.show(message, MUTED)
            self.progress.set(fraction)

        def install():
            config = network.manifest() if local is None else {}
            self.events.put((self.set_links, config))
            return installer.install(selected, name, port, lambda msg, pct: self.events.put((report, (msg, pct))),
                                     config=config, local=local)

        def ready(backup):
            self.progress.set(1)
            self.show("Ready. Play offline or choose a relay server." + (f" Backup: {backup.name}" if backup else ""))

        self.operation("Preparing Menyoo download…" if local is None else "Reading local Menyoo files…", install, ready)

    def clear(self):
        selected = self.selected()
        if selected:
            self.operation("Clearing shader and pipeline caches…", lambda: game.clear_caches(selected),
                           self.cache_result)

    def cache_result(self, result):
        removed, skipped = result
        self.show(f"DX12 cache cleared. {removed} files removed, {skipped} entries skipped.")
        toast = ctk.CTkLabel(self, text="  ✓  Cache cleanup complete  ", fg_color=ACCENT, text_color=BG,
                             height=36, corner_radius=8, font=("Roboto", 14, "bold"))
        toast.place(relx=0.98, rely=0.03, anchor="ne")
        self.after(3500, toast.destroy)

    def force_close(self):
        try:
            selected = self.locate_game()
        except (ValueError, OSError):
            selected = None
        self.operation("Closing game processes…", lambda: game.force_close(selected),
                       lambda r: self.show(f"Closed {r[0]} game processes. Access denied for {r[1]}." if any(r)
                                           else "No matching game process is running."))

    def checked_update(self, result):
        self.asset, message = result
        if self.asset:
            self.version.configure(text=f"v{network.VERSION}")
            self.update_btn.configure(text=f"Update Available ({message})")
            self.update_btn.grid(row=0, column=1, padx=4)
        else:
            self.version.configure(text=f"v{network.VERSION}  ·  {message}")

    def update_launcher(self):
        if not getattr(sys, "frozen", False):
            self.error("Run LeonidaNet.exe to apply a launcher update.")
            return
        if not self.save():
            return

        def download():
            path = network.stage_update(self.asset, Path(sys.executable).parent)
            try:
                network.apply_update(path)
            except OSError:
                path.unlink(missing_ok=True)
                raise
        self.operation("Downloading launcher update…", download, lambda _: self.close())

    def close(self):
        if self.busy:
            # Keep the window alive until a file operation finishes.
            self.show("Finishing the current operation before closing…", MUTED)
            self.closing = True
        else:
            if self.pending_save:
                self.save(sync=True)
            self.closing = True
            self.destroy()


if __name__ == "__main__":
    ctk.set_appearance_mode("dark")
    if sys.argv[1:] == ["--self-test"]:
        from smoke import verify
        verify(Launcher)
    else:
        try:
            Launcher(game.preferences()).mainloop()
        except (OSError, ValueError) as error:
            messagebox.showerror("LeonidaNet", f"{error}\n\nPreferences: {game.PREFERENCES}")
