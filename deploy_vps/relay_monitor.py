"""LeonidaNet relay monitor for the Ubuntu VPS (169.40.37.158).

User-mode UDP front end for the bundled MYRL relay. Cross-platform port of
the Windows monitor used in dist/LeonidaNet-Control:

* Binds the public UDP port on 0.0.0.0 and forwards game traffic to the
  backend relay process on 127.0.0.1 (port + 10000).
* Answers the launcher's read-only 2 s status probes (``LNET_STAT`` magic +
  monotonically checked ``request_id`` echo). Status probes NEVER register
  or refresh peers.
* Counts strictly confirmed peers only, removes clean-leave packets and
  expires peers after 25 s of inactivity (PEER_TIMEOUT).
* Logs salted-IP sessions, public room names (op11/op12) and daily peaks
  into the shared telemetry database, and answers banned peers with
  MYRL_ERR_BANNED without ever touching the backend relay.

Run one instance per port, e.g. under systemd::

    python3 relay_monitor.py --serve 27019 --bind 0.0.0.0 \
        --relay-cmd "/opt/leonidanet/menyoo-relay-linux-x86_64 --region custom"
"""

import argparse
import hashlib
import json
import os
import selectors
import shlex
import socket
import sqlite3
import struct
import subprocess
import sys
import tempfile
import time
from contextlib import ExitStack, closing
from dataclasses import dataclass
from pathlib import Path


PEER_TIMEOUT = 25
STATUS_MAGIC = b'LNET_STAT'
STATUS_QUERY = struct.Struct('!9sQ')
WINDOWS = os.name == 'nt'
DAY = 86400
BANNED_ERROR = 8  # MYRL_ERR_BANNED from the official MYRL v1 header
BANNED_MESSAGE = b"Banned by LeonidaNet. Appeal: t.me/nok01101"


def kind(data):
    if (len(data) >= 8 and data[:5] == b"MYRL\x01"
            and int.from_bytes(data[6:8], "little") == len(data) - 8):
        return data[5]
    return 0


@dataclass
class Channel:
    sock: socket.socket
    address: tuple
    last_seen: float
    request: tuple = ()


class Membership:
    def __init__(self):
        self.peers = {}

    def request(self, channel, data):
        op = kind(data)
        if op == 1 and len(data) >= 16 and len(data) == 16 + data[13]:
            channel.request = (2, int.from_bytes(data[8:12], "little"), b"")
        elif op == 3 and len(data) >= 24 and len(data) == 24 + data[15]:
            channel.request = (4, int.from_bytes(data[16:20], "little"), data[8:14])
        elif (op == 8 and len(data) == 20) or (op == 6 and len(data) > 24):
            peer = int.from_bytes(data[16:20], "little")
            previous = self.peers.get(peer)
            if previous and previous[:2] == (data[8:14], channel.address):
                if op == 8:
                    del self.peers[peer]
                else:
                    self.peers[peer] = (previous[0], channel.address, time.time())

    def reply(self, channel, data, now):
        op = kind(data)
        code = data[8:14]
        if op == 9:
            channel.request = ()
        if len(code) != 6 or not code.isalnum():
            return
        if op == 7 and len(data) == 24:
            peer = int.from_bytes(data[16:20], "little")
            # Only a successfully registered session can renew its membership.
            previous = self.peers.get(peer)
            if not previous or previous[:2] != (code, channel.address):
                return
        elif ((op == 2 and len(data) == 36)
              or (op == 4 and len(data) >= 40 and len(data) == 40 + 52 * data[15])):
            if not channel.request:
                return
            expected, peer, requested_code = channel.request
            if op != expected or (requested_code and requested_code != code):
                return
            channel.request = ()
        else:
            return
        if peer:
            self.peers[peer] = (code, channel.address, now)

    def snapshot(self, now):
        self.peers = {peer: record for peer, record in self.peers.items()
                      if 0 <= now - record[2] < PEER_TIMEOUT}
        return {peer: [code.decode("ascii").upper(), seen]
                for peer, (code, _, seen) in self.peers.items()}


def public_endpoints(data, clients):
    """Keep the original client's IPv4 address in MYRL NAT introductions."""
    op = kind(data)
    if op == 2 and len(data) == 36:
        offsets = [16]
    elif op == 4 and len(data) >= 40 and len(data) == 40 + 52 * data[15]:
        offsets = [20, *range(48, len(data), 52)]
    elif op == 5 and len(data) == 68:
        offsets = [24]
    else:
        return data
    result = bytearray(data)
    for offset in offsets:
        if data[offset] != 4 or data[offset + 4:offset + 8] != b"\x7f\0\0\1":
            continue
        client = clients.get(int.from_bytes(data[offset + 2:offset + 4], "little"))
        if client:
            address, port = client
            struct.pack_into("<H4s", result, offset + 2, port, socket.inet_aton(address))
    return result


def room_error(message=BANNED_MESSAGE, code=BANNED_ERROR):
    """Build MYRL_MSG_ROOM_ERROR (op9): header | err u8 | msg_len u8 | msg (<= 96 B)."""
    message = message.encode("utf-8") if isinstance(message, str) else message
    body = bytes([code & 0xFF, len(message)]) + message
    return b"MYRL\x01" + bytes([9]) + struct.pack("<H", len(body)) + body


BANNED_REPLY = room_error()


def parse_public_rooms(data):
    """Decode MYRL_MSG_PUBLIC_ROOMS (op11): code | players | max | flags | nlen | hlen | name | host."""
    if kind(data) != 11 or len(data) < 9:
        return []
    rooms, pos, end = [], 9, len(data)
    for _ in range(data[8]):
        if pos + 11 > end:
            break
        code = data[pos:pos + 6]
        players, max_players, flags = data[pos + 6], data[pos + 7], data[pos + 8]
        nlen, hlen = data[pos + 9], data[pos + 10]
        pos += 11
        if len(code) != 6 or not code.isalnum() or pos + nlen + hlen > end:
            break
        name = data[pos:pos + nlen].decode("utf-8", "replace")
        host = data[pos + nlen:pos + nlen + hlen].decode("utf-8", "replace")
        pos += nlen + hlen
        rooms.append({"code": code.decode("ascii").upper(), "players": players, "max_players": max_players,
                      "flags": flags, "name": name, "host_name": host})
    return rooms


def parse_room_meta(data):
    """Decode MYRL_MSG_SET_ROOM_META (op12): code | flags | max_players | peer_id | nlen | name."""
    if kind(data) != 12 or len(data) < 21:
        return None
    code = data[8:14]
    if len(code) != 6 or not code.isalnum():
        return None
    nlen = data[20]
    if 21 + nlen > len(data):
        return None
    return {"code": code.decode("ascii").upper(), "flags": data[14], "max_players": data[15],
            "name": data[21:21 + nlen].decode("utf-8", "replace")}


def load_salt(path):
    """Read LEONIDA_SALT from the environment override or a KEY=VALUE file."""
    value = os.environ.get("LEONIDA_SALT", "").strip()
    if not value:
        try:
            for line in Path(path).read_text().splitlines():
                if line.startswith("LEONIDA_SALT="):
                    value = line.split("=", 1)[1].strip()
                    break
        except OSError:
            pass
    return value.encode("ascii", "ignore") or None


class Telemetry:
    """Diff membership snapshots into SQLite sessions, rooms and daily peaks.

    Only salted SHA-256 IP hashes ever touch disk. The database uses the
    DELETE journal mode so the social service (a different user) can read it
    read-only, and writers use busy_timeout because four instances share it.
    """

    def __init__(self, database, salt, port, clock=time.time):
        self.database = Path(database)
        self.salt = bytes(salt)
        self.port = port
        self.clock = clock
        self.active = {}
        self.today = None
        self.seen_today = set()
        self.database.parent.mkdir(parents=True, exist_ok=True)
        with closing(self.connect()) as db, db:
            db.executescript("""
                PRAGMA journal_mode=DELETE;
                CREATE TABLE IF NOT EXISTS sessions(
                    id INTEGER PRIMARY KEY, peer_id INTEGER NOT NULL, ip_hash TEXT NOT NULL,
                    port INTEGER NOT NULL, room TEXT NOT NULL,
                    started_at REAL NOT NULL, ended_at REAL);
                CREATE INDEX IF NOT EXISTS sessions_ended ON sessions(ended_at);
                CREATE TABLE IF NOT EXISTS rooms(
                    port INTEGER NOT NULL, code TEXT NOT NULL, name TEXT DEFAULT '',
                    host_name TEXT DEFAULT '', flags INTEGER DEFAULT 0, max_players INTEGER DEFAULT 0,
                    peak_players INTEGER DEFAULT 0, first_seen REAL, last_seen REAL,
                    PRIMARY KEY(port, code));
                CREATE TABLE IF NOT EXISTS daily_stats(
                    day INTEGER NOT NULL, port INTEGER NOT NULL, peak_online INTEGER DEFAULT 0,
                    unique_peers INTEGER DEFAULT 0, PRIMARY KEY(day, port));
            """)
            # A crash or restart must not leave sessions open forever.
            db.execute("UPDATE sessions SET ended_at=? WHERE ended_at IS NULL", (self.clock(),))
        # The social service (a different user) reads this database read-only.
        if not WINDOWS:
            for target, mode in ((self.database.parent, 0o755), (self.database, 0o644)):
                try:
                    os.chmod(target, mode)
                except OSError:
                    pass

    def connect(self):
        return sqlite3.connect(self.database, timeout=5)

    def ip_hash(self, address):
        return hashlib.sha256(self.salt + address[0].encode("ascii")).hexdigest()

    def tick(self, peers, now=None):
        """Open/close sessions and refresh room and daily aggregates from live membership.

        ``peers`` is the internal membership format ``{peer_id: (room_bytes, address, seen_at)}``,
        so real client IPs feed the salted uniqueness hash; snapshots carry no address.
        """
        now = self.clock() if now is None else now
        day = int(now // DAY)
        if day != self.today:
            self.today, self.seen_today = day, set()
        changed = False
        with closing(self.connect()) as db, db:
            db.execute("PRAGMA busy_timeout=5000")
            for peer in list(self.active):
                if peer in peers:
                    continue
                rowid = self.active.pop(peer)[2]
                db.execute("UPDATE sessions SET ended_at=? WHERE id=? AND ended_at IS NULL", (now, rowid))
                changed = True
            for peer, (code, address, seen) in peers.items():
                self.seen_today.add((peer, self.ip_hash(address)))
                if peer not in self.active:
                    cursor = db.execute("INSERT INTO sessions(peer_id, ip_hash, port, room, started_at) "
                                        "VALUES (?,?,?,?,?)",
                                        (peer, self.ip_hash(address), self.port,
                                         code.decode("ascii", "replace").upper(), now))
                    self.active[peer] = (code, seen, cursor.lastrowid)
                    changed = True
            if not changed and not peers:
                return
            counts = {}
            for code, _address, _seen in peers.values():
                room = code.decode("ascii", "replace").upper()
                counts[room] = counts.get(room, 0) + 1
            for room, count in counts.items():
                db.execute("INSERT INTO rooms(port, code, peak_players, first_seen, last_seen) VALUES (?,?,?,?,?) "
                           "ON CONFLICT(port, code) DO UPDATE SET "
                           "peak_players=max(peak_players, excluded.peak_players), last_seen=excluded.last_seen",
                           (self.port, room, count, now, now))
            db.execute("INSERT INTO daily_stats(day, port, peak_online, unique_peers) VALUES (?,?,?,?) "
                       "ON CONFLICT(day, port) DO UPDATE SET "
                       "peak_online=max(peak_online, excluded.peak_online), unique_peers=excluded.unique_peers",
                       (day, self.port, len(peers), len(self.seen_today)))

    def note_frontend(self, data):
        """Client-to-relay packets: op12 SET_ROOM_META carries host-chosen lobby names."""
        meta = parse_room_meta(data)
        if meta:
            self._upsert_room(meta["code"], meta["name"], "", meta["flags"], meta["max_players"])

    def note_backend(self, data):
        """Relay-to-client packets: op11 PUBLIC_ROOMS lists every public lobby."""
        for room in parse_public_rooms(data):
            self._upsert_room(room["code"], room["name"], room["host_name"], room["flags"], room["max_players"])

    def _upsert_room(self, code, name, host, flags, max_players):
        now = self.clock()
        with closing(self.connect()) as db, db:
            db.execute("PRAGMA busy_timeout=5000")
            db.execute("INSERT INTO rooms(port, code, name, host_name, flags, max_players, peak_players, first_seen, last_seen) "
                       "VALUES (?,?,?,?,?,?,0,?,?) ON CONFLICT(port, code) DO UPDATE SET "
                       "name=CASE WHEN excluded.name<>'' THEN excluded.name ELSE rooms.name END, "
                       "host_name=CASE WHEN excluded.host_name<>'' THEN excluded.host_name ELSE rooms.host_name END, "
                       "flags=excluded.flags, "
                       "max_players=CASE WHEN excluded.max_players>0 THEN excluded.max_players ELSE rooms.max_players END, "
                       "last_seen=excluded.last_seen",
                       (self.port, code, name, host, flags, max_players, now, now))


class BanCache:
    """Cached active-ban lookups. social_server writes the bans table; relays only read it.

    Fails open: a missing or locked social database must never take a relay down.
    """

    def __init__(self, database, salt, clock=time.time, interval=5):
        self.database = Path(database)
        self.salt = bytes(salt)
        self.clock = clock
        self.interval = interval
        self.checked_at = -1.0
        self.active = frozenset()

    def banned(self, ip):
        now = self.clock()
        if now - self.checked_at >= self.interval:
            self.checked_at = now
            try:
                uri = self.database.as_uri() + "?mode=ro"
                with closing(sqlite3.connect(uri, uri=True, timeout=1)) as db:
                    self.active = frozenset(row[0] for row in
                                            db.execute("SELECT ip_hash FROM bans WHERE expires_at > ?", (now,)))
            except sqlite3.Error:
                pass
        return self.ip_hash(ip) in self.active

    def ip_hash(self, ip):
        return hashlib.sha256(self.salt + ip.encode("ascii")).hexdigest()


ROOM_NOT_FOUND_ERROR = 1
ROOM_FULL_ERROR = 2
ROOM_NOT_FOUND_REPLY = room_error("Приватная комната не найдена или истекла", ROOM_NOT_FOUND_ERROR)
ROOM_FULL_REPLY = room_error("Комната заполнена", ROOM_FULL_ERROR)


class PrivateRooms:
    """Cached room-code -> max_players lookups for the private port (27022).

    social_server owns the private_rooms table; relays only read it. Fails
    open exactly like BanCache: a locked database must never take a relay down.
    """

    def __init__(self, database, clock=time.time, interval=5):
        self.database = Path(database)
        self.clock = clock
        self.interval = interval
        self.checked_at = -1.0
        self.active = {}

    def refresh(self):
        now = self.clock()
        if now - self.checked_at < self.interval:
            return
        self.checked_at = now
        try:
            uri = self.database.as_uri() + "?mode=ro"
            with closing(sqlite3.connect(uri, uri=True, timeout=1)) as db:
                self.active = {row[0]: row[1] for row in db.execute(
                    "SELECT code, max_players FROM private_rooms WHERE expires_at > ?", (now,))}
        except sqlite3.Error:
            pass

    def max_players(self, code):
        self.refresh()
        return self.active.get(code)


def room_peers(peers, code):
    """Count confirmed peers currently attached to a room code."""
    return sum(1 for room, _ in peers.values() if room == code)


def private_verdict(private, members, data):
    """Enforce private rooms on port 27022: known unexpired code and free slot, else op9.

    op1 CREATE carries no code (the backend assigns one in op2), so only op3
    JOIN is validated here. Returns None when the packet must be forwarded.
    """
    op = kind(data)
    if op != 3 or len(data) < 24 or len(data) != 24 + data[15]:
        return None
    code = data[8:14].decode("ascii", "ignore").upper()
    limit = private.max_players(code)
    if limit is None:
        return ROOM_NOT_FOUND_REPLY
    if room_peers(members.snapshot(time.time()), code) >= limit:
        return ROOM_FULL_REPLY
    return None


def serve(relay_command, port, publish, *, bind="0.0.0.0", backend_port=None, telemetry=None, bans=None,
          private=None):
    backend = ("127.0.0.1", backend_port or port + 10000)
    channels, clients = {}, {}
    members = Membership()
    with ExitStack() as stack:
        front = stack.enter_context(socket.socket(socket.AF_INET, socket.SOCK_DGRAM))
        if WINDOWS:
            front.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        front.bind((bind, port))
        selector = stack.enter_context(selectors.DefaultSelector())
        selector.register(front, selectors.EVENT_READ)
        popen_kwargs = {}
        if WINDOWS:
            popen_kwargs["creationflags"] = subprocess.CREATE_NO_WINDOW
        extra = ["--bind", "%s:%d" % backend]
        # Never duplicate flags the operator already placed in --relay-cmd.
        if "--peer-timeout-secs" not in relay_command:
            extra += ["--peer-timeout-secs", str(PEER_TIMEOUT)]
        if "--metrics-interval-secs" not in relay_command:
            extra += ["--metrics-interval-secs", "0"]
        relay = subprocess.Popen([*relay_command, *extra],
                                 stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                 **popen_kwargs)
        try:
            line = relay.stdout.readline()
            if b"listening on " not in line:
                raise OSError("Relay startup failed: " + line.decode(errors="replace").strip())
            next_sample = 0
            while relay.poll() is None:
                now = time.monotonic()
                if now >= next_sample:
                    publish(members.snapshot(time.time()))
                    if telemetry is not None:
                        telemetry.tick(members.peers)
                    for address, channel in list(channels.items()):
                        if now - channel.last_seen >= PEER_TIMEOUT + 5:
                            clients.pop(channel.sock.getsockname()[1])
                            selector.unregister(channel.sock)
                            channel.sock.close()
                            del channels[address]
                    next_sample = now + 2
                for key, _ in selector.select(max(0, next_sample - now)):
                    try:
                        if key.fileobj is front:
                            data, address = front.recvfrom(65535)
                            if data.startswith(STATUS_MAGIC):
                                # Read-only status probe: never touches membership.
                                if len(data) == STATUS_QUERY.size:
                                    _, request_id = STATUS_QUERY.unpack(data)
                                    peers = members.snapshot(time.time())
                                    response = dict(request_id=request_id, players=len(peers), max_players=15,
                                                    rooms=sorted({code for code, _ in peers.values()}))
                                    front.sendto(json.dumps(response, separators=(",", ":")).encode(), address)
                                continue
                            if bans is not None and bans.banned(address[0]):
                                # Active ban: answer MYRL ERR_BANNED without touching the backend relay.
                                front.sendto(BANNED_REPLY, address)
                                continue
                            if private is not None:
                                reply = private_verdict(private, members, data)
                                if reply is not None:
                                    # Unknown/expired code or a full private room: op9, never forwarded.
                                    front.sendto(reply, address)
                                    continue
                            channel = channels.get(address)
                            if channel is None:
                                # Windows select() has a 512-socket limit.
                                if len(channels) >= 500 or not kind(data):
                                    continue
                                sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                                try:
                                    sock.connect(backend)
                                    channel = Channel(sock, address, now)
                                    selector.register(sock, selectors.EVENT_READ, channel)
                                except OSError:
                                    sock.close()
                                    raise
                                channels[address] = channel
                                clients[sock.getsockname()[1]] = address
                            channel.last_seen = time.monotonic()
                            members.request(channel, data)
                            if telemetry is not None:
                                telemetry.note_frontend(data)
                            channel.sock.send(data)
                        else:
                            channel = key.data
                            data = channel.sock.recv(65535)
                            members.reply(channel, data, time.time())
                            if telemetry is not None:
                                telemetry.note_backend(data)
                            front.sendto(public_endpoints(data, clients), channel.address)
                    except ConnectionResetError:
                        # Windows reports an ICMP port-unreachable on the next UDP read.
                        continue
        finally:
            relay.terminate()
            relay.wait()
            relay.stdout.close()
            for channel in channels.values():
                channel.sock.close()


def replace(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        temp = Path(out.name)
    try:
        temp.write_bytes(data)
        if not WINDOWS:
            os.chmod(temp, 0o644)  # the social service reads snapshots as another user
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--serve", type=int, required=True,
                        choices=(27019, 27020, 27021, 27022),
                        help="Public UDP port to monitor.")
    parser.add_argument("--bind", default="0.0.0.0", help="Front-end bind address (default: 0.0.0.0).")
    parser.add_argument("--relay-cmd", default=None,
                        help="Backend relay command; defaults to menyoo-relay-linux-x86_64 beside this script.")
    parser.add_argument("--telemetry-db", default="/var/lib/leonidanet-telemetry/telemetry.sqlite3",
                        help="SQLite telemetry database (sessions, rooms, daily peaks).")
    parser.add_argument("--salt-file", default="/etc/leonidanet-telemetry.env",
                        help="KEY=VALUE file holding LEONIDA_SALT for salted IP hashes.")
    parser.add_argument("--bans-db", default="/var/lib/leonidanet-social/social.sqlite3",
                        help="Social database whose bans table is enforced on this port.")
    parser.add_argument("--no-telemetry", action="store_true",
                        help="Run without session logging and ban enforcement.")
    args = parser.parse_args()
    root = Path(__file__).resolve().parent
    relay_command = (shlex.split(args.relay_cmd) if args.relay_cmd
                     else [str(root / "menyoo-relay-linux-x86_64")])
    snapshot = root / f"relay-{args.serve}.metrics"

    def publish(peers):
        replace(snapshot, json.dumps(peers).encode())

    salt = None if args.no_telemetry else load_salt(args.salt_file)
    telemetry = bans = private = None
    if salt:
        telemetry = Telemetry(args.telemetry_db, salt, args.serve)
        bans = BanCache(args.bans_db, salt)
        if args.serve == 27022:
            private = PrivateRooms(args.bans_db)
    else:
        print("warning: LEONIDA_SALT missing; telemetry and ban enforcement disabled", file=sys.stderr)
    serve(relay_command, args.serve, publish, bind=args.bind, telemetry=telemetry, bans=bans, private=private)