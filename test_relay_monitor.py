"""Telemetry and ban-enforcement tests for the VPS relay monitor."""
import hashlib
import json
import socket
import sqlite3
import struct
import sys
import tempfile
import threading
import time
import unittest
from contextlib import closing
from pathlib import Path

from deploy_vps.relay_monitor import (BANNED_REPLY, ROOM_FULL_REPLY, ROOM_NOT_FOUND_REPLY, STATUS_MAGIC,
                                      STATUS_QUERY, BanCache, Membership, PrivateRooms, Telemetry,
                                      kind, load_salt, parse_public_rooms, parse_room_meta, private_verdict,
                                      room_error, serve)

SALT = b"test-salt"


def header(op, body):
    return b"MYRL" + bytes([1]) + bytes([op]) + struct.pack("<H", len(body)) + body


def create_packet(peer=7, name=b"QA"):
    """op1 CREATE_ROOM: peer u32 @8, name length @13, total 16 + name length."""
    return header(1, struct.pack("<I", peer) + bytes([0, len(name), 0, 0]) + name)


def join_packet(code, peer=7):
    """op3 JOIN_ROOM: code @8:14, peer u32 @16:20, extra length @15; total 24 bytes."""
    code = code.encode("ascii") if isinstance(code, str) else code
    return header(3, code + b"\x00\x00" + struct.pack("<I", peer) + b"\x00" * 4)


FAKE_RELAY_ROOM = '''import socket, struct, sys, time
log_path = sys.argv[1]
host = port = None
for i, arg in enumerate(sys.argv):
    if arg == "--bind":
        host, port = sys.argv[i + 1].rsplit(":", 1)
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
sock.bind((host, int(port)))
sock.settimeout(0.5)
print("listening on %s:%s" % (host, port), flush=True)
log = open(log_path, "ab")
end = time.time() + 8
while time.time() < end:
    try:
        data, addr = sock.recvfrom(65535)
    except socket.timeout:
        continue
    except OSError:
        break
    log.write(data + b"\\n")
    log.flush()
    if len(data) >= 24 and data[:5] == b"MYRL\\x01" and data[5] == 3:
        body = data[8:14] + b"\\x00\\x00" + data[16:20] + b"\\x00" * 20
        sock.sendto(b"MYRL" + bytes([1, 4]) + struct.pack("<H", len(body)) + body, addr)
'''


FAKE_RELAY = '''import socket, sys, time
log_path = sys.argv[1]
host = port = None
for i, arg in enumerate(sys.argv):
    if arg == "--bind":
        host, port = sys.argv[i + 1].rsplit(":", 1)
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
sock.bind((host, int(port)))
sock.settimeout(0.5)
print("listening on %s:%s" % (host, port), flush=True)
log = open(log_path, "ab")
end = time.time() + 2.5
while time.time() < end:
    try:
        data, addr = sock.recvfrom(65535)
    except socket.timeout:
        continue
    except OSError:
        break
    log.write(data + b"\\n")
    log.flush()
'''


def free_port():
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


class PacketParsing(unittest.TestCase):
    def test_banned_reply_is_op9_with_appeal(self):
        self.assertEqual(kind(BANNED_REPLY), 9)
        body = BANNED_REPLY[8:]
        self.assertEqual(len(body), struct.unpack("<H", BANNED_REPLY[6:8])[0])
        self.assertEqual(body[0], 8)  # MYRL_ERR_BANNED
        self.assertIn(b"t.me/nok01101", BANNED_REPLY)
        self.assertEqual(room_error(b"custom", 3)[8:10], b"\x03\x06")

    def test_public_rooms_listing(self):
        entry = b"ABC123" + bytes([3, 15, 0, 5, 4]) + b"Arena" + b"Host"
        self.assertEqual(parse_public_rooms(header(11, bytes([1]) + entry)),
                         [{"code": "ABC123", "players": 3, "max_players": 15, "flags": 0,
                           "name": "Arena", "host_name": "Host"}])
        self.assertEqual(parse_public_rooms(b"short"), [])
        self.assertEqual(parse_public_rooms(header(12, entry)), [])

    def test_room_meta(self):
        name = b"Story night"
        body = b"DEF456" + bytes([2, 16]) + struct.pack("<I", 9) + bytes([len(name)]) + name
        self.assertEqual(parse_room_meta(header(12, body)),
                         {"code": "DEF456", "flags": 2, "max_players": 16, "name": "Story night"})
        self.assertIsNone(parse_room_meta(header(12, b"bad!12" + bytes(8))))


class TelemetryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.now = 1000.0
        self.tele = Telemetry(self.root / "telemetry.sqlite3", SALT, 27019, clock=lambda: self.now)

    def rows(self, query):
        with closing(sqlite3.connect(self.tele.database)) as db:
            return db.execute(query).fetchall()

    def test_sessions_daily_and_salted_hash(self):
        peers = {1: (b"ABC123", ("1.2.3.4", 5000), self.now),
                 2: (b"ABC123", ("5.6.7.8", 5001), self.now)}
        self.tele.tick(peers, self.now)
        self.tele.tick({}, self.now + 300)
        sessions = self.rows("SELECT peer_id, ip_hash, room, started_at, ended_at FROM sessions ORDER BY peer_id")
        self.assertEqual([row[0] for row in sessions], [1, 2])
        self.assertEqual(sessions[0][2], "ABC123")
        self.assertAlmostEqual(sessions[0][4], self.now + 300)
        self.assertEqual(sessions[0][1], hashlib.sha256(SALT + b"1.2.3.4").hexdigest())
        self.assertEqual(self.rows("SELECT day, peak_online, unique_peers FROM daily_stats"),
                         [(int(self.now // 86400), 2, 2)])
        blob = b"".join(repr(row).encode() for table in ("sessions", "rooms", "daily_stats")
                        for row in self.rows("SELECT * FROM " + table))
        self.assertNotIn(b"1.2.3.4", blob)
        self.assertNotIn(b"5.6.7.8", blob)

    def test_restart_closes_open_sessions(self):
        self.tele.tick({3: (b"XYZ789", ("9.9.9.9", 1), self.now)}, self.now)
        again = Telemetry(self.root / "telemetry.sqlite3", SALT, 27019, clock=lambda: self.now + 50)
        with closing(sqlite3.connect(again.database)) as db:
            self.assertEqual(db.execute("SELECT ended_at FROM sessions").fetchall(), [(self.now + 50,)])

    def test_room_names_from_op11_and_op12(self):
        self.tele.note_frontend(header(12, b"ABC123" + bytes([1, 8]) + struct.pack("<I", 4)
                                       + bytes([7]) + b"Sandbox"))
        self.tele.note_backend(header(11, bytes([1]) + b"ABC123" + bytes([5, 15, 0, 3, 0])
                                      + b"PvP" + b""))
        rooms = {row[0]: row for row in self.rows("SELECT code, name, host_name, max_players FROM rooms")}
        self.assertEqual(rooms["ABC123"], ("ABC123", "PvP", "", 15))

    def test_load_salt_env_and_file(self):
        import os
        env = self.root / "salt.env"
        env.write_text("# comment\nLEONIDA_SALT=abc123\n")
        os.environ.pop("LEONIDA_SALT", None)
        self.assertEqual(load_salt(env), b"abc123")
        self.assertEqual(load_salt(self.root / "missing.env"), None)


class BanCacheTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.db = Path(self.temp.name) / "social.sqlite3"
        with closing(sqlite3.connect(self.db)) as db, db:
            db.execute("CREATE TABLE bans(ip_hash TEXT PRIMARY KEY, reason TEXT DEFAULT '',"
                       " created_at REAL NOT NULL, expires_at REAL NOT NULL, banned_by TEXT DEFAULT 'creator')")

    def ban(self, ip, seconds):
        with closing(sqlite3.connect(self.db)) as db, db:
            db.execute("INSERT INTO bans VALUES (?,?,?,?,?)",
                       (hashlib.sha256(SALT + ip.encode()).hexdigest(), "test", 0,
                        time.time() + seconds, "creator"))

    def test_active_expired_and_missing_fail_open(self):
        cache = BanCache(self.db, SALT, interval=0)
        self.assertFalse(cache.banned("8.8.8.8"))
        self.ban("8.8.8.8", 3600)
        self.ban("9.9.9.9", -1)
        self.assertTrue(cache.banned("8.8.8.8"))
        self.assertFalse(cache.banned("9.9.9.9"))
        self.assertFalse(cache.banned("4.4.4.4"))
        self.assertFalse(BanCache(Path(self.temp.name) / "missing.sqlite3", SALT, interval=0).banned("8.8.8.8"))


class ServeBanEnforcement(unittest.TestCase):
    """Banned peers get MYRL ERR_BANNED and their packets never reach the backend."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.script = self.root / "fake_relay.py"
        self.script.write_text(FAKE_RELAY)
        self.log = self.root / "backend.log"
        with closing(sqlite3.connect(self.root / "bans.sqlite3")) as db, db:
            db.execute("CREATE TABLE bans(ip_hash TEXT PRIMARY KEY, reason TEXT DEFAULT '',"
                       " created_at REAL NOT NULL, expires_at REAL NOT NULL, banned_by TEXT DEFAULT 'creator')")
            db.execute("INSERT INTO bans VALUES (?,?,?,?,?)",
                       (hashlib.sha256(SALT + b"127.0.0.1").hexdigest(), "test", 0,
                        time.time() + 3600, "creator"))

    def run_serve(self, *, banned):
        port, backend = free_port(), free_port()
        snapshots = []
        cache = BanCache(self.root / "bans.sqlite3", SALT) if banned else None
        thread = threading.Thread(target=serve, args=([sys.executable, str(self.script), str(self.log)],
                                                      port, snapshots.append),
                                  kwargs={"bind": "127.0.0.1", "backend_port": backend, "bans": cache},
                                  daemon=True)
        thread.start()
        time.sleep(1.0)  # let the fake backend bind and print its startup line
        client = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        client.settimeout(3)
        try:
            client.sendto(STATUS_QUERY.pack(STATUS_MAGIC, 42), ("127.0.0.1", port))
            status = client.recvfrom(2048)[0]
            client.sendto(create_packet(), ("127.0.0.1", port))
            try:
                reply = client.recvfrom(2048)[0]
            except socket.timeout:
                reply = None  # clean peers get no instant reply; the fake backend stays silent
        finally:
            client.close()
        thread.join(timeout=10)
        self.assertFalse(thread.is_alive())
        return json.loads(status), reply

    def test_banned_peer_blocked_and_status_still_answers(self):
        status, reply = self.run_serve(banned=True)
        self.assertEqual((status["request_id"], status["players"], status["max_players"]), (42, 0, 15))
        self.assertEqual(reply, BANNED_REPLY)
        self.assertEqual(self.log.read_bytes(), b"")  # nothing was forwarded to the backend

    def test_clean_peer_is_forwarded(self):
        status, _ = self.run_serve(banned=False)
        self.assertEqual(status["request_id"], 42)
        deadline = time.time() + 5
        while not self.log.exists() and time.time() < deadline:
            time.sleep(0.1)
        self.assertTrue(self.log.exists())
        self.assertIn(create_packet(), self.log.read_bytes())


class PrivateRoomTests(unittest.TestCase):
    """Private-room cache and verdict rules for port 27022."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.db = Path(self.temp.name) / "social.sqlite3"
        with closing(sqlite3.connect(self.db)) as db, db:
            db.execute("CREATE TABLE private_rooms(code TEXT PRIMARY KEY, owner_id TEXT DEFAULT '',"
                       " creator_ip_hash TEXT DEFAULT '', max_players INTEGER NOT NULL,"
                       " created_at REAL NOT NULL, expires_at REAL NOT NULL)")
            db.execute("INSERT INTO private_rooms VALUES ('OPEN12', '', 'h', 3, 0, ?)", (time.time() + 3600,))
            db.execute("INSERT INTO private_rooms VALUES ('GONE12', '', 'h', 2, 0, ?)", (time.time() - 1,))

    def test_cache_reads_active_and_fails_open(self):
        cache = PrivateRooms(self.db, interval=0)
        self.assertEqual(cache.max_players("OPEN12"), 3)
        self.assertIsNone(cache.max_players("GONE12"))
        self.assertIsNone(cache.max_players("MISSING"))
        self.assertIsNone(PrivateRooms(Path(self.temp.name) / "missing.sqlite3", interval=0).max_players("OPEN12"))

    def test_verdict_unknown_full_and_open(self):
        cache = PrivateRooms(self.db, interval=0)
        members = Membership()
        self.assertIsNone(private_verdict(cache, members, join_packet("OPEN12")))
        self.assertEqual(private_verdict(cache, members, join_packet("GONE12")), ROOM_NOT_FOUND_REPLY)
        self.assertEqual(private_verdict(cache, members, join_packet("AAAAAA")), ROOM_NOT_FOUND_REPLY)
        self.assertIsNone(private_verdict(cache, members, create_packet()))  # op1 carries no code
        for peer in (7, 8, 9):
            members.peers[peer] = (b"OPEN12", ("127.0.0.1", peer), time.time())
        self.assertEqual(private_verdict(cache, members, join_packet("OPEN12", peer=10)), ROOM_FULL_REPLY)
        members.peers.pop(9)
        self.assertIsNone(private_verdict(cache, members, join_packet("OPEN12", peer=10)))


class ServePrivateRoomEnforcement(unittest.TestCase):
    """Port 27022: unknown codes and full rooms answer op9 without touching the backend."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.script = self.root / "fake_relay.py"
        self.script.write_text(FAKE_RELAY_ROOM)
        self.log = self.root / "backend.log"
        with closing(sqlite3.connect(self.root / "bans.sqlite3")) as db, db:
            db.execute("CREATE TABLE bans(ip_hash TEXT PRIMARY KEY, reason TEXT DEFAULT '',"
                       " created_at REAL NOT NULL, expires_at REAL NOT NULL, banned_by TEXT DEFAULT 'creator')")
            db.execute("CREATE TABLE private_rooms(code TEXT PRIMARY KEY, owner_id TEXT DEFAULT '',"
                       " creator_ip_hash TEXT DEFAULT '', max_players INTEGER NOT NULL,"
                       " created_at REAL NOT NULL, expires_at REAL NOT NULL)")
            db.execute("INSERT INTO private_rooms VALUES ('ROOM01', '', 'h', 2, 0, ?)", (time.time() + 3600,))

    def run_serve(self):
        port, backend = free_port(), free_port()
        private = PrivateRooms(self.root / "bans.sqlite3", interval=0)
        thread = threading.Thread(target=serve, args=([sys.executable, str(self.script), str(self.log)],
                                                      port, lambda peers: None),
                                  kwargs={"bind": "127.0.0.1", "backend_port": backend, "private": private},
                                  daemon=True)
        thread.start()
        time.sleep(1.0)
        client = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        client.settimeout(3)
        replies = []
        try:
            client.sendto(join_packet("ROOM01", peer=7), ("127.0.0.1", port))
            replies.append(("op4", client.recvfrom(2048)[0]))  # first peer joins, backend confirms
            client.sendto(join_packet("NOPE99"), ("127.0.0.1", port))
            replies.append(("notfound", client.recvfrom(2048)[0]))
            client.sendto(join_packet("ROOM01", peer=8), ("127.0.0.1", port))
            replies.append(("op4", client.recvfrom(2048)[0]))  # second peer fills the room
            client.sendto(join_packet("ROOM01", peer=9), ("127.0.0.1", port))
            replies.append(("full", client.recvfrom(2048)[0]))
        finally:
            client.close()
        thread.join(timeout=12)
        self.assertFalse(thread.is_alive())
        return replies

    def test_unknown_room_and_full_room_get_op9(self):
        replies = dict(self.run_serve())
        self.assertEqual(replies["notfound"], ROOM_NOT_FOUND_REPLY)
        self.assertEqual(replies["full"], ROOM_FULL_REPLY)
        forwarded = self.log.read_bytes()
        self.assertIn(join_packet("ROOM01", peer=7), forwarded)
        self.assertNotIn(join_packet("NOPE99"), forwarded)
        self.assertNotIn(join_packet("ROOM01", peer=9), forwarded)


if __name__ == "__main__":
    unittest.main()