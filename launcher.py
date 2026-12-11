import configparser
import json
from concurrent.futures import CancelledError
import os
import queue
import re
from weakref import WeakKeyDictionary
import sys
import threading
import time
import webbrowser
from pathlib import Path
from tkinter import StringVar, TclError, filedialog, ttk
from urllib.parse import urlsplit

import customtkinter as ctk
from PIL import Image, ImageDraw, ImageFilter

import game
import installer
import network
from modals import Modal, RequiredModal, selection_list


# Nexus-style palette: deep dark background, elevated cards, crisp 1px outlines.
BG, SURFACE, CARD, LINE = "#0C0E14", "#131620", "#131620", "#282E40"
TEXT, MUTED, ACCENT = "#F2F4FB", "#8A93B2", "#FF2E93"
CYAN = "#00F0FF"
GREEN, YELLOW, RED = "#35E08A", "#FFC24B", "#FF4D6D"
HOVER, TRAY = CYAN, "#181C28"  # cyan hover glow; recessed control tray
PINK = "#FF2E93"
OUTLINE = LINE  # 1px outlined-button border in every state
SIDEBAR_BG = "#0A0C11"
VERSION = "3.0.0"
INVITE = "Play GTA 6 Multiplayer with LeonidaNet Launcher! Download & updates: https://t.me/nok01101"


PRESET_HINT = "Series S — 8–12 GB VRAM (recommended)\nSeries X — 16+ GB VRAM"
SUPPORT_MESSAGE = "Support the author to expand servers and improve the service!"
DONATE_CAPTION = "Donate on DonationAlerts"
DONATE_BUTTON = "Донат"
VPN_HINT = "Best speed: download with a VPN enabled."
INSTALL_HINT = "Choose a base folder to see the final installation path. Larp loads Menyoo from its bin folder."
DATA_HINT = "Select the unpacked base game folder (with game_scarlett_master.exe and .rpf files)."
CACHE_HINT = "Clears the shader cache after crashes"
NVIDIA_HINT = "Fixes crash 0x887A0005 on NVIDIA cards"
NAV_PAGES = (("play", "▶ Play"), ("install", "⬇ Install builds"), ("settings", "⚙ Settings"))

TEST_BANNER = "These are test servers — ping will improve in the future • @nok01101"
RU = {
    "Settings": "Настройки",
    "Game & Servers": "Игра и Серверы",
    "▶ Play": "▶ Играть",
    "⬇ Install builds": "⬇ Установка сборок",
    "⚙ Settings": "⚙ Настройки",
    "Nicknames can contain up to 23 characters. Latin letters only.": "Длина ника — до 23 символов. Только латиница.",
    "Welcome to LeonidaNet": "Добро пожаловать в LeonidaNet",
    "Choose your nickname to start.": "Выберите ник, чтобы начать.",
    "Save nickname": "Сохранить ник",
    "Fast spawn at Jason’s house": "Быстрый спавн дома у Джейсона",
    "On first use, existing saves are backed up before the bundled slots are installed.": "При первом запуске лаунчер сохранит резервную копию профиля и установит готовые слоты.",
    "Sound when the selected server gains its first player": "Звук при появлении первого игрока на выбранном сервере",
    "After launch": "После запуска",
    "Keep open": "Оставить открытым", "Minimize": "Свернуть", "Close": "Закрыть",
    "Clear shader / pipeline cache": "Очистить кэш шейдеров / пайплайнов",
    "Copy": "Копировать", "Room: {}": "Комната: {}", "Rooms: {}": "Комнаты: {}", "Room code copied.": "Код комнаты скопирован.",
    "Paste the copied code in F7 → Online → Join by Room Code.": "Вставьте код в F7 → Online → Join by Room Code.",
    "Use A-Z, a-z, 0-9, _, -, [ or ] in your nickname.": "Используйте в нике A-Z, a-z, 0-9, _, -, [ или ].",
    "Nicknames can contain up to 23 characters.": "Длина ника — до 23 символов.",
    "This staff nickname or prefix requires the local creator key.": "Для этого ника или префикса нужен локальный ключ создателя.",
    TEST_BANNER: "Это тестовые серверы — в будущем пинг будет лучше • @nok01101",
    "Online": "В сети",
    "No ping reply": "Нет ответа",
    "Checking ping…": "Проверка связи…",
    "Players: {}/15 ({}s)": "Игроки: {}/15 ({} с)",
    "Players: {}/15": "Игроки: {}/15",
    "Cancel": "Отмена",
    "Stop": "Остановить",
    "Download stopped": "Загрузка остановлена",
    VPN_HINT: "Лучше всего скачивать с включённым VPN.",
    "Select": "Выбрать",
    "Up": "Вверх",
    "Select an existing folder or matching file.": "Выберите существующую папку или файл подходящего типа.",
    "Play": "Играть",
    "Install Build": "Установка сборки",
    "GTA VI Co-Op Launcher": "Лаунчер совместной игры GTA VI",
    "Player nickname": "Ник игрока",
    "Game folder": "Папка игры",
    "Browse…": "Обзор…",
    "Settings · Game executable…": "Выбрать файл запуска…",
    "Larp Preset:": "Профиль Larp:",
    "Relay servers": "Релейные серверы",
    "Server #{}": "Сервер №{}",
    "●   Checking…": "●   Проверка…",
    "Checking…": "Проверка…",
    "Tools": "Инструменты",
    "NVIDIA VRAM Fix": "Настроить VRAM NVIDIA",
    "Applying NVIDIA VRAM Fix…": "Настройка видеопамяти NVIDIA…",
    "NVIDIA VRAM Fix applied ({} MB).": "Видеопамять NVIDIA настроена ({} МБ).",
    "Select the Larp folder containing bin/larp.exe.": "Выберите папку Larp с файлом bin/larp.exe.",
    "Choose Series S or Series X for the Larp preset.": "Выберите профиль Larp Series S или Series X.",
    "NVIDIA VRAM Fix timed out.": "Время ожидания настройки видеопамяти NVIDIA истекло.",
    "NVIDIA VRAM Fix failed (exit code {}).": "Не удалось настроить видеопамять NVIDIA (код выхода {}).",
    "NVIDIA VRAM Fix was not applied. Retry from Tools.": "Настройку видеопамяти NVIDIA применить не удалось. Повторите попытку в разделе «Инструменты».",
    "Play Offline (With Mod)": "Играть оффлайн (с модом)",
    "Clear DX12 Cache": "Очистить кэш DX12",
    "Force Close GTA": "Закрыть GTA",
    "Install Menyoo from Install Build, then play offline or choose a relay server.": "Установите Menyoo на вкладке «Установка сборки», затем играйте оффлайн или выберите релейный сервер.",
    "Import Settings (.ini)": "Импорт настроек (.ini)",
    "Choose a separate preset file.": "Выберите отдельный файл для профиля.",
    SUPPORT_MESSAGE: "Поддержите автора для расширения серверов и улучшения сервиса!",
    DONATE_CAPTION: "Поддержать на DonationAlerts",
    "Settings imported.": "Настройки импортированы.",
    "Invalid settings profile.": "Некорректный профиль настроек.",
    PRESET_HINT: "Series S — 8–12 ГБ VRAM (рекомендуется)\nSeries X — 16+ ГБ VRAM",
    INSTALL_HINT: "Выберите базовую папку, чтобы увидеть полный путь установки. Larp загружает Menyoo из папки bin.",
    "Select a runner first.": "Сначала выберите среду запуска.",
    DATA_HINT: "Укажите папку с распакованной игрой (где лежит game_scarlett_master.exe и .rpf).",
    CACHE_HINT: "Очищает кэш шейдеров при вылетах",
    NVIDIA_HINT: "Устраняет вылет 0x887A0005 на картах NVIDIA",
    "Checking for updates…": "Поиск обновлений…",
    "Update check unavailable": "Не удалось проверить обновления",
    "Up to date": "Установлена последняя версия",
    "Update": "Обновить",
    "Copy Invite": "Скопировать приглашение",
    "Copied!": "Скопировано!",
    "Donate": "Поддержать",
    "Loading…": "Загрузка…",
    "Runner": "Среда запуска",
    "Build": "Сборка",
    "Install folder": "Папка установки",
    "GTA game data folder": "Папка с данными GTA",
    "Install Runner (Larp / Vodka)": "Установить сборку (Larp / Vodka)",
    "Install Menyoo DX12 Mod": "Установить мод Menyoo DX12",
    "Install selected components": "Установить выбранные компоненты",
    "Select at least one component to install.": "Выберите хотя бы один компонент для установки.",
    "Choose the install folder.": "Выберите папку установки.",
    "Runner installed ({}).": "Сборка установлена ({}).",
    "Menyoo DX12 installed.": "Мод Menyoo DX12 установлен.",
    "Select a runner build, install folder and GTA game data folder.": "Выберите сборку, папку установки и папку с данными GTA.",
    "This community link is currently unavailable.": "Ссылка на сообщество сейчас недоступна.",
    "No default browser is available.": "Браузер по умолчанию недоступен.",
    "Select game or runner folder": "Выберите папку игры или среды запуска",
    "Game folder saved.": "Папка игры сохранена.",
    "Choose the Windows game executable": "Выберите файл запуска игры для Windows",
    "Game executable or script": "Файл запуска или скрипт",
    "Select GTA game data folder containing game_scarlett_master.exe": "Выберите папку с данными GTA, содержащую game_scarlett_master.exe",
    "Game started offline with Menyoo.": "Игра запущена оффлайн с Menyoo.",
    "Preparing Menyoo…": "Подготовка Menyoo…",
    "Local Menyoo install": "Локальная установка Menyoo",
    "Choose Yes for a ZIP or No for an extracted folder.": "Нажмите «Да», чтобы выбрать ZIP, или «Нет», чтобы выбрать распакованную папку.",
    "Menyoo archive": "Архив Menyoo",
    "Folder containing dxgi.dll": "Папка с файлом dxgi.dll",
    "Ready. Play offline or choose a relay server.": "Готово. Играйте оффлайн или выберите релейный сервер.",
    "Preparing Menyoo download…": "Подготовка к загрузке Menyoo…",
    "Reading local Menyoo files…": "Чтение локальных файлов Menyoo…",
    "Clearing shader and pipeline caches…": "Очистка кэша шейдеров и конвейеров…",
    "  ✓  Cache cleanup complete  ": "  ✓  Кэш очищен  ",
    "Closing game processes…": "Завершение процессов игры…",
    "No matching game process is running.": "Активные процессы игры не найдены.",
    "Run LeonidaNet.exe to apply a launcher update.": "Запустите LeonidaNet.exe для обновления лаунчера.",
    "Downloading launcher update…": "Загрузка обновления лаунчера…",
    "In Menyoo’s Online menu, keep “Proximity Traffic & NPC Sync” off. Version 3.6.0 controls it in-game.": "В меню Online в Menyoo оставьте «Proximity Traffic & NPC Sync» выключенным. В версии 3.6.0 этот параметр меняется в игре.",
    "{} and Menyoo installed. Choose a relay server to play.": "{} и Menyoo установлены. Выберите релейный сервер для игры.",
    "Downloading {}…": "Загрузка {}…",
    "Couldn’t copy the invite: {}": "Не удалось скопировать приглашение: {}",
    "Play will start {}.": "Для запуска выбран файл {}.",
    "●   Scheduled": "●   По расписанию",
    "●   Offline": "●   Не в сети",
    "●   {} ms": "●   {} мс",
    "Game started. Open F7 → Online to use Server #{}.": "Игра запущена. Для подключения к серверу №{} откройте F7 → Online.",
    "Ready. Play offline or choose a relay server. Backup: {}": "Готово. Играйте оффлайн или выберите релейный сервер. Резервная копия: {}",
    "DX12 cache cleared. {} files removed, {} entries skipped.": "Кэш DX12 очищен. Удалено файлов: {}. Пропущено: {}.",
    "Closed {} game processes. Access denied for {}.": "Завершено процессов игры: {}. Отказано в доступе: {}.",
    "Update to {} available": "Доступно обновление {} — Обновить",
    "Enter nickname": "Введите ник",
    "Select a folder": "Выберите папку",
}
PATTERNS = [(re.compile("(.*?)".join(re.escape(part) for part in key.split("{}")), re.S), value)
            for key, value in RU.items() if "{}" in key]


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


def header_logo():
    with Image.open(Path(__file__).resolve().parent / "assets" / "logo.png") as source:
        # The palms and sun sit above the wordmark, which the header already supplies.
        art = source.crop((0, 64, 1024, 672)).convert("RGBA")
    mask = Image.new("L", art.size)
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, 984, 579), radius=64, fill=255)
    art.putalpha(mask.filter(ImageFilter.GaussianBlur(16)))
    return ctk.CTkImage(light_image=art, dark_image=art, size=(128, 76))


class ModalOptionMenu(ctk.CTkOptionMenu):
    def __init__(self, parent, caption, **options):
        super().__init__(parent, **options)
        self.caption = caption

    def _open_dropdown_menu(self):
        root = self.winfo_toplevel()
        popup = Modal(root)
        values = self.cget("values")
        ttk.Label(popup, text=root.tr(self.caption)).pack(anchor="w", padx=12, pady=8)
        items = selection_list(popup, min(len(values), 10))
        items.insert("end", *values)
        if self.get() in values:
            index = values.index(self.get())
            items.selection_set(index)
            items.activate(index)
            items.see(index)

        def choose(event=None):
            selection = items.curselection()
            if selection:
                value = items.get(selection[0])
                popup.destroy()
                if value in self.cget("values"):
                    self._dropdown_callback(value)

        items.bind("<ButtonRelease-1>", choose)
        items.bind("<Return>", choose)
        ttk.Button(popup, text=root.tr("Cancel"), command=popup.destroy).pack(pady=8)
        popup.show()
        items.focus_set()


RELEASE_POLL_MS = 600_000  # Auto-update: GitHub release polling interval for new runner builds.


def build_key(build):
    """Deduplication key for a runner build: version + graphics platform."""
    return (str(build.get("version", "")).strip(), str(build.get("platform", "")).strip().casefold())


class Launcher(ctk.CTk):
    def label(self, parent, text, size=14, color=TEXT, bold=False, **kwargs):
        kwargs.setdefault("fg_color", "transparent")
        widget = ctk.CTkLabel(parent, text=text, text_color=color, anchor="w",
                            font=("Roboto", size, "bold" if bold else "normal"), **kwargs)
        self.set_text(widget, text)
        return widget


    def button(self, parent, text, command, primary=False, **kwargs):
        kwargs.setdefault("height", 37)
        kwargs.setdefault("corner_radius", 8)
        kwargs.setdefault("font", ("Roboto", 14, "bold"))
        kwargs.setdefault("fg_color", ACCENT if primary else TRAY)
        kwargs.setdefault("hover_color", HOVER if primary else "#2A3148")
        kwargs.setdefault("text_color", BG if primary else TEXT)
        widget = ctk.CTkButton(parent, text=text, command=command, **kwargs)
        self.set_text(widget, text)
        return widget


    def tr(self, text):
        if self.language == "ru":
            if text in RU:
                return RU[text]
            if "\n" in text:
                return "\n".join(self.tr(line) for line in text.split("\n"))
            if "  ·  " in text:
                prefix, status = text.split("  ·  ", 1)
                return prefix + "  ·  " + self.tr(status)
            for pattern, translation in PATTERNS:
                match = pattern.fullmatch(text)
                if match:
                    return translation.format(*match.groups())
        return text

    def set_text(self, widget, text, **options):
        self.captions[widget] = text
        widget.configure(text=self.tr(text), **options)

    def apply_language(self):
        self.title("LeonidaNet — " + self.tr("GTA VI Co-Op Launcher"))
        for widget, text in self.captions.items():
            widget.configure(text=self.tr(text))
        for menu in (self.runner_menu, self.build_menu):
            if menu.get() in ("Loading…", RU["Loading…"]):
                placeholder = self.tr("Loading…")
                menu.configure(values=[placeholder])
                menu.set(placeholder)
        self.language_button.set(self.language.upper())

    def switch_language(self, value):
        old = self.language
        active = self.tabs.get()
        self.language = self.settings["language"] = value.lower()
        for key in ("Game & Servers", "Install Build", "Settings"):
            previous = RU[key] if old == "ru" else key
            current = self.tr(key)
            if previous != current:
                self.tabs.rename(previous, current)
            if previous == active:
                selected = current
        self.tabs.set(selected)
        self.apply_language()
        try:
            game.save_preferences(self.settings)
        except OSError as exc:
            self.error(str(exc))

    def __init__(self, settings, start_services=True):
        super().__init__()
        self.title("LeonidaNet — GTA VI Co-Op Launcher")
        self.iconbitmap(default=str(Path(__file__).resolve().with_name("leonida.ico")))
        self.configure(fg_color=BG)
        self.geometry("960x700")
        self.minsize(790, 560)
        self.settings = settings
        self.language = settings["language"] = "en" if settings.get("language") == "en" else "ru"
        self.captions = WeakKeyDictionary()
        self.links = dict(game.FOOTER_URLS)
        self.events = queue.Queue()
        self.pending_save = None
        self.busy = False
        self.shutdown = threading.Event()
        self.download_cancel = None
        self.pings = {}
        self.rooms = {}
        self.last_counts = {}
        self.direct = {}
        self.poll_id = 0
        self.room_widgets = {}
        self.status_pending = False
        self.servers_live = None
        self.invite_reset = None
        self.asset = None
        self.controls = []
        self.cards = {}
        self.panels = {}
        self.room_flash = None
        self.nickname = StringVar(self, value=settings["nickname"])
        self.folder = StringVar(self, value=settings["game_folder"])
        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=1)
        scroll = ctk.CTkScrollableFrame(self, fg_color=BG, corner_radius=0,
                                        scrollbar_button_color=LINE)
        scroll.grid(row=0, column=0, sticky="nsew")
        scroll.grid_columnconfigure(0, weight=1)
        content = ctk.CTkFrame(scroll, fg_color=BG)
        content.grid(row=0, column=0, padx=(26, 22), pady=(16, 10), sticky="ew")
        content.grid_columnconfigure(0, weight=1)

        mast = ctk.CTkFrame(content, fg_color=SURFACE, corner_radius=14, border_width=1, border_color=LINE)
        mast.grid(row=0, column=0, sticky="ew")
        mast.grid_columnconfigure(1, weight=1)
        self.header_art = ctk.CTkLabel(mast, text="", image=header_logo(), fg_color="transparent")
        self.header_art.grid(row=0, column=0, rowspan=3, padx=(16, 12), pady=14)
        self.label(mast, "LeonidaNet", 34, bold=True).grid(row=0, column=1, sticky="sw", padx=(2, 0), pady=(14, 2))
        self.label(mast, "GTA VI Co-Op Launcher", 15, CYAN).grid(row=1, column=1, sticky="nw", padx=2)
        # Version badge: recessed chip, restyled by checked_update() during auto-update.
        self.version = self.label(mast, f"v{network.VERSION}  ·  Checking for updates…", 12, CYAN, bold=True,
                                  fg_color=TRAY, corner_radius=10, height=24)
        self.version.grid(row=2, column=1, sticky="w", padx=2, pady=(4, 12))
        self.update_btn = self.button(mast, "Update", self.update_launcher, primary=True)
        self.update_btn.grid(row=2, column=2, sticky="e", padx=(8, 16), pady=(0, 12))
        self.update_btn.grid_remove()
        self.language_button = ctk.CTkSegmentedButton(mast, values=["EN", "RU"], command=self.switch_language,
                                                      width=76, height=26, dynamic_resizing=False,
                                                      fg_color="#10131C", selected_color=ACCENT,
                                                      selected_hover_color=HOVER, unselected_color=TRAY,
                                                      unselected_hover_color="#2A3148")
        self.language_button.grid(row=0, column=2, rowspan=2, sticky="ne", padx=(8, 16), pady=14)

        self.banner = ctk.CTkFrame(content, fg_color="#161226", border_color=LINE, border_width=1, corner_radius=10)
        self.banner.grid_columnconfigure(1, weight=1)
        ctk.CTkFrame(self.banner, width=3, height=1, fg_color=ACCENT, corner_radius=1).grid(
            row=0, column=0, sticky="ns", padx=(11, 0), pady=8)
        self.banner_text = self.label(self.banner, "", 13, TEXT, wraplength=690, justify="left")
        self.banner_text.grid(row=0, column=1, sticky="ew", padx=12, pady=7)

        shell = content
        self.tabs = ctk.CTkTabview(shell, fg_color=BG, anchor="w", corner_radius=12,
                                   segmented_button_fg_color="#10131C",
                                   segmented_button_selected_color=ACCENT,
                                   segmented_button_selected_hover_color=HOVER,
                                   segmented_button_unselected_color=TRAY,
                                   segmented_button_unselected_hover_color="#2A3148",
                                   text_color=TEXT, text_color_disabled=MUTED)
        self.tabs.grid(row=1, column=0, sticky="ew", pady=(8, 0))
        content = self.tabs.add(self.tr("Game & Servers"))
        content.grid_columnconfigure(0, weight=1)
        self.build_page(self.tabs.add(self.tr("Install Build")))
        self.settings_page(self.tabs.add(self.tr("Settings")))
        profile = ctk.CTkFrame(content, fg_color=SURFACE, corner_radius=12, border_width=1, border_color=LINE)
        profile.grid(row=1, column=0, sticky="ew")
        profile.grid_columnconfigure(1, weight=1)
        nick_head = ctk.CTkFrame(profile, fg_color="transparent")
        nick_head.grid(row=0, column=0, sticky="w", padx=16, pady=(11, 0))
        self.label(nick_head, "Player nickname", 13, MUTED, True).pack(side="left")
        # Creator badge: visible only when the local creator key unlocks staff nicknames.
        self.creator_badge = ctk.CTkLabel(nick_head, text="Creator", fg_color=ACCENT, text_color=BG,
                                          corner_radius=8, height=20, font=("Roboto", 11, "bold"),
                                          padx=8, cursor="hand2")
        self.creator_badge.pack(side="left", padx=(8, 0))
        if not game.PREFERENCES.with_name("creator.key").is_file():
            self.creator_badge.pack_forget()
        self.label(profile, "Game folder", 13, MUTED, True).grid(row=0, column=1, sticky="w", padx=4, pady=(11, 0))
        opts = dict(height=36, fg_color=BG, border_color=LINE, text_color=TEXT, corner_radius=8)
        self.name_input = ctk.CTkEntry(profile, textvariable=self.nickname, width=154, **opts)
        self.name_input.grid(row=1, column=0, padx=(16, 10), pady=(2, 14), sticky="ew")
        self.name_input.bind("<FocusOut>", lambda _: self.save(sync=True) if self.pending_save else None)
        self.controls.append(self.name_input)
        self.folder_input = ctk.CTkEntry(profile, textvariable=self.folder, state="readonly", **opts)
        self.folder_input.grid(row=1, column=1, padx=4, pady=(2, 14), sticky="ew")
        browse = self.button(profile, "Browse…", self.browse, width=196)
        browse.grid(row=1, column=2, padx=(4, 16), pady=(2, 14), sticky="ew")
        self.controls.append(browse)
        choose_exe = self.button(profile, "Settings · Game executable…", self.choose_executable)
        choose_exe.grid(row=2, column=0, columnspan=2, padx=16, pady=(0, 10), sticky="w")
        self.controls.append(choose_exe)
        presets = ctk.CTkFrame(profile, fg_color="transparent")
        presets.grid(row=3, column=0, columnspan=4, sticky="w", padx=16, pady=(0, 10))
        self.label(presets, "Larp Preset:", 13, MUTED, True).pack(side="left", padx=(0, 8))
        selector = ctk.CTkSegmentedButton(presets, values=list(game.LARP_PRESETS.values()),
                                          command=self.change_preset, height=28)
        selector.set(game.LARP_PRESETS[self.settings.get("larp_preset", "series-s")])
        selector.pack(side="left")
        self.label(presets, PRESET_HINT, 12, MUTED, wraplength=340, justify="left").pack(side="left", padx=10)
        self.controls.append(selector)

        relay_header = ctk.CTkFrame(content, fg_color="transparent")
        relay_header.grid(row=2, column=0, sticky="w", pady=(20, 7))
        self.label(relay_header, "Relay servers", 23, bold=True).pack(side="left")
        self.refresh_btn = self.button(relay_header, "↻", self.refresh, width=32)
        self.refresh_btn.configure(height=32)
        self.refresh_btn.pack(side="left", padx=(8, 0))
        self.server_container = content
        self.relays = game.parse_relays(self.build_config) or game.DEFAULT_RELAYS
        self.relay_buttons = []
        self.draw_relays()
        self.label(content, "In Menyoo’s Online menu, keep “Proximity Traffic & NPC Sync” off. "
              "Version 3.6.0 controls it in-game.", 13, MUTED, wraplength=690).grid(
                  row=4, column=0, sticky="w", pady=(7, 0))

        self.label(content, "Tools", 22, bold=True).grid(row=5, column=0, sticky="w", pady=(14, 6))
        tools = ctk.CTkFrame(content, fg_color=SURFACE, corner_radius=12, border_width=1, border_color=LINE)
        tools.grid(row=6, column=0, sticky="ew")
        for i, (name, action, hint) in enumerate((("Play Offline (With Mod)", self.play, None),
                ("Force Close GTA", self.force_close, None), ("NVIDIA VRAM Fix", self.nvidia_fix, NVIDIA_HINT),
                ("Clear DX12 Cache", self.clear, CACHE_HINT))):
            row, column = divmod(i, 2)
            tools.grid_columnconfigure(column, weight=1, uniform="tool")
            control = self.button(tools, name, action, primary=(i == 0))
            control.grid(row=row, column=column, sticky="ew", padx=10, pady=(8, 4))
            if hint:
                self.label(tools, hint, 12, MUTED, wraplength=275, justify="left").grid(
                    row=2, column=column, sticky="nw", padx=12, pady=(0, 8))
            self.controls.append(control)
        self.notice = self.label(shell, "Install Menyoo from Install Build, then play offline or choose a relay server.", 14, MUTED, wraplength=700)
        self.notice.grid(row=7, column=0, sticky="w", pady=(8, 0))
        bar_row = ctk.CTkFrame(shell, fg_color="transparent")
        bar_row.grid(row=8, column=0, sticky="ew", pady=(6, 0))
        bar_row.grid_columnconfigure(0, weight=1)
        self.progress = ctk.CTkProgressBar(bar_row, height=6, fg_color=TRAY, corner_radius=3,
                                           progress_color=CYAN)
        self.progress.grid(row=0, column=0, sticky="ew", padx=(0, 10))
        self.progress.set(0)
        self.cancel_btn = self.button(bar_row, "Stop", self.stop_download, width=150,
                                      fg_color=RED, hover_color="#FF7A90", text_color=BG)
        self.cancel_btn.grid(row=0, column=1)
        self.cancel_btn.grid_remove()
        self.vpn_hint = self.label(shell, VPN_HINT, 12, MUTED)
        self.vpn_hint.grid(row=9, column=0, sticky="w", pady=(2, 6))
        button = self.button(content, "Import Settings (.ini)", self.import_profile)
        button.grid(row=7, column=0, sticky="w", pady=(8, 0))
        self.controls.append(button)
        archive_btn = self.button(content, "Menyoo archive", self.choose_archive)
        archive_btn.grid(row=7, column=0, sticky="e", pady=(8, 0))
        self.controls.append(archive_btn)

        footer = ctk.CTkFrame(self, fg_color=SURFACE, corner_radius=0, border_width=1, border_color=LINE)
        footer.grid(row=1, column=0, sticky="ew")
        footer.grid_columnconfigure(0, weight=1)
        self.invite_btn = self.button(footer, "Copy Invite", self.copy_invite, width=96)
        self.invite_btn.grid(row=0, column=0, sticky="w", padx=(28, 4), pady=8)
        for i, title in enumerate(("Telegram", "Discord", "Donate")):
            key = title.lower() + "_url"
            action = self.support_popup if title == "Donate" else lambda k=key: self.open_link(k)
            self.button(footer, title, action, width=104,
                   image=footer_icon(key), compound="left").grid(
                       row=0, column=i+1, padx=(4, 18 if title == "Donate" else 4), pady=8)
        self.apply_language()
        self.nickname.trace_add("write", self.name_changed)
        self.protocol("WM_DELETE_WINDOW", self.close)
        self.after(40, self.drain)
        self.update_idletasks()
        self.after(150, self.startup_support)
        if start_services:
            self.after(50, self.start)

    def settings_page(self, page):
        def persist(key, value):
            self.settings[key] = value
            try:
                game.save_preferences(self.settings)
            except OSError as exc:
                self.error(str(exc))

        for key, label in (("fast_spawn", "Fast spawn at Jason’s house"),
                           ("notify_players", "Sound when the selected server gains its first player")):
            var = StringVar(self, value="on" if self.settings.get(key) is True else "off")
            switch = ctk.CTkSwitch(page, variable=var, onvalue="on", offvalue="off",
                                   fg_color=TRAY, progress_color=ACCENT, button_color=TEXT,
                                   text_color=TEXT,
                                   command=lambda k=key, v=var: persist(k, v.get() == "on"))
            self.set_text(switch, label)
            switch.pack(anchor="w", padx=12, pady=8)
            if key == "fast_spawn":
                self.label(page, "On first use, existing saves are backed up before the bundled slots are installed.",
                           12, MUTED).pack(anchor="w", padx=12)
        self.label(page, "After launch", bold=True).pack(anchor="w", padx=12, pady=(16, 4))
        mode = StringVar(self, value=self.settings.get("after_launch", "keep"))
        for key, label in (("keep", "Keep open"), ("minimize", "Minimize"), ("close", "Close")):
            radio = ctk.CTkRadioButton(page, variable=mode, value=key, fg_color=ACCENT,
                                       border_color=LINE, hover_color="#2A3148", text_color=TEXT,
                                       command=lambda: persist("after_launch", mode.get()))
            self.set_text(radio, label)
            radio.pack(anchor="w", padx=12, pady=4)
        clear = self.button(page, "Clear shader / pipeline cache", lambda: self.clear(build_only=True))
        clear.pack(anchor="w", padx=12, pady=16)
        self.controls.append(clear)

    def startup_support(self):
        if not self.winfo_viewable() or self.grab_current():
            self.after(150, self.startup_support)
            return
        self.support_popup()

    def support_popup(self):
        popup = Modal(self, bg=LINE)
        popup.title(self.tr("Donate"))
        body = ctk.CTkFrame(popup, fg_color=SURFACE, corner_radius=0)
        body.pack(fill="both", expand=True, padx=1, pady=1)
        close = ctk.CTkButton(body, text="✕", width=32, height=28, fg_color="transparent",
                              hover_color=LINE, text_color=TEXT, command=popup.destroy)
        close.pack(anchor="e", padx=5, pady=(4, 0))
        ctk.CTkLabel(body, text=self.tr(SUPPORT_MESSAGE), font=("Roboto", 16, "bold"),
                     text_color=TEXT, wraplength=315, justify="center").pack(padx=24, pady=(2, 16))

        def donate():
            popup.destroy()
            self.open_link("donate_url")

        ctk.CTkButton(body, text=self.tr(DONATE_CAPTION), command=donate, height=37, fg_color=ACCENT,
                      hover_color=HOVER, text_color=BG, font=("Roboto", 14, "bold")).pack(padx=24, pady=(0, 20))
        popup.show()

    def build_page(self, page):
        page.grid_columnconfigure(1, weight=1)
        self.build_config = {}
        self.runners = {}
        self.builds = {}
        self.runner_menu = ModalOptionMenu(page, "Runner", values=["Loading…"], command=self.choose_runner,
                                           fg_color=TRAY, button_color="#2A3148", button_hover_color="#343C58",
                                           text_color=TEXT, dropdown_fg_color=CARD)
        self.build_menu = ModalOptionMenu(page, "Build", values=["Loading…"],
                                          fg_color=TRAY, button_color="#2A3148", button_hover_color="#343C58",
                                          text_color=TEXT, dropdown_fg_color=CARD)
        for row, (caption, menu) in enumerate((("Runner", self.runner_menu), ("Build", self.build_menu))):
            self.label(page, caption).grid(row=row, column=0, sticky="w", padx=10)
            menu.grid(row=row, column=1, sticky="ew", pady=6)
            self.controls.append(menu)
        self.install_folder = StringVar(self)
        self.install_target = StringVar(self)
        self.data_folder = StringVar(self)
        for row, caption, var, hint in ((2, "Install folder", self.install_folder, INSTALL_HINT),
                                        (4, "GTA game data folder", self.data_folder, DATA_HINT)):
            self.label(page, caption).grid(row=row, column=0, sticky="w", padx=10)
            display = self.install_target if var is self.install_folder else var
            ctk.CTkEntry(page, textvariable=display, state="readonly", fg_color=BG, border_color=LINE,
                         text_color=TEXT, height=36, corner_radius=8).grid(row=row, column=1, sticky="ew")
            browse = self.button(page, "Browse…", lambda v=var, c=caption: self.pick_directory(v, c))
            browse.grid(row=row, column=2, padx=8, pady=6)
            self.label(page, hint, 13, MUTED, wraplength=650, justify="left").grid(
                row=row + 1, column=0, columnspan=3, sticky="w", padx=10, pady=(0, 8))
            self.controls.append(browse)
        self.runner_check = ctk.CTkCheckBox(page, text="", command=self.update_install_target,
                                            fg_color=TRAY, hover_color="#2A3148", border_color=LINE,
                                            text_color=TEXT)
        self.mod_check = ctk.CTkCheckBox(page, text="", fg_color=TRAY, hover_color="#2A3148",
                                         border_color=LINE, text_color=TEXT)
        for row, (check, caption) in enumerate(((self.runner_check, "Install Runner (Larp / Vodka)"),
                                               (self.mod_check, "Install Menyoo DX12 Mod")), 6):
            self.set_text(check, caption)
            check.select()
            check.grid(row=row, column=0, columnspan=3, sticky="w", padx=10, pady=4)
            self.controls.append(check)
        action = self.button(page, "Install selected components", self.install_build, primary=True)
        action.grid(row=8, column=0, columnspan=3, pady=12)
        self.controls.append(action)
        self.install_folder.trace_add("write", self.update_install_target)
        manifest = Path(__file__).with_name("manifest.json")
        if manifest.is_file():
            self.set_links(json.loads(manifest.read_text(encoding="utf-8-sig")))

    def choose_runner(self, title, keep=None):
        self.builds = {" · ".join(filter(None, (b["version"], b.get("platform")))): b
                       for b in self.runners[title]["builds"]}
        self.build_menu.configure(values=list(self.builds))
        self.build_menu.set(keep if keep in self.builds else next(iter(self.builds)))
        self.update_install_target()

    def update_install_target(self, *_):
        base = self.install_folder.get()
        try:
            target = installer.build_folder(base, self.runner_menu.get(), install_runner=self.runner_check.get())
        except (OSError, ValueError) as error:
            self.install_target.set(self.tr(str(error)) if base else "")
        else:
            self.install_target.set(str(target))

    def dialog_options(self, caption, directory):
        folder = Path(directory) if directory else Path.home()
        return dict(parent=self, title=self.tr(caption),
                    initialdir=str(folder if folder.is_dir() else Path.home()))

    def pick_directory(self, var, caption):
        path = filedialog.askdirectory(**self.dialog_options(caption, var.get()), mustexist=True)
        if path:
            var.set(path)

    def install_build(self):
        runner, mod = bool(self.runner_check.get()), bool(self.mod_check.get())
        if not (runner or mod):
            self.error("Select at least one component to install.")
            return
        title = self.runner_menu.get()
        build = self.builds.get(self.build_menu.get())
        dest, data = self.install_folder.get(), self.data_folder.get()
        if not dest:
            self.error("Choose the install folder.")
            return
        if runner and (not build or not data):
            self.error("Select a runner build, install folder and GTA game data folder.")
            return
        try:
            target = installer.build_folder(dest, title, install_runner=runner)
        except (ValueError, OSError) as error:
            self.error(str(error))
            return
        if not self.save():
            return
        preset = self.settings.get("larp_preset", "series-s")
        args = (title, build, dest, data, self.settings["nickname"],
                self.preferred_relay(), preset, self.build_config)

        def update(result):
            message, fraction = result
            self.show(f"{message}\n{target}")
            self.progress.set(fraction)

        fast_spawn = self.settings.get("fast_spawn") is True

        def install():
            def report(message, fraction):
                self.post_result(update, (message, fraction))

            folder = installer.install_build(*args, report, install_runner=runner, install_mod=mod,
                                             fast_spawn=fast_spawn, cancel=self.download_cancel)
            if runner and mod:
                message = f"{title} and Menyoo installed. Choose a relay server to play."
            elif runner:
                message = f"Runner installed ({title})."
            else:
                message = "Menyoo DX12 installed."
            if runner and title == "Larp":
                report("Applying NVIDIA VRAM Fix…", 1)
                try:
                    mb = game.apply_nvidia_profile(folder, preset)
                except (OSError, ValueError, RuntimeError) as error:
                    return folder, f"{message}\nNVIDIA VRAM Fix was not applied. Retry from Tools.\n{error}", YELLOW
                message += f"\nNVIDIA VRAM Fix applied ({mb} MB)."
            return folder, message, CYAN

        def ready(result):
            folder, message, color = result
            if runner or Path(self.folder.get()) != folder:
                self.settings.pop("executable", None)
            self.folder.set(str(folder))
            self.tabs.set(self.tr("Game & Servers"))
            if self.save():
                self.progress.set(1)
                self.show(message, color)

        self.progress.set(0)
        message = f"Downloading {title}…" if runner else "Preparing Menyoo download…"
        self.operation(f"{message}\n{target}", install, ready, cancellable=True)

    def start(self):
        self.poll_direct()
        self.refresh(check_update=True)
        self.after(30000, self.poll_servers)
        self.after(RELEASE_POLL_MS, self.poll_releases)
        if not self.folder.get():
            preset = self.settings.get("larp_preset", "series-s")
            self.worker(lambda: game.detect_game(preset), self.detected)
        if not game.PREFERENCES.exists():
            self.save()

    def poll_direct(self):
        self.poll_id += 1
        seq = self.poll_id
        for relay in self.relays:
            self.worker(lambda r=relay: network.direct_status(r, seq),
                        lambda sample, r=relay: self.direct_result(r, seq, sample))
            # Also bound DNS delays and ignore results from expired probes.
            self.after(1900, lambda r=relay: self.direct_result(r, seq, None))
        self.after(2000, self.poll_direct)

    def direct_result(self, relay, seq, sample):
        if relay not in self.cards:
            return
        last, misses, seen, count, rooms = self.direct.get(relay.address, (0, 0, 0, None, ()))
        if seq <= last:
            return
        if sample is None:
            misses += 1
        else:
            count, rooms = sample
            misses, seen = 0, time.monotonic()
        self.direct[relay.address] = seq, misses, seen, count, rooms
        self.render_room(relay)
        self.render_ping(relay, self.pings.get(relay))

    def direct_view(self, relay):
        _, misses, seen, count, rooms = self.direct.get(relay.address, (0, 0, 0, None, ()))
        age = int(time.monotonic() - seen)
        if count is None or misses >= 3 or age >= 8:
            return None, (), ""
        return count, rooms, f" ({age}s)" if misses else ""

    def poll_servers(self):
        self.refresh(reload_manifest=False)
        self.after(30000, self.poll_servers)

    def poll_releases(self):
        """Auto-update: fetch newly published runner releases from GitHub.

        New builds are added to the runner menus on top; older builds are kept.
        """
        def fetch():
            return {title: network.runner_releases(repo, title)
                    for title, repo in installer.RUNNER_REPOS.items()}

        self.worker(fetch, self.merge_releases, lambda _: None)
        self.after(RELEASE_POLL_MS, self.poll_releases)

    def merge_releases(self, feeds):
        if self.shutdown.is_set():
            return
        changed = False
        for title, builds in (feeds or {}).items():
            runner = self.runners.get(title)
            if not runner or not builds:
                continue
            known = {build_key(b) for b in runner["builds"]}
            extra = [b for b in builds if build_key(b) not in known]
            if extra:
                runner["builds"] = [*extra, *runner["builds"]]  # newest first
                changed = True
        if changed:
            self.set_links({})

    def set_links(self, config):
        if "mod_zip_url" in config:
            self.build_config = config
        self.links.update({key: config[key] for key in game.FOOTER_URLS if key in config})
        incoming = {}
        for runner in config.get("runners") or ():
            if not isinstance(runner, dict):
                continue
            title = runner.get("title")
            builds = [build for build in runner.get("builds") or () if isinstance(build, dict)
                      and installer.runner_url_ok(title, build.get("url", ""))]
            if title in ("Larp", "Vodka") and builds:
                incoming[title] = {**runner, "builds": builds}
        # A stale remote feed must never drop the bundled runners or inject
        # invalid build URLs. Validated incoming builds merge by version +
        # platform: known builds refresh their URLs, new builds are added and
        # existing older builds are kept (auto-update without removals).
        if incoming:
            self.build_config = config
            runners = dict(self.runners)
            for title, runner in incoming.items():
                current = runners.get(title)
                if current is None:
                    runners[title] = runner
                    continue
                builds = list(current["builds"])
                index = {build_key(b): i for i, b in enumerate(builds)}
                for build in runner["builds"]:
                    key = build_key(build)
                    if key in index:
                        refresh = dict(build)
                        if not refresh.get("fallback_url") and builds[index[key]].get("fallback_url"):
                            refresh["fallback_url"] = builds[index[key]]["fallback_url"]
                        builds[index[key]] = refresh
                    else:
                        index[key] = len(builds)
                        builds.append(build)
                runners[title] = {**current, "builds": builds}
            self.runners = runners
        if self.runners:
            title = self.runner_menu.get()
            title = title if title in self.runners else next(iter(self.runners))
            self.runner_menu.configure(values=list(self.runners))
            self.runner_menu.set(title)
            self.choose_runner(title, keep=self.build_menu.get())

    def post_result(self, callback, result):
        if self.shutdown.is_set():
            raise CancelledError()
        self.events.put((callback, result))

    def worker(self, work, done, failed=None):
        def run():
            if self.shutdown.is_set():
                return
            try:
                self.post_result(done, work())
            except CancelledError:
                return
            except installer.DownloadCancelled as error:
                # Keep the exception type so operations can report a user cancel.
                if not self.shutdown.is_set():
                    self.events.put((failed or self.error, error))
            except Exception as error:
                if not self.shutdown.is_set():
                    self.events.put((failed or self.error, str(error)))
        threading.Thread(target=run, daemon=True).start()

    def drain(self):
        # Yield to Tk between batches of download progress events.
        for _ in range(24):
            try:
                callback, result = self.events.get_nowait()
            except queue.Empty:
                break
            callback(result)
            if self.shutdown.is_set():
                return
        self.after(40, self.drain)

    def open_link(self, key):
        self.open_url(self.links.get(key))

    def open_url(self, url):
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
        self.set_text(self.invite_btn, "Copied!")
        self.invite_reset = self.after(1600, self.reset_invite)

    def reset_invite(self):
        self.invite_reset = None
        self.set_text(self.invite_btn, "Copy Invite")

    def show(self, text, color=CYAN):
        self.set_text(self.notice, text, text_color=color)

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
        path = filedialog.askdirectory(**self.dialog_options("Select game or runner folder", self.folder.get()),
                                       mustexist=True)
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
        path = filedialog.askopenfilename(
            **self.dialog_options("Choose the Windows game executable", self.folder.get()),
            filetypes=[("Windows", ("*.exe", "*.cmd", "*.bat"))])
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

    def draw_relays(self):
        if self.cards:
            self.servers.destroy()
            self.cards.clear()
            self.room_widgets.clear()
            self.relay_buttons.clear()
            self.panels.clear()
        servers = self.servers = ctk.CTkFrame(self.server_container, fg_color=BG)
        servers.grid(row=3, column=0, sticky="ew")
        for i, relay in enumerate(self.relays):
            column = i % 3
            servers.grid_columnconfigure(column, weight=1, uniform="server")
            panel = ctk.CTkFrame(servers, fg_color=CARD, corner_radius=12, border_width=1, border_color=LINE)
            panel.grid(row=i // 3, column=column, padx=4, pady=2, sticky="nsew")
            panel.grid_columnconfigure(0, weight=1)
            self.label(panel, relay.name, 20, bold=True).grid(row=0, column=0, padx=16, pady=(13, 0), sticky="w")
            self.label(panel, relay.address, 13, MUTED).grid(row=1, column=0, padx=16, sticky="w")
            status = self.label(panel, "●   Checking…\nPlayers: —/15", 14, MUTED, True)
            status.grid(row=2, column=0, padx=16, pady=(6, 5), sticky="w")
            play = self.button(panel, "Play", lambda r=relay: self.play(r), primary=True)
            room = self.label(panel, "", 14, CYAN, wraplength=205, justify="left")
            room.grid(row=3, column=0, padx=16, sticky="w")
            # The room code itself is clickable: it copies to the clipboard like the Copy button.
            room.bind("<Button-1>", lambda _event, r=relay: self.copy_room(r))
            copy = self.button(panel, "Copy", lambda r=relay: self.copy_room(r))
            copy.grid(row=4, column=0, padx=16, pady=2, sticky="ew")
            self.room_widgets[relay] = room, copy
            self.render_room(relay)
            play.grid(row=5, column=0, padx=16, pady=(2, 15), sticky="ew")
            self.relay_buttons.append(play)
            play.configure(state="disabled" if self.busy else "normal")
            self.cards[relay] = status
            self.panels[relay] = panel

    def active_codes(self, relay):
        if self.poll_id:
            return self.direct_view(relay)[1]
        codes = self.rooms.get(relay.address, (None, None))[0]
        if codes is None:
            return (relay.room_code,) if relay.room_code else ()
        return codes

    def active_code(self, relay):
        return next(iter(self.active_codes(relay)), "")

    def render_room(self, relay):
        label, copy = self.room_widgets[relay]
        codes = self.active_codes(relay)
        title = "Rooms" if len(codes) > 1 else "Room"
        self.set_text(label, f"{title}: {', '.join(codes) or '—'}")
        copy.configure(state="normal" if codes else "disabled")
        label.configure(cursor="hand2" if codes else "arrow")

    def copy_room(self, relay):
        code = self.active_code(relay)
        if code:
            try:
                self.clipboard_clear()
                self.clipboard_append(code)
                self.show("Room code copied.")
                # Brief confirmation: flash the room code green, then restore it.
                label = self.room_widgets[relay][0]
                if self.room_flash is not None:
                    self.after_cancel(self.room_flash)
                label.configure(text_color=GREEN)
                self.room_flash = self.after(1400, lambda: label.configure(text_color=CYAN))
                return True
            except TclError as exc:
                self.error(str(exc))
        return False

    def preferred_relay(self):
        return next((r for r in self.relays if r.host == self.settings.get("relay_host")
                     and r.port == self.settings.get("relay_port")), self.relays[0])

    def refresh(self, check_update=False, *, reload_manifest=True):
        if self.refresh_btn.cget("state") == "disabled":
            return
        self.pings.clear()
        self.status_pending = True
        self.refresh_btn.configure(state="disabled")
        if not self.poll_id:
            for card in self.cards.values():
                self.set_text(card, "●   Checking…\nPlayers: —/15", text_color=MUTED)
        url = self.settings.get("status_url") or self.build_config.get("status_url") or network.STATUS_URL
        self.worker(lambda: network.launch_status(url), self.received_status,
                    lambda _: self.received_status(("", None, {})))
        if check_update:
            self.worker(lambda: network.latest(self.settings.get("github_repo", game.DEFAULT_REPO)), self.checked_update,
                        lambda error: self.set_text(self.version, f"v{network.VERSION}  ·  {error}"))
        if reload_manifest:
            self.worker(network.manifest, self.refresh_relays, lambda _: self.refresh_relays({}))
        else:
            self.refresh_relays({})

    def refresh_relays(self, config):
        self.set_links(config)
        relays = game.parse_relays(config) or self.relays
        if relays != self.relays:
            self.relays = relays
            self.draw_relays()
        report = lambda port, ms: self.post_result(self.ping_result, (port, ms))
        self.worker(lambda: network.refresh(report, relays), lambda _: None, self.ping_error)

    def received_status(self, result):
        banner, self.servers_live, self.rooms = result
        self.status_pending = False
        self.set_text(self.banner_text, banner or TEST_BANNER)
        self.banner.grid(row=2, column=0, columnspan=2, sticky="ew", pady=(10, 0))
        for relay in self.cards:
            self.render_room(relay)
            self.render_ping(relay, self.pings.get(relay))
        self.finish_refresh_if_ready()

    def ping_error(self, text):
        for port in self.cards.keys() - self.pings.keys():
            self.ping_result((port, None))
        self.error(text)

    def ping_result(self, result):
        port, ms = result
        self.pings[port] = ms
        if not self.status_pending or ms is not None:
            self.render_ping(port, ms)
        self.finish_refresh_if_ready()

    def render_ping(self, port, result):
        ms = result[0] if result is not None else None
        observed = None if self.status_pending else self.rooms.get(port.address, (None, None))[1]
        count = observed if observed is not None else (result[1] if result else None)
        age = ""
        if self.poll_id:
            observed, _, age = self.direct_view(port)
            count = observed
        if count is None:
            count = "—"
        if not self.status_pending:
            previous = self.last_counts.get(port.address)
            self.last_counts[port.address] = observed
            if (previous == 0 and observed and port == self.preferred_relay()
                    and self.settings.get("notify_players") is True):
                self.bell()
        if port not in self.pings:
            text, color = self.tr("Checking ping…"), MUTED
        elif ms is None and observed:
            text, color = self.tr("No ping reply"), YELLOW
        elif ms is None:
            text, color = ("Scheduled", YELLOW) if self.servers_live is False else ("Offline", RED)
        else:
            text = self.tr("Online") + " · " + self.tr(f"●   {ms:.1f} ms").removeprefix("●   ")
            color = RED if ms > 150 else (YELLOW if ms >= 80 else GREEN)
        panel = self.panels.get(port)
        if panel is not None:
            # Vice Neon Night: neon-pink border marks rooms that already have players.
            panel.configure(border_color=ACCENT if isinstance(count, int) and count >= 1 else LINE)
        self.set_text(self.cards[port], f"●   {text}\nPlayers: {count}/15{age}", text_color=color)

    def finish_refresh_if_ready(self):
        if not self.status_pending and len(self.pings) == len(self.cards):
            self.refresh_btn.configure(state="normal")

    def busy_state(self, busy):
        self.busy = busy
        for control in [*self.controls, *self.relay_buttons, self.update_btn]:
            control.configure(state="disabled" if busy else "normal")

    def operation(self, message, work, done, cancellable=False):
        if self.busy:
            return
        self.download_cancel = threading.Event() if cancellable else None
        if cancellable:
            self.set_text(self.cancel_btn, "Stop")
            self.cancel_btn.configure(state="normal")
            self.cancel_btn.grid()
        self.busy_state(True)
        self.show(message, MUTED)

        def finish(callback, result):
            self.busy_state(False)
            self.end_download()
            callback(result)

        def fail(error):
            self.busy_state(False)
            self.end_download()
            if isinstance(error, installer.DownloadCancelled):
                self.progress.set(0)
                self.show("Download stopped", YELLOW)
            else:
                self.error(error)
        self.worker(work, lambda r: finish(done, r), fail)

    def end_download(self):
        self.download_cancel = None
        self.cancel_btn.grid_remove()

    def stop_download(self):
        """Abort the running download at its next chunk boundary."""
        cancel = self.download_cancel
        if cancel is None:
            return
        cancel.set()
        self.cancel_btn.configure(state="disabled")

    def selected(self):
        try:
            return self.locate_game()
        except (ValueError, OSError) as exc:
            self.error(str(exc))
            return None

    def play(self, relay=None):
        if self.busy:
            return
        if isinstance(relay, int):
            relay = game.legacy_relay(relay)
        if relay is not None:
            self.settings["relay_port"] = relay.port
            self.settings["relay_host"] = relay.host
        if not self.save():
            return
        name = self.settings["nickname"]
        selected = self.selected()
        if selected:
            try:
                if game.needs_data(selected):
                    data = filedialog.askdirectory(**self.dialog_options(
                        "Select GTA game data folder containing game_scarlett_master.exe", self.data_folder.get()),
                        mustexist=True)
                    if not data:
                        return
                    game.configure_data(selected.folder, data)
            except (ValueError, OSError) as exc:
                self.error(str(exc))
                return
            message = ("Game started offline with Menyoo." if relay is None else
                       f"Game started. Open F7 → Online to use {relay.name}.")
            if relay and self.active_code(relay):
                if not self.copy_room(relay):
                    return
                message += "\nPaste the copied code in F7 → Online → Join by Room Code."
            fast_spawn = self.settings.get("fast_spawn") is True

            def started(_):
                self.show(message)
                mode = self.settings.get("after_launch")
                if mode == "minimize":
                    self.iconify()
                elif mode == "close":
                    self.close()
            self.operation("Preparing Menyoo…", lambda: game.launch(selected, name, relay, fast_spawn=fast_spawn), started)

    def import_profile(self):
        selected = self.selected()
        if not selected:
            return
        path = filedialog.askopenfilename(**self.dialog_options("Import Settings (.ini)", selected.folder),
                                          filetypes=[("INI", "*.ini")])
        if not path:
            return
        try:
            game.import_profile(selected, Path(path))
            self.show("Settings imported.")
        except (configparser.Error, ValueError, OSError) as exc:
            self.error(str(exc))

    def choose_archive(self):
        path = filedialog.askopenfilename(**self.dialog_options("Menyoo archive", self.folder.get()),
                                          filetypes=[("ZIP", "*.zip")])
        if path:
            self.reinstall(Path(path))

    def reinstall(self, local=None):
        selected = self.selected()
        if not selected or not self.save():
            return
        name = self.settings["nickname"]
        port = self.preferred_relay()
        self.progress.set(0)

        def report(update):
            message, fraction = update
            self.show(message, MUTED)
            self.progress.set(fraction)

        def install():
            config = network.manifest() if local is None else {}
            self.post_result(self.set_links, config)
            return installer.install(selected, name, port, lambda msg, pct: self.post_result(report, (msg, pct)),
                                     config=config, local=local, cancel=self.download_cancel)

        def ready(backup):
            self.progress.set(1)
            self.show("Ready. Play offline or choose a relay server." + (f" Backup: {backup.name}" if backup else ""))

        self.operation("Preparing Menyoo download…" if local is None else "Reading local Menyoo files…",
                       install, ready, cancellable=local is None)

    def nvidia_fix(self):
        folder = self.folder.get()
        preset = self.settings.get("larp_preset", "series-s")
        self.operation("Applying NVIDIA VRAM Fix…", lambda: game.apply_nvidia_profile(folder, preset),
                       lambda mb: self.show(f"NVIDIA VRAM Fix applied ({mb} MB)."))

    def clear(self, build_only=False):
        selected = self.selected()
        if selected:
            self.operation("Clearing shader and pipeline caches…", lambda: game.clear_caches(selected, build_only=build_only),
                           self.cache_result)

    def cache_result(self, result):
        removed, skipped = result
        self.show(f"DX12 cache cleared. {removed} files removed, {skipped} entries skipped.")
        toast = ctk.CTkLabel(self, text="  ✓  Cache cleanup complete  ", fg_color=ACCENT, text_color=BG,
                             height=36, corner_radius=8, font=("Roboto", 14, "bold"))
        self.set_text(toast, "  ✓  Cache cleanup complete  ")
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
            self.set_text(self.version, f"v{network.VERSION}")
            self.set_text(self.update_btn, f"Update to {message} available")
            self.update_btn.grid(row=2, column=2, sticky="e", padx=(8, 16), pady=(0, 12))
        else:
            self.update_btn.grid_remove()
            self.set_text(self.version, f"v{network.VERSION}  ·  {message}")

    def update_launcher(self):
        if not getattr(sys, "frozen", False):
            self.error("Run LeonidaNet.exe to apply a launcher update.")
            return
        if not self.save():
            return

        speed_state = []

        def progress(update):
            count, total = update
            label = f"{count / 1_000_000:.1f} MB"
            now = time.monotonic()
            if not speed_state:
                speed_state.append([now, count])
            started, first = speed_state[0]
            elapsed = now - started
            if elapsed > 0 and count > first:
                label += f" · {(count - first) / elapsed / 1_000_000:.1f} MB/s"
            if total:
                label = f"{count / total:.0%} · {label}"
                self.progress.set(count / total)
            self.set_text(self.version, label)

        self.progress.set(0)

        def download():
            path = installer.stage_update(self.asset, Path(sys.executable).parent, network.request,
                                          lambda count, total: self.post_result(progress, (count, total)),
                                          cancel=self.download_cancel)
            try:
                if self.shutdown.is_set():
                    raise CancelledError()
                installer.apply_update(path)
            except BaseException:
                path.unlink(missing_ok=True)
                path.parent.rmdir()
                raise
        self.operation("Downloading launcher update…", download, lambda _: self.close(), cancellable=True)

    def close(self):
        if self.shutdown.is_set():
            return
        self.shutdown.set()
        try:
            if self.pending_save:
                self.save()
            for child in self.winfo_children():
                if isinstance(child, Modal):
                    child.destroy()
        finally:
            for timer in self.tk.call("after", "info"):
                self.tk.call("after", "cancel", timer)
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
            from tkinter import _default_root
            parent = _default_root or ctk.CTk()
            parent.title("LeonidaNet")
            popup = Modal(parent)
            ttk.Label(popup, text=f"{error}\n\nPreferences: {game.PREFERENCES}",
                      wraplength=460).pack(padx=16, pady=12)
            ttk.Button(popup, text="OK", command=popup.destroy).pack(pady=(0, 12))
            popup.show()
            parent.wait_window(popup)
            parent.destroy()
