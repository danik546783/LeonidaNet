"""Windows regression checks. All writes and process launches use disposable fixtures."""

import ctypes
import gc
import hashlib
import io
import json
import os
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import urllib.error
from urllib.parse import urlsplit
import zipfile
from pathlib import Path
from unittest.mock import patch

from PIL import Image

from smoke import startup_popup, submit_nickname
import host_metrics
import relay_monitor
import modals
import launcher as app
import installer
import maintenance
import game
import network
import social_client
from connection import OFFLINE


def close_test_window(window):
    for job in window.tk.call("after", "info"):
        window.tk.call("after", "cancel", job)
    window.destroy()


class LauncherIconTests(unittest.TestCase):
    def test_windows_icon_sizes_load(self):
        with Image.open(Path(app.__file__).with_name("leonida.ico")) as icon:
            self.assertEqual(icon.format, "ICO")
            for size in (16, 32, 48, 64, 256):
                with self.subTest(size=size):
                    frame = icon.ico.getimage((size, size))
                    frame.load()
                    self.assertEqual(frame.size, (size, size))


class LauncherModalTests(unittest.TestCase):
    def test_startup_and_input_after_dismissal(self):
        with patch.object(app.Launcher, "start"):
            window = app.Launcher(dict(nickname="QA", game_folder="", language="en"))
            self.addCleanup(close_test_window, window)
            window.update()
            self.assertIsNone(window.grab_current())
            window.support_popup()
            popup = startup_popup(window)
            self.assertIsInstance(popup, app.Modal)
            self.assertTrue(popup.winfo_viewable())
            image = window.header_art.cget("image").create_scaled_photo_image(2, "dark")
            self.assertEqual((image.width(), image.height()), (256, 152))
            close = popup.winfo_children()[0].winfo_children()[0]
            close._canvas.event_generate("<Button-1>")
            window.update()
            self.assertIsNone(window.grab_current())
            self.assertEqual(window.focus_get(), window)
            button = window.invite_btn
            canvas = button._canvas
            canvas.event_generate("<Enter>")
            self.assertEqual(canvas.itemcget("inner_parts", "fill"), button.cget("hover_color"))
            canvas.event_generate("<Leave>")
            self.assertEqual(canvas.itemcget("inner_parts", "fill"), button.cget("fg_color"))
            clicks = []
            button.configure(command=lambda: clicks.append(True))
            canvas.event_generate("<Button-1>")
            self.assertEqual(clicks, [True])
            window.support_popup()
            window.update()
            donate = window.grab_current().winfo_children()[0].winfo_children()[-1]
            with patch.object(window, "open_url") as browser:
                donate._canvas.event_generate("<Button-1>")
                browser.assert_called_once_with(game.FOOTER_URLS["donate_url"])
            self.assertIsNone(window.grab_current())
            refresh = window.refresh_btn
            self.assertEqual(refresh.master.winfo_children()[0].cget("text"), "Relay servers")
            self.assertEqual(refresh.cget("text"), "↻")
            self.assertEqual(refresh.cget("width"), refresh.cget("height"))

    def test_native_close_during_modal_and_busy_worker(self):
        window = app.Launcher(dict(nickname="QA", game_folder=""), start_services=False)
        window.update()
        window.support_popup()
        startup_popup(window)
        release = threading.Event()
        started = threading.Event()

        def work():
            started.set()
            release.wait(3)

        try:
            window.operation("Working", work, lambda _: self.fail("Callback after close"))
            self.assertTrue(started.wait(1))
            popup = window.grab_current()
            window.after(2000, window.quit)
            hwnd = ctypes.c_void_p(int(window.frame(), 16))
            self.assertTrue(ctypes.windll.user32.PostMessageW(hwnd, 0x0010, 0, 0))  # WM_CLOSE
            window.mainloop()
            self.assertTrue(window.shutdown.is_set())
            self.assertTrue(popup.dismissed)
            self.assertFalse(window.tk.call("after", "info"))
        finally:
            release.set()
            if not window.shutdown.is_set():
                close_test_window(window)

    def test_center_input_and_cleanup(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", language="en"), start_services=False)
        self.addCleanup(close_test_window, window)
        window.update()
        window.support_popup()
        popup = startup_popup(window)
        self.assertIsInstance(popup, app.Modal)

        for geometry in ("800x600+20+30", "880x640+100+60", "800x600+-540+30"):
            window.geometry(geometry)
            window.update()
            x, y = window.winfo_rootx(), window.winfo_rooty()
            width, height = window.winfo_width(), window.winfo_height()
            left, top, right, bottom = modals.work_area(window)
            rect = ctypes.wintypes.RECT()
            hwnd = ctypes.c_void_p(int(popup.frame(), 0))
            self.assertTrue(ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(rect)))
            w, h = rect.right - rect.left, rect.bottom - rect.top
            self.assertEqual(rect.left, max(left, min(x + (width - w) // 2, right - w)))
            self.assertEqual(rect.top, max(top, min(y + (height - h) // 2, bottom - h)))
        popup.focus_force()
        popup.event_generate("<Escape>")
        window.update()
        self.assertIsNone(window.grab_current())

        for menu in (window.runner_menu, window.build_menu):
            menu._open_dropdown_menu()
            dialog = window.grab_current()
            self.assertIsInstance(dialog, app.Modal)
            dialog.withdraw()
            self.assertIsNone(window.grab_current())
            dialog.destroy()

        with tempfile.TemporaryDirectory() as directory:
            window.folder.set(directory)
            with patch.object(app.filedialog, "askdirectory", return_value="") as picker:
                window.browse()
                self.assertIs(picker.call_args.kwargs["parent"], window)
                self.assertEqual(picker.call_args.kwargs["initialdir"], directory)
                self.assertEqual(window.folder.get(), directory)
            with patch.object(app.filedialog, "askopenfilename", return_value="") as picker:
                window.choose_executable()
                self.assertIs(picker.call_args.kwargs["parent"], window)
                self.assertEqual(picker.call_args.kwargs["initialdir"], directory)
        self.assertIsNone(window.grab_current())


class LaunchStatusTests(unittest.TestCase):
    def test_selected_room_sound_and_status_updates(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", language="en",
                                   notify_players=True), start_services=False)
        self.addCleanup(close_test_window, window)
        first, second = window.relays[:2]
        with patch.object(window, "bell") as sound:
            window.ping_result((first, (10, 0)))
            window.ping_result((second, (11, 0)))
            def sample(a, b):
                window.received_status(("", True, {first.address: (("ABC234",), a),
                                                    second.address: (("KLM234",), b)}))
            sample(0, 0)
            sample(0, 3)
            sound.assert_not_called()
            sample(1, 3)
            sample(2, 3)
            sound.assert_called_once()
            self.assertEqual(window.active_code(first), "ABC234")
            self.assertIn("Players: 2/15", window.cards[first].cget("text"))
            window.received_status(("", None, {}))
            self.assertEqual(window.room_widgets[first][1].cget("state"), "disabled")

    def test_partial_ping_results_follow_status_in_either_order(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", github_repo=game.DEFAULT_REPO,
                                   language="en"), start_services=False)
        window.withdraw()
        self.addCleanup(close_test_window, window)
        first, second, third = window.relays
        # Drive the two independent callbacks in a deterministic order.
        with patch.object(window, "worker"):
            window.refresh()
            window.ping_result((first, None))
            window.ping_result((second, (41.0, 7)))
            self.assertIn("Checking", window.cards[first].cget("text"))
            self.assertIn("41.0 ms", window.cards[second].cget("text"))
            self.assertIn("Players: 7/15", window.cards[second].cget("text"))
            window.received_status(("Launch soon", False, {}))
            window.ping_result((third, None))
            for port in (first, third):
                self.assertIn("Scheduled", window.cards[port].cget("text"))
                self.assertEqual(window.cards[port].cget("text_color"), app.YELLOW)
            self.assertEqual(window.banner_text.cget("text"), "Launch soon")
            self.assertEqual(window.banner.winfo_manager(), "grid")
            self.assertEqual(window.refresh_btn.cget("state"), "normal")
            for live in (True, None):
                window.refresh()
                window.received_status(("", live, {}))
                for port in window.relays:
                    window.ping_result((port, None))
                    self.assertIn("Offline", window.cards[port].cget("text"))
                self.assertEqual(window.banner_text.cget("text"), app.TEST_BANNER)

    def test_status_request(self):
        sample = json.dumps({"banner": "  Pre-launch  ", "servers_live": False}).encode()
        with patch("urllib.request.urlopen", return_value=io.BytesIO(sample)) as fetch:
            self.assertEqual(network.launch_status(), ("Pre-launch", False, {}))
            self.assertTrue(fetch.call_args.args[0].full_url.startswith(network.STATUS_URL + "?refresh="))
            self.assertEqual(fetch.call_args.kwargs["timeout"], 3)


class Fixture(unittest.TestCase):
    def setUp(self):
        gc.collect()  # Finalize previous Tk fixtures on the UI thread before starting workers.
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.folder = self.root / "Game With Spaces"
        self.folder.mkdir()
        self.exe = self.folder / "GTA6.exe"
        self.exe.touch()
        self.game = game.locate(self.folder)

    def test_settings_survive_reopening_launcher(self):
        with patch.object(game, "PREFERENCES", self.root / "launcher_config.json"), patch("social_client.confirm_nickname"):
            for attempt in range(2):
                window = app.Launcher(dict(game.preferences(), language="en"), start_services=False)
                try:
                    if attempt == 0:
                        popup = startup_popup(window)
                        self.assertIsInstance(popup, app.RequiredModal)
                        popup.event_generate("<Escape>")
                        popup.tk.call(popup.protocol("WM_DELETE_WINDOW"))
                        submit_nickname(popup, "[Admin]QA")
                        self.assertIs(window.grab_current(), popup)
                        with patch.object(game, "save_preferences", side_effect=OSError("disk full")):
                            submit_nickname(popup, "Valid")
                        self.assertIs(window.grab_current(), popup)
                        submit_nickname(popup, "Saved_QA")
                    window.update()
                    self.assertIsNone(window.grab_current())
                    for key in ("install", "play", "settings"):
                        window.navigation[key].invoke()
                        window.update()
                        self.assertEqual([k for k, p in window.pages.items() if p.winfo_ismapped()], [key])
                    page = window.pages["settings"]
                    def descendants(widget):
                        for child in widget.winfo_children():
                            yield child
                            yield from descendants(child)
                    switches = [w for w in descendants(page) if isinstance(w, app.ctk.CTkSwitch)]
                    self.assertEqual(len(switches), 3)
                    minimize = next(w for w in descendants(page) if isinstance(w, app.ctk.CTkRadioButton)
                                    and w.cget("text") == "Minimize")
                    for switch in switches:
                        auto_copy = switch.cget("text") == "Auto-copy the active room code on Play"
                        if attempt == 0:
                            self.assertEqual(switch.get(), "on" if auto_copy else "off")
                            switch.toggle()
                        self.assertEqual(switch.get(), "off" if auto_copy else "on")
                    if attempt == 0:
                        minimize.invoke()
                        window.nickname.set("Saved_QA")
                        window.update()
                        window.name_input._entry.event_generate("<FocusOut>")
                        window.update()
                        self.assertEqual(game.preferences()["nickname"], "Saved_QA")
                    else:
                        self.assertEqual(window.nickname.get(), "Saved_QA")
                    self.assertEqual(minimize.cget("variable").get(), "minimize")
                finally:
                    close_test_window(window)
            settings = game.preferences()
            self.assertTrue(all(settings[k] for k in ("fast_spawn", "notify_players")))
            self.assertEqual(settings["after_launch"], "minimize")

    def test_save_snapshot_restore_and_recovery(self):
        profile = self.folder / game.SAVE_PROFILE
        slot = profile / "slot" / "0"
        slot.parent.mkdir(parents=True)
        slot.write_bytes(b"first")
        with patch.object(game, "PREFERENCES", self.root / "private" / "launcher_config.json"):
            backup = maintenance.manage_saves(self.game)
            self.assertEqual((backup / "profile/slot/0").read_bytes(), b"first")
            slot.write_bytes(b"second")
            (profile / "extra").touch()
            maintenance.manage_saves(self.game, backup)
            self.assertEqual(slot.read_bytes(), b"first")
            self.assertFalse((profile / "extra").exists())
            previous, = set(backup.parent.iterdir()) - {backup}
            self.assertEqual((previous / "profile/slot/0").read_bytes(), b"second")
            self.assertTrue((previous / "profile/extra").is_file())
            with self.assertRaises(ValueError):
                maintenance.manage_saves(self.game, self.root)
            with patch.object(maintenance.shutil, "copytree", side_effect=OSError("disk full")):
                with self.assertRaises(OSError):
                    maintenance.manage_saves(self.game, backup)
            self.assertEqual(slot.read_bytes(), b"first")

    def test_diagnostics_only_report_public_fields(self):
        for name in ("account.key", "creator.key"):
            (self.folder / name).write_text("private-content")
        (self.folder / "dxgi.dll").write_bytes(b"truncated")
        shutil.copyfile(sys.executable, self.exe)
        with patch.object(network, "direct_status", side_effect=[(1, ("SECRET",)), None, (0, ())]) as probe:
            report = maintenance.support_report(app.VERSION, self.folder)
        self.assertEqual([call.args[0] for call in probe.call_args_list], list(game.DEFAULT_RELAYS))
        for public in (app.VERSION, "EXE запуска: OK", "dxgi.dll: повреждён", "Menyoo.asi: отсутствует",
                       "27019", "27020 — нет ответа", "27021"):
            self.assertIn(public, report)
        for private in (str(self.folder), "account.key", "creator.key", "private-content", "SECRET"):
            self.assertNotIn(private, report)
        self.exe.unlink()
        with patch.object(network, "direct_status", return_value=None):
            self.assertIn("отсутствует файл запуска", maintenance.support_report(app.VERSION, self.folder))

    def test_invalid_stored_nickname_requires_confirmation(self):
        prefs = self.root / "launcher_config.json"
        with patch.object(game, "PREFERENCES", prefs):
            for value in (None, "Админ", "Admin"):
                game.save_preferences(dict(game.preferences(), nickname=value))
                window = app.Launcher(game.preferences(), start_services=False)
                try:
                    popup = startup_popup(window)
                    self.assertIsInstance(popup, app.RequiredModal)
                finally:
                    window.close()

    def test_offline_nickname_is_session_only_and_singleplayer_works(self):
        prefs = self.root / "private" / "prefs.json"
        with patch.object(game, "PREFERENCES", prefs), patch("urllib.request.OpenerDirector.open",
                                                             side_effect=socket.gaierror("DNS failed")):
            window = app.Launcher(dict(game.preferences(), game_folder=str(self.folder)), start_services=False)
            self.addCleanup(close_test_window, window)
            submit_nickname(startup_popup(window), "LocalQA")
            self.assertEqual(window.notice.cget("text"), OFFLINE)
            self.assertEqual(window.settings["nickname"], "")
            self.assertFalse(window.save(online=True))
            self.assertEqual(game.preferences()["nickname"], "")
            with patch.object(window, "operation", side_effect=lambda _, work, done: work()), patch.object(game, "launch") as launch:
                window.play()
            self.assertEqual(launch.call_args.args[1:3], ("LocalQA", None))

    def test_refused_rename_keeps_preferences(self):
        with patch.object(game, "PREFERENCES", self.root / "prefs.json"):
            settings = dict(game.preferences(), nickname="Old")
            game.save_preferences(settings)
            window = app.Launcher(settings, start_services=False)
            self.addCleanup(close_test_window, window)
            window.nickname.set("Taken")
            message = "Этот ник уже занят другим игроком"
            with patch.object(social_client, "confirm_nickname", side_effect=social_client.SocialError(message)):
                self.assertFalse(window.save(sync=True))
            self.assertEqual(window.notice.cget("text"), message)
            self.assertEqual(game.preferences()["nickname"], "Old")

    def test_network_errors_in_downloads_manifest_and_friends(self):
        data = self.root / "data"
        data.mkdir()
        (data / "game_scarlett_master.exe").touch()
        config = json.loads(Path(installer.__file__).with_name("manifest.json").read_text())
        build = next(r for r in config["runners"] if r["title"] == "Vodka")["builds"][0]
        for error in (socket.gaierror("DNS"), urllib.error.URLError("offline"), TimeoutError(), OSError("down")):
            with self.subTest(error=type(error)), patch("urllib.request.urlopen", side_effect=error), patch(
                    "urllib.request.OpenerDirector.open", side_effect=error):
                for operation in (network.manifest, lambda: social_client.friends({}),
                                  lambda: installer.download(config, self.root / "mod.zip", lambda *_: None),
                                  lambda: installer.install_build("Vodka", build, self.root, data, "QA", 27019,
                                                                 "series-s", config, lambda *_: None)):
                    with self.assertRaises(ConnectionError) as caught:
                        operation()
                    self.assertEqual(str(caught.exception), OFFLINE)

    def test_staff_key_and_ascii(self):
        with patch.object(game, "PREFERENCES", self.root / "launcher_config.json"):
            for name in ("Creator", "ADMIN", "Owner", "moderator", "mod", "dev", "Staff", "System",
                         "LeonidaNet", "[aDmIn]QA", "[Creator] danik", "[Owner]X"):
                with self.assertRaisesRegex(ValueError, "creator key"):
                    game.nickname(name)
            (self.root / "creator.key").touch()
            self.assertEqual(game.nickname("[Creator] danik"), "[Creator] danik")
            for name in ("РРјСЏ", "QA QA", "a" * 24, "QA\n", "[creator] РёРіСЂРѕРє"):
                with self.assertRaises(ValueError):
                    game.nickname(name)
            self.assertEqual(game.nickname("QA_9-[x]"), "QA_9-[x]")

    def test_room_packets_reach_status_feed(self):
        relays = [dict(host="localhost", port=n+100, local_port=n) for n in host_metrics.PORTS]
        for file in ("manifest.json", "status.json"):
            (self.root / file).write_text(json.dumps({"relays": relays}))
        def packet(op, body):
            return struct.pack("<4sBBH", b"MYRL", 1, op, len(body)) + body

        now = time.time()
        def register(members, endpoint, peer, code):
            channel = relay_monitor.Channel(None, ("127.0.0.1", endpoint), now)
            members.request(channel, packet(1, struct.pack("<IBBH", peer, 1, 0, 0)))
            members.reply(channel, packet(2, code + bytes(22)), now)
            return channel

        first, second = relay_monitor.Membership(), relay_monitor.Membership()
        for client in (40001, 40002, 40003):
            channel = register(first, client, 123, b"ABC234")
        register(second, 40001, 123, b"KLM234")
        def feed():
            for n, members in zip(host_metrics.PORTS, (first, second)):
                (self.root / f"relay-{n}.metrics").write_text(json.dumps(members.snapshot(now)))
            host_metrics.update(self.root)
            self.assertFalse(host_metrics.update(self.root))
            return json.loads((self.root / "status.json").read_bytes())["relays"]
        a, b, unknown = feed()
        self.assertEqual((a["players"], a["rooms"]), (1, ["ABC234"]))
        self.assertEqual((b["players"], b["rooms"]), (1, ["KLM234"]))
        self.assertIsNone(unknown["players"])
        register(first, 40004, 456, b"AAA123")
        a = feed()[0]
        self.assertEqual((a["players"], a["rooms"], a["room_code"]), (2, ["AAA123", "ABC234"], "ABC234"))
        override = self.root / "relay-27019.room"
        override.write_text("xyz-789")
        self.assertEqual(feed()[0]["rooms"], ["XYZ789"])
        override.write_text("")
        self.assertEqual(feed()[0]["rooms"], [])
        override.unlink()
        first.request(channel, packet(8, b"ABC234" + struct.pack("<HI", 0, 123)))
        self.assertEqual(feed()[0]["rooms"], ["AAA123"])
        now += 25
        self.assertEqual((feed()[0]["players"], feed()[1]["rooms"]), (0, []))
        self.assertIsNone(feed()[0]["room_code"])
        (self.root / "relay-27019.metrics").write_text("3")
        network.export_metrics(self.root)
        live = json.loads((self.root / "status-live.json").read_bytes())
        self.assertIsNone(live["relays"][0]["players"])

    def test_room_card_and_clipboard(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", language="ru"), start_services=False)
        self.addCleanup(close_test_window, window)
        relay = window.relays[0]
        label, copy = window.room_widgets[relay]
        entry = dict(host=relay.host, port=relay.port, players=1, room_code="AbC-123",
                     rooms=["xyz789", "ABC123", "bad"])
        window.received_status(network.status_snapshot({"relays": [entry]}))
        self.assertEqual(label.cget("text"), "Комнаты: ABC123, XYZ789")
        copy.invoke()
        self.assertEqual(window.clipboard_get(), "ABC123")
        del entry["rooms"]
        window.received_status(network.status_snapshot({"relays": [entry]}))
        self.assertEqual(label.cget("text"), "Комната: ABC123")
        entry["players"] = 0
        window.received_status(network.status_snapshot({"relays": [entry]}))
        self.assertEqual(label.cget("text"), "Комната: —")
        self.assertEqual(copy.cget("state"), "disabled")
        entry.update(players=3, observed_at=time.time()-100)
        self.assertEqual(network.status_snapshot({"relays":[entry]})[2][relay.address], ((), None))

    def test_direct_card_staleness_and_ordering(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", language="en"), start_services=False)
        self.addCleanup(close_test_window, window)
        window.poll_id = 1
        relay = window.relays[0]
        card = window.cards[relay]
        with patch.object(app.time, "monotonic", return_value=100) as clock:
            window.direct_result(relay, 1, (0, ()))
            self.assertIn("0/15", card.cget("text"))
            window.direct_result(relay, 3, (2, ("ABC123",)))
            window.direct_result(relay, 2, (0, ()))
            clock.return_value = 104
            window.direct_result(relay, 4, None)
            self.assertIn("2/15 (4s)", card.cget("text"))
            self.assertEqual(window.active_code(relay), "ABC123")
            for seq in (5, 6):
                window.direct_result(relay, seq, None)
            self.assertIn("—/15", card.cget("text"))
            self.assertFalse(window.active_code(relay))
            window.direct_result(relay, 7, (1, ("ABC123",)))
            clock.return_value += 8
            window.direct_result(relay, 8, None)
            self.assertIn("—/15", card.cget("text"))

    def test_jason_save_seeds_once(self):
        profile = self.folder / game.SAVE_PROFILE
        engine = self.folder / "bin/larp.exe"
        engine.parent.mkdir()
        engine.touch()
        (self.folder / "series-s.cmd").touch()
        (engine.parent / "dxgi.dll").touch()
        ini = engine.parent / game.INI
        ini.parent.mkdir()
        ini.touch()
        selected = game.locate(engine.parent)
        slots = {p.relative_to(game.JASON_SAVE): p.read_bytes() for p in game.JASON_SAVE.rglob("*") if p.is_file()}
        self.assertEqual({p.parts[0].split("~")[0] for p in slots}, {"SARC0015", "Player", "SettingsProfileSettings"})
        slot = next(iter(slots))
        (profile / slot).parent.mkdir(parents=True)
        (profile / slot).write_bytes(b"original")
        (profile / "extra").write_bytes(b"keep")
        with patch.object(game, "start_external") as runner:
            runner.return_value.wait.side_effect = subprocess.TimeoutExpired("larp", 2)
            game.launch(selected, "QA", None)
            self.assertEqual((profile / slot).read_bytes(), b"original")
            game.launch(selected, "QA", None, fast_spawn=True)
        for path, data in slots.items():
            self.assertEqual((profile / path).read_bytes(), data)
        backup = profile.with_name(profile.name + ".before-jason")
        self.assertEqual((backup / slot).read_bytes(), b"original")
        self.assertEqual((profile / "extra").read_bytes(), b"keep")
        (profile / slot).write_bytes(b"progress")
        self.assertFalse(game.seed_jason_save(self.game))
        self.assertEqual((profile / slot).read_bytes(), b"progress")
        self.assertEqual((backup / slot).read_bytes(), b"original")

    def test_build_zip_and_mod_share_dedicated_runner(self):
        base = self.root / "Downloads"
        base.mkdir()
        (base / "keep.zip").write_bytes(b"personal archive")
        data = self.root / "data"
        data.mkdir()
        (data / "game_scarlett_master.exe").touch()
        runner_url = "https://git.larpcity.xyz/larpcity/larp/releases/download/v1/test.zip"
        mod_url = "https://github.com/joeplenty/menyoo-dx12/releases/download/v1/test.zip"

        def archive(files):
            result = io.BytesIO()
            with zipfile.ZipFile(result, "w") as bundle:
                for name, contents in files.items():
                    bundle.writestr(name, contents)
            return result.getvalue()

        runner = archive({"wrapper/bin/larp.exe": b"runner", "wrapper/series-s.cmd": b"fixture"})
        mod = archive({"release/dxgi.dll": b"menyooConfig.ini", "release/dinput8.dll": b"loader",
                       "release/Menyoo.asi": b"mod", "release/menyooStuff/menyooConfig.ini": b"[coop]"})
        config = dict(mod_zip_url=mod_url, mod_sha256=hashlib.sha256(mod).hexdigest())

        def stream(url, **kwargs):
            if url == installer.MENYOO_LATEST:
                raise OSError("offline")
            response = io.BytesIO({runner_url: runner, mod_url: mod}[url])
            response.geturl = lambda: url
            response.headers = {}
            return response

        with patch("installer.urllib.request.urlopen", side_effect=stream):
            args = (data, "QA", 27019, "series-s", config, lambda *args: None)
            root = installer.install_build("Larp", {"url": runner_url}, base, *args)
            self.assertEqual(root, base / "Larp")
            self.assertEqual(set(base.iterdir()), {root, base / "keep.zip"})
            self.assertEqual(set(p.name for p in root.iterdir()), {"bin", "series-s.cmd", "game-dir.txt"})
            self.assertEqual((root / "game-dir.txt").read_text(), str(data))
            for file in (*installer.MOD_BINARIES, game.INI):
                self.assertTrue((game.locate(root).mod_dir / file).is_file())
            with self.assertRaisesRegex(ValueError, "already exist"):
                installer.install_build("Larp", {"url": runner_url}, root, *args, install_mod=False)
            self.assertEqual((root / "bin/larp.exe").read_bytes(), b"runner")
            self.assertFalse(list(root.rglob("*.zip")))
            self.assertFalse(list(root.rglob(".leonidanet-*")))
            self.assertEqual(installer.build_folder(base / "lArP", "Larp"), root)
            renamed = root.rename(base / "My runner")
            actual = installer.install_build("Larp", None, renamed / "bin", *args, install_runner=False, fast_spawn=True)
            self.assertTrue((renamed / game.SAVE_PROFILE / ".leonidanet-jason").is_file())
            self.assertEqual(actual, renamed)
            self.assertFalse((renamed / "Larp").exists())
        with self.assertRaises(ValueError):
            installer.build_folder(base, "../escape")

    def test_install_target_preview_and_play_preferences(self):
        base = self.root / "Games"
        data = self.root / "data"
        data.mkdir()
        (data / "game_scarlett_master.exe").touch()
        with patch.object(game, "PREFERENCES", self.root / "prefs/launcher_config.json"):
            window = app.Launcher(dict(game.preferences(), nickname="QA", language="en"), start_services=False)
            try:
                window.install_folder.set(str(base))
                self.assertEqual(Path(window.install_target.get()), base / "Larp")
                window.runner_menu.set("Vodka")
                window.choose_runner("Vodka")
                expected = base / "Vodka"
                self.assertEqual(Path(window.install_target.get()), expected)
                window.data_folder.set(str(data))
                window.mod_check.deselect()
                url = window.builds[window.build_menu.get()]["url"]
                buffer = io.BytesIO()
                with zipfile.ZipFile(buffer, "w") as bundle:
                    bundle.writestr("vodka.exe", b"fixture runner")
                response = io.BytesIO(buffer.getvalue())
                response.geturl = lambda: url
                response.headers = {}
                with patch("installer.urllib.request.urlopen", return_value=response), patch.object(
                        window, "worker", side_effect=lambda work, done, failed: done(work())):
                    window.install_build()
                self.assertEqual(window.folder.get(), str(expected))
                self.assertEqual(game.preferences()["game_folder"], str(expected))
                self.assertEqual(window.locate_game().exe, expected / "vodka.exe")
                self.assertEqual(list(base.iterdir()), [expected])
            finally:
                close_test_window(window)

    def test_patch_existing_ini(self):
        path = self.folder / game.INI
        path.parent.mkdir()
        original = b"\xef\xbb\xbf[coop]\r\nplayer_name = old  ; note\r\n[custom]\r\nrelay_addr=test\r\n"
        path.write_bytes(original)
        game.patch_coop(self.game, "New", 27020)
        expected = original.replace(b"old", b"New").replace(b"[custom]", b"relay_addr = 169.40.37.158:27020\r\n[custom]")
        self.assertEqual(path.read_bytes(), expected)
        game.patch_coop(self.game, "New", 27020)
        self.assertEqual(path.read_bytes(), expected)

    def test_menyoo_cleanup_after_archive_validation(self):
        source = self.folder / "Menyoo-current.zip"
        with zipfile.ZipFile(source, "w") as archive:
            archive.writestr("dxgi.dll", b"new")
            archive.writestr(game.INI.as_posix(), b"[coop]")
        stale = ["Menyoo.asi", "dinput8.dll", "menyoo-old.zip"]
        for name in stale + ["dxgi.dll", "unrelated.zip"]:
            (self.folder / name).write_bytes(b"old menyooConfig.ini")
        with self.assertRaises(RuntimeError):
            def interrupt(msg, progress):
                if msg.startswith("Installing"):
                    raise RuntimeError("interrupted")
            installer.install(self.game, "QA", 27019, interrupt, local=source)
        self.assertTrue(all((self.folder / name).is_file() for name in stale))
        installer.install(self.game, "QA", 27019, lambda *_: None, local=source)
        self.assertTrue(all(not (self.folder / name).exists() for name in stale))
        self.assertEqual((self.folder / "dxgi.dll").read_bytes(), b"new")
        self.assertTrue(source.is_file() and (self.folder / "unrelated.zip").is_file())

    def test_menyoo_latest_and_manifest_fallback(self):
        config = {"mod_version": "3.6.0", "mod_sha256": "1" * 64}
        url = "https://github.com/joeplenty/menyoo-dx12/releases/download/v4/Menyoo-DX12-v4-Windows-x64.zip"
        asset = dict(browser_download_url=url, digest="sha256:" + "2" * 64, size=456)
        release = dict(tag_name="v4", assets=[dict(asset, browser_download_url="https://other.invalid/file.zip"), asset])
        with patch("installer.urllib.request.urlopen", return_value=io.BytesIO(json.dumps(release).encode())) as get:
            result = installer.resolve_menyoo(config)
        self.assertEqual(get.call_args.args, (installer.MENYOO_LATEST,))
        self.assertEqual(result, dict(mod_version="4", mod_zip_url=url, mod_sha256="2"*64, mod_size=456))
        for response in (b"{}", b"invalid json", OSError("offline")):
            with patch("installer.urllib.request.urlopen", side_effect=response if isinstance(response, OSError)
                       else lambda *_args, **_kw: io.BytesIO(response)):
                self.assertEqual(installer.resolve_menyoo(config), config)

    def test_restore_and_launch(self):
        (self.folder / "dxgi.dll").write_bytes(b"existing overlay")
        local = self.root / "source"
        (local / game.INI).parent.mkdir(parents=True)
        (local / game.INI).write_bytes(b"[coop]\n")
        (local / "dxgi.dll").write_bytes(b"menyooConfig.ini")
        installer.install(self.game, "QA", 27019, lambda *args: None, local=local)
        self.assertEqual((self.folder / "dxgi_chain.dll").read_bytes(), b"existing overlay")
        path = self.folder / game.INI
        path.write_bytes(b"[custom]\nkeep=yes\n")
        extra = path.parent / "PlayersOwnScript.ms"
        extra.write_bytes(b"custom")
        for port in game.PORTS:
            with patch("game.subprocess.Popen") as popen:
                popen.return_value.wait.side_effect = subprocess.TimeoutExpired("GTA6.exe", 2)
                game.launch(self.game, "QA", port)
                self.assertEqual(popen.call_args.args[0], [str(self.exe)])
                self.assertEqual(popen.call_args.kwargs["cwd"], self.folder)
                self.assertIn(f"{game.HOST}:{port}", path.read_text())
                self.assertIn("keep=yes", path.read_text())
        before = path.read_bytes()
        backup = installer.install(self.game, "New", 27019, lambda *args: None, local=local)
        self.assertEqual((backup / game.INI).read_bytes(), before)
        self.assertIn("keep=yes", path.read_text())
        self.assertIn("player_name = New", path.read_text())
        self.assertEqual(extra.read_bytes(), b"custom")

    def test_cache_scope(self):
        local = self.root / "local"
        cache = local / "D3DSCache"
        cache.mkdir(parents=True)
        shaders = self.folder / "cache/shaders/01"
        shaders.mkdir(parents=True)
        (cache / "part.cache").touch()
        (shaders / ("1" * 62)).touch()
        (shaders / "game-save.sav").touch()
        (self.folder / "shaders.rpf").touch()
        with patch.dict(os.environ, LOCALAPPDATA=str(local)):
            self.assertEqual(game.clear_caches(self.game, build_only=True), (1, 0))
            self.assertTrue((cache / "part.cache").is_file())
            self.assertEqual(game.clear_caches(self.game), (1, 0))
        self.assertTrue((shaders / "game-save.sav").is_file())
        self.assertTrue((self.folder / "shaders.rpf").is_file())

    def test_bootstrap_priority_and_override(self):
        for name in ("GTAVI.exe", "start.bat", "Launcher.exe", "PlayGTAVI.exe"):
            (self.folder / name).touch()
            self.assertEqual(game.locate(self.folder).exe.name, name)
        self.assertEqual(game.locate(self.folder, self.exe).exe, self.exe)

    def test_vodka_launcher_starts_directly(self):
        folder = self.root / "Vodka build"
        folder.mkdir()
        (folder / "start.bat").touch()
        (folder / "play.cmd").touch()
        launcher = folder / "vodka-launcher.exe"
        launcher.touch()
        self.assertEqual(game.existing_runner_folder(folder), folder)
        (folder / "dxgi.dll").touch()
        ini = folder / game.INI
        ini.parent.mkdir()
        ini.touch()
        selected = game.locate(folder)
        self.assertEqual(selected.exe, launcher)
        with patch("game.subprocess.Popen") as popen:
            popen.return_value.wait.side_effect = subprocess.TimeoutExpired("vodka", 2)
            game.launch(selected, "QA", game.PORTS[0])
        # vodka-launcher.exe runs on its own — no cmd.exe/.bat wrapper like Larp presets.
        self.assertEqual(popen.call_args.args[0], [str(launcher)])
        self.assertEqual(popen.call_args.kwargs["cwd"], folder)
        # Nickname and relay still reach the game through the patched Menyoo config.
        synced = ini.read_text(encoding="utf-8")
        self.assertIn("player_name = QA", synced)
        self.assertIn(f"relay_addr = {game.legacy_relay(game.PORTS[0]).address}", synced)
        # Without the launcher exe the batch-script fallback still resolves.
        launcher.unlink()
        self.assertEqual(game.locate(folder).exe, folder / "start.bat")

    def test_larp_launch_path_unchanged(self):
        folder = self.root / "Larp build"
        (folder / "bin").mkdir(parents=True)
        engine = folder / "bin/larp.exe"
        engine.touch()
        script = folder / "series-s.cmd"
        script.touch()
        (folder / "bin/dxgi.dll").touch()
        ini = folder / "bin" / game.INI
        ini.parent.mkdir(parents=True)
        ini.touch()
        selected = game.locate(folder)
        self.assertEqual(selected.exe, engine)
        self.assertEqual(selected.startup, script)
        with patch("game.subprocess.Popen") as popen:
            popen.return_value.wait.side_effect = subprocess.TimeoutExpired("larp", 2)
            game.launch(selected, "QA", None)
        # Larp keeps its preset script wrapped in cmd.exe.
        args = popen.call_args.args[0]
        self.assertEqual(len(args), 4)
        self.assertTrue(args[0].lower().endswith("cmd.exe"))
        self.assertEqual(args[1:], ["/d", "/c", r".\series-s.cmd"])
        self.assertEqual(popen.call_args.kwargs["cwd"], folder)
        self.assertIn("player_name = QA", ini.read_text(encoding="utf-8"))

    def test_download_install_and_invalid_digest(self):
        body = io.BytesIO()
        with zipfile.ZipFile(body, "w") as bundle:
            bundle.writestr("release/dxgi.dll", b"fixture")
            for mode in ("trainer", "online", "both"):
                bundle.writestr(f"release/bins/{mode}/dxgi.dll", mode.encode())
            bundle.writestr("release/menyooStuff/menyooConfig.ini", b"[custom]\nkeep=1\n")
            bundle.writestr("release/addons/menyoo_chaos_pack.dll", b"optional")
            bundle.writestr("release/Update-Menyoo.cmd", b"unused")
        url = "https://github.com/joeplenty/menyoo-dx12/releases/download/v1/mod.zip"
        config = dict(mod_zip_url=url, mod_sha256=hashlib.sha256(body.getvalue()).hexdigest(),
                      mod_size=len(body.getvalue()))
        def stream(*args, **kwargs):
            result = io.BytesIO(body.getvalue())
            result.headers = {}
            result.geturl = lambda: url
            return result
        with patch("installer.urllib.request.urlopen", side_effect=stream):
            installer.install(self.game, "QA", 27021, lambda *args: None, config=config)
            self.assertIn("relay_addr = 169.40.37.158:27021", (self.folder / game.INI).read_text())
            self.assertEqual((self.folder / "dxgi.dll").read_bytes(), b"both")
            self.assertEqual((self.folder / "menyooStuff/install_mode.txt").read_text().strip(), "both")
            self.assertFalse((self.folder / "addons").exists())
            self.assertFalse((self.folder / "Update-Menyoo.cmd").exists())
            with self.assertRaisesRegex(ValueError, "size"):
                installer.install(self.game, "Changed", 27019, lambda *args: None,
                                  config=dict(config, mod_size=config["mod_size"] + 1))
            config["mod_sha256"] = "1" * 64
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                installer.install(self.game, "Changed", 27019, lambda *args: None, config=config)
            self.assertIn("player_name = QA", (self.folder / game.INI).read_text())

    def test_invalid_archive_leaves_game_intact(self):
        archive = self.root / "invalid.zip"
        with zipfile.ZipFile(archive, "w") as bundle:
            bundle.writestr("dxgi.dll", b"fixture")
            bundle.writestr("menyooStuff/menyooConfig.ini", b"[coop]")
            bundle.writestr("menyooStuff/../other.ini", b"bad")
        with self.assertRaises(ValueError):
            installer.install(self.game, "QA", 27019, lambda *args: None, local=archive)
        self.assertEqual(list(self.folder.iterdir()), [self.exe])

    def test_reserved_peer_probe(self):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        exe = os.environ.get("MENYOO_RELAY_EXE")
        if not exe:
            self.skipTest("Set MENYOO_RELAY_EXE to test with a local Menyoo relay.")
        relay = subprocess.Popen([exe, "--bind", f"127.0.0.1:{port}"],
                                 stdout=subprocess.PIPE, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            self.assertIn(b"listening", relay.stdout.readline())
            results = {}
            endpoint = game.Relay("Test", "127.0.0.1", port)
            network.refresh(results.__setitem__, (endpoint,))
            self.assertIsNotNone(results[endpoint])
        finally:
            relay.terminate()
            relay.communicate(timeout=5)

    def test_monitored_relay_on_loopback(self):
        exe = os.environ.get("MENYOO_RELAY_EXE")
        if not exe:
            self.skipTest("Set MENYOO_RELAY_EXE for the monitored relay integration test.")
        ready, stop = threading.Event(), threading.Event()
        samples, errors = [], []
        with socket.socket(type=socket.SOCK_DGRAM) as front, socket.socket(type=socket.SOCK_DGRAM) as back:
            front.bind(("127.0.0.1", 0))
            back.bind(("127.0.0.1", 0))
            port, backend = front.getsockname()[1], back.getsockname()[1]

        def publish(peers):
            samples.append(peers)
            ready.set()
            if stop.is_set():
                raise InterruptedError()

        def monitor():
            try:
                relay_monitor.serve(exe, port, publish, backend_port=backend)
            except InterruptedError:
                pass
            except Exception as error:
                errors.append(error)
                ready.set()

        def send(client, op, body):
            client.send(struct.pack("<4sBBH", b"MYRL", 1, op, len(body)) + body)

        def receive(client, op):
            data = client.recv(4096)
            self.assertEqual(relay_monitor.kind(data), op, data)
            return data

        def wait_count(count):
            end = time.monotonic() + 5
            while time.monotonic() < end and len(samples[-1]) != count:
                time.sleep(.05)
            self.assertEqual(len(samples[-1]), count)

        worker = threading.Thread(target=monitor)
        worker.start()
        try:
            self.assertTrue(ready.wait(5))
            self.assertFalse(errors, errors)
            endpoint = game.Relay("Test", "127.0.0.1", port)
            for seq in range(3):
                self.assertEqual(network.direct_status(endpoint, seq), (0, ()))
            with socket.socket(type=socket.SOCK_DGRAM) as host, socket.socket(type=socket.SOCK_DGRAM) as guest:
                for client in (host, guest):
                    client.settimeout(3)
                    client.connect(("127.0.0.1", port))
                for _ in range(3):
                    send(host, 1, struct.pack("<IBBH", 123, 1, 0, 0))
                    reply = receive(host, 2)
                    self.assertEqual(int.from_bytes(reply[18:20], "little"), host.getsockname()[1])
                room = reply[8:14]
                self.assertEqual(network.direct_status(endpoint, 4), (1, (room.decode(),)))
                wait_count(1)
                self.assertEqual(samples[-1][123][0], room.decode())
                send(guest, 3, room + struct.pack("<BBIHH", 1, 0, 456, 0, 0))
                joined = receive(guest, 4)
                self.assertEqual(int.from_bytes(joined[22:24], "little"), guest.getsockname()[1])
                self.assertEqual(int.from_bytes(joined[50:52], "little"), host.getsockname()[1])
                wait_count(2)
                for client, peer in ((guest, 456), (host, 123)):
                    send(client, 8, room + struct.pack("<HI", 0, peer))
                wait_count(0)
                self.assertEqual(network.direct_status(endpoint, 5), (0, ()))
        finally:
            stop.set()
            worker.join(6)
        self.assertFalse(worker.is_alive())
        self.assertFalse(errors, errors)

    base = f"https://github.com/{game.DEFAULT_REPO}/releases"

    @staticmethod
    def response(data, url="", **headers):
        stream = io.BytesIO(data)
        stream.geturl = lambda: url
        stream.headers = headers
        return stream

    def test_release_selection(self):
        def latest(tag, assets=(), **fields):
            body = json.dumps(dict(tag_name=tag, assets=assets, **fields)).encode()
            with patch("network.request", return_value=self.response(body)) as fetch:
                result = network.latest(game.DEFAULT_REPO)
                fetch.assert_called_once_with(f"https://api.github.com/repos/{game.DEFAULT_REPO}/releases/latest")
                return result

        url = self.base + "/download/v3.2.0/LeonidaNet.exe"
        asset = {"name": network.ASSET, "browser_download_url": url, "digest": "sha256:" + "a" * 64}
        sidecar = {"name": "LeonidaNet.exe.sha256", "browser_download_url": url + ".sha256"}
        self.assertEqual(latest("v3.2.0", [asset, sidecar]),
                         (dict(asset, checksums=[(sidecar["name"], url + ".sha256")]), "v3.2.0"))
        self.assertEqual(latest("4.0.0")[0]["browser_download_url"], self.base + "/latest/download/LeonidaNet.exe")
        for tag in ("v2.0.0", "v1.99.0", "v3.0.0rc1", "invalid"):
            self.assertIsNone(latest(tag)[0])
        for flag in ("draft", "prerelease"):
            self.assertIsNone(latest("v3.0.0", **{flag: True})[0])
        with self.assertRaisesRegex(ValueError, "asset URL"):
            latest("v3.2.0", [dict(asset, browser_download_url="https://example.com/LeonidaNet.exe")])

    def test_rate_limit_redirect_and_html_fallback(self):
        url = self.base + "/tag/v4.0.0"
        binary = self.base + "/download/v4.0.0/LeonidaNet.exe"
        digest = "sha256:" + "a" * 64
        assets = (f'<a href="{binary}">Download</a>'
                  f'<clipboard-copy aria-label="Copy to clipboard digest for LeonidaNet.exe" value="{digest}">')
        for status, redirected in [(403, True), (429, False)]:
            limited = urllib.error.HTTPError("", status, "Rate limited", {}, None)
            page = self.response(f'<meta property="og:url" content="{url}">'.encode(),
                                 url if redirected else self.base + "/latest")
            with patch("network.request", side_effect=[limited, page, self.response(assets.encode())]) as fetch:
                asset, tag = network.latest(game.DEFAULT_REPO)
            self.assertEqual(fetch.call_args_list[1].args, (self.base + "/latest", "text/html"))
            self.assertEqual((tag, asset["browser_download_url"], asset["digest"]), ("v4.0.0", binary, digest))

    def test_release_download_and_checksum(self):
        sample = Path(sys.executable).read_bytes()
        url = self.base + "/download/v4.0.0/LeonidaNet.exe"
        digest = hashlib.sha256(sample).hexdigest()
        asset = {"browser_download_url": url, "checksums": [("LeonidaNet.exe.sha256", url + ".sha256")]}
        progress = []

        def fetch(req, **kwargs):
            self.assertTrue(req.get_header("User-agent").startswith("LeonidaNet/"))
            self.assertEqual(req.get_header("Accept"), "application/octet-stream")
            if req.full_url == url + ".sha256":
                return self.response((digest + " *LeonidaNet.exe").encode(), req.full_url)
            self.assertEqual(req.full_url, url)
            return self.response(sample, "https://release-assets.githubusercontent.com/abc",
                                 **{"Content-Length": str(len(sample))})

        def report(count, size):
            self.assertTrue((self.root / "LeonidaNet.exe.new").is_file())
            progress.append((count, size))

        with patch("installer.tempfile.gettempdir", return_value=str(self.root)), patch("urllib.request.urlopen", side_effect=fetch):
            staged = installer.stage_update(asset, self.folder, network.request, report)
            self.assertEqual(staged.read_bytes(), sample)
            self.assertEqual(progress[-1], (len(sample), len(sample)))
            self.assertFalse((self.root / "LeonidaNet.exe.new").exists())
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                installer.stage_update(dict(asset, digest="sha256:" + "0" * 64), self.folder, network.request)

            with patch("installer.checksum_asset", return_value="0" * 64), self.assertRaisesRegex(ValueError, "SHA-256"):
                installer.stage_update(asset, self.folder, network.request)
            occupied = self.root / "LeonidaNet.exe.new"
            occupied.write_bytes(b"another download")
            with self.assertRaises(FileExistsError):
                installer.stage_update(asset, self.folder, network.request)
            self.assertEqual(occupied.read_bytes(), b"another download")

    def test_invalid_pe_or_interrupted_download_cleans_up(self):
        url = self.base + "/latest/download/LeonidaNet.exe"
        for data, headers, message in [(b"", {}, "empty"), (b"<html>" * 20, {}, "Windows executable"),
                                       (b"MZ" + bytes(80), {}, "x64 executable"),
                                       (b"MZ", {"Content-Length": "256"}, "Incomplete")]:
            with self.subTest(message=message), patch("installer.tempfile.gettempdir", return_value=str(self.root)):
                stream = self.response(data, url, **headers)
                with patch("network.request", return_value=stream), self.assertRaisesRegex(ValueError, message):
                    installer.stage_update({"browser_download_url": url}, self.folder, network.request)
                self.assertFalse((self.root / "LeonidaNet.exe.new").exists())
                self.assertEqual(list(self.folder.iterdir()), [self.exe])

    def test_detached_update_helper(self):
        live = self.folder / network.ASSET
        live.write_bytes(b"old launcher")
        stage_dir = self.folder / "stage"
        stage_dir.mkdir()
        staged = stage_dir / (network.ASSET + ".new")
        # A Windows GUI executable that exits immediately without arguments.
        binary = Path(os.environ["SystemRoot"]) / "System32" / "rundll32.exe"
        shutil.copyfile(binary, staged)
        sleeper = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(20)"],
                                   creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            with patch("installer.os.getpid", return_value=sleeper.pid):
                helper = installer.apply_update(staged, live)
            script = Path(helper.args[-1])
            self.assertTrue(script.is_file())
            self.assertEqual(live.read_bytes(), b"old launcher")
        finally:
            sleeper.terminate()
            sleeper.wait(5)
        self.assertEqual(helper.wait(20), 0)
        self.assertEqual(live.read_bytes(), binary.read_bytes())
        self.assertEqual(live.with_suffix(".exe.bak").read_bytes(), b"old launcher")
        self.assertFalse(stage_dir.exists())
        self.assertFalse(script.exists())

    def test_only_selected_game_processes(self):
        # A temporary Windows process with a unique name exercises psutil's kill path
        # without touching any running game on the workstation.
        exe = self.folder / "LeonidaNet-Test-Sleeper.exe"
        shutil.copyfile(sys.executable, exe)
        env = dict(os.environ, PYTHONHOME=sys.base_prefix,
                   PATH=str(Path(sys.executable).parent) + os.pathsep + os.environ["PATH"])
        proc = subprocess.Popen([str(exe), "-c", "import time; time.sleep(20)"], env=env,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            with patch.object(game, "GAME_NAMES", (exe.name,)):
                self.assertEqual(game.force_close(), (1, 0))
            proc.wait(timeout=5)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait()


class RunnerFeedTests(unittest.TestCase):
    """Release-URL validation and the Download window runner list (Larp/Vodka)."""

    def setUp(self):
        gc.collect()  # Finalize previous Tk fixtures on the UI thread before starting workers.
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_runner_release_url_validation(self):
        good = {"Larp": ("https://github.com/larpcity/larp/releases/download/v1.3.0/larp-v1.3.0-windows-FULL.zip",
                         "https://github.com/larpcity/larp/releases/download/v1.3.0/larp-v1.3.0-amd-windows-amd-FULL.zip",
                         "https://git.larpcity.xyz/larpcity/larp/releases/download/v1.2.4/larp-v1.2.4-windows-FULL.zip"),
                "Vodka": ("https://github.com/skuza-oss/vodka/releases/download/v0.5.5/vodka-win64.zip",
                          "https://git.gtahub.st/skuza/vodka/releases/download/v0.5.5/vodka-win64.zip")}
        for title, urls in good.items():
            for url in urls:
                with self.subTest(title=title, url=url):
                    self.assertTrue(installer.runner_url_ok(title, url))
        bad = ("https://portwatch.xyz/larpcity/larp/releases/download/v1/larp.zip",  # aggregator, not a host
               "https://github.com/someone-else/larp/releases/download/v1/larp.zip",  # foreign repo
               "https://git.larpcity.xyz/other/larp/releases/download/v1/larp.zip",
               "http://git.larpcity.xyz/larpcity/larp/releases/download/v1/larp.zip",
               "https://git.larpcity.xyz/larpcity/larp/releases/download/v1/larp.exe",
               "https://evil.example/larpcity/larp/releases/download/v1/larp.zip",
               "not a url")
        for title in ("Larp", "Vodka"):
            for url in bad:
                with self.subTest(title=title, url=url):
                    self.assertFalse(installer.runner_url_ok(title, url))
        # A Larp URL is never a valid Vodka build and vice versa.
        self.assertFalse(installer.runner_url_ok("Vodka",
                         "https://git.larpcity.xyz/larpcity/larp/releases/download/v1.3.0/larp.zip"))
        self.assertFalse(installer.runner_url_ok("Larp",
                         "https://github.com/skuza-oss/vodka/releases/download/v0.5.5/vodka-win64.zip"))
        self.assertFalse(installer.runner_url_ok("Darner",
                         "https://git.gtahub.st/TrustNo1/Darner/releases/download/v1/darner.exe"))

    def test_bundled_manifest_urls_are_valid(self):
        manifest = json.loads(Path(app.__file__).with_name("manifest.json").read_text(encoding="utf-8-sig"))
        self.assertEqual([runner["title"] for runner in manifest["runners"]], ["Larp", "Vodka", "CNF"])
        self.assertEqual(urlsplit(manifest["game_build_url"]).netloc, "github.com")
        hosts = {"Larp": {"github.com", "git.larpcity.xyz"}, "Vodka": {"github.com", "git.gtahub.st"},
                 "CNF": {"git.gtahub.st"}}
        for runner in manifest["runners"]:
            for build in runner["builds"]:
                self.assertIn(urlsplit(build["url"]).netloc, hosts[runner["title"]], build["url"])
                if runner["title"] in ("Larp", "Vodka"):
                    self.assertTrue(installer.runner_url_ok(runner["title"], build["url"]), build["url"])
                    if build.get("fallback_url"):
                        self.assertTrue(installer.runner_url_ok(runner["title"], build["fallback_url"]))

    def test_download_window_lists_larp_and_vodka(self):
        with patch.object(game, "PREFERENCES", self.root / "prefs/launcher_config.json"):
            window = app.Launcher(dict(game.preferences(), nickname="QA", language="en"), start_services=False)
        self.addCleanup(close_test_window, window)
        # The bundled manifest feeds the Download window: Larp + Vodka, never Darner.
        self.assertEqual(list(window.runner_menu.cget("values")), ["Larp", "Vodka"])
        self.assertEqual(list(window.build_menu.cget("values")),
                         ["v1.3.0 · NVIDIA", "v1.3.0 · AMD", "v1.2.4 · NVIDIA", "v1.2.4 · AMD"])
        for build in window.builds.values():
            self.assertTrue(installer.runner_url_ok("Larp", build["url"]), build["url"])
            self.assertTrue(build["url"].startswith("https://github.com/larpcity/larp/"), build["url"])
            self.assertTrue(build.get("fallback_url", "").startswith("https://git.larpcity.xyz/larpcity/larp/"))
        # A stale remote feed (invalid hosts + Darner) must be ignored entirely.
        stale = {"runners": [
            {"title": "Larp", "builds": [{"version": "v1.2.4",
                                          "url": "https://portwatch.xyz/larpcity/larp/releases/download/v1.2.4/larp.zip"}]},
            {"title": "Darner", "builds": [{"version": "v1",
                                            "url": "https://git.gtahub.st/TrustNo1/Darner/releases/download/v1/darner.exe"}]}]}
        window.set_links(stale)
        self.assertEqual(list(window.runner_menu.cget("values")), ["Larp", "Vodka"])
        for build in window.builds.values():
            self.assertTrue(installer.runner_url_ok("Larp", build["url"]), build["url"])
        window.runner_menu.set("Vodka")
        window.choose_runner("Vodka")
        self.assertEqual(list(window.build_menu.cget("values")), ["v0.5.5"])
        self.assertTrue(window.builds["v0.5.5"]["url"].startswith("https://github.com/skuza-oss/vodka/"))
        self.assertTrue(window.builds["v0.5.5"].get("fallback_url", "").startswith("https://git.gtahub.st/skuza/vodka/"))
        # A valid remote feed merges into the bundled list: the new build is
        # added and every older bundled build is kept (auto-update, no removals).
        window.set_links({"runners": [{"title": "Larp", "builds": [
            {"version": "v9.9.9", "platform": "NVIDIA",
             "url": "https://git.larpcity.xyz/larpcity/larp/releases/download/v9.9.9/larp-v9.9.9-windows-FULL.zip"}]}]})
        self.assertEqual(list(window.runner_menu.cget("values")), ["Larp", "Vodka"])
        window.runner_menu.set("Larp")
        window.choose_runner("Larp")
        self.assertEqual(list(window.build_menu.cget("values")),
                         ["v1.3.0 · NVIDIA", "v1.3.0 · AMD", "v1.2.4 · NVIDIA", "v1.2.4 · AMD", "v9.9.9 · NVIDIA"])
        self.assertTrue(window.builds["v9.9.9 · NVIDIA"]["url"].startswith(
            "https://git.larpcity.xyz/larpcity/larp/releases/download/v9.9.9/"))
        # A release-feed update adds a new Vodka build on top and keeps v0.5.5.
        window.runner_menu.set("Vodka")
        window.choose_runner("Vodka")
        window.merge_releases({"Vodka": [{"version": "v0.6.0", "platform": "",
                                          "url": "https://github.com/skuza-oss/vodka/releases/download/v0.6.0/vodka-win64.zip"}]})
        self.assertEqual(list(window.build_menu.cget("values")), ["v0.6.0", "v0.5.5"])
        self.assertTrue(window.builds["v0.5.5"]["url"].startswith("https://github.com/skuza-oss/vodka/"))
        # A release feed without new builds must not touch the menus.
        window.merge_releases({"Vodka": []})
        self.assertEqual(list(window.build_menu.cget("values")), ["v0.6.0", "v0.5.5"])

    def test_runner_releases_auto_update_feed(self):
        releases = [
            {"tag_name": "v0.6.0", "draft": False, "prerelease": False, "assets": [
                {"name": "vodka-win64.zip",
                 "browser_download_url": "https://github.com/skuza-oss/vodka/releases/download/v0.6.0/vodka-win64.zip"},
                {"name": "vodka-win64.zip.sha256",
                 "browser_download_url": "https://github.com/skuza-oss/vodka/releases/download/v0.6.0/vodka-win64.zip.sha256"}]},
            {"tag_name": "v0.7.0-rc1", "prerelease": True, "assets": []},
            {"tag_name": "v0.8.0", "draft": True, "assets": []},
            {"tag_name": "v0.9.0", "assets": [
                {"name": "evil.exe", "browser_download_url": "https://github.com/skuza-oss/vodka/releases/download/v0.9.0/evil.exe"},
                {"name": "bad.zip", "browser_download_url": "https://portwatch.xyz/v0.9.0/bad.zip"}]},
        ]
        with patch("network.request", return_value=io.BytesIO(json.dumps(releases).encode())) as fetch:
            builds = network.runner_releases("skuza-oss/vodka", "Vodka")
        fetch.assert_called_once_with("https://api.github.com/repos/skuza-oss/vodka/releases?per_page=30")
        # Drafts, prereleases, non-ZIP and unapproved-host assets are filtered out.
        self.assertEqual(builds, [{"version": "v0.6.0", "platform": "",
                                   "url": "https://github.com/skuza-oss/vodka/releases/download/v0.6.0/vodka-win64.zip"}])
        # Larp asset naming: "amd" marks the AMD build, plain Windows builds are NVIDIA.
        # Linux and UPDATE delta assets are excluded (Windows-only launcher).
        larp = [{"tag_name": "v1.4.0", "assets": [
            {"name": "larp-v1.4.0-windows-FULL.zip",
             "browser_download_url": "https://github.com/larpcity/larp/releases/download/v1.4.0/larp-v1.4.0-windows-FULL.zip"},
            {"name": "larp-v1.4.0-amd-windows-amd-FULL.zip",
             "browser_download_url": "https://github.com/larpcity/larp/releases/download/v1.4.0/larp-v1.4.0-amd-windows-amd-FULL.zip"},
            {"name": "larp-v1.4.0-windows-UPDATE.zip",
             "browser_download_url": "https://github.com/larpcity/larp/releases/download/v1.4.0/larp-v1.4.0-windows-UPDATE.zip"},
            {"name": "larp-v1.4.0-linux-linux-FULL.zip",
             "browser_download_url": "https://github.com/larpcity/larp/releases/download/v1.4.0/larp-v1.4.0-linux-linux-FULL.zip"}]}]
        with patch("network.request", return_value=io.BytesIO(json.dumps(larp).encode())):
            builds = network.runner_releases("larpcity/larp", "Larp")
        self.assertEqual([(b["version"], b["platform"]) for b in builds],
                         [("v1.4.0", "NVIDIA"), ("v1.4.0", "AMD")])
        # A failing GitHub API call or a malformed repo degrades silently.
        with patch("network.request", side_effect=urllib.error.URLError("offline")):
            self.assertEqual(network.runner_releases("skuza-oss/vodka", "Vodka"), [])
        self.assertEqual(network.runner_releases("not a repo", "Vodka"), [])


class DownloadCancelTests(unittest.TestCase):
    """Mid-stream cancellation must stop transfers and remove partial files."""

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def fake_stream(self, data, url, **headers):
        stream = io.BytesIO(data)
        stream.headers = dict(headers)
        stream.geturl = lambda: url
        return stream

    def test_menyy_download_cancel_midstream_removes_partial(self):
        url = "https://github.com/joeplenty/menyoo-dx12/releases/download/v1/mod.zip"
        block = 256 * 1024
        config = dict(mod_zip_url=url, mod_sha256="0" * 64, mod_size=5 * block)
        target = self.root / "menyoo.zip"
        cancel = threading.Event()
        seen = []

        def report(message, fraction):
            seen.append(message)
            cancel.set()  # The user clicks “Stop” right after the first chunk.

        with patch("installer.urllib.request.urlopen",
                   return_value=self.fake_stream(bytes(block * 5), url)):
            with self.assertRaises(installer.DownloadCancelled):
                installer.download(config, target, report, cancel=cancel)
        # Exactly one chunk was delivered before the transfer stopped, and the
        # progress report already carries the download speed.
        self.assertEqual(len(seen), 1)
        self.assertIn("MiB/s", seen[0])
        self.assertFalse(target.exists())
        # A cancel pending before the first chunk also leaves no partial file.
        preset = threading.Event()
        preset.set()
        with patch("installer.urllib.request.urlopen",
                   return_value=self.fake_stream(bytes(block * 5), url)):
            with self.assertRaises(installer.DownloadCancelled):
                installer.download(config, target, lambda *args: None, cancel=preset)
        self.assertFalse(target.exists())


    def test_launcher_update_cancel_removes_temp_file(self):
        chunk = 256 * 1024
        sample = bytes(chunk * 2 + 1024)
        url = "https://github.com/danik546783/LeonidaNet/releases/latest/download/LeonidaNet.exe"
        cancel = threading.Event()
        seen = []

        def report(count, size):
            seen.append(count)
            cancel.set()

        stream = self.fake_stream(sample, "https://release-assets.githubusercontent.com/abc",
                                  **{"Content-Length": str(len(sample))})
        with patch("installer.tempfile.gettempdir", return_value=str(self.root)):
            with self.assertRaises(installer.DownloadCancelled):
                installer.stage_update({"browser_download_url": url, "size": len(sample)},
                                       self.root, lambda target, accept: stream, report, cancel=cancel)
        self.assertEqual(seen, [chunk])
        # The temporary handle is delete-on-close, so the partial binary is gone.
        self.assertFalse((self.root / "LeonidaNet.exe.new").exists())

    def test_runner_download_cancel_cleans_staging(self):
        data = self.root / "data"
        data.mkdir()
        (data / "game_scarlett_master.exe").touch()
        base = self.root / "Games"
        base.mkdir()
        url = "https://github.com/skuza-oss/vodka/releases/download/v0.5.5/vodka-win64.zip"
        cancel = threading.Event()
        chunk = 1024**2

        def report(message, fraction):
            cancel.set()  # Stop after the first runner chunk.

        stream = self.fake_stream(bytes(chunk * 2), url, **{"Content-Length": str(chunk * 2)})
        with patch("installer.urllib.request.urlopen", return_value=stream):
            with self.assertRaises(installer.DownloadCancelled):
                installer.install_build("Vodka", {"url": url}, base, data, "QA", game.PORTS[0],
                                        "series-s", {}, report, cancel=cancel)
        # The staging directory and the partial build.zip are removed; only the
        # empty runner folder (created before the download) remains.
        self.assertFalse(list(base.rglob(".leonidanet-*")))
        self.assertEqual(list((base / "Vodka").iterdir()), [])


    def test_stop_button_cancels_running_download(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", language="ru"), start_services=False)
        self.addCleanup(close_test_window, window)
        window.navigate("install")
        window.update()
        self.assertIsNone(window.grab_current())
        # The stop button stays hidden until a download starts; the VPN hint is always visible.
        self.assertIsNone(window.download_cancel)
        self.assertFalse(window.cancel_btn.winfo_manager())
        self.assertEqual(window.vpn_hint.winfo_manager(), "grid")
        self.assertEqual(window.vpn_hint.cget("text"), "Лучше всего скачивать с включённым VPN.")

        def work():
            cancel = window.download_cancel
            while not cancel.is_set():
                time.sleep(.01)
            raise installer.DownloadCancelled()

        window.operation("Downloading Larp…", work, lambda _: None, cancellable=True)
        self.assertIsNotNone(window.download_cancel)
        self.assertEqual(window.cancel_btn.winfo_manager(), "grid")
        self.assertEqual(window.cancel_btn.cget("text"), "Остановить")
        window.stop_download()
        self.assertTrue(window.download_cancel.is_set())
        deadline = time.monotonic() + 5
        while window.busy and time.monotonic() < deadline:
            window.update()
            time.sleep(.01)
        self.assertFalse(window.busy)
        window.update()
        self.assertEqual(window.notice.cget("text"), "Загрузка остановлена")
        self.assertIsNone(window.download_cancel)
        self.assertFalse(window.cancel_btn.winfo_manager())
        self.assertEqual(window.progress.get(), 0)
        # Stopping without an active download is a no-op.
        window.stop_download()


if __name__ == "__main__":
    unittest.main()
