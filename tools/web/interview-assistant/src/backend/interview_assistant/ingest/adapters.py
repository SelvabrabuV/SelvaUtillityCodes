"""Live transcript sources. Each adapter yields batches of normalized events and may
yield the same event again; storage removes duplicates."""
from __future__ import annotations

import asyncio
import json
import sqlite3
from collections.abc import AsyncIterator, Callable
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import urlparse

import httpx
import websockets

from ..services.transcript import IncomingEvent
from . import parsers

Batch = list[IncomingEvent]


class SourceError(Exception):
    """Shown to the interviewer. The runner retries."""


def _require_local(url: str, schemes: tuple[str, ...]) -> None:
    u = urlparse(url)
    if u.scheme not in schemes or (u.hostname or "") not in ("127.0.0.1", "localhost", "::1"):
        raise ValueError(f"Use a local address that starts with {schemes[0]}://127.0.0.1")


# ----- Smeargle database -----

def open_readonly(path: str) -> sqlite3.Connection:
    p = Path(path)
    if not p.is_file():
        raise SourceError(f"The Smeargle database was not found at {path}.")
    con = sqlite3.connect(f"{p.resolve().as_uri()}?mode=ro", uri=True, timeout=3)
    con.row_factory = sqlite3.Row
    con.execute("PRAGMA query_only=ON")
    return con


def smeargle_sessions(path: str, limit: int = 20) -> list[dict]:
    con = open_readonly(path)
    try:
        return [dict(r) for r in con.execute(
            "SELECT id, status, created_at, updated_at, duration_sec, source, engine, "
            "(SELECT COUNT(*) FROM transcript_segments g WHERE g.session_id = s.id) AS segment_count "
            "FROM sessions s ORDER BY created_at DESC LIMIT ?", (limit,))]
    except sqlite3.Error as e:
        raise SourceError(f"The Smeargle database could not be read: {e}") from e
    finally:
        con.close()


def _segment(r) -> IncomingEvent:
    return IncomingEvent(event_id=r["segment_id"], speaker_label=r["speaker"] or "", timestamp=r["created_at"], text=r["text"], sequence=r["seq"])


async def smeargle_db(config: dict, poll: float) -> AsyncIterator[Batch]:
    """Polls transcript_segments read-only. `updated_at` finds new and edited lines."""
    path, sid = config["path"], config.get("smeargle_session_id") or ""
    mark, seen = "", set()
    while True:
        def read():
            con = open_readonly(path)
            try:
                target = sid or (con.execute("SELECT id FROM sessions WHERE status='active' ORDER BY updated_at DESC LIMIT 1").fetchone() or [""])[0]
                rows = con.execute(
                    "SELECT segment_id, seq, speaker, text, created_at, updated_at FROM transcript_segments "
                    "WHERE session_id=? AND updated_at>=? ORDER BY seq", (target, mark)).fetchall() if target else []
                ids = {r[0] for r in con.execute("SELECT segment_id FROM transcript_segments WHERE session_id=?", (target,))} if target else set()
                return target, rows, ids
            except sqlite3.Error as e:
                raise SourceError(f"The Smeargle database could not be read: {e}") from e
            finally:
                con.close()

        target, rows, ids = await asyncio.to_thread(read)
        if target and not sid:
            sid = config["smeargle_session_id"] = target  # stay with this recording
        batch = [_segment(r) for r in rows]
        batch += [IncomingEvent(event_id=i, deleted=True) for i in seen - ids]
        seen = ids
        if rows:
            mark = max(r["updated_at"] for r in rows)
        yield batch
        await asyncio.sleep(poll)


async def smeargle_rest(config: dict, poll: float) -> AsyncIterator[Batch]:
    base, sid = config["url"].rstrip("/"), config.get("smeargle_session_id") or ""
    _require_local(base, ("http",))
    seen: dict[str, tuple] = {}
    async with httpx.AsyncClient(timeout=8, trust_env=False) as http:
        while True:
            try:
                if not sid:
                    rows = (await http.get(f"{base}/api/transcripts")).raise_for_status().json()["sessions"]
                    active = sorted((r for r in rows if r["status"] == "active"), key=lambda r: r["updatedAt"])
                    if active:
                        sid = config["smeargle_session_id"] = active[-1]["id"]
                batch: Batch = []
                if sid:
                    d = (await http.get(f"{base}/api/transcripts/{sid}")).raise_for_status().json()
                    start = datetime.fromisoformat(d["session"]["createdAt"].replace("Z", "+00:00"))
                    now_ids = {}
                    for i, g in enumerate(d["segments"]):
                        off = g.get("offsetSec")
                        now_ids[g["id"]] = key = (g.get("text"), g.get("speaker"))
                        if seen.get(g["id"]) != key:
                            ts = parsers._at(start, 0, 0, int(off), int(off % 1 * 1000)) if isinstance(off, (int, float)) else None
                            batch.append(IncomingEvent(event_id=g["id"], speaker_label=g.get("speaker") or "", timestamp=ts, text=g["text"], sequence=i))
                    batch += [IncomingEvent(event_id=i, deleted=True) for i in seen.keys() - now_ids.keys()]
                    seen = now_ids
            except (httpx.HTTPError, KeyError, ValueError) as e:
                raise SourceError(f"Smeargle did not answer at {base}. Is it running? ({type(e).__name__})") from e
            yield batch
            await asyncio.sleep(poll)


async def rest_poll(config: dict, poll: float) -> AsyncIterator[Batch]:
    """Any local endpoint that returns normalized events as JSON."""
    _require_local(config["url"], ("http", "https"))
    async with httpx.AsyncClient(timeout=8, trust_env=False) as http:
        while True:
            try:
                data = (await http.get(config["url"])).raise_for_status().json()
            except (httpx.HTTPError, ValueError) as e:
                raise SourceError(f"The transcript address did not answer ({type(e).__name__}).") from e
            yield parsers.from_dicts(data if isinstance(data, list) else data.get("events", []))
            await asyncio.sleep(poll)


async def ws_client(config: dict, poll: float) -> AsyncIterator[Batch]:
    """Connects to a local WebSocket that sends normalized events, one or a list per message."""
    _require_local(config["url"], ("ws", "wss"))
    try:
        async with websockets.connect(config["url"], open_timeout=8, max_size=2**20) as ws:
            yield []
            async for msg in ws:
                try:
                    data = json.loads(msg)
                except ValueError:
                    continue
                yield parsers.from_dicts(data if isinstance(data, list) else data.get("events", [data]))
    except (OSError, websockets.WebSocketException) as e:
        raise SourceError(f"The transcript stream is not reachable ({type(e).__name__}).") from e
    raise SourceError("The transcript stream was closed.")


async def file_tail(config: dict, poll: float) -> AsyncIterator[Batch]:
    """Re-reads a growing file. Lines keep their id by position, so a line that is still
    being written is updated, not duplicated. The last line counts as final once it ends
    with a line break or stays unchanged for a while."""
    path = Path(config["path"])
    base = datetime.fromtimestamp(path.stat().st_ctime, timezone.utc) if path.exists() else datetime.now(timezone.utc)
    base = datetime.fromisoformat(config.setdefault("base", base.isoformat()))
    last, still = None, 0
    while True:
        if not path.is_file():
            raise SourceError(f"The file {path} was not found.")
        st = path.stat()
        sig = (st.st_size, st.st_mtime_ns)
        still = still + 1 if sig == last else 0
        if sig != last or still == 3:
            data = await asyncio.to_thread(path.read_bytes)
            events = parsers.parse(path.name, data, base)
            if events and still < 3 and not data.endswith(b"\n"):
                events[-1].is_final = False
            last = sig
            yield events
        else:
            yield []
        await asyncio.sleep(poll)


ADAPTERS: dict[str, Callable[[dict, float], AsyncIterator[Batch]]] = {
    "smeargle_db": smeargle_db, "smeargle_rest": smeargle_rest, "rest": rest_poll, "websocket": ws_client, "file": file_tail,
}
