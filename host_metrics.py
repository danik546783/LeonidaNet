"""Publish the relay monitors' latest peer totals to the launcher's Git feed."""

import argparse
import json
import logging
import msvcrt
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time

from relay_monitor import PEER_TIMEOUT, serve

ROOT = Path(__file__).resolve().parent
PORTS = (27019, 27020, 27021)
CODE = re.compile(r"[a-zA-Z0-9]{3}-?[a-zA-Z0-9]{3}")


def normalize(value):
    if isinstance(value, str) and CODE.fullmatch(value):
        return value.replace("-", "").upper()
    return None


def replace(path, text):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        temp = Path(out.name)
    try:
        temp.write_bytes(text.encode("utf-8"))
        for attempt in range(5):
            try:
                os.replace(temp, path)
                break
            except PermissionError:
                if attempt == 4:
                    raise
                time.sleep(0.02)
    finally:
        temp.unlink(missing_ok=True)


def live_sample(folder, port):
    path = folder / f"relay-{port}.metrics"
    try:
        with path.open("rb") as stream:
            sampled = os.fstat(stream.fileno()).st_mtime
            data = json.load(stream)
    except (FileNotFoundError, ValueError):
        return None, [], None
    age = time.time() - sampled
    if type(data) is int and data in (0, 1) and 0 <= age < 35:
        # A legacy aggregate of zero or one is unambiguous during migration.
        return data, [], sampled
    if not isinstance(data, dict) or not 0 <= age < 10:
        return None, [], None
    now = time.time()
    active = [code for code, seen in data.values()
              if normalize(code) and 0 <= now - seen < PEER_TIMEOUT]
    return len(active), sorted(set(active)), sampled


def status_from_metrics(folder, *, include_timestamp=False):
    manifest = json.loads((folder / "manifest.json").read_bytes())
    ports = {(r["host"], r["port"]): r["local_port"] for r in manifest["relays"]}
    status = json.loads((folder / "status.json").read_bytes())
    for entry in status["relays"]:
        port = ports.get((entry["host"], entry["port"]))
        if port not in PORTS:
            continue
        count, rooms, sampled = live_sample(folder, port)
        if count:
            try:
                code = normalize((folder / f"relay-{port}.room").read_text().strip())
                rooms = [code] if code else []
            except FileNotFoundError:
                pass
        previous = entry.get("room_code")
        code = previous if previous in rooms else next(iter(rooms), None)
        entry.update(players=count, room_code=code, rooms=rooms)
        entry.pop("observed_at", None)
        if include_timestamp and sampled is not None:
            entry["observed_at"] = sampled
    return status


def update(folder):
    path = folder / "status.json"
    status = status_from_metrics(folder)
    if status == json.loads(path.read_bytes()):
        return False
    (folder / "host_metrics.pending").touch()
    replace(path, json.dumps(status, ensure_ascii=False, indent=2) + "\n")
    return True


def watch(folder):
    pending = folder / "host_metrics.pending"
    while True:
        try:
            update(folder)
            if pending.exists() and (folder / ".git").exists():
                def git(*args, check=True):
                    return subprocess.run(["git", *args], cwd=folder, timeout=30, check=check,
                                          env={**os.environ, "GIT_TERMINAL_PROMPT": "0"})

                diff = git("diff", "--quiet", "HEAD", "--", "status.json", check=False)
                if diff.returncode == 1:
                    git("add", "--", "status.json")
                    git("commit", "--only", "-m", "Update live relay status", "--", "status.json")
                else:
                    diff.check_returncode()
                git("push")
                pending.unlink()
        except (OSError, ValueError, KeyError, subprocess.SubprocessError):
            logging.exception("Relay status update failed")
        time.sleep(5)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--room", nargs=2, metavar=("PORT", "CODE"))
    parser.add_argument("--serve", type=int, choices=PORTS)
    parser.add_argument("--relay-exe", type=Path)
    args = parser.parse_args()
    if args.room:
        port, code = args.room
        if port not in tuple(map(str, PORTS)) or not (normalize(code) or code in ("-", "auto")):
            parser.error("Use a relay port and a six-character code, - to clear, or auto.")
        path = ROOT / f"relay-{port}.room"
        if code == "auto":
            path.unlink(missing_ok=True)
        else:
            replace(path, normalize(code) or "")
    elif args.serve:
        if not args.relay_exe:
            parser.error("--serve requires --relay-exe")
        snapshot = ROOT / f"relay-{args.serve}.metrics"
        logging.basicConfig(filename=ROOT / f"relay-{args.serve}.log", level=logging.WARNING)
        try:
            serve(str(args.relay_exe), args.serve, lambda peers: replace(snapshot, json.dumps(peers)))
        except Exception:
            logging.exception("Relay monitor stopped")
            raise
    else:
        with (ROOT / "host_metrics.lock").open("a+b") as lock:
            lock.seek(0)
            try:
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError:
                raise SystemExit(0)
            logging.basicConfig(filename=ROOT / "host_metrics.log", level=logging.WARNING)
            watch(ROOT)
