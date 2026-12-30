"""SQLite engine (WAL) and schema migration on start."""
from __future__ import annotations

import re
import sqlite3
from contextlib import contextmanager
from pathlib import Path

from alembic import command
from alembic.config import Config
from sqlalchemy import create_engine, event, text
from sqlalchemy.engine import Engine
from sqlalchemy.orm import Session, sessionmaker

from .config import db_path

_engine: Engine | None = None
_maker: sessionmaker[Session] | None = None


def make_engine(path: Path) -> Engine:
    engine = create_engine(f"sqlite:///{path.as_posix()}", connect_args={"check_same_thread": False, "timeout": 15})

    @event.listens_for(engine, "connect")
    def _pragmas(conn: sqlite3.Connection, _rec):
        cur = conn.cursor()
        cur.execute("PRAGMA journal_mode=WAL")
        cur.execute("PRAGMA synchronous=FULL")  # finalized transcript lines survive a power cut
        cur.execute("PRAGMA foreign_keys=ON")
        cur.close()

    return engine


def migrate(engine: Engine) -> None:
    root = Path(__file__).resolve().parents[1]
    cfg = Config()
    cfg.set_main_option("script_location", str(root / "migrations").replace("%", "%%"))
    with engine.begin() as conn:
        cfg.attributes["connection"] = conn
        command.upgrade(cfg, "head")


def init_db() -> None:
    global _engine, _maker
    close_db()
    _engine = make_engine(db_path())
    migrate(_engine)
    _maker = sessionmaker(_engine, expire_on_commit=False)


def close_db() -> None:
    global _engine, _maker
    if _engine is not None:
        _engine.dispose()
    _engine = _maker = None


@contextmanager
def tx():
    """One short transaction: commits on success, rolls back on error."""
    if _maker is None:
        raise RuntimeError("Database is not initialised")
    with _maker() as s, s.begin():
        yield s


def fts_query(raw: str, *, any_word: bool = True, limit: int = 24) -> str:
    """Turn free text into a safe FTS5 query (every word quoted)."""
    words: list[str] = []
    for w in re.findall(r"[\w]+", raw.lower()):
        if len(w) > 2 and w not in _STOP and w not in words:
            words.append(w)
    return (" OR " if any_word else " ").join(f'"{w}"' for w in words[:limit])


_STOP = set(
    "the and for with that this was were are you your our have has had not but from they them then than what when "
    "how why who which will would could should can did does its into about also there their been being just very "
    "so we use used using like get got one all any some more most other over only same such too".split()
)


def typed_query(raw: str) -> str:
    """For a search box: every word must occur, and unfinished words match too."""
    return " ".join(f'"{w}"*' for w in re.findall(r"\w+", raw.lower())[:12])


def search_transcript(s: Session, session_id: str, query: str, limit: int = 50, before_ingest: int | None = None, typed: bool = False):
    q = typed_query(query) if typed else fts_query(query)
    if not q:
        return []
    sql = (
        "SELECT e.id FROM transcript_fts f JOIN transcript_events e ON e.id = f.rowid "
        "WHERE transcript_fts MATCH :q AND e.session_id = :sid AND e.is_final = 1 AND e.retracted = 0 "
    )
    params: dict = {"q": q, "sid": session_id, "n": limit}
    if before_ingest is not None:
        sql += "AND e.ingest_no <= :before "
        params["before"] = before_ingest
    return [r[0] for r in s.execute(text(sql + "ORDER BY f.rank LIMIT :n"), params)]
