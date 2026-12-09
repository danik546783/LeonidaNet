"""Menyoo v3.3.7 installation, launcher preferences, and game operations."""

import base64
import ctypes
import json
import os
import re
import stat
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path

import psutil


PORTS = (27019, 27020, 27021)
HOST = "leonidanet.duckdns.org"
GAME_NAMES = ("GTAVI.exe", "GTA6.exe", "game_scarlett_master.exe")
DARNER = ("darner.exe", "start.bat", "play.cmd")
BOOTSTRAPPERS = ("PlayGTAVI.exe", "Launcher.exe")
LARP_PRESETS = {"series-s": "Series S", "series-x": "Series X"}
DEFAULT_REPO = "danik546783/LeonidaNet"
FOOTER_URLS = {"telegram_url": "https://t.me/nok01101", "discord_url": "https://discord.gg/HeSWdmhFJ",
               "donate_url": "https://www.donationalerts.com/r/djkidxd"}
INI = Path("menyooStuff/menyooConfig.ini")
PREFERENCES = Path(os.environ["LOCALAPPDATA"]) / "LeonidaNet" / "launcher_config.json"


def atomic_write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        temp = Path(out.name)
    try:
        temp.write_bytes(data)
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def preferences():
    defaults = {"nickname": "Player", "game_folder": "", "larp_preset": "series-s", "github_repo": DEFAULT_REPO, **FOOTER_URLS}
    if PREFERENCES.exists():
        stored = json.loads(PREFERENCES.read_text(encoding="utf-8-sig"))
        if not isinstance(stored, dict):
            raise ValueError("launcher_config.json must contain a JSON object.")
        defaults.update(stored)
        if defaults["larp_preset"] not in tuple(LARP_PRESETS):
            defaults["larp_preset"] = "series-s"
        if not all(isinstance(defaults[k], str) for k in ("nickname", "game_folder", "github_repo")):
            raise ValueError("Nickname, game folder and GitHub repository must be text.")
        if FOOTER_URLS.keys() - stored.keys():
            save_preferences(defaults)
    return defaults


def save_preferences(settings):
    atomic_write(PREFERENCES, (json.dumps(settings, indent=2, ensure_ascii=False) + "\n").encode())


def profile_paths(selected):
    root = selected.folder
    mod = selected.mod_dir.relative_to(root)
    names = ("settings.ini", "options.ini", "controls.ini")
    paths = {Path("game-dir.txt"), mod / INI, mod / INI.name}
    for directory in (Path(), mod):
        paths.update(directory / name for name in names)
    data = safe_target(root, Path("data"))
    if data.is_dir():
        for child in data.iterdir():
            if re.fullmatch(r"[0-9a-fA-F]{8}", child.name) and not is_link(child) and child.is_dir():
                paths.update(Path("data", child.name, name) for name in names)
    return paths


def export_profile(selected, path, name, preset):
    files = {}
    for relative in sorted(profile_paths(selected)):
        source = safe_target(selected.folder, relative)
        if source.is_file():
            files[relative.as_posix()] = base64.b64encode(source.read_bytes()).decode("ascii")
    profile = {"version": 1, "nickname": nickname(name), "larp_preset": preset, "files": files}
    atomic_write(path, json.dumps(profile, indent=2, ensure_ascii=False).encode("utf-8"))


def import_profile(selected, path, settings):
    profile = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(profile, dict) or profile.get("version") != 1 or not isinstance(profile.get("files"), dict):
        raise ValueError("Invalid settings profile.")
    preset = profile.get("larp_preset")
    if not isinstance(profile.get("nickname"), str) or preset not in tuple(LARP_PRESETS):
        raise ValueError("Invalid settings profile.")
    updated = dict(settings, nickname=nickname(profile["nickname"]), larp_preset=preset)
    allowed = {p.as_posix() for p in profile_paths(selected)}
    changes = {}
    originals = {}
    for key, encoded in profile["files"].items():
        if key not in allowed and not re.fullmatch(r"data/[0-9a-fA-F]{8}/(?:settings|options|controls)\.ini", key):
            raise ValueError("Invalid settings profile.")
        if not isinstance(encoded, str):
            raise ValueError("Invalid settings profile.")
        target = safe_target(selected.folder, Path(key))
        if target in changes:
            raise ValueError("Invalid settings profile.")
        changes[target] = base64.b64decode(encoded, validate=True)
        originals[target] = target.read_bytes() if target.exists() else None
    written = []
    try:
        for target, content in changes.items():
            atomic_write(target, content)
            written.append(target)
        save_preferences(updated)
    except OSError:
        for target in reversed(written):
            if originals[target] is None:
                target.unlink()
            else:
                atomic_write(target, originals[target])
        raise
    return updated


def nickname(value):
    value = value.strip()
    if not value or not value.isprintable() or any(c in value for c in ";#"):
        raise ValueError("Enter a nickname without control characters, # or ;.")
    if len(value.encode("utf-8")) > 23:
        raise ValueError("The relay accepts nicknames up to 23 UTF-8 bytes.")
    return value


@dataclass(frozen=True)
class Game:
    folder: Path
    exe: Path
    startup: Path | None = None
    preset: str | None = None

    @property
    def mod_dir(self):
        return self.exe.parent


def preset_script(root, preset):
    if preset not in LARP_PRESETS:
        raise ValueError("Choose Series S or Series X for the Larp preset.")
    script = root / f"{preset}.cmd"
    if not script.is_file():
        raise ValueError(f"Missing {script.name} in the Larp folder.")
    return script


def locate(folder, override="", preset="series-s"):
    if not folder:
        raise ValueError("Choose the game or runner folder first.")
    root = Path(folder).resolve()
    if root.name.lower() == "bin" and (root / "larp.exe").is_file():
        root = root.parent
    engine = root / "bin/larp.exe"
    larp = engine.is_file()
    if override:
        exe = (root / override).resolve()
        if not exe.is_relative_to(root) or exe.suffix.lower() not in (".exe", ".cmd", ".bat") or not exe.is_file():
            raise ValueError("Choose an existing game executable inside the selected game folder.")
        return Game(root, engine if larp else exe, exe if larp else None)
    if larp:
        return Game(root, engine, preset_script(root, preset), preset)
    for name in ("darner.exe", *BOOTSTRAPPERS, *DARNER[1:]):
        exe = root / name
        if exe.is_file():
            return Game(root, exe)
    for name in GAME_NAMES:
        exe = root / name
        if exe.is_file():
            if name == "game_scarlett_master.exe" and (root / "MicrosoftGame.Config").is_file() and any(root.glob("*.rpf")):
                raise ValueError("These are Xbox game files. Choose the Windows runner folder.")
            return Game(root, exe)
    matches = sorted(p for p in root.glob("*.exe") if p.is_file() and
                     re.fullmatch(r"(?:play)?(?:gta\s*(?:6|vi)|grand theft auto\s*(?:6|vi))(?:[-_ ](?:x64|win64|shipping))*", p.stem, re.I))
    if len(matches) == 1:
        return Game(root, matches[0])
    raise ValueError("Choose a game or configured runner folder, or select its executable in Settings.")


def configure_data(root, folder):
    data = Path(folder).resolve()
    if not (data / "game_scarlett_master.exe").is_file():
        raise ValueError("Choose the GTA data folder containing game_scarlett_master.exe.")
    atomic_write(safe_target(root, Path("game-dir.txt")), str(data).encode("utf-8"))


def needs_data(selected):
    root = selected.folder
    if not (root / "bin/larp.exe").is_file() and not any((root / n).is_file() for n in DARNER):
        return False
    config = safe_target(root, Path("game-dir.txt"))
    path = config.read_text(encoding="utf-8-sig").strip() if config.is_file() else ""
    return not path or not (root / path / "game_scarlett_master.exe").is_file()


def apply_nvidia_profile(folder, preset):
    if not folder:
        raise ValueError("Select the Larp folder containing bin/larp.exe.")
    root = Path(folder).resolve()
    if root.name.lower() == "bin" and (root / "larp.exe").is_file():
        root = root.parent
    engine = safe_target(root, Path("bin/larp.exe"))
    if not engine.is_file():
        raise ValueError("Select the Larp folder containing bin/larp.exe.")
    sizes = {"series-s": 1024, "series-x": 2048}
    if preset not in sizes:
        raise ValueError("Choose Series S or Series X for the Larp preset.")
    mb = sizes[preset]
    args = [str(engine), "nv-profile", "--mb", str(mb)]
    with start_external(args, cwd=root, creationflags=subprocess.CREATE_NO_WINDOW,
                        stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                        text=True, errors="replace") as proc:
        try:
            output, _ = proc.communicate(timeout=60)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.communicate()
            raise RuntimeError("NVIDIA VRAM Fix timed out.") from None
        if proc.returncode:
            detail = output.strip()[-500:]
            message = f"NVIDIA VRAM Fix failed (exit code {proc.returncode})."
            raise RuntimeError(message + ("\n" + detail if detail else ""))
    return mb


def detect_game(preset="series-s"):
    here = Path(sys.executable if getattr(sys, "frozen", False) else __file__).resolve().parent
    candidates = [here, Path.cwd(), here.parent]
    drives = [Path(p.mountpoint) for p in psutil.disk_partitions() if "fixed" in p.opts]
    parents = [Path.home() / "Games", Path.home() / "Downloads", *drives]
    for drive in drives:
        parents.extend((drive / "Games", drive / "SteamLibrary/steamapps/common",
                        drive / "Program Files (x86)/Steam/steamapps/common"))
    for base in parents:
        try:
            for child in base.iterdir():
                if child.is_dir() and any(s in child.name.lower() for s in ("gta", "grand theft", "larp", "darner")):
                    candidates.extend((child, child / "Larp", child / "Darner", child / "bin"))
        except OSError:
            continue
    for candidate in dict.fromkeys(candidates):
        try:
            return locate(candidate, preset=preset)
        except (ValueError, OSError):
            continue
    return None


def safe_target(root, relative):
    """Reject links/junctions under the selected folder, including the final file."""
    path = root
    for part in relative.parts:
        if part in ("..", ".") or Path(part).anchor:
            raise ValueError("Invalid resource path.")
        path /= part
        if is_link(path):
            raise ValueError(f"Skipping linked path: {path}")
    return path


def is_link(path):
    try:
        return bool(path.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)
    except FileNotFoundError:
        return False


def patch_coop(game, player, port=None, *, offline=False):
    """Merge actual [coop] keys while retaining comments, BOM, line endings and other sections."""
    path = safe_target(game.mod_dir, INI)
    original = path.read_bytes()
    encoding = "utf-8-sig" if original.startswith(b"\xef\xbb\xbf") else "utf-8"
    source = original.decode(encoding)
    eol = "\r\n" if "\r\n" in source else "\n"
    lines = source.splitlines(keepends=True)
    keys = {"player_name": nickname(player)}
    if offline:
        keys["relay_addr"] = ""
    elif port is not None:
        if port not in PORTS:
            raise ValueError("Unknown relay port.")
        keys["relay_addr"] = f"{HOST}:{port}"
    section = False
    end = None
    found = set()
    for i, line in enumerate(lines):
        header = re.match(r"^\s*\[([^\]]+)\]", line)
        if header:
            section = header[1].strip().lower() == "coop"
        if section:
            end = i + 1
            match = re.fullmatch(r"([ \t]*([\w]+)[ \t]*=[ \t]*)(.*?)([ \t]+[;#].*)?(\r?\n)?", line)
            if match and (key := match[2].lower()) in keys:
                lines[i] = match[1] + keys[key] + (match[4] or "") + (match[5] or "")
                found.add(key)
    if end is None:
        if lines and not lines[-1].endswith("\n"):
            lines[-1] += eol
        lines.extend([eol, "[coop]" + eol])
        end = len(lines)
    if end and not lines[end - 1].endswith("\n"):
        lines[end - 1] += eol
    lines[end:end] = [f"{k} = {v}{eol}" for k, v in keys.items() if k not in found]
    result = "".join(lines).encode(encoding)
    if result != original:
        atomic_write(path, result)


def start_external(args, **options):
    # External runners must resolve their own DLLs even in the frozen launcher.
    frozen = getattr(sys, "frozen", False)
    if frozen:
        ctypes.windll.kernel32.SetDllDirectoryW(None)
    try:
        return subprocess.Popen(args, **options)
    finally:
        if frozen:
            ctypes.windll.kernel32.SetDllDirectoryW(sys._MEIPASS)


def launch(game, player, port, preset=None):
    if not (game.mod_dir / "dxgi.dll").is_file() or not (game.mod_dir / INI).is_file():
        raise ValueError("Install Menyoo from Install Build or use a local ZIP or folder before playing.")
    patch_coop(game, player, port, offline=port is None)
    target = game.startup or game.exe
    if game.preset and preset is not None:
        target = preset_script(game.folder, preset)
    env = None
    if target.suffix.lower() in (".cmd", ".bat"):
        cmd = str(Path(os.environ["SystemRoot"]) / "System32/cmd.exe")
        script = str(target.relative_to(game.folder))
        if re.fullmatch(r"[\w.\\-]+", script):
            args = [cmd, "/d", "/c", script]
        else:
            # Expand the path once inside quotes so cmd treats shell characters literally.
            env = {**os.environ, "LEONIDANET_SCRIPT": str(target)}
            args = f'"{cmd}" /d /v:off /s /c ""%LEONIDANET_SCRIPT%""'
    else:
        args = [str(target)]
    try:
        proc = start_external(args, cwd=game.folder, env=env)
    except OSError as error:
        raise OSError(f"Could not start {target.name}: {error}") from error
    try:
        code = proc.wait(timeout=2)
    except subprocess.TimeoutExpired:
        return proc
    raise RuntimeError(f"{target.name} exited within two seconds (exit code {code}). Check the game folder and runner settings.")


def clear_caches(game):
    roots = [Path(os.environ["LOCALAPPDATA"]) / "D3DSCache"]
    removed = skipped = 0
    for name in ("D3DSCache", "ShaderCache", "PipelineCache", "cache/shaders", "cache/pipelines"):
        try:
            roots.append(safe_target(game.folder, Path(name)))
        except ValueError:
            skipped += 1

    def remove(path):
        nonlocal removed, skipped
        try:
            if path.is_file() and not is_link(path):
                path.unlink()
                removed += 1
        except OSError:
            skipped += 1

    for root in roots:
        if root.is_dir() and not is_link(root):
            for base, dirs, files in os.walk(root, followlinks=False):
                dirs[:] = [d for d in dirs if not is_link(Path(base) / d)]
                for name in files:
                    candidate = Path(base) / name
                    if (candidate.suffix.lower() in {".cache", ".toc", ".bin", ".pso", ".dxil", ".dxbc", ".cso", ".upipelinecache"}
                            or re.fullmatch(r"[a-fA-F0-9]{24,64}", name)
                            or name in {"drawn-pipelines.txt", "quad-pipelines.txt"}):
                        remove(candidate)
    for name in ("shader.cache", "pipeline.cache", "pipeline_library.bin", "D3D12PipelineCache.bin"):
        remove(game.folder / name)
    return removed, skipped


def force_close(game=None):
    stopped = denied = 0
    names = {name.lower() for name in GAME_NAMES}
    for proc in psutil.process_iter(["name"]):
        try:
            name = (proc.info["name"] or "").lower()
            if name not in names:
                if not (game and game.startup and name == "larp.exe" and Path(proc.exe()) == game.exe):
                    continue
            proc.kill()
            stopped += 1
        except psutil.NoSuchProcess:
            continue
        except psutil.AccessDenied:
            denied += 1
    return stopped, denied
