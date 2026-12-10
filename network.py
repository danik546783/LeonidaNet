"""MYRL v1 latency checks and the GitHub Releases updater."""

import hashlib
import json
import os
import queue
import re
import selectors
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path
from urllib.parse import urlsplit

from packaging.version import Version, InvalidVersion

from game import DEFAULT_RELAYS


VERSION = "1.0.12"
ASSET = "LeonidaNet.exe"
STATUS_URL = "https://raw.githubusercontent.com/danik546783/LeonidaNet/main/status.json"
MANIFEST_URL = STATUS_URL.replace("status.json", "manifest.json")


def manifest():
    with request(MANIFEST_URL) as response:
        body = response.read(65537)
    if len(body) > 65536:
        raise ValueError("The download manifest exceeds 64 KiB.")
    data = json.loads(body)
    if not isinstance(data, dict):
        raise ValueError("Invalid download manifest.")
    return data
# v3.3.7 has no ping opcode. A registration with reserved peer ID zero returns
# a validation reply before creating any room or peer. Confirmed on the bundled relay.
_BODY = struct.pack("<IBBH", 0, 0, 3, 0) + b"RTT"
PROBE = struct.pack("<4sBBH", b"MYRL", 1, 1, len(_BODY)) + _BODY


def relay_reply(data):
    if len(data) < 10:
        return False
    magic, version, kind, size = struct.unpack_from("<4sBBH", data)
    return (magic, version, kind, size) == (b"MYRL", 1, 9, len(data) - 8) and data[9] == size - 2


def ping(port, addresses, deadline):
    with selectors.DefaultSelector() as selector:
        sockets = []
        try:
            for family, address in addresses:
                try:
                    sock = socket.socket(family, socket.SOCK_DGRAM)
                    sockets.append(sock)
                    sock.setblocking(False)
                    sock.connect((address[0], port, *address[2:]))
                    start = time.perf_counter()
                    sock.send(PROBE)
                    selector.register(sock, selectors.EVENT_READ, start)
                except OSError:
                    continue
            while selector.get_map() and time.perf_counter() < deadline:
                for key, _ in selector.select(max(0, deadline - time.perf_counter())):
                    try:
                        if relay_reply(key.fileobj.recv(1500)):
                            return (time.perf_counter() - key.data) * 1000
                    except OSError:
                        selector.unregister(key.fileobj)
        finally:
            for sock in sockets:
                sock.close()
    return None


def refresh(report, relays=DEFAULT_RELAYS):
    results = queue.Queue()
    deadline = time.perf_counter() + 1.5

    def probe(relay):
        try:
            entries = socket.getaddrinfo(relay.host, relay.port, type=socket.SOCK_DGRAM)
            addresses = list(dict.fromkeys((f, addr) for f, _, _, _, addr in entries))
            latency = ping(relay.port, addresses, deadline) if time.perf_counter() < deadline else None
        except OSError:
            latency = None
        results.put((relay, latency))

    pending = set(relays)
    for relay in pending:
        threading.Thread(target=probe, args=(relay,), daemon=True).start()
    while pending:
        try:
            relay, latency = results.get(timeout=max(0, deadline - time.perf_counter()))
        except queue.Empty:
            break
        pending.remove(relay)
        report(relay, latency)
    for relay in pending:
        report(relay, None)


def request(url):
    return urllib.request.urlopen(urllib.request.Request(url, headers={
        "User-Agent": f"LeonidaNet/{VERSION}", "Accept": "application/vnd.github+json",
    }), timeout=12)


def launch_status():
    req = urllib.request.Request(STATUS_URL, headers={
        "User-Agent": f"LeonidaNet/{VERSION}", "Accept": "application/json",
    })
    with urllib.request.urlopen(req, timeout=3) as response:
        body = response.read(16_385)
    if len(body) > 16_384:
        return "", None
    data = json.loads(body)
    if not isinstance(data, dict):
        return "", None
    banner, live = data.get("banner"), data.get("servers_live")
    return (banner.strip() if isinstance(banner, str) else "",
            live if isinstance(live, bool) else None)


def latest(repo):
    if not re.fullmatch(r"[a-zA-Z0-9][\w.-]*/[a-zA-Z0-9][\w.-]*", repo):
        raise ValueError("Set github_repo to owner/repository in launcher_config.json.")
    try:
        with request(f"https://api.github.com/repos/{repo}/releases/latest") as stream:
            data = json.loads(stream.read(2_000_000))
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None, "No published release"
        raise
    tag = data["tag_name"]
    try:
        version = Version(tag)
    except InvalidVersion:
        return None, "Unrecognized release tag"
    if data.get("draft") or data.get("prerelease") or version.is_prerelease or version <= Version(VERSION):
        return None, "Up to date"
    for asset in data.get("assets", []):
        url = urlsplit(asset.get("browser_download_url", ""))
        if (asset.get("name") == ASSET and url.scheme == "https" and url.netloc == "github.com"
                and url.path.lower().startswith(f"/{repo}/releases/download/".lower())
                and url.path.endswith("/" + ASSET)):
            return asset, f"v{version}"
    return None, "Release has no launcher asset"


def stage_update(asset, directory):
    size = int(asset["size"])
    if not 0 < size <= 512 * 1024 * 1024:
        raise ValueError("Unexpected update size.")
    digest = hashlib.sha256()
    with tempfile.NamedTemporaryFile(prefix=".LeonidaNet-", suffix=".new", dir=directory, delete=False) as out:
        path = Path(out.name)
    try:
        with request(asset["browser_download_url"]) as stream, path.open("wb") as out:
            if urlsplit(stream.geturl()).scheme != "https":
                raise ValueError("Update download requires HTTPS.")
            count = 0
            while chunk := stream.read(256 * 1024):
                count += len(chunk)
                if count > size:
                    raise ValueError("Update exceeded the published size.")
                out.write(chunk)
                digest.update(chunk)
        expected = asset.get("digest")
        if count != size or (expected and expected.lower() != "sha256:" + digest.hexdigest()):
            raise ValueError("Update download failed its integrity check.")
        with path.open("rb") as f:
            head = f.read(64)
            if len(head) != 64 or head[:2] != b"MZ":
                raise ValueError("The release asset is not a Windows executable.")
            f.seek(struct.unpack_from("<I", head, 60)[0])
            if f.read(6) != b"PE\0\0\x64\x86":
                raise ValueError("The release asset is not a Windows x64 executable.")
        return path
    except BaseException:
        path.unlink(missing_ok=True)
        raise


# File.Replace is atomic on the target volume. Wait for the one-file bootloader
# as well as the Python process to release its image. Paths are passed as data.
_REPLACE = r"""
$ErrorActionPreference = 'Stop'
$live = $env:LN_LIVE
$stage = $env:LN_STAGE
$backup = $stage + '.bak'
try {
    Wait-Process -Id ([int]$env:LN_PID) -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 100; $i++) {
        try { [IO.File]::Replace($stage, $live, $backup); break }
        catch [IO.IOException] { if ($i -eq 99) { throw }; Start-Sleep -Milliseconds 200 }
    }
    try { Start-Process -FilePath $live -WorkingDirectory ([IO.Path]::GetDirectoryName($live)) }
    catch { [IO.File]::Replace($backup, $live, $stage); throw }
    [IO.File]::Delete($backup)
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'LeonidaNet update')
} finally {
    if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) }
}
"""


def apply_update(staged, live=None):
    exe = Path(sys.executable) if live is None else live
    env = dict(os.environ, LN_LIVE=str(exe), LN_STAGE=str(staged), LN_PID=str(os.getpid()),
               PYINSTALLER_RESET_ENVIRONMENT="1")
    ps = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    subprocess.Popen([str(ps), "-NoProfile", "-NonInteractive", "-Command", _REPLACE],
                     cwd=exe.parent, env=env, creationflags=subprocess.CREATE_NO_WINDOW)
