"""Command line: python -m interview_assistant.cli backup [file] | restore <file> | migrate"""
from __future__ import annotations

import sys
from pathlib import Path

import httpx

from .config import HOST, PORT
from .db import close_db, init_db
from .services import backup


def running() -> bool:
    try:
        return httpx.get(f"http://{HOST}:{PORT}/api/health", timeout=2, trust_env=False).json().get("app") == "interview-assistant"
    except (httpx.HTTPError, ValueError):
        return False


def main(argv: list[str]) -> int:
    match argv:
        case ["backup"]:
            print(backup.create())
        case ["backup", target]:
            print(backup.create(Path(target).resolve()))
        case ["restore", source]:
            if running():
                print("Interview Assistant is running. Stop it first with stop.ps1.", file=sys.stderr)
                return 1
            safety = backup.restore(Path(source).resolve())
            init_db()
            close_db()
            print(f"Restored. The previous data was saved to {safety}")
        case ["migrate"]:
            init_db()
            close_db()
            print("The database is up to date.")
        case _:
            print(__doc__, file=sys.stderr)
            return 2
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (ValueError, OSError) as e:
        print(f"Failed: {e}", file=sys.stderr)
        sys.exit(1)
