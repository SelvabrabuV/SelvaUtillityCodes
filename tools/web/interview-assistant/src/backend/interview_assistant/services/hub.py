"""Pushes changes to open browser windows."""
from __future__ import annotations

import asyncio
from collections import defaultdict

_queues: dict[str, set[asyncio.Queue]] = defaultdict(set)


def subscribe(session_id: str) -> asyncio.Queue:
    q: asyncio.Queue = asyncio.Queue(maxsize=500)
    _queues[session_id].add(q)
    return q


def unsubscribe(session_id: str, q: asyncio.Queue) -> None:
    _queues[session_id].discard(q)
    if not _queues[session_id]:
        _queues.pop(session_id, None)


def publish(session_id: str, kind: str, data) -> None:
    for q in list(_queues.get(session_id, ())):
        try:
            q.put_nowait({"type": kind, "data": data})
        except asyncio.QueueFull:
            # A stuck window: make it reload everything instead of missing something.
            while not q.empty():
                q.get_nowait()
            q.put_nowait({"type": "resync", "data": None})
