"""Keeps live sources running, with reconnect, and hands stored events to the engine."""
from __future__ import annotations

import asyncio
import logging

from sqlalchemy import select

from ..ai import engine
from ..db import tx
from ..models import InterviewSession, TranscriptSource
from ..services import hub, settings, transcript
from .adapters import ADAPTERS, SourceError

log = logging.getLogger("interview_assistant.ingest")
_tasks: dict[str, asyncio.Task] = {}


def store(session_id: str, events: list[transcript.IncomingEvent], source_id: str | None = None, *, analyse: bool = True) -> int:
    """Save, show and analyse one batch. The commit happens before anything else."""
    if not events:
        return 0
    with tx() as s:
        changed = transcript.ingest(s, session_id, events, s.get(TranscriptSource, source_id) if source_id else None)
        s.flush()
        rows = [r.to_dict() for r in changed]
        live = s.get(InterviewSession, session_id).status == "live"
    if changed:
        hub.publish(session_id, "transcript", rows)
        if analyse and live:
            engine.engine_for(session_id).on_events(changed)
    return len(changed)


def _status(source_id: str, status: str, error: str = "", config: dict | None = None) -> None:
    with tx() as s:
        src = s.get(TranscriptSource, source_id)
        if src is None:
            return
        if config is not None and config != src.config:
            src.config = dict(config)
        if src.status == status and src.last_error == error:
            return
        src.status, src.last_error, sid = status, error, src.session_id
    engine.publish_state(sid)


async def _run(source_id: str, session_id: str, kind: str, config: dict) -> None:
    delay = 1.0
    while True:
        try:
            async for batch in ADAPTERS[kind](config, settings.get().transcription.poll_seconds):
                store(session_id, batch, source_id)
                _status(source_id, "connected", config=config)
                delay = 1.0
            error = "The source ended."
        except SourceError as e:
            error = str(e)
        except LookupError:
            return  # interview deleted
        except Exception as e:
            log.exception("source %s failed", kind)
            error = f"{type(e).__name__}: {e}"
        _status(source_id, "reconnecting", error)
        await asyncio.sleep(delay)
        delay = min(delay * 2, 20)


def start(source_id: str) -> None:
    if source_id in _tasks and not _tasks[source_id].done():
        return
    with tx() as s:
        src = s.get(TranscriptSource, source_id)
        args = (src.id, src.session_id, src.kind, dict(src.config))
    if args[2] in ADAPTERS:
        _tasks[source_id] = asyncio.create_task(_run(*args))


async def stop(source_id: str) -> None:
    t = _tasks.pop(source_id, None)
    if t:
        t.cancel()
        await asyncio.gather(t, return_exceptions=True)


async def stop_session(session_id: str, *, deactivate: bool) -> None:
    with tx() as s:
        rows = list(s.scalars(select(TranscriptSource).where(TranscriptSource.session_id == session_id, TranscriptSource.active.is_(True))))
        for r in rows:
            r.status = "stopped"
            if deactivate:
                r.active = False
        ids = [r.id for r in rows]
    for i in ids:
        await stop(i)


def resume_all() -> None:
    """After a restart: reconnect the sources of every running interview."""
    with tx() as s:
        live = list(s.scalars(select(InterviewSession).where(InterviewSession.status == "live")))
        ids = list(s.scalars(select(TranscriptSource.id).where(TranscriptSource.active.is_(True), TranscriptSource.session_id.in_([x.id for x in live]))))
        pending = [x.id for x in live if x.ingest_counter > x.analyzed_upto]
    for i in ids:
        start(i)
    if settings.get().analysis.auto:
        for sid in pending:
            engine.engine_for(sid).start("restart")


async def shutdown() -> None:
    for i in list(_tasks):
        await stop(i)
    for sid in list(engine.engines):
        await engine.drop(sid)
