"""Menyoo v3.6.0 installation, launcher preferences, and game operations."""

import configparser
import ctypes
import io
import json
import msvcrt
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path

import psutil


@dataclass(frozen=True)
class Relay:
    name: str
    host: str
    port: int
    room_code: str = ""

    @property
    def address(self):
        return f"{self.host}:{self.port}"


def room_code(value):
    if isinstance(value, str) and re.fullmatch(r"[a-zA-Z0-9]{3}-?[a-zA-Z0-9]{3}", value):
        return value.replace("-", "").upper()
    return ""


def parse_relays(config):
    entries = config.get("relays")
    if not isinstance(entries, list):
        return ()
    relays = []
    for entry in entries:
        if not isinstance(entry, dict):
            continue
        name, host, port = (entry.get(key) for key in ("name", "host", "port"))
        if (isinstance(name, str) and name.strip() and isinstance(host, str)
                and re.fullmatch(r"[a-zA-Z0-9.-]+", host)
                and type(port) is int and 1 <= port <= 65535):
            relays.append(Relay(name.strip(), host, port, room_code(entry.get("room_code"))))
    return tuple(dict.fromkeys(relays))


DEFAULT_RELAYS = (
    Relay("Server #1", "169.40.37.158", 27019),
    Relay("Server #2", "169.40.37.158", 27020),
    Relay("Server #3", "169.40.37.158", 27021),
)
# Legacy port-only callers use the shared VPS host.
PORTS = (27019, 27020, 27021)
HOST = "169.40.37.158"


def legacy_relay(port):
    if port not in PORTS:
        raise ValueError("Unknown relay port.")
    return Relay(f"Server #{PORTS.index(port) + 1}", HOST, port)
GAME_NAMES = ("GTAVI.exe", "GTA6.exe", "game_scarlett_master.exe")
VODKA_LAUNCHER = "vodka-launcher.exe"
# Vodka marker order: the launcher exe is started directly; the batch scripts are a fallback.
VODKA = (VODKA_LAUNCHER, "vodka.exe", "start.bat", "play.cmd")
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
    # An empty default forces the launcher's mandatory nickname onboarding on first run.
    defaults = {"nickname": "", "game_folder": "", "larp_preset": "series-s", "github_repo": DEFAULT_REPO, **FOOTER_URLS}
    if PREFERENCES.exists():
        stored = json.loads(PREFERENCES.read_text(encoding="utf-8-sig"))
        if not isinstance(stored, dict):
            raise ValueError("launcher_config.json must contain a JSON object.")
        defaults.update(stored)
        if defaults["larp_preset"] not in tuple(LARP_PRESETS):
            defaults["larp_preset"] = "series-s"
        if not isinstance(defaults["nickname"], str):
            defaults["nickname"] = ""
        if not all(isinstance(defaults[k], str) for k in ("game_folder", "github_repo")):
            raise ValueError("Game folder and GitHub repository must be text.")
        if FOOTER_URLS.keys() - stored.keys():
            save_preferences(defaults)
    return defaults


def save_preferences(settings):
    atomic_write(PREFERENCES, (json.dumps(settings, indent=2, ensure_ascii=False) + "\n").encode())


PROFILE_FILES = {"settings": "settings.ini", "menu": "options.ini", "controls": "controls.ini"}


def portable_setting(key, value):
    name = key.casefold()
    local = ("path", "cache", "directory", "folder", "dll", "driverstore")
    return (bool(re.fullmatch(r"[\w.-]+", key)) and not any(word in name for word in local)
            and not name.endswith(("dir", "file", "filename")) and "\n" not in value
            and not re.search(r'[\\/]|[A-Za-z]:|\.dll\b|%\w+%', value, re.I))


def ini_parser():
    parser = configparser.ConfigParser(interpolation=None, delimiters=("=",), inline_comment_prefixes=(";", "#"))
    parser.optionxform = str
    return parser


def runner_configs(selected):
    configs = {}
    for section, filename in PROFILE_FILES.items():
        root = selected.folder
        candidates = [Path(filename), selected.mod_dir.relative_to(root) / filename]
        if section == "settings":
            candidates.insert(0, Path("data/7952987A") / filename)
        else:
            candidates.append(Path("data/7952987A") / filename)
        paths = [safe_target(root, relative) for relative in candidates]
        path = next((p for p in paths if p.is_file()), paths[0] if paths[0].parent.is_dir() else root / filename)
        original = path.read_bytes() if path.exists() else None
        data = original or b""
        encoding = "utf-8-sig" if data.startswith(b"\xef\xbb\xbf") else "utf-8"
        if data.startswith((b"\xff\xfe", b"\xfe\xff")):
            encoding = "utf-16"
        source = data.decode(encoding)
        parser = ini_parser()
        # Some runner builds use bare key/value files.
        parser.read_string("[__flat__]\n" + source)
        configs[section] = (path, original, encoding, parser)
    return configs


def section_location(configs, section):
    for owner in dict.fromkeys((section, *configs)):
        parser = configs[owner][3]
        for header in parser.sections():
            if header.casefold() == section:
                return owner, header
    parser = configs[section][3]
    if section == "menu":
        for header in parser.sections():
            if header.casefold() == "options":
                return section, header
    if configs[section][1] is not None and (parser["__flat__"] or len(parser.sections()) == 1):
        return section, "__flat__"
    return section, section


def write_ini(parser):
    out = io.StringIO()
    parser.write(out)
    return out.getvalue()


def merge_runner_ini(original, encoding, updates):
    source = (original or b"").decode(encoding)
    eol = "\r\n" if "\r\n" in source else "\n"
    lines = []
    section = "__flat__"

    def append_keys(values):
        if values and lines and not lines[-1].endswith(("\r", "\n")):
            lines[-1] += eol
        lines.extend(f"{key} = {value}{eol}" for key, value in values.items())

    for line in source.splitlines(keepends=True):
        header = re.match(r"^\s*\[([^\]]+)\]", line)
        if header:
            append_keys(updates.pop(section, {}))
            section = header[1]
        elif section in updates and "=" in line:
            prefix, rhs = line.split("=", 1)
            key = prefix.strip()
            if key in updates[section]:
                suffix = re.search(r"(?:[ \t]+[;#][^\r\n]*)?[ \t]*(?:\r?\n)?\Z", rhs)[0]
                line = f"{prefix}= {updates[section].pop(key)}{suffix}"
        lines.append(line)
    append_keys(updates.pop(section, {}))
    for header, values in updates.items():
        if lines:
            lines.append(eol)
        lines.append(f"[{header}]{eol}")
        append_keys(values)
    return "".join(lines).encode(encoding)


def export_profile(selected, path):
    configs = runner_configs(selected)
    if path.resolve() in {item[0].resolve() for item in configs.values()}:
        raise ValueError("Choose a separate preset file.")
    profile = ini_parser()
    profile["larp-settings"] = {"format": "larp-settings", "version": "1"}
    for section in PROFILE_FILES:
        owner, header = section_location(configs, section)
        runner = configs[owner][3]
        profile[section] = {k: v for k, v in runner.items(header) if portable_setting(k, v)} if header in runner else {}
    atomic_write(path, write_ini(profile).encode("utf-8"))


def import_profile(selected, path):
    profile = ini_parser()
    profile.read_string(path.read_text(encoding="utf-8-sig"))
    if (profile.defaults() or profile.get("larp-settings", "format", fallback="") != "larp-settings"
            or profile.get("larp-settings", "version", fallback="") != "1"
            or not any(section in profile for section in PROFILE_FILES)):
        raise ValueError("Invalid settings profile.")
    configs = runner_configs(selected)
    changes = {}
    originals = {}
    for section in PROFILE_FILES:
        if section not in profile:
            continue
        owner, header = section_location(configs, section)
        target, original, encoding, parser = configs[owner]
        for key, value in profile.items(section):
            if not portable_setting(key, value):
                continue
            current = parser[header] if header in parser else {}
            existing = next((k for k in current if k.casefold() == key.casefold()), key)
            if existing in current and not portable_setting(existing, current[existing]):
                continue
            if current.get(existing) != value:
                changes.setdefault(target, {}).setdefault(header, {})[existing] = value
                originals[target] = original
    contents = {target: merge_runner_ini(originals[target], encoding, changes[target])
                for target, _, encoding, _ in configs.values() if target in changes}
    written = []
    try:
        for target, content in contents.items():
            atomic_write(target, content)
            written.append(target)
    except OSError:
        for target in reversed(written):
            if originals[target] is None:
                target.unlink()
            else:
                atomic_write(target, originals[target])
        raise


def nickname(value):
    reserved = {"creator", "admin", "owner", "moderator", "mod", "dev", "staff", "system", "leonidanet"}
    name = value.lower()
    tagged = name.startswith(("[admin]", "[creator]", "[owner]"))
    if (tagged or name in reserved) and not PREFERENCES.with_name("creator.key").is_file():
        raise ValueError("This staff nickname or prefix requires the local creator key.")
    if not re.fullmatch(r"[A-Za-z0-9_\[\]-]+", value):
        if not (tagged and re.fullmatch(r"\[(?:admin|creator|owner)\] [A-Za-z0-9_\[\]-]+", value, re.I | re.ASCII)):
            raise ValueError("Use A-Z, a-z, 0-9, _, -, [ or ] in your nickname.")
    if len(value) > 23:
        raise ValueError("Nicknames can contain up to 23 characters.")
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


def existing_runner_folder(root):
    if root.name.lower() == "bin" and (root / "larp.exe").is_file():
        return root.parent
    if (root / "bin/larp.exe").is_file() or any((root / name).is_file() for name in VODKA):
        return root
    return None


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
    # Vodka builds start vodka-launcher.exe directly instead of wrapping a .cmd/.bat script.
    for name in (VODKA_LAUNCHER, "vodka.exe", *BOOTSTRAPPERS, *VODKA[2:]):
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
    if existing_runner_folder(root) is None:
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
                if child.is_dir() and any(s in child.name.lower() for s in ("gta", "grand theft", "larp", "vodka")):
                    candidates.extend((child, child / "Larp", child / "Vodka", child / "bin"))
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
        relay = port if isinstance(port, Relay) else legacy_relay(port)
        keys["relay_addr"] = relay.address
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


JASON_SAVE = Path(__file__).resolve().with_name("jason_house_save")
SAVE_PROFILE = Path("data/7952987A/saves/0009000000000001/00000000-0000-0000-0000-00007952987a")


def seed_jason_save(selected):
    target = safe_target(selected.folder, SAVE_PROFILE)
    backup = safe_target(target.parent, Path(target.name + ".before-jason"))
    marker = safe_target(target, Path(".leonidanet-jason"))
    target.parent.mkdir(parents=True, exist_ok=True)
    lock = safe_target(target.parent, Path(".leonidanet-jason.lock"))
    with lock.open("a+b") as stream:
        stream.seek(0)
        msvcrt.locking(stream.fileno(), msvcrt.LK_LOCK, 1)
        if marker.is_file():
            return False
        files = [p for p in JASON_SAVE.rglob("*") if p.is_file()]
        if not any(p.name == "manifest" for p in files):
            raise ValueError("The bundled Jason save is missing.")
        if target.is_dir() and not backup.exists():
            for base, dirs, names in os.walk(target):
                for name in dirs + names:
                    safe_target(target, (Path(base) / name).relative_to(target))
            with tempfile.TemporaryDirectory(dir=target.parent) as temp:
                staged = Path(temp) / "original"
                shutil.copytree(target, staged)
                staged.rename(backup)
        elif not target.exists() and not backup.exists():
            # An empty backup records that this profile started empty, even across a retry.
            backup.mkdir()
        for path in files:
            dest = safe_target(target, path.relative_to(JASON_SAVE))
            atomic_write(dest, path.read_bytes())
        atomic_write(marker, b"1\n")
    return True


def launch(game, player, port, preset=None, *, fast_spawn=False):
    if not (game.mod_dir / "dxgi.dll").is_file() or not (game.mod_dir / INI).is_file():
        raise ValueError("Install Menyoo from Install Build or use a local ZIP or folder before playing.")
    patch_coop(game, player, port, offline=port is None)
    if fast_spawn and game.exe == game.folder / "bin/larp.exe":
        seed_jason_save(game)
    target = game.startup or game.exe
    if game.preset and preset is not None:
        target = preset_script(game.folder, preset)
    env = None
    if target.suffix.lower() in (".cmd", ".bat"):
        cmd = str(Path(os.environ["SystemRoot"]) / "System32/cmd.exe")
        script = str(target.relative_to(game.folder))
        if re.fullmatch(r"[\w.\\-]+", script):
            args = [cmd, "/d", "/c", ".\\" + script]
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


def clear_caches(game, *, build_only=False):
    roots = [] if build_only else [Path(os.environ["LOCALAPPDATA"]) / "D3DSCache"]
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
