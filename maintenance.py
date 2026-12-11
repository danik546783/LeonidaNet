"""Profile snapshots and read-only checks used by the Settings page."""

import msvcrt
import re
import shutil
import tempfile
import time
from datetime import datetime
from pathlib import Path

import psutil

import game
import installer
import network

def backup_folder():
    return game.safe_target(game.PREFERENCES.parent.parent, Path(game.PREFERENCES.parent.name, "backups"))


def copy_profile(source, target):
    def check(directory, names):
        for name in names:
            if game.is_link(Path(directory) / name):
                raise ValueError("В профиле обнаружена ссылка. Операция отменена.")
        return []

    if not source.is_dir() or not any(source.iterdir()):
        raise ValueError("Папка сохранений пуста или отсутствует.")
    shutil.copytree(source, target, ignore=check)


def snapshot(profile, backups):
    backups.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=backups) as tmp:
        staged = Path(tmp) / "snapshot"
        copy_profile(profile, staged / "profile")
        name = datetime.now().strftime("save-%Y%m%d-%H%M%S-%f")
        result = backups / name
        staged.rename(result)
    return result


def manage_saves(selected, restore=None):
    profile = game.safe_target(selected.folder, game.SAVE_PROFILE)
    backups = backup_folder()
    if backups.is_relative_to(profile) or profile.is_relative_to(backups):
        raise ValueError("Выберите отдельную папку игры.")
    source = None
    if restore is not None:
        restore = Path(restore)
        if restore.parent != backups or not re.fullmatch(r"save-\d{8}-\d{6}-\d{6}", restore.name):
            raise ValueError("Выберите резервную копию LeonidaNet.")
        source = game.safe_target(backups, Path(restore.name, "profile"))
    profile.parent.mkdir(parents=True, exist_ok=True)
    lock = game.safe_target(profile.parent, Path(".leonidanet-jason.lock"))
    with lock.open("a+b") as stream:
        stream.seek(0)
        msvcrt.locking(stream.fileno(), msvcrt.LK_LOCK, 1)
        game_names = {n.lower() for n in game.GAME_NAMES}
        game_names.update((selected.exe.name.lower(), "larp.exe", "vodka.exe", game.VODKA_LAUNCHER))
        for process in psutil.process_iter(["name", "exe"]):
            exe = process.info["exe"]
            if ((process.info["name"] or "").lower() in game_names and exe
                    and Path(exe).is_relative_to(selected.folder)):
                raise ValueError("Закройте игру перед операцией с сохранениями.")
        if source is None:
            return snapshot(profile, backups)
        with tempfile.TemporaryDirectory(dir=profile.parent) as tmp:
            staged = Path(tmp) / "restored"
            previous = Path(tmp) / "previous"
            copy_profile(source, staged)
            if profile.exists():
                if any(profile.iterdir()):
                    snapshot(profile, backups)
                profile.rename(previous)
            try:
                staged.rename(profile)
            except OSError:
                if previous.exists():
                    previous.rename(profile)
                raise
    return restore


def file_status(path):
    try:
        if game.is_link(path):
            return "ссылка, проверка пропущена"
        with path.open("rb") as stream:
            installer.validate_launcher(stream)
    except FileNotFoundError:
        return "отсутствует"
    except OSError:
        return "недоступен"
    except ValueError:
        return "повреждён заголовок файла"
    return "OK"


def support_report(version, folder, executable="", preset="series-s"):
    # Only fixed labels and numeric measurements leave this function.
    runner, lines = "не определён", []
    if folder:
        root = Path(folder)
        mod_dir = root
        try:
            selected = game.locate(root, executable, preset)
            mod_dir = selected.mod_dir
            name = selected.exe.name.lower()
            runner = "другой"
            if name == "larp.exe":
                runner = "Larp"
            elif name in (game.VODKA_LAUNCHER, "vodka.exe"):
                runner = "Vodka"
            if selected.exe.suffix.lower() == ".exe":
                lines.append("EXE запуска: " + file_status(selected.exe))
            else:
                lines.append("Сценарий запуска: найден")
                if root.name.casefold() == "vodka":
                    runner = "Vodka"
                    lines.append("vodka-launcher.exe: " + file_status(root / game.VODKA_LAUNCHER))
        except (ValueError, OSError):
            if (root / "bin/larp.exe").is_file() or (root / "series-s.cmd").is_file() or (root / "series-x.cmd").is_file():
                runner = "Larp"
                mod_dir = root / "bin"
                lines.append("larp.exe: " + file_status(mod_dir / "larp.exe"))
            lines.append("Запуск: отсутствует файл запуска или сборка не настроена")
        for filename in ("dxgi.dll", "Menyoo.asi"):
            status = file_status(mod_dir / filename)
            if filename == "Menyoo.asi" and status == "отсутствует":
                status += " (необязателен для сборок с единым dxgi.dll)"
            lines.append(f"{filename}: {status}")
    else:
        lines.append("Папка игры не выбрана")
    for relay in game.DEFAULT_RELAYS:
        start = time.monotonic_ns()
        reply = network.direct_status(relay, start)
        ping = f"{(time.monotonic_ns()-start)/1e6:.0f} мс" if reply is not None else "нет ответа"
        lines.append(f"{relay.address} — {ping}")
    return "\n".join([f"LeonidaNet {version} · Среда запуска: {runner}", *lines])
