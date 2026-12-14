"""Lua syntax checker for LeonidaNet resources (lupa-based, no luac needed).

Usage:
    python tools/lua_check.py resources/leonida-events/server.lua [...]

Exit code 0 = all files parse; 1 = at least one syntax error.
"""
from __future__ import annotations

import sys
from pathlib import Path

from lupa import LuaRuntime


def check(path: Path) -> str | None:
    src = path.read_text(encoding="utf-8")
    lua = LuaRuntime()
    lua.globals()["SRC"] = src
    try:
        lua.execute("local f, e = load(SRC, 'chunk'); assert(f, e)")
    except Exception as exc:  # noqa: BLE001
        return str(exc)
    return None


def main(argv: list[str]) -> int:
    if not argv:
        print("usage: lua_check.py <file.lua> ...")
        return 2
    bad = 0
    for arg in argv:
        p = Path(arg)
        err = check(p)
        if err:
            bad += 1
            print(f"FAIL {p}: {err}")
        else:
            print(f"OK   {p}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))