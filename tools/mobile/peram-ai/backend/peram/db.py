from __future__ import annotations

import hashlib
import json
import secrets
import sqlite3
from datetime import UTC, datetime, timedelta
from pathlib import Path

MIGRATIONS = Path(__file__).parent / "migrations"


def now() -> datetime:
    return datetime.now(UTC)


class Database:
    """One SQLite file. Every call is short, so it runs on the event loop thread."""

    def __init__(self, path: Path) -> None:
        path.parent.mkdir(parents=True, exist_ok=True)
        self.conn = sqlite3.connect(path, check_same_thread=False, isolation_level=None)
        self.conn.execute("PRAGMA foreign_keys = ON")
        self.conn.execute("PRAGMA busy_timeout = 3000")
        self.migrate()

    def migrate(self) -> None:
        current = self.conn.execute("PRAGMA user_version").fetchone()[0]
        for file in sorted(MIGRATIONS.glob("*.sql")):
            number = int(file.name.split("_")[0])
            if number > current:
                self.conn.executescript(f"BEGIN;\n{file.read_text(encoding='utf-8')}\nPRAGMA user_version = {number};\nCOMMIT;")

    def close(self) -> None:
        self.conn.close()

    # devices -----------------------------------------------------------------
    def add_device(self, name: str) -> str:
        """Returns the token once. Only its hash is stored."""
        token = secrets.token_urlsafe(32)
        self.conn.execute("INSERT INTO device(name, token_sha256, created_at) VALUES (?, ?, ?)", (name, _hash(token), now().isoformat()))
        return token

    def device_id(self, token: str) -> int | None:
        row = self.conn.execute("SELECT id FROM device WHERE token_sha256 = ? AND revoked_at IS NULL", (_hash(token),)).fetchone()
        return row[0] if row else None

    def devices(self) -> list[tuple[int, str, str, str | None]]:
        return self.conn.execute("SELECT id, name, created_at, revoked_at FROM device ORDER BY id").fetchall()

    def revoke(self, device_id: int) -> bool:
        return self.conn.execute("UPDATE device SET revoked_at = ? WHERE id = ? AND revoked_at IS NULL", (now().isoformat(), device_id)).rowcount > 0

    # cache -------------------------------------------------------------------
    def cached(self, key: str, max_age: timedelta) -> tuple[list[dict], str] | None:
        row = self.conn.execute("SELECT offers_json, retrieved_at FROM search_cache WHERE key = ?", (key,)).fetchone()
        if not row or now() - datetime.fromisoformat(row[1]) > max_age:
            return None
        return json.loads(row[0]), row[1]

    def store(self, key: str, offers: list[dict], retrieved_at: str) -> None:
        self.conn.execute(
            "INSERT INTO search_cache(key, offers_json, retrieved_at) VALUES (?, ?, ?) "
            "ON CONFLICT(key) DO UPDATE SET offers_json = excluded.offers_json, retrieved_at = excluded.retrieved_at",
            (key, json.dumps(offers), retrieved_at),
        )

    def link(self, session_id: str, key: str) -> None:
        self.conn.execute("INSERT OR IGNORE INTO session_cache(session_id, key) VALUES (?, ?)", (session_id, key))

    def forget_session(self, session_id: str) -> None:
        """Removes cached results this session used and cuts its link to the call counts."""
        self.conn.execute("DELETE FROM search_cache WHERE key IN (SELECT key FROM session_cache WHERE session_id = ?)", (session_id,))
        self.conn.execute("DELETE FROM session_cache WHERE session_id = ?", (session_id,))
        self.conn.execute("UPDATE usage SET session_id = NULL WHERE session_id = ?", (session_id,))

    def purge_old_cache(self, max_age: timedelta) -> None:
        self.conn.execute("DELETE FROM search_cache WHERE retrieved_at < ?", ((now() - max_age).isoformat(),))

    # usage -------------------------------------------------------------------
    def count(self, kind: str, *, session_id: str | None = None, since: datetime | None = None) -> int:
        sql, args = "SELECT COUNT(*) FROM usage WHERE kind = ?", [kind]
        if session_id is not None:
            sql, args = sql + " AND session_id = ?", [*args, session_id]
        if since is not None:
            sql, args = sql + " AND at >= ?", [*args, since.isoformat()]
        return self.conn.execute(sql, args).fetchone()[0]

    def record(self, kind: str, session_id: str) -> int:
        return self.conn.execute("INSERT INTO usage(kind, session_id, at) VALUES (?, ?, ?)", (kind, session_id, now().isoformat())).lastrowid

    def record_tokens(self, usage_id: int, input_tokens: int, output_tokens: int) -> None:
        self.conn.execute("UPDATE usage SET input_tokens = ?, output_tokens = ? WHERE id = ?", (input_tokens, output_tokens, usage_id))


def _hash(token: str) -> str:
    return hashlib.sha256(token.encode()).hexdigest()
