"""Frozen Windows UI test, using only temporary game and mod fixtures."""

import io
import json
import sys
import tempfile
import time
import zipfile
from unittest.mock import patch
from pathlib import Path

import game
import installer
import network


def verify(launcher):
    with tempfile.TemporaryDirectory(prefix="LeonidaNet-check-") as directory:
        root = Path(directory)
        game.PREFERENCES = root / "prefs/launcher_config.json"
        folder = root / "Test & Game"
        folder.mkdir()
        batch = folder / "start.bat"
        batch.write_text('@echo off\ncd > cwd.txt\nexit /b 17\n')
        archive = root / "local.zip"
        with zipfile.ZipFile(archive, "w") as bundle:
            bundle.writestr("Menyoo/dxgi.dll", b"fixture")
            bundle.writestr("Menyoo/menyooStuff/menyooConfig.ini", "[settings]\n")
        window = launcher(dict(nickname="Build Check", game_folder=str(folder), github_repo=game.DEFAULT_REPO),
                          start_services=False)
        window.withdraw()

        def finish():
            until = time.monotonic() + 20
            while window.busy and time.monotonic() < until:
                window.update()
                time.sleep(.02)
            if window.busy:
                raise RuntimeError("UI operation timed out.")
            return window.notice.cget("text")

        try:
            with Path(sys.executable).open("rb") as binary:
                installer.validate_launcher(binary)
            tag = "v99.0.0"
            release = json.dumps({"tag_name": tag, "assets": []}).encode()
            with patch.object(network, "request", return_value=io.BytesIO(release)):
                window.checked_update(network.latest(game.DEFAULT_REPO))
            if window.update_btn.cget("text") != f"Update to {tag} available" or not window.update_btn.winfo_manager():
                raise RuntimeError("Missing update button.")
            window.language = "ru"
            window.apply_language()
            if window.update_btn.cget("text") != f"Доступно обновление {tag} — Обновить":
                raise RuntimeError("Missing Russian update prompt.")
            window.language = "en"
            window.apply_language()
            with patch("tkinter.filedialog.askopenfilename", return_value=str(archive)) as picker:
                window.choose_archive()
                if picker.call_args.kwargs["parent"] is not window:
                    raise RuntimeError("Archive dialog owner mismatch.")
            message = finish()
            if not window.notice.cget("text").startswith("Ready."):
                raise RuntimeError(message)
            data = root / "GTA data"
            data.mkdir()
            (data / "game_scarlett_master.exe").touch()
            with patch("tkinter.filedialog.askdirectory", return_value=str(data)) as picker:
                window.play(game.PORTS[0])
                picker.assert_called_once()
            if (folder / "game-dir.txt").read_text(encoding="utf-8") != str(data):
                raise RuntimeError("Runner data folder was not saved.")
            message = finish()
            if "start.bat" not in message or "17" not in message:
                raise RuntimeError(message)
            if Path((folder / "cwd.txt").read_text().strip()) != folder:
                raise RuntimeError("Game working directory mismatch.")
            batch.write_text("@echo off\nping.exe -n 4 127.0.0.1 >nul\n")
            for relay, button in zip(window.relays, window.relay_buttons, strict=True):
                button.invoke()
                message = finish()
                if not message.startswith("Game started."):
                    raise RuntimeError(message)
                ini = (folder / game.INI).read_text()
                if "player_name = Build Check" not in ini or f"relay_addr = {relay.address}" not in ini:
                    raise RuntimeError("Relay or nickname was not synchronized.")
            time.sleep(2)  # Let the final test batch close before removing the directory.
        finally:
            window.destroy()
