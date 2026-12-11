import json
import os
import sqlite3
import tempfile
import unittest
from contextlib import closing
from datetime import date, timedelta
from pathlib import Path
from unittest.mock import Mock, patch

from deploy_vps.backup_social import backup
from deploy_vps.tg_notify import poll


class CreatorAlerts(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.env = self.root / "notify.env"
        self.env.write_text("TG_BOT_TOKEN=test\nTG_CHAT_ID=test\n")
        self.db = self.root / "social.sqlite3"
        self.state = self.root / "state.json"
        self.send = Mock()
        with closing(sqlite3.connect(self.db)) as db:
            db.execute("CREATE TABLE players(id INTEGER PRIMARY KEY)")

    def tick(self, now=5000):
        poll(self.env, self.db, self.state, self.root, self.send, lambda: now)

    def players(self, count):
        with closing(sqlite3.connect(self.db)) as db, db:
            db.executemany("INSERT INTO players VALUES (NULL)", [()] * count)

    def test_milestones(self):
        self.players(9)
        self.tick()
        self.send.assert_not_called()
        self.players(1)
        self.tick()
        self.players(21)
        self.tick()
        self.tick()
        messages = [call.args[2] for call in self.send.call_args_list]
        self.assertEqual(messages, [f"В LeonidaNet зарегистрировались {n} игроков!"
                                    for n in (10, 20, 30)])

    def test_failed_delivery_retried(self):
        self.players(20)
        self.send.side_effect = [None, RuntimeError()]
        with self.assertRaises(RuntimeError):
            self.tick()
        self.assertEqual(json.loads(self.state.read_text())["milestone"], 10)
        self.send.side_effect = None
        self.tick()
        self.assertIn("20", self.send.call_args.args[2])

    def test_rooms_and_per_server_cooldown(self):
        def metrics(port, rooms, now):
            peers = {i: (room, now) for i, room in enumerate(rooms)}
            peers["expired"] = ("ABC", now - 25)
            (self.root / f"relay-{port}.metrics").write_text(json.dumps(peers))

        metrics(27019, ["ABC", "DEF"], 5000)
        self.tick()
        self.send.assert_not_called()
        metrics(27019, ["ABC", "ABC"], 5000)
        self.tick()
        self.assertIn("№1", self.send.call_args.args[2])
        self.assertIn("ABC (2)", self.send.call_args.args[2])
        metrics(27019, ["DEF"] * 3, 8599)
        metrics(27020, ["XYZ"] * 2, 8599)
        self.tick(8599)
        self.assertEqual(self.send.call_count, 2)
        self.assertIn("№2", self.send.call_args.args[2])
        self.tick(8600)
        self.assertEqual(self.send.call_count, 3)
        self.assertIn("DEF (3)", self.send.call_args.args[2])

    def test_missing_or_unfilled_env(self):
        self.env.unlink()
        self.db.unlink()
        with patch.dict(os.environ, TG_BOT_TOKEN="ignored", TG_CHAT_ID="ignored"):
            self.tick()
            self.env.write_text("TG_BOT_TOKEN=\nTG_CHAT_ID=\n")
            self.tick()
        self.send.assert_not_called()
        self.assertFalse(self.state.exists())
        self.assertFalse(self.db.exists())

    def test_daily_backup_includes_wal_and_expires_old_snapshots(self):
        def snapshot(age):
            return self.root / f"social-{date.today() - timedelta(days=age)}.sqlite3"

        snapshot(13).touch()
        snapshot(14).touch()
        with closing(sqlite3.connect(self.db)) as writer:
            writer.execute("PRAGMA journal_mode=WAL")
            self.players(2)
            backup(self.db, self.root)
            self.players(1)
            backup(self.db, self.root)
        with closing(sqlite3.connect(snapshot(0))) as db:
            self.assertEqual(db.execute("SELECT COUNT(*) FROM players").fetchone(), (3,))
        self.assertTrue(snapshot(13).exists())
        self.assertFalse(snapshot(14).exists())
