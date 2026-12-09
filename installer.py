"""Install the user's chosen Menyoo release beside the Windows engine."""

import filecmp
import hashlib
import os
import re
import shutil
import tempfile
import urllib.request
import zipfile
from pathlib import Path, PurePosixPath
from urllib.parse import urlsplit

import game


def install_build(title, build, destination, data, player, port, preset, config, report,
                  *, install_runner=True, install_mod=True):
    root = Path(destination).resolve()
    if not install_runner:
        if not install_mod:
            raise ValueError("Select at least one component to install.")
        mod_dir = root / "bin" if (root / "bin" / "larp.exe").is_file() else root
        install_mod_files(mod_dir, player, port, report, config=config)
        return root
    url = build["url"]
    parts = urlsplit(url)
    origins = {"Larp": ("github.com", "/larpcity/larp/releases/download/"),
               "Darner": ("git.gtahub.st", "/TrustNo1/Darner/releases/download/")}
    host, prefix = origins[title]
    standalone = title == "Darner" and parts.path.endswith("/darner.exe")
    if (parts.scheme != "https" or parts.netloc != host or not parts.path.startswith(prefix)
            or not (standalone or parts.path.lower().endswith(".zip"))):
        raise ValueError("Invalid runner release URL.")
    if not (Path(data) / "game_scarlett_master.exe").is_file():
        raise ValueError("Choose the GTA data folder containing game_scarlett_master.exe.")
    with tempfile.TemporaryDirectory(dir=root, prefix=".leonidanet-") as tmp:
        stage = Path(tmp) / "runner"
        stage.mkdir()
        target = stage / "darner.exe" if standalone else Path(tmp) / "build.zip"
        with urllib.request.urlopen(url, timeout=60) as response, target.open("xb") as out:
            if urlsplit(response.geturl()).scheme != "https":
                raise ValueError("Runner download requires HTTPS.")
            size = int(response.headers.get("Content-Length") or 0)
            count = 0
            while block := response.read(1024**2):
                out.write(block)
                count += len(block)
                report(f"Downloading {title} · {count / 1024**2:.1f} MiB",
                       min(.45, .45 * count / size) if size else 0)
            if not count or (size and count != size):
                raise ValueError("Runner download was incomplete.")
        if not standalone:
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
            markers = ("bin/larp.exe",) if title == "Larp" else game.DARNER
            roots = {p.parents[len(Path(marker).parts)-1] for marker in markers
                     for p in stage.rglob(marker) if p.is_file()}
            if len(roots) != 1:
                raise ValueError(f"Expected one {title} installation in the archive.")
            stage = roots.pop()
        selected = game.locate(stage, preset=preset)
        game.configure_data(stage, data)
        if install_mod:
            install(selected, player, port, lambda msg, pct: report(msg, .5 + .49*pct), config=config)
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


def download(config, target, report):
    url = config.get("mod_zip_url", "")
    parts = urlsplit(url)
    if (parts.scheme != "https" or parts.netloc != "github.com" or
            not parts.path.startswith("/joeplenty/menyoo-dx12/releases/download/") or
            not parts.path.lower().endswith(".zip")):
        raise ValueError("The manifest needs an official Menyoo release ZIP URL.")
    expected = config.get("mod_sha256", "")
    if not re.fullmatch(r"[0-9a-fA-F]{64}", expected):
        raise ValueError("The manifest needs the release ZIP's SHA-256 digest.")
    digest = hashlib.sha256()
    with urllib.request.urlopen(url, timeout=30) as stream, target.open("wb") as out:
        if urlsplit(stream.geturl()).scheme != "https":
            raise ValueError("Archive download requires HTTPS.")
        total = int(stream.headers.get("Content-Length") or 0)
        count = 0
        while block := stream.read(256 * 1024):
            count += len(block)
            if count > 512 * 1024**2:
                raise ValueError("Archive exceeds the download limit.")
            out.write(block)
            digest.update(block)
            report(f"Downloading Menyoo · {count / 1024**2:.1f} MiB", min(.72, .72 * count / total) if total else 0)
    if digest.hexdigest() != expected.lower():
        raise ValueError("The downloaded archive failed its SHA-256 check.")


def unpack(archive, stage):
    with zipfile.ZipFile(archive) as z:
        roots = [item.filename[:-8] for item in z.infolist()
                 if PurePosixPath(item.filename).name == "dxgi.dll"]
        if len(roots) != 1:
            raise ValueError("Choose a Menyoo ZIP containing one dxgi.dll.")
        prefix = roots[0]
        total = 0
        for item in z.infolist():
            name = item.filename.removeprefix(prefix)
            if not item.filename.startswith(prefix) or item.is_dir():
                continue
            if name != "dxgi.dll" and not name.startswith("menyooStuff/"):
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


def install(selected, player, port, report, *, config=None, local=None):
    return install_mod_files(selected.mod_dir, player, port, report, config=config, local=local)


def install_mod_files(root, player, port, report, *, config=None, local=None):
    game.nickname(player)
    with tempfile.TemporaryDirectory(prefix="LeonidaNet-stage-") as tmp:
        stage = Path(tmp) / "payload"
        if local is not None and local.is_dir():
            stage = local
        else:
            archive = local or Path(tmp) / "menyoo.zip"
            if local is None:
                download(config, archive, report)
            report("Reading Menyoo archive…", .74)
            unpack(archive, stage)
        if not (stage / "dxgi.dll").is_file() or not (stage / game.INI).is_file():
            raise ValueError("Select the Menyoo archive or folder containing dxgi.dll and menyooStuff.")
        if local and local.is_dir() and (root.is_relative_to(local) or local.is_relative_to(root)):
            raise ValueError("Choose a source folder separate from the game installation.")
        payload = [p.relative_to(stage) for p in (stage / "menyooStuff").rglob("*") if p.is_file()]
        # Replace the engine DLL last, after its data files and settings are ready.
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

        try:
            for index, relative in enumerate(payload):
                src = game.safe_target(stage, relative)
                dst = game.safe_target(root, relative)
                if relative == game.INI:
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
            raise
        return backup_dir
