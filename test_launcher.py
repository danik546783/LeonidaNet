"""Windows regression checks. All writes and process launches use disposable fixtures."""

import hashlib
import io
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

import launcher as app
import installer
import game
import network


class LaunchStatusTests(unittest.TestCase):
    def test_partial_ping_results_follow_status_in_either_order(self):
        window = app.Launcher(dict(nickname="QA", game_folder="", github_repo=game.DEFAULT_REPO), start_services=False)
        window.withdraw()
        self.addCleanup(window.destroy)
        first, second, third = game.PORTS
        # Drive the two independent callbacks in a deterministic order.
        with patch.object(window, "worker"):
            window.refresh()
            window.ping_result((first, None))
            window.ping_result((second, 41.0))
            self.assertIn("Checking", window.cards[first].cget("text"))
            self.assertIn("41.0 ms", window.cards[second].cget("text"))
            window.received_status(("Launch soon", False))
            window.ping_result((third, None))
            for port in (first, third):
                self.assertIn("Scheduled", window.cards[port].cget("text"))
                self.assertEqual(window.cards[port].cget("text_color"), app.YELLOW)
            self.assertEqual(window.banner_text.cget("text"), "Launch soon")
            self.assertEqual(window.banner.winfo_manager(), "grid")
            self.assertEqual(window.refresh_btn.cget("state"), "normal")
            for live in (True, None):
                window.refresh()
                window.received_status(("", live))
                for port in game.PORTS:
                    window.ping_result((port, None))
                    self.assertIn("Offline", window.cards[port].cget("text"))
                self.assertFalse(window.banner.winfo_manager())

    def test_status_request(self):
        sample = json.dumps({"banner": "  Pre-launch  ", "servers_live": False}).encode()
        with patch("urllib.request.urlopen", return_value=io.BytesIO(sample)) as fetch:
            self.assertEqual(network.launch_status(), ("Pre-launch", False))
            self.assertEqual(fetch.call_args.args[0].full_url, network.STATUS_URL)
            self.assertEqual(fetch.call_args.kwargs["timeout"], 3)


class Fixture(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.folder = self.root / "Game With Spaces"
        self.folder.mkdir()
        self.exe = self.folder / "GTA6.exe"
        self.exe.touch()
        self.game = game.locate(self.folder)

    def test_patch_existing_ini(self):
        path = self.folder / game.INI
        path.parent.mkdir()
        original = b"\xef\xbb\xbf[coop]\r\nplayer_name = old  ; note\r\n[custom]\r\nrelay_addr=test\r\n"
        path.write_bytes(original)
        game.patch_coop(self.game, "New", 27020)
        expected = original.replace(b"old", b"New").replace(b"[custom]", b"relay_addr = leonidanet.duckdns.org:27020\r\n[custom]")
        self.assertEqual(path.read_bytes(), expected)
        game.patch_coop(self.game, "New", 27020)
        self.assertEqual(path.read_bytes(), expected)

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
            self.assertEqual(game.clear_caches(self.game), (2, 0))
        self.assertTrue((shaders / "game-save.sav").is_file())
        self.assertTrue((self.folder / "shaders.rpf").is_file())

    def test_bootstrap_priority_and_override(self):
        for name in ("GTAVI.exe", "start.bat", "Launcher.exe", "PlayGTAVI.exe"):
            (self.folder / name).touch()
            self.assertEqual(game.locate(self.folder).exe.name, name)
        self.assertEqual(game.locate(self.folder, self.exe).exe, self.exe)

    def test_download_install_and_invalid_digest(self):
        body = io.BytesIO()
        with zipfile.ZipFile(body, "w") as bundle:
            bundle.writestr("release/dxgi.dll", b"fixture")
            bundle.writestr("release/menyooStuff/menyooConfig.ini", b"[custom]\nkeep=1\n")
            bundle.writestr("release/preview.exe", b"unused")
        url = "https://github.com/joeplenty/menyoo-dx12/releases/download/v1/mod.zip"
        config = dict(mod_zip_url=url, mod_sha256=hashlib.sha256(body.getvalue()).hexdigest())
        def stream(*args, **kwargs):
            result = io.BytesIO(body.getvalue())
            result.headers = {}
            result.geturl = lambda: url
            return result
        with patch("installer.urllib.request.urlopen", side_effect=stream):
            installer.install(self.game, "QA", 27021, lambda *args: None, config=config)
            self.assertIn("relay_addr = leonidanet.duckdns.org:27021", (self.folder / game.INI).read_text())
            self.assertFalse((self.folder / "preview.exe").exists())
            config["mod_sha256"] = "1" * 64
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                installer.install(self.game, "Changed", 27019, lambda *args: None, config=config)
            self.assertIn("player_name = QA", (self.folder / game.INI).read_text())

    def test_invalid_archive_leaves_game_intact(self):
        archive = self.root / "invalid.zip"
        with zipfile.ZipFile(archive, "w") as bundle:
            bundle.writestr("dxgi.dll", b"fixture")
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
            network.refresh(results.__setitem__, "127.0.0.1", (port,))
            self.assertIsNotNone(results[port])
        finally:
            relay.terminate()
            relay.communicate(timeout=5)

    def test_release_selection_and_integrity(self):
        sample = Path(sys.executable).read_bytes()
        asset = {"name": network.ASSET, "size": len(sample), "digest": "sha256:" + hashlib.sha256(sample).hexdigest(),
                 "browser_download_url": f"https://github.com/{game.DEFAULT_REPO}/releases/download/v1.10.0/LeonidaNet.exe"}
        release = {"tag_name": "v1.10.0", "assets": [asset]}
        with patch("network.request", return_value=io.BytesIO(json.dumps(release).encode())):
            self.assertEqual(network.latest(game.DEFAULT_REPO), (asset, "v1.10.0"))

        def download(_url):
            stream = io.BytesIO(sample)
            stream.geturl = lambda: asset["browser_download_url"]
            return stream

        with patch("network.request", side_effect=download):
            self.assertEqual(network.stage_update(asset, self.folder).read_bytes(), sample)
            asset["digest"] = "sha256:" + "0" * 64
            with self.assertRaises(ValueError):
                network.stage_update(asset, self.folder)
        self.assertEqual(len(list(self.folder.glob("*.new"))), 1)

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


if __name__ == "__main__":
    unittest.main()
