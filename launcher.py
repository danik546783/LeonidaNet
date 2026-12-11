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
import tkinter as tk
from tkinter import StringVar, TclError, filedialog, ttk
from urllib.parse import urlsplit

import customtkinter as ctk
from PIL import Image, ImageDraw, ImageFilter, ImageOps, ImageTk

import game
import installer
import maintenance
import network
import social_client
from connection import OFFLINE
from social_view import SocialView, TRANSLATIONS
from modals import Modal, RequiredModal, selection_list


BG, SURFACE, CARD, LINE = "#09090F", "#11101C", "#161426", "#2A2540"
TEXT, MUTED, ACCENT = "#F5F2FA", "#B6AEC8", "#FF8C42"
CYAN = "#C4A5FF"
GREEN, YELLOW, RED = "#69DEA0", "#F8B84D", "#FF7690"
HOVER, TRAY = "#9333EA", "#211D30"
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
NAV_PAGES = (("play", "🏠 Home"), ("install", "📦 Builds"), ("settings", "⚙ Settings"), ("friends", "👥 Friends"))

TEST_BANNER = "Dedicated servers 24/7 • Hosting fundraiser: ₽400/month • @nok01101"
LEGACY_BANNERS = {
    "These are test servers — ping will improve in the future • @nok01101",
    "Это тестовые серверы — в будущем пинг будет лучше • @nok01101",
}
RU = {
    "Home": "Главная", "Builds": "Сборки",
    "🏠 Home": "🏠 Главная", "📦 Builds": "📦 Сборки", "PLAY": "ИГРАТЬ",
    "Donate": "Донат", "Game executable…": "Выбрать файл запуска…",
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
    "Launch & behavior": "Запуск и поведение",
    "Saves & maintenance": "Сохранения и обслуживание",
    "Diagnostics & folders": "Диагностика и папки",
    "Auto-copy the active room code on Play": "Авто-копировать код активной комнаты при нажатии «Играть»",
    "Back up saves": "Создать бэкап сейвов", "Restore saves": "Восстановить сейв",
    "Close the game before copying or restoring saves.": "Закройте игру перед копированием или восстановлением сейвов.",
    "Select a dated backup to restore": "Выберите резервную копию по дате для восстановления",
    "Backup created: {}": "Создан бэкап: {}", "Restored: {}": "Восстановлен сейв: {}",
    "Copying saves…": "Копирование сейвов…", "Restoring saves…": "Восстановление сейвов…",
    "No backups yet.": "Резервных копий пока нет.",
    "Check files and network": "Проверить файлы и сеть",
    "Open game folder": "Открыть папку игры",
    "Copy support report": "Скопировать отчёт для поддержки",
    "Checking files and relays…": "Проверка файлов и реле…",
    "Report copied.": "Отчёт скопирован.", "Diagnostics complete.": "Проверка завершена.",
    "Check for updates": "Проверить обновления", "Checking for updates…": "Проверка обновлений…",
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
    TEST_BANNER: "Выделенные серверы 24/7 • Сбор на хостинг: 400 ₽/мес • @nok01101",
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
    "Loading…": "Загрузка…",
    "Runner": "Среда запуска",
    "Build": "Сборка",
    "Install folder": "Папка установки",
    "GTA game data folder": "Папка с данными GTA",
    "Install Runner (Larp / Vodka)": "Установить сборку (Larp / Vodka)",
    "Install Menyoo DX12 Mod": "Установить мод Menyoo DX12",
    "Install Menyoo DX12 Mod (v{})": "Установить мод Menyoo DX12 (v{})",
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
RU.update(TRANSLATIONS)
PATTERNS = [(re.compile("(.*?)".join(re.escape(part) for part in key.split("{}")), re.S), value)
            for key, value in RU.items() if "{}" in key]


def sunset_strip(left, right):
    return ImageOps.colorize(Image.linear_gradient("L").rotate(90), left, right).resize((256, 1))


def ambient_banner():
    with Image.open(Path(__file__).with_name("assets") / "banner.png") as source:
        art = source.convert("RGB")
    art.thumbnail((1400, 900))
    black = Image.new("RGB", art.size, BG)
    return Image.blend(art.filter(ImageFilter.GaussianBlur(10)), black, .78)


class OutlinedButton(ctk.CTkButton):
    def _on_enter(self, event=None):
        if self.cget("state") == "normal":
            self.resting_border = self.cget("border_color")
            self.configure(border_color=getattr(self, "hover_border", "#9333EA"))
        super()._on_enter(event)

    def _on_leave(self, event=None):
        if hasattr(self, "resting_border"):
            self.configure(border_color=self.resting_border)
            del self.resting_border
        super()._on_leave(event)


class GradientButton(tk.Button):
    """Native keyboard-accessible button with a rounded, resize-aware image."""
    def __init__(self, parent, text, command, *, nav=False):
        self.nav = nav
        self.selected = False
        self.hover = False
        self.surface = SURFACE if nav else CARD
        super().__init__(parent, text=text, command=command, compound="center",
                         bg=self.surface, activebackground=self.surface, fg=TEXT,
                         activeforeground=TEXT, disabledforeground=MUTED, cursor="hand2",
                         relief="flat", bd=0, highlightthickness=0, padx=0, pady=0,
                         width=158 if nav else 120, height=40 if nav else 35,
                         font=("Segoe UI", 10, "bold"))
        self.bind("<Configure>", self.paint)
        self.bind("<Enter>", lambda _: self.highlight(True))
        self.bind("<Leave>", lambda _: self.highlight(False))
        self.bind("<FocusIn>", self.paint)
        self.bind("<FocusOut>", self.paint)
        self.paint()

    def highlight(self, hover):
        self.hover = hover
        self.paint()

    def paint(self, event=None):
        w, h = self.winfo_width(), self.winfo_height()
        if w < 4 or h < 4:
            w, h = (158, 40) if self.nav else (120, 35)
        active = self.hover or self.focus_get() is self
        if self.nav and not self.selected:
            art = Image.new("RGB", (w, h), TRAY if active else SURFACE)
        else:
            colors = ("#7C3AED", "#A855F7") if self.nav else (ACCENT, "#9333EA")
            strip = sunset_strip(*colors)
            shaded = Image.blend(strip, Image.new("RGB", strip.size, BG), .25 if active else .42)
            art = shaded.resize((w, h))
        radius = min(10, h // 2)
        mask = Image.new("L", (w, h))
        box = (0, 0, w - 1, h - 1)
        ImageDraw.Draw(mask).rounded_rectangle(box, radius, fill=255)
        ImageDraw.Draw(art).rounded_rectangle(box, radius, outline=(
            "#F59E0B" if active else "#9333EA" if self.selected or not self.nav else LINE))
        art.putalpha(mask)
        self.photo = ImageTk.PhotoImage(art, master=self)
        self.configure(image=self.photo)


class GradientProgress(tk.Canvas):
    def __init__(self, parent):
        super().__init__(parent, height=6, width=1, bg=TRAY, highlightthickness=0)
        self.strip = sunset_strip(ACCENT, "#A855F7")
        self.bind("<Configure>", lambda _: self.set(self.value))
        self.set(0)

    def set(self, value):
        self.value = min(1, max(0, value))
        self.delete("all")
        width = round(self.winfo_width() * self.value)
        if width:
            self.photo = ImageTk.PhotoImage(self.strip.resize((width, self.winfo_height())), master=self)
            self.create_image(0, 0, anchor="nw", image=self.photo)

    def get(self):
        return self.value


def sidebar_icon(name):
    # Keep a 4× RGBA master so CTk can rasterize at the current Windows DPI.
    art = Image.new("RGBA", (72, 72))
    draw = ImageDraw.Draw(art)
    if name in ("ru", "en"):
        art = Image.new("RGB", (96, 60), "#012169")
        draw = ImageDraw.Draw(art)
        if name == "ru":
            for y, color in enumerate(("white", "#0039A6", "#D52B1E")):
                draw.rectangle((0, 20*y, 95, 20*y + 19), fill=color)
        else:
            for diagonal in ((0, 0, 96, 60), (0, 60, 96, 0)):
                draw.line(diagonal, fill="white", width=11)
            for stripe in ((0, 3, 48, 33), (48, 27, 96, 57),
                           (0, 57, 48, 27), (48, 33, 96, 3)):
                draw.line(stripe, fill="#C8102E", width=4)
            for width, color in ((18, "white"), (10, "#C8102E")):
                draw.line((48, 0, 48, 60), fill=color, width=width)
                draw.line((0, 30, 96, 30), fill=color, width=width)
        return ctk.CTkImage(light_image=art, dark_image=art, size=(24, 15))
    elif name == "TG":
        draw.polygon([(3, 32), (68, 7), (56, 64), (35, 48), (25, 58), (23, 40)], fill="#2AABEE")
        draw.polygon([(23, 40), (56, 19), (32, 45), (25, 58)], fill="#B9EDFF")
    elif name == "DC":
        draw.rounded_rectangle((3, 12, 68, 53), radius=15, fill="#5865F2")
        draw.polygon([(13, 46), (13, 65), (34, 50)], fill="#5865F2")
        draw.line((15, 33, 32, 33), fill="white", width=5)
        draw.line((23, 25, 23, 41), fill="white", width=5)
        for x, y in ((44, 35), (53, 28)):
            draw.ellipse((x - 3, y - 3, x + 3, y + 3), fill="white")
    elif name == "Donate":
        draw.ellipse((4, 4, 67, 67), fill="#F59E0B")
        draw.ellipse((9, 9, 62, 62), outline="#FFE0A0", width=3)
        ink = "#703813"
        draw.ellipse((17, 22, 36, 41), fill=ink)
        draw.ellipse((34, 22, 53, 41), fill=ink)
        draw.polygon([(18, 35), (52, 35), (35, 52)], fill=ink)
    return ctk.CTkImage(light_image=art, dark_image=art, size=(18, 18))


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
        kwargs.setdefault("border_width", 1)
        kwargs.setdefault("border_color", LINE)
        kwargs.setdefault("height", 37)
        kwargs.setdefault("corner_radius", 8)
        kwargs.setdefault("font", ("Roboto", 14, "bold"))
        kwargs.setdefault("fg_color", ACCENT if primary else TRAY)
        kwargs.setdefault("hover_color", HOVER if primary else "#382D50")
        kwargs.setdefault("text_color", BG if primary else TEXT)
        widget = OutlinedButton(parent, text=text, command=command, **kwargs)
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
        for widget, text in list(self.captions.items()):
            if not widget.winfo_exists():
                continue
            widget.configure(text=self.tr(text))
        for menu in (self.runner_menu, self.build_menu):
            if menu.get() in ("Loading…", RU["Loading…"]):
                placeholder = self.tr("Loading…")
                menu.configure(values=[placeholder])
                menu.set(placeholder)
        self.update_heading()
        self.social.render_registry()
        self.social.refresh()
        for lang, button in self.languages.items():
            button.configure(border_color=ACCENT if lang == self.language else LINE)

    def update_heading(self):
        title = dict(NAV_PAGES, stats="📊 Statistics")[self.active_page].split(" ", 1)[1]
        self.backdrop.itemconfigure(self.heading, text=self.tr(title))

    def add_stats_navigation(self):
        rail = self.navigation["friends"].master
        button = GradientButton(rail, "", lambda: self.navigate("stats"), nav=True)
        self.set_text(button, "📊 Statistics")
        button.grid(row=6, column=0, sticky="ew", padx=12, pady=3)
        self.navigation["stats"] = button
        self.pages["stats"] = ctk.CTkFrame(self.scroll, fg_color=SURFACE, corner_radius=12)

    def navigate(self, key):
        if key == "stats" and self.social.authorized_key != self.social.current_key():
            self.social.set_creator("")
            return
        for name, page in self.pages.items():
            active = name == key
            if active:
                page.grid(row=1, column=0, sticky="ew")
            else:
                page.grid_remove()
            button = self.navigation[name]
            button.selected = active
            button.paint()
        self.active_page = key
        self.update_heading()
        self.scroll._parent_canvas.yview_moveto(0)
        self.social.refresh()

    def switch_language(self, value):
        self.language = self.settings["language"] = value.lower()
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
        self.geometry("1100x780")
        self.minsize(960, 600)
        self.settings = settings
        self.language = settings["language"] = "en" if settings.get("language") == "en" else "ru"
        self.captions = WeakKeyDictionary()
        self.links = dict(game.FOOTER_URLS)
        self.events = queue.Queue()
        self.offline_name = None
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
        self.grid_columnconfigure(1, weight=1)
        self.grid_rowconfigure(0, weight=1)
        ambience = ambient_banner()
        backdrop = self.backdrop = tk.Canvas(self, highlightthickness=0, bg=BG)
        backdrop.place(relwidth=1, relheight=1)
        background = backdrop.create_image(0, 0, anchor="nw")
        self.heading = backdrop.create_text(0, 0, fill=TEXT, anchor="w", font=("Segoe UI", 22, "bold"))

        def resize_banner(event):
            fitted = ImageOps.fit(ambience, (event.width, event.height))
            fade = Image.linear_gradient("L").resize(fitted.size)
            fitted = Image.composite(Image.new("RGB", fitted.size, BG), fitted, fade)
            backdrop.photo = ImageTk.PhotoImage(fitted, master=self)
            backdrop.itemconfigure(background, image=backdrop.photo)
            backdrop.coords(self.heading, self.scroll._parent_frame.winfo_x() + 10, self.scroll._parent_frame.winfo_y() / 2)
        backdrop.bind("<Configure>", resize_banner)

        rail = ctk.CTkFrame(self, width=196, fg_color=SURFACE, corner_radius=14,
                            border_color=LINE, border_width=1)
        rail.grid(row=0, column=0, sticky="ns", padx=(12, 0), pady=12)
        rail.grid_columnconfigure(0, minsize=192)
        rail.grid_rowconfigure(7, weight=1)
        self.header_art = ctk.CTkLabel(rail, text="", image=header_logo())
        self.header_art.grid(row=0, column=0, pady=(18, 0))
        self.label(rail, f"LeonidaNet v{VERSION}", 16, bold=True, corner_radius=9, fg_color=TRAY, padx=10).grid(row=1, column=0, pady=(0, 22))
        self.navigation = {}
        for row, (key, caption) in enumerate(NAV_PAGES, 2):
            button = GradientButton(rail, caption, lambda k=key: self.navigate(k), nav=True)
            self.set_text(button, caption)
            button.grid(row=row, column=0, sticky="ew", padx=12, pady=3)
            self.navigation[key] = button
        self.version = self.label(rail, "Checking for updates…", 12, MUTED, wraplength=155)
        self.version.grid(row=8, column=0, pady=5)
        self.update_btn = self.button(rail, "Update", self.update_launcher, width=160)
        self.update_btn._text_label.configure(wraplength=155)
        self.update_btn.grid(row=9, column=0, padx=8)
        self.update_btn.grid_remove()

        self.scroll = ctk.CTkScrollableFrame(self, fg_color=BG, corner_radius=16,
                                             border_width=1, border_color=LINE,
                                             scrollbar_button_color=LINE)
        self.scroll.grid(row=0, column=1, sticky="nsew", padx=16, pady=(64, 16))
        self.scroll.grid_columnconfigure(0, weight=1)
        content = shell = self.scroll
        self.banner = ctk.CTkFrame(content, fg_color="#161226", border_color=LINE, border_width=1, corner_radius=10)
        self.banner.grid(row=0, column=0, sticky="ew", pady=(10, 0))
        self.banner.grid_columnconfigure(1, weight=1)
        ctk.CTkFrame(self.banner, width=3, height=1, fg_color=ACCENT, corner_radius=1).grid(
            row=0, column=0, sticky="ns", padx=(11, 0), pady=8)
        self.banner_text = self.label(self.banner, TEST_BANNER, 13, TEXT, wraplength=690, justify="left")
        self.banner_text.grid(row=0, column=1, sticky="ew", padx=12, pady=7)

        self.pages = {key: ctk.CTkFrame(shell, fg_color=SURFACE if key != "play" else BG,
                                        corner_radius=12) for key, _ in NAV_PAGES}
        content = self.pages["play"]
        content.grid_columnconfigure(0, weight=1)
        self.build_page(self.pages["install"])
        self.settings_page(self.pages["settings"])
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
        self.name_input.bind("<FocusOut>", lambda _: self.save(sync=True) if self.nickname.get() != self.settings["nickname"] else None)
        self.name_input.bind("<Return>", lambda _: self.save(sync=True, online=True))
        self.controls.append(self.name_input)
        self.folder_input = ctk.CTkEntry(profile, textvariable=self.folder, state="readonly", **opts)
        self.folder_input.grid(row=1, column=1, padx=4, pady=(2, 14), sticky="ew")
        browse = self.button(profile, "Browse…", self.browse, width=100)
        browse.grid(row=1, column=2, padx=(4, 16), pady=(2, 14), sticky="ew")
        self.controls.append(browse)
        choose_exe = self.button(profile, "Game executable…", self.choose_executable)
        choose_exe.grid(row=2, column=0, columnspan=2, padx=16, pady=(0, 10), sticky="w")
        self.controls.append(choose_exe)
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

        offline = self.button(content, "Play Offline (With Mod)", self.play)
        offline.grid(row=5, column=0, sticky="w", pady=8)
        self.controls.append(offline)
        self.notice = self.label(shell, "", 14, MUTED, wraplength=700)
        self.notice.grid(row=7, column=0, sticky="w", pady=(8, 0))
        bar_row = ctk.CTkFrame(shell, fg_color="transparent")
        bar_row.grid(row=8, column=0, sticky="ew", pady=(6, 0))
        bar_row.grid_columnconfigure(0, weight=1)
        self.progress = GradientProgress(bar_row)
        self.progress.grid(row=0, column=0, sticky="ew", padx=(0, 10))
        self.progress.set(0)
        self.cancel_btn = self.button(bar_row, "Stop", self.stop_download, width=150,
                                      fg_color=RED, hover_color="#FF7A90", text_color=BG)
        self.cancel_btn.grid(row=0, column=1)
        self.cancel_btn.grid_remove()
        self.vpn_hint = self.label(self.pages["install"], VPN_HINT, 12, MUTED)
        self.vpn_hint.grid(row=11, column=0, columnspan=3, sticky="w", pady=(2, 6))
        archive_btn = self.button(self.pages["install"], "Menyoo archive", self.choose_archive)
        archive_btn.grid(row=10, column=0, columnspan=3, pady=4)
        self.controls.append(archive_btn)

        footer = ctk.CTkFrame(rail, fg_color="transparent")
        footer.grid(row=10, column=0, pady=12)
        self.languages = {}
        for i, lang in enumerate(("ru", "en")):
            button = self.button(footer, "", lambda l=lang: self.switch_language(l), width=42, image=sidebar_icon(lang))
            button.grid(row=0, column=i, padx=2, pady=2)
            self.languages[lang] = button
        self.invite_btn = self.button(footer, "Copy Invite", self.copy_invite, width=120)
        self.invite_btn.configure(font=("Roboto", 12, "bold"))
        self.invite_btn.grid(row=2, column=0, columnspan=3, pady=4)
        for i, (caption, action) in enumerate((("TG", lambda: self.open_link("telegram_url")),
                                               ("DC", lambda: self.open_link("discord_url")),
                                               ("Donate", self.support_popup))):
            self.button(footer, "", action, width=42, image=sidebar_icon(caption)).grid(row=1, column=i, padx=2, pady=2)
        self.social = SocialView(self)
        self.navigate("play")
        self.apply_language()
        self.protocol("WM_DELETE_WINDOW", self.close)
        self.after(40, self.drain)
        self.update_idletasks()
        self.onboard(start_services)

    def settings_page(self, page):
        def persist(key, value):
            self.settings[key] = value
            try:
                game.save_preferences(self.settings)
            except OSError as exc:
                self.error(str(exc))

        def card(title):
            frame = ctk.CTkFrame(page, fg_color=CARD, corner_radius=12, border_width=1, border_color=LINE)
            frame.pack(fill="x", padx=8, pady=5)
            self.label(frame, title, 17, "#FFB84D", True).pack(anchor="w", padx=14, pady=(10, 4))
            return frame

        def actions(parent, items):
            row = ctk.CTkFrame(parent, fg_color="transparent")
            row.pack(fill="x", padx=10, pady=(2, 8))
            for i, (caption, command) in enumerate(items):
                col = i % 2
                row.grid_columnconfigure(col, weight=1, uniform="action")
                button = self.button(row, caption, command)
                span = 2 if col == 0 and i == len(items) - 1 else 1
                button.grid(row=i // 2, column=col, columnspan=span, padx=4, pady=3, sticky="ew")
                self.controls.append(button)

        launch = card("Launch & behavior")
        for key, label in (("fast_spawn", "Fast spawn at Jason’s house"),
                           ("notify_players", "Sound when the selected server gains its first player"),
                           ("auto_copy_room", "Auto-copy the active room code on Play")):
            var = StringVar(self, value="on" if self.settings.get(key, key == "auto_copy_room") is True else "off")
            switch = ctk.CTkSwitch(launch, variable=var, onvalue="on", offvalue="off",
                                   fg_color=TRAY, progress_color=ACCENT, button_color=TEXT,
                                   text_color=TEXT,
                                   command=lambda k=key, v=var: persist(k, v.get() == "on"))
            self.set_text(switch, label)
            switch.pack(anchor="w", padx=12, pady=8)
            if key == "fast_spawn":
                self.label(launch, "On first use, existing saves are backed up before the bundled slots are installed.",
                           12, MUTED).pack(anchor="w", padx=12)
        modes = ctk.CTkFrame(launch, fg_color="transparent")
        modes.pack(anchor="w", padx=12, pady=6)
        self.label(modes, "After launch", bold=True).pack(side="left", padx=(0, 10))
        mode = StringVar(self, value=self.settings.get("after_launch", "keep"))
        for key, label in (("keep", "Keep open"), ("minimize", "Minimize"), ("close", "Close")):
            radio = ctk.CTkRadioButton(modes, variable=mode, value=key, fg_color=ACCENT,
                                       border_color=LINE, hover_color="#382D50", text_color=TEXT,
                                       command=lambda: persist("after_launch", mode.get()))
            self.set_text(radio, label)
            radio.pack(side="left", padx=4)
        presets = ctk.CTkFrame(launch, fg_color="transparent")
        presets.pack(anchor="w", padx=12, pady=12)
        self.label(presets, "Larp Preset:", 13, MUTED, True).pack(side="left", padx=(0, 8))
        selector = ctk.CTkSegmentedButton(presets, values=list(game.LARP_PRESETS.values()),
                                          command=self.change_preset, height=28, selected_color="#7C3AED")
        selector.set(game.LARP_PRESETS[self.settings.get("larp_preset", "series-s")])
        selector.pack(side="left")
        self.label(presets, PRESET_HINT, 12, MUTED, wraplength=340, justify="left").pack(side="left", padx=10)
        self.controls.append(selector)

        saves = card("Saves & maintenance")
        self.label(saves, "Close the game before copying or restoring saves.", 12, MUTED).pack(anchor="w", padx=14)
        actions(saves, (("Back up saves", self.save_snapshot), ("Restore saves", lambda: self.save_snapshot(True)),
                        ("Clear shader / pipeline cache", lambda: self.clear(build_only=True)),
                        ("Clear DX12 Cache", self.clear), ("Import Settings (.ini)", self.import_profile),
                        ("Force Close GTA", self.force_close), ("NVIDIA VRAM Fix", self.nvidia_fix)))
        diagnostics = card("Diagnostics & folders")
        actions(diagnostics, (("Check files and network", self.diagnose), ("Open game folder", self.open_game_folder),
                              ("Copy support report", lambda: self.diagnose(True))))
        self.report_label = self.label(diagnostics, "", 13, MUTED, justify="left")
        update = self.button(page, "Check for updates", self.check_settings_update)
        update.pack(anchor="e", padx=12, pady=8)
        self.controls.append(update)

    def save_snapshot(self, restore=False):
        selected = self.selected()
        if not selected:
            return
        path = None
        if restore:
            try:
                root = maintenance.backup_folder()
                if not any(root.glob("save-*/profile")):
                    self.error("No backups yet.")
                    return
                path = filedialog.askdirectory(**self.dialog_options("Select a dated backup to restore", root),
                                               mustexist=True)
            except (OSError, ValueError) as error:
                self.error(str(error))
                return
            if not path:
                return
        caption = "Restored: {}" if restore else "Backup created: {}"
        self.operation("Restoring saves…" if restore else "Copying saves…",
                       lambda: maintenance.manage_saves(selected, path),
                       lambda result: self.show(caption.format(result.name)))

    def open_game_folder(self):
        try:
            folder = self.folder.get()
            if not folder or not Path(folder).is_dir():
                raise ValueError(self.tr("Choose the game or runner folder first."))
            os.startfile(str(Path(folder).resolve()), "open")
        except (ValueError, OSError) as exc:
            self.error(str(exc))

    def diagnose(self, copy=False):
        args = VERSION, self.folder.get(), self.settings.get("executable", ""), self.settings.get("larp_preset", "series-s")

        def ready(report):
            self.set_text(self.report_label, report)
            self.report_label.pack(anchor="w", padx=14, pady=(0, 10))
            if copy:
                try:
                    self.clipboard_clear()
                    self.clipboard_append(report)
                except TclError as exc:
                    self.error(str(exc))
                    return
            self.show("Report copied." if copy else "Diagnostics complete.")

        self.operation("Checking files and relays…", lambda: maintenance.support_report(*args), ready)

    def check_settings_update(self):
        repo = self.settings.get("github_repo", game.DEFAULT_REPO)

        def ready(result):
            self.checked_update(result)
            self.show(f"Update to {result[1]} available" if result[0] else result[1])

        self.operation("Checking for updates…", lambda: network.latest(repo), ready)

    def onboard(self, start_services):
        def ready():
            if start_services:
                self.after_idle(self.start)
        try:
            game.nickname(self.settings["nickname"])
        except ValueError:
            self.settings["nickname"] = ""
        else:
            ready()
            return
        self.deiconify()
        self.update_idletasks()
        popup = RequiredModal(self, bg=SURFACE)
        popup.title(self.tr("Welcome to LeonidaNet"))
        self.label(popup, "Choose your nickname to start.", 19, bold=True,
                   fg_color=SURFACE).pack(anchor="w", padx=24, pady=(20, 6))
        entry = ctk.CTkEntry(popup, width=320, height=38, fg_color=BG, border_color=LINE,
                             text_color=TEXT, placeholder_text=self.tr("Enter nickname"))
        entry.pack(padx=24)
        feedback = self.label(popup, "Use A-Z, a-z, 0-9, _, -, [ or ] in your nickname.",
                              13, MUTED, wraplength=310, fg_color=SURFACE)
        feedback.pack(anchor="w", padx=24, pady=8)

        def confirm(event=None):
            try:
                name = game.nickname(entry.get())
                social_client.confirm_nickname(name)
                game.save_preferences(dict(self.settings, nickname=name))
            except ConnectionError:
                # This nickname exists only for this offline session.
                self.offline_name = name
                self.nickname.set(name)
                popup.completed = True
                popup.destroy()
                self.show(OFFLINE)
                ready()
                return
            except (ValueError, OSError, social_client.SocialError) as exc:
                self.set_text(feedback, str(exc), text_color=RED)
                return
            self.settings["nickname"] = name
            self.nickname.set(name)
            popup.completed = True
            popup.destroy()
            ready()

        self.button(popup, "Save nickname", confirm, primary=True).pack(fill="x", padx=24, pady=(0, 20))
        popup.bind("<Return>", confirm)
        popup.show()
        entry.focus_set()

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
        deck = ctk.CTkFrame(page, fg_color="transparent")
        deck.grid(row=0, column=0, columnspan=3, sticky="ew", padx=6, pady=8)
        for col, (title, detail) in enumerate((("Vodka", game.VODKA_LAUNCHER),
                                               ("Larp", "Series S / X"))):
            deck.grid_columnconfigure(col, weight=1, uniform="component")
            card = self.button(deck, title + "\n" + detail, lambda t=title: self.select_component(t),
                               fg_color=CARD, height=64, width=100, border_width=2,
                               border_color="#F59E0B", text_color="#FFB84D", hover_color="#49321D")
            card.hover_border = "#FFB84D"
            card.grid(row=0, column=col, sticky="ew", padx=4)
            self.controls.append(card)
        self.build_config = {}
        self.runners = {}
        self.builds = {}
        self.runner_menu = ModalOptionMenu(page, "Runner", values=["Loading…"], command=self.choose_runner,
                                           fg_color=TRAY, button_color="#382D50", button_hover_color="#343C58",
                                           text_color=TEXT, dropdown_fg_color=CARD)
        self.build_menu = ModalOptionMenu(page, "Build", values=["Loading…"],
                                          fg_color=TRAY, button_color="#382D50", button_hover_color="#343C58",
                                          text_color=TEXT, dropdown_fg_color=CARD)
        for row, (caption, menu) in enumerate((("Runner", self.runner_menu), ("Build", self.build_menu)), 1):
            self.label(page, caption).grid(row=row, column=0, sticky="w", padx=10)
            menu.grid(row=row, column=1, sticky="ew", pady=6)
            self.controls.append(menu)
        self.install_folder = StringVar(self)
        self.install_target = StringVar(self)
        self.data_folder = StringVar(self)
        for row, caption, var, hint in ((3, "Install folder", self.install_folder, INSTALL_HINT),
                                        (5, "GTA game data folder", self.data_folder, DATA_HINT)):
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
                                            fg_color=TRAY, hover_color="#382D50", border_color=LINE,
                                            text_color=TEXT)
        self.mod_check = ctk.CTkCheckBox(page, text="", fg_color=TRAY, hover_color="#382D50",
                                         border_color=LINE, text_color=TEXT)
        for row, (check, caption) in enumerate(((self.runner_check, "Install Runner (Larp / Vodka)"),
                                               (self.mod_check, "Install Menyoo DX12 Mod")), 7):
            self.set_text(check, caption)
            check.select()
            check.grid(row=row, column=0, columnspan=3, sticky="w", padx=10, pady=4)
            self.controls.append(check)
        action = self.button(page, "Install selected components", self.install_build, primary=True)
        action.grid(row=9, column=0, columnspan=3, pady=12)
        self.controls.append(action)
        self.install_folder.trace_add("write", self.update_install_target)
        manifest = Path(__file__).with_name("manifest.json")
        if manifest.is_file():
            self.set_links(json.loads(manifest.read_text(encoding="utf-8-sig")))

    def select_component(self, title):
        if title in self.runners:
            self.runner_check.select()
            self.runner_menu.set(title)
            self.choose_runner(title)
        self.update_install_target()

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
        args = (title, build, dest, data, self.settings["nickname"] or self.offline_name,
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
            self.navigate("play")
            if self.save():
                self.progress.set(1)
                self.show(message, color)

        self.progress.set(0)
        message = f"Downloading {title}…" if runner else "Preparing Menyoo download…"
        self.operation(f"{message}\n{target}", install, ready, cancellable=True)

    def start(self):
        self.social.start()
        self.poll_direct()
        self.refresh(check_update=True)
        self.after(30000, self.poll_servers)
        self.after(RELEASE_POLL_MS, self.poll_releases)
        if not self.folder.get():
            preset = self.settings.get("larp_preset", "series-s")
            self.worker(lambda: game.detect_game(preset), self.detected)
        if self.settings["nickname"] and not game.PREFERENCES.exists():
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
            if config.get("mod_version"):
                self.set_text(self.mod_check, f"Install Menyoo DX12 Mod (v{config['mod_version']})")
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

    def save(self, sync=False, online=False):
        try:
            name = game.nickname(self.nickname.get())
            guest = not online and name == self.offline_name and not self.settings["nickname"]
            if not guest and (online or name != self.settings["nickname"]):
                social_client.confirm_nickname(name)
            settings = dict(self.settings, nickname="" if guest else name, game_folder=self.folder.get())
            game.save_preferences(settings)
            self.settings.update(settings)
            self.social.sync()
            if sync and not guest and self.folder.get():
                selected = self.locate_game()
                if (selected.mod_dir / game.INI).is_file():
                    game.patch_coop(selected, name)
        except (OSError, ValueError, social_client.SocialError) as error:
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
            status = self.label(panel, "●   Checking…\nPlayers: 0/15", 14, MUTED, True)
            status.grid(row=2, column=0, padx=16, pady=(6, 5), sticky="w")
            play = GradientButton(panel, "PLAY", lambda r=relay: self.play(r))
            self.set_text(play, "PLAY")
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

    def copy_room(self, relay, code=""):
        code = code or self.active_code(relay)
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
                self.set_text(card, "●   Checking…\nPlayers: 0/15", text_color=MUTED)
        url = self.settings.get("status_url") or self.build_config.get("status_url") or network.STATUS_URL
        self.worker(lambda: network.launch_status(url), self.received_status,
                    lambda _: self.received_status(("", None, {})))
        if check_update:
            self.worker(lambda: network.latest(self.settings.get("github_repo", game.DEFAULT_REPO)), self.checked_update,
                        lambda error: self.set_text(self.version, str(error)))
        if reload_manifest:
            bundled = self.build_config
            def latest_manifest():
                try:
                    remote = network.manifest()
                except OSError:
                    self.post_result(self.error, OFFLINE)
                    remote = {}
                except ValueError:
                    remote = {}
                return installer.resolve_menyoo({**bundled, **remote})
            self.worker(latest_manifest, self.refresh_relays, lambda _: self.refresh_relays({}))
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
        self.set_text(self.banner_text, TEST_BANNER if not banner or banner in LEGACY_BANNERS else banner)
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

    def play(self, relay=None, *, room=""):
        if self.busy:
            return
        if isinstance(relay, int):
            relay = game.legacy_relay(relay)
        if relay is not None:
            self.settings["relay_port"] = relay.port
            self.settings["relay_host"] = relay.host
        if relay is None:
            try:
                name = game.nickname(self.settings["nickname"] or self.nickname.get())
            except ValueError as exc:
                self.error(str(exc))
                return
        else:
            if not self.save(online=True):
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
            chosen_room = room or (self.active_code(relay) if relay else "")
            if chosen_room and (room or self.settings.get("auto_copy_room", True)):
                if not self.copy_room(relay, chosen_room):
                    return
                message += "\nPaste the copied code in F7 → Online → Join by Room Code."
            fast_spawn = self.settings.get("fast_spawn") is True

            def started(process):
                if self.social.enabled:
                    server = game.PORTS.index(relay.port) + 1 if relay and relay.host == game.HOST and relay.port in game.PORTS else None
                    runner = "Larp" if selected.exe.name.lower() == "larp.exe" else self.social.presence.runner
                    self.social.presence.launched(process, server, chosen_room, runner, selected.folder)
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
        name = self.settings["nickname"] or self.offline_name
        port = self.preferred_relay()
        self.progress.set(0)

        def report(update):
            message, fraction = update
            self.show(message, MUTED)
            self.progress.set(fraction)

        def install():
            config = self.build_config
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
            self.set_text(self.version, "")
            self.set_text(self.update_btn, f"Update to {message} available")
            self.update_btn.grid()
        else:
            self.update_btn.grid_remove()
            self.set_text(self.version, message)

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
        self.social.presence.close()
        try:
            for child in self.winfo_children():
                if isinstance(child, RequiredModal):
                    child.completed = True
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
