"""Install the user's chosen Menyoo release beside the Windows engine."""

import filecmp
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import urllib.request
import zipfile
from pathlib import Path
from urllib.parse import urlsplit

import game
from connection import transfer


ASSET = "LeonidaNet.exe"
RUNNER_ORIGINS = {"Larp": (("github.com", "/larpcity/larp/releases/download/"),
                           ("git.larpcity.xyz", "/larpcity/larp/releases/download/"),
                           ("git.gtahub.st", "/larpcity/larp/releases/download/")),
                  "Vodka": (("github.com", "/skuza-oss/vodka/releases/download/"),
                             ("git.gtahub.st", "/skuza/vodka/releases/download/"),)}
# GitHub repositories polled for newly published runner builds (auto-update).
RUNNER_REPOS = {"Larp": "larpcity/larp", "Vodka": "skuza-oss/vodka"}
MOD_BINARIES = ("dinput8.dll", "Menyoo.asi", "dxgi.dll")
MENYOO_LATEST = "https://api.github.com/repos/joeplenty/menyoo-dx12/releases/latest"
BOTH_DLL = Path("bins/both/dxgi.dll")


class DownloadCancelled(Exception):
    """Raised inside a download loop after the user clicks “Stop”."""


def ensure_active(cancel):
    """Abort the transfer when the optional cancellation event has been set."""
    if cancel is not None and cancel.is_set():
        raise DownloadCancelled()


def runner_url_ok(title, source):
    """True only for HTTPS release ZIPs on a runner's approved download hosts."""
    origins = RUNNER_ORIGINS.get(title)
    if not origins or not isinstance(source, str):
        return False
    try:
        parts = urlsplit(source)
    except ValueError:
        return False
    return (parts.scheme == "https"
            and any(parts.netloc == host and parts.path.startswith(prefix)
                    for host, prefix in origins)
            and parts.path.lower().endswith(".zip"))


def build_folder(destination, title, *, install_runner=True):
    if not destination:
        raise ValueError("Choose the install folder.")
    base = Path(destination).resolve()
    # Only canonical runner names may become filesystem components.
    target = None
    if title in RUNNER_ORIGINS:
        target = base if base.name.casefold() == title.casefold() else game.safe_target(base, Path(title))
        if install_runner or target == base or target.is_dir():
            return target
    if not install_runner:
        existing = game.existing_runner_folder(base)
        if existing is not None:
            return existing
    if target is None:
        raise ValueError("Select a runner first.")
    return target


def install_build(title, build, destination, data, player, port, preset, config, report,
                  *, install_runner=True, install_mod=True, fast_spawn=False, cancel=None):
    root = build_folder(destination, title, install_runner=install_runner)
    if not install_runner:
        if not install_mod:
            raise ValueError("Select at least one component to install.")
        root.mkdir(parents=True, exist_ok=True)
        mod_dir = game.safe_target(root, Path("bin")) if (root / "bin" / "larp.exe").is_file() else root
        install_mod_files(mod_dir, player, port, report, config=config, cancel=cancel)
        if fast_spawn and mod_dir != root:
            game.seed_jason_save(game.Game(root, mod_dir / "larp.exe"))
        return root
    sources = [build["url"]]
    fallback = build.get("fallback_url", "")
    if fallback and fallback != sources[0] and runner_url_ok(title, fallback):
        sources.append(fallback)
    sources = [source for source in sources if runner_url_ok(title, source)]
    if not sources:
        raise ValueError("Invalid runner release URL.")
    if not (Path(data) / "game_scarlett_master.exe").is_file():
        raise ValueError("Choose the GTA data folder containing game_scarlett_master.exe.")
    root.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=root, prefix=".leonidanet-") as tmp:
        stage = Path(tmp) / "runner"
        stage.mkdir()
        target = Path(tmp) / "build.zip"
        failure = None
        for source in sources:
            try:
                with transfer(urllib.request.urlopen, source, timeout=60) as response, target.open("wb") as out:
                    if urlsplit(response.geturl()).scheme != "https":
                        raise ValueError("Runner download requires HTTPS.")
                    ensure_active(cancel)
                    size = int(response.headers.get("Content-Length") or 0)
                    count = 0
                    started = time.monotonic()
                    while block := transfer(response.read, 1024**2):
                        ensure_active(cancel)
                        out.write(block)
                        count += len(block)
                        elapsed = time.monotonic() - started
                        speed = count / elapsed / 1024**2 if elapsed > 0 else 0.0
                        report(f"Downloading {title} · {count / 1024**2:.1f} MiB · {speed:.1f} MiB/s",
                               min(.45, .45 * count / size) if size else 0)
                    if not count or (size and count != size):
                        raise ValueError("Runner download was incomplete.")
                failure = None
                break
            except DownloadCancelled:
                target.unlink(missing_ok=True)
                raise
            except (urllib.error.URLError, OSError, ValueError) as error:
                failure = error
        if failure is not None:
            raise failure
        ensure_active(cancel)
        report(f"Extracting {title}…", .46)
        with zipfile.ZipFile(target) as archive:
            for item in archive.infolist():
                pieces = item.filename.rstrip("/").split("/")
                if any(not p or p in (".", "..") or p.endswith((".", " ")) or os.path.isreserved(p)
                       or "\\" in p or ":" in p for p in pieces):
                    raise ValueError("Invalid path in runner archive.")
                path = stage.joinpath(*pieces)
                if item.is_dir():
                    path.mkdir(parents=True, exist_ok=True)
                else:
                    path.parent.mkdir(parents=True, exist_ok=True)
                    with archive.open(item) as src, path.open("xb") as dst:
                        shutil.copyfileobj(src, dst)
        markers = ("bin/larp.exe",) if title == "Larp" else game.VODKA
        roots = {p.parents[len(Path(marker).parts)-1] for marker in markers
                 for p in stage.rglob(marker) if p.is_file()}
        if len(roots) != 1:
            raise ValueError(f"Expected one {title} installation in the archive.")
        stage = roots.pop()
        selected = game.locate(stage, preset=preset)
        if fast_spawn and title == "Larp":
            game.seed_jason_save(selected)
        game.configure_data(stage, data)
        if install_mod:
            install(selected, player, port, lambda msg, pct: report(msg, .5 + .49*pct), config=config,
                    cancel=cancel)
        entries = list(stage.iterdir())
        if any(os.path.lexists(root / entry.name) for entry in entries):
            raise ValueError("Runner files already exist here. Choose a fresh install folder.")
        moved = []
        try:
            for entry in entries:
                entry.rename(root / entry.name)
                moved.append(entry)
        except OSError:
            for entry in reversed(moved):
                (root / entry.name).rename(entry)
            raise
    return root


def sha256_hex(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", value):
        raise ValueError("Expected a 64-digit SHA-256 digest.")
    return value.lower()


def official_mod_zip(url):
    parts = urlsplit(url)
    return (parts.scheme == "https" and parts.netloc == "github.com" and
            parts.path.lower().startswith("/joeplenty/menyoo-dx12/releases/download/") and
            parts.path.lower().endswith(".zip"))


def resolve_menyoo(config):
    """Prefer the official Windows package with verifiable release metadata."""
    try:
        with urllib.request.urlopen(MENYOO_LATEST, timeout=6) as response:
            release = json.loads(response.read(1024 * 1024))
        if not isinstance(release, dict) or release.get("draft") or release.get("prerelease"):
            return config
        tag = release.get("tag_name")
        if not isinstance(tag, str) or not tag.strip():
            return config
        for asset in release.get("assets") or ():
            if not isinstance(asset, dict):
                continue
            url = asset.get("browser_download_url")
            if not isinstance(url, str) or not official_mod_zip(url):
                continue
            filename = urlsplit(url).path.rsplit("/", 1)[-1]
            if not re.fullmatch(r"menyoo[-_]dx12.*windows[-_]x64\.zip", filename, re.I):
                continue
            digest = asset.get("digest")
            if not isinstance(digest, str) or not digest.startswith("sha256:"):
                continue
            return dict(config, mod_zip_url=url, mod_version=tag.lstrip("vV"),
                        mod_sha256=sha256_hex(digest[7:]), mod_size=asset.get("size"))
    except (OSError, ValueError):
        pass
    return config


def download(config, target, report, cancel=None):
    url = config.get("mod_zip_url", "")
    if not official_mod_zip(url):
        raise ValueError("The manifest needs an official Menyoo release ZIP URL.")
    expected = sha256_hex(config.get("mod_sha256"))
    expected_size = config.get("mod_size")
    digest = hashlib.sha256()
    try:
        with transfer(urllib.request.urlopen, url, timeout=30) as stream, target.open("wb") as out:
            if urlsplit(stream.geturl()).scheme != "https":
                raise ValueError("Archive download requires HTTPS.")
            ensure_active(cancel)
            total = expected_size or int(stream.headers.get("Content-Length") or 0)
            count = 0
            started = time.monotonic()
            while block := transfer(stream.read, 256 * 1024):
                ensure_active(cancel)
                count += len(block)
                if count > 512 * 1024**2:
                    raise ValueError("Archive exceeds the download limit.")
                if expected_size is not None and count > expected_size:
                    raise ValueError("Archive exceeds the expected size.")
                out.write(block)
                digest.update(block)
                elapsed = time.monotonic() - started
                speed = count / elapsed / 1024**2 if elapsed > 0 else 0.0
                report(f"Downloading Menyoo · {count / 1024**2:.1f} MiB · {speed:.1f} MiB/s",
                       min(.72, .72 * count / total) if total else 0)
    except DownloadCancelled:
        target.unlink(missing_ok=True)
        raise
    if expected_size is not None and count != expected_size:
        raise ValueError("Archive does not match the expected size.")
    if digest.hexdigest() != expected:
        raise ValueError("The downloaded archive failed its SHA-256 check.")


def unpack(archive, stage):
    with zipfile.ZipFile(archive) as z:
        ini = game.INI.as_posix()
        roots = [name.removesuffix(ini) for name in z.namelist()
                 if name == ini or name.endswith("/" + ini)]
        if len(roots) != 1:
            raise ValueError("Choose a Menyoo ZIP containing one menyooStuff/menyooConfig.ini.")
        prefix = roots[0]
        both = prefix + BOTH_DLL.as_posix() in z.namelist()
        total = 0
        for item in z.infolist():
            name = item.filename.removeprefix(prefix)
            if not item.filename.startswith(prefix) or item.is_dir():
                continue
            if both and name == "dxgi.dll":
                continue
            if name not in MOD_BINARIES and name != BOTH_DLL.as_posix() and not name.startswith("menyooStuff/"):
                continue
            parts = name.split("/")
            if any(not p or p in (".", "..") or p.endswith((".", " ")) or os.path.isreserved(p)
                   or "\\" in p or ":" in p for p in parts):
                raise ValueError("Invalid path inside the mod archive.")
            total += item.file_size
            if total > 1024**3:
                raise ValueError("Unpacked mod exceeds the installation size limit.")
            path = stage.joinpath(*parts)
            path.parent.mkdir(parents=True, exist_ok=True)
            with z.open(item) as src, path.open("xb") as dst:
                shutil.copyfileobj(src, dst)


def install(selected, player, port, report, *, config=None, local=None, cancel=None):
    return install_mod_files(selected.mod_dir, player, port, report, config=config, local=local,
                             cancel=cancel)


def install_mod_files(root, player, port, report, *, config=None, local=None, cancel=None):
    game.nickname(player)
    if local and local.is_dir() and (root.is_relative_to(local) or local.is_relative_to(root)):
        raise ValueError("Choose a source folder separate from the game installation.")
    with tempfile.TemporaryDirectory(dir=root, prefix=".leonidanet-mod-") as tmp:
        stage = Path(tmp) / "payload"
        if local is not None and local.is_dir():
            stage = local
        else:
            archive = local or Path(tmp) / "menyoo.zip"
            if local is None:
                download(resolve_menyoo(config), archive, report, cancel=cancel)
            report("Reading Menyoo archive…", .74)
            unpack(archive, stage)
        both = game.safe_target(stage, BOTH_DLL).is_file()
        proxy = BOTH_DLL if both else Path("dxgi.dll")
        if not (stage / proxy).is_file() or not (stage / game.INI).is_file():
            raise ValueError("Select the Menyoo archive or folder containing dxgi.dll and menyooStuff.")
        payload = [p.relative_to(stage) for p in (stage / "menyooStuff").rglob("*") if p.is_file()]
        # Replace the engine DLL last, after its data files and settings are ready.
        mode = Path("menyooStuff/install_mode.txt")
        if both and mode not in payload:
            payload.append(mode)
        payload.extend(Path(name) for name in MOD_BINARIES[:-1] if (stage / name).is_file())
        payload.append(Path("dxgi.dll"))
        backups = {}
        backup_dir = None

        def write(relative, data):
            nonlocal backup_dir
            dest = game.safe_target(root, relative)
            if dest.exists():
                if not backup_dir:
                    backup_dir = Path(tempfile.mkdtemp(prefix="LeonidaNet-backup-", dir=root))
                saved = backup_dir / relative
                saved.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(dest, saved)
            else:
                saved = None
            game.atomic_write(dest, data)
            backups[relative] = saved

        removed = {}
        try:
            ensure_active(cancel)
            # Missing optional loaders must not survive a change of package.
            # Payload DLLs are replaced atomically below, preserving overlay chaining.
            stale = [Path(name) for name in MOD_BINARIES if Path(name) not in payload]
            stale.extend(path.relative_to(root) for path in root.glob("menyoo*.zip")
                         if path.is_file() and (local is None or path.resolve() != local.resolve()))
            for relative in stale:
                dst = game.safe_target(root, relative)
                if dst.is_file():
                    saved = Path(tmp) / "removed" / relative
                    saved.parent.mkdir(exist_ok=True)
                    dst.rename(saved)
                    removed[dst] = saved
            for index, relative in enumerate(payload):
                src = game.safe_target(stage, proxy if relative == Path("dxgi.dll") else relative)
                dst = game.safe_target(root, relative)
                if both and relative == mode:
                    src = Path(tmp) / "install_mode.txt"
                    src.write_bytes(b"both\r\n")
                elif relative == game.INI:
                    # Patch a staged copy, preserving custom sections and encoding.
                    temp_game = game.Game(Path(tmp), Path(tmp) / "engine.exe")
                    temp_ini = temp_game.mod_dir / game.INI
                    temp_ini.parent.mkdir(exist_ok=True)
                    shutil.copyfile(dst if dst.exists() else src, temp_ini)
                    game.patch_coop(temp_game, player, port)
                    src = temp_ini
                if dst.is_file() and filecmp.cmp(src, dst, shallow=False):
                    continue
                if relative == Path("dxgi.dll") and dst.is_file() and b"menyooConfig.ini" not in dst.read_bytes():
                    chain = game.safe_target(root, Path("dxgi_chain.dll"))
                    if chain.exists() and not filecmp.cmp(chain, dst, shallow=False):
                        raise ValueError("A different dxgi_chain.dll already exists. Check your overlay chain.")
                    if not chain.exists():
                        write(Path("dxgi_chain.dll"), dst.read_bytes())
                write(relative, src.read_bytes())
                report("Installing " + relative.name, .76 + .23 * (index+1)/len(payload))
        except Exception:
            for relative, saved in reversed(backups.items()):
                dst = game.safe_target(root, relative)
                if saved is None:
                    dst.unlink(missing_ok=True)
                else:
                    game.atomic_write(dst, saved.read_bytes())
            for dst, saved in removed.items():
                saved.replace(dst)
            raise
        return backup_dir


def validate_launcher(file):
    file.seek(0)
    head = file.read(64)
    if len(head) != 64 or head[:2] != b"MZ":
        raise ValueError("The release asset is not a Windows executable.")
    file.seek(struct.unpack_from("<I", head, 60)[0])
    if file.read(6) != b"PE\0\0\x64\x86":
        raise ValueError("The release asset is not a Windows x64 executable.")


def checksum_asset(name, stream):
    body = stream.read(65537)
    if len(body) > 65536:
        raise ValueError("Release checksum file is too large.")
    text = body.decode("utf-8-sig").strip()
    if name.casefold() in ("leonidanet.exe.sha256", "leonidanet.sha256") and re.fullmatch(r"[0-9a-fA-F]{64}", text):
        return sha256_hex(text)
    for line in text.splitlines():
        fields = line.strip().split(maxsplit=1)
        if len(fields) == 2 and fields[1].removeprefix("*").removeprefix("./").casefold() == ASSET.casefold():
            return sha256_hex(fields[0])
    raise ValueError("Release checksum file has no SHA-256 for LeonidaNet.exe.")


def stage_update(asset, directory, request, report=None, cancel=None):
    limit = 512 * 1024**2
    expected = []
    if asset.get("digest") is not None:
        algorithm, _, value = asset["digest"].partition(":")
        if algorithm.lower() != "sha256":
            raise ValueError("Invalid update SHA-256 digest.")
        expected.append(sha256_hex(value))
    for name, url in asset.get("checksums", ()):
        with request(url, "application/octet-stream") as stream:
            if urlsplit(stream.geturl()).scheme != "https":
                raise ValueError("Release checksum download requires HTTPS.")
            expected.append(checksum_asset(name, stream))

    # Exclusive creation keeps concurrent launchers apart. Windows releases the
    # fixed TEMP filename on last close, even if the downloading process exits.
    path = Path(tempfile.gettempdir()) / (ASSET + ".new")

    def temporary_file(name, flags):
        return os.open(name, flags | os.O_TEMPORARY)

    with open(path, "x+b", opener=temporary_file) as out:
        digest = hashlib.sha256()
        with request(asset["browser_download_url"], "application/octet-stream") as stream:
            if urlsplit(stream.geturl()).scheme != "https":
                raise ValueError("Update download requires HTTPS.")
            ensure_active(cancel)
            size = asset.get("size")
            if size is None:
                size = stream.headers.get("Content-Length")
            if size is not None:
                size = int(size)
                if not 0 < size <= limit:
                    raise ValueError("Empty or oversized launcher update.")
            count = 0
            while chunk := stream.read(256 * 1024):
                ensure_active(cancel)
                count += len(chunk)
                if count > (size or limit):
                    raise ValueError("Update exceeded the expected download size.")
                out.write(chunk)
                digest.update(chunk)
                if report:
                    report(count, size)
        if not count:
            raise ValueError("The downloaded launcher is empty.")
        if size is not None and count != size:
            raise ValueError("Incomplete launcher download.")
        if any(value != digest.hexdigest() for value in expected):
            raise ValueError("Launcher update failed its SHA-256 check.")
        validate_launcher(out)
        # File.Replace needs a source on the install volume, even with TEMP on C:.
        out.seek(0)
        stage_dir = Path(tempfile.mkdtemp(prefix=".LeonidaNet-", dir=directory))
        staged = stage_dir / path.name
        try:
            with staged.open("xb") as target:
                shutil.copyfileobj(out, target)
            return staged
        except BaseException:
            staged.unlink(missing_ok=True)
            stage_dir.rmdir()
            raise


# File.Replace is atomic on the target volume. Wait for the one-file bootloader
# as well as the Python process to release its image. Paths are passed as data.
_REPLACE = r"""
$ErrorActionPreference = 'Stop'
$live = $env:LN_LIVE
$stage = $env:LN_STAGE
$backup = $live + '.bak'
try {
    Wait-Process -Id ([int]$env:LN_PID) -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 100; $i++) {
        try { [IO.File]::Replace($stage, $live, $backup); break }
        catch [IO.IOException] { if ($i -eq 99) { throw }; Start-Sleep -Milliseconds 200 }
    }
    try { Start-Process -FilePath $live -WorkingDirectory ([IO.Path]::GetDirectoryName($live)) }
    catch { [IO.File]::Replace($backup, $live, $stage); throw }
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'LeonidaNet update')
    exit 1
} finally {
    try {
        [IO.File]::Delete($stage)
        [IO.Directory]::Delete([IO.Path]::GetDirectoryName($stage))
    } finally { [IO.File]::Delete($PSCommandPath) }
}
"""


def apply_update(staged, live=None):
    exe = Path(sys.executable) if live is None else live
    env = dict(os.environ, LN_LIVE=str(exe), LN_STAGE=str(staged), LN_PID=str(os.getpid()),
               PYINSTALLER_RESET_ENVIRONMENT="1")
    ps = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    with tempfile.NamedTemporaryFile(mode="w", prefix="LeonidaNet-update-", suffix=".ps1",
                                     encoding="ascii", delete=False) as helper:
        helper.write(_REPLACE)
    try:
        return subprocess.Popen([str(ps), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                                 "-File", helper.name], cwd=exe.parent, env=env, close_fds=True,
                                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                creationflags=subprocess.CREATE_NO_WINDOW | subprocess.CREATE_NEW_PROCESS_GROUP)
    except OSError:
        Path(helper.name).unlink(missing_ok=True)
        raise
