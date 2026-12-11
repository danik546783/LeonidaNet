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


def startup_popup(window):
    deadline = time.monotonic() + 4
    while time.monotonic() < deadline:
        window.update()
        popup = window.grab_current()
        if popup:
            from modals import work_area
            left, top, right, bottom = work_area(window)
            x, y = popup.winfo_rootx(), popup.winfo_rooty()
            assert popup.winfo_ismapped() and min(popup.winfo_width(), popup.winfo_height()) > 10
            assert left <= x <= right - popup.winfo_width()
            assert top <= y <= bottom - popup.winfo_height()
            return popup
        time.sleep(.01)
    raise AssertionError("Startup popup did not appear")


def verify(launcher):
    with tempfile.TemporaryDirectory(prefix="LeonidaNet-check-") as directory:
        root = Path(directory)
        game.PREFERENCES = root / "prefs/launcher_config.json"
        folder = root / "Test & Game"
        folder.mkdir()
        batch = folder / "start.bat"
        batch.write_text('@echo off\ncd > cwd.txt\nexit /b 17\n')
        fixture = game.Game(folder, folder / "bin/larp.exe")
        profile = folder / game.SAVE_PROFILE
        profile.mkdir(parents=True)
        (profile / "original").write_bytes(b"backup")
        assert game.seed_jason_save(fixture)
        assert (profile.with_name(profile.name + ".before-jason") / "original").read_bytes() == b"backup"
        for slot in ("Player~333dc56ddffd8ea0/v9", "SARC0015~f3ad35e1a05a7da0/v8",
                     "SettingsProfileSettings~0b4e25fca06268d0/v1"):
            assert all((profile / slot / name).is_file() for name in ("0", "1", "manifest"))
        assert not game.seed_jason_save(fixture)
        archive = root / "local.zip"
        with zipfile.ZipFile(archive, "w") as bundle:
            bundle.writestr("Menyoo/dxgi.dll", b"fixture")
            bundle.writestr("Menyoo/menyooStuff/menyooConfig.ini", "[settings]\n")
        first = launcher(game.preferences(), start_services=False)
        try:
            popup = startup_popup(first)
            assert popup and popup.winfo_viewable()
            popup.event_generate("<Escape>")
            first.update()
            assert first.grab_current() is None
            clicks = []
            first.invite_btn.configure(command=lambda: clicks.append(True))
            first.invite_btn._canvas.event_generate("<Button-1>")
            assert clicks == [True]
        finally:
            first.close()
        with patch.object(launcher, "start"):
            window = launcher(dict(game.preferences(), game_folder=str(folder), language="en"))

        def finish():
            until = time.monotonic() + 20
            while window.busy and time.monotonic() < until:
                window.update()
                time.sleep(.02)
            if window.busy:
                raise RuntimeError("UI operation timed out.")
            return window.notice.cget("text")

        try:
            popup = startup_popup(window)
            assert popup and popup.winfo_viewable()
            # The stop button stays hidden until a download starts; the VPN hint is always visible.
            assert not window.cancel_btn.winfo_manager()
            assert window.vpn_hint.winfo_manager() == "grid"
            body = popup.winfo_children()[0]
            body.winfo_children()[0]._canvas.event_generate("<Button-1>")
            assert window.grab_current() is None
            window.support_popup()
            window.update()
            popup = window.grab_current()
            with patch.object(window, "open_url") as browser:
                popup.winfo_children()[0].winfo_children()[-1]._canvas.event_generate("<Button-1>")
                browser.assert_called_once_with(game.FOOTER_URLS["donate_url"])
            window.support_popup()
            window.update()
            window.grab_current().event_generate("<Escape>")
            window.update()
            assert window.grab_current() is None
            refresh = window.refresh_btn
            assert refresh.cget("text") == "↻" and refresh.master.winfo_children()[0].cget("text") == "Relay servers"
            window.nickname.set("Build_Check")
            window.name_input._entry.event_generate("<FocusOut>")
            window.update()
            assert game.preferences()["nickname"] == "Build_Check"
            window.withdraw()
            window.tabs.set("Settings")
            window.switch_language("RU")
            assert window.tabs.get() == "Настройки"
            window.switch_language("EN")
            window.tabs.set("Game & Servers")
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
            relay = window.relays[0]
            window.switch_language("RU")
            window.ping_result((relay, (12, 0)))
            window.received_status(network.status_snapshot({"relays": [
                {"host": relay.host, "port": relay.port, "players": 1, "room_code": "ABC234", "rooms": ["ABC234", "XYZ789"]}
            ]}))
            assert window.room_widgets[relay][0].cget("text") == "Комнаты: ABC234, XYZ789"
            assert "Игроки: 1/15" in window.cards[relay].cget("text")
            window.switch_language("EN")
            for relay, button in zip(window.relays, window.relay_buttons, strict=True):
                button.invoke()
                message = finish()
                if not message.startswith("Game started."):
                    raise RuntimeError(message)
                ini = (folder / game.INI).read_text()
                if relay == window.relays[0] and window.clipboard_get() != "ABC234":
                    raise RuntimeError("Play did not copy the selected room.")
                if "player_name = Build_Check" not in ini or f"relay_addr = {relay.address}" not in ini:
                    raise RuntimeError("Relay or nickname was not synchronized.")
            time.sleep(2)  # Let the final test batch close before removing the directory.
        finally:
            window.destroy()


if __name__ == "__main__":
    from launcher import Launcher
    verify(Launcher)
    print("Launcher smoke test passed.")
