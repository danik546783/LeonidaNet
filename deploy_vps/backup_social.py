"""Create a consistent daily SQLite snapshot, then expire old snapshots."""

import sqlite3
from contextlib import closing
from datetime import date, timedelta
from pathlib import Path
from tempfile import NamedTemporaryFile

DATABASE = Path("/var/lib/leonidanet-social/social.sqlite3")


def backup(database=DATABASE, directory=Path("/var/backups/leonidanet")):
    today = date.today()
    destination = directory / f"social-{today}.sqlite3"
    with NamedTemporaryFile(dir=directory, delete=False) as handle:
        temporary = Path(handle.name)
    try:
        with closing(sqlite3.connect(database.as_uri() + "?mode=ro", uri=True)) as source:
            with closing(sqlite3.connect(temporary)) as snapshot:
                source.backup(snapshot)
                snapshot.execute("PRAGMA journal_mode=DELETE")
        temporary.replace(destination)
    finally:
        temporary.unlink(missing_ok=True)
    cutoff = today - timedelta(days=13)
    for path in directory.glob("social-????-??-??.sqlite3"):
        try:
            day = date.fromisoformat(path.stem.removeprefix("social-"))
        except ValueError:
            continue
        if day < cutoff:
            path.unlink()


if __name__ == "__main__":
    backup()
