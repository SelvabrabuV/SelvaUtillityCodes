"""Interview Assistant server. One process serves the API, the live socket and the built frontend."""
from __future__ import annotations

import asyncio
import json
import logging
import os
from contextlib import asynccontextmanager
from logging.handlers import RotatingFileHandler
from urllib.parse import urlparse

from fastapi import FastAPI, Request, WebSocket, WebSocketDisconnect
from fastapi.responses import FileResponse, JSONResponse
from fastapi.staticfiles import StaticFiles
from pydantic import ValidationError

from .api import admin, interviews
from .config import APP_VERSION, FRONTEND_DIST, HOST, PORT, sub_dir
from .db import close_db, init_db, tx
from .ingest import parsers, runner
from .models import InterviewSession
from .services import hub, seed, sessions, settings

log = logging.getLogger("interview-assistant")
LOCAL_HOSTS = {"127.0.0.1", "localhost", "[::1]", "testserver"}


class _Memory(logging.Handler):
    def emit(self, record):
        admin.log_lines.append(self.format(record))


def setup_logging() -> None:
    fmt = logging.Formatter("%(asctime)s %(levelname)s %(name)s: %(message)s")
    root = logging.getLogger("interview-assistant")
    root.setLevel(logging.INFO)
    for h in list(root.handlers):
        root.removeHandler(h)
        h.close()
    for h in (RotatingFileHandler(sub_dir("logs") / "interview-assistant.log", maxBytes=2_000_000, backupCount=3, encoding="utf-8"), _Memory()):
        h.setFormatter(fmt)
        root.addHandler(h)


async def _retention() -> None:
    while True:
        try:
            with tx() as s:
                n = sessions.purge_expired(s, settings.get().privacy.retention_days)
            if n:
                log.info("retention: deleted %d interview(s)", n)
        except Exception:
            log.exception("retention failed")
        await asyncio.sleep(6 * 3600)


@asynccontextmanager
async def lifespan(_app: FastAPI):
    setup_logging()
    settings.reset_cache()
    init_db()
    with tx() as s:
        seed.seed(s)
    runner.resume_all()
    keeper = asyncio.create_task(_retention())
    log.info("Interview Assistant %s started", APP_VERSION)
    yield
    keeper.cancel()
    await runner.shutdown()
    close_db()


app = FastAPI(title="Interview Assistant", version=APP_VERSION, lifespan=lifespan, docs_url="/api/docs", openapi_url="/api/openapi.json", redoc_url=None)


def _local_origin(headers) -> bool:
    """Blocks DNS rebinding and calls from other websites in the same browser."""
    host = headers.get("host", "").rsplit(":", 1)[0] if not headers.get("host", "").endswith("]") else headers["host"]
    if host not in LOCAL_HOSTS:
        return False
    origin = headers.get("origin")
    return not origin or f"{urlparse(origin).hostname}" in ("127.0.0.1", "localhost", "::1", "testserver")


@app.middleware("http")
async def guard(request: Request, call_next):
    if not _local_origin(request.headers) or request.headers.get("sec-fetch-site") == "cross-site" and request.url.path.startswith("/api"):
        return JSONResponse({"detail": "Only this computer can use Interview Assistant."}, 403)
    res = await call_next(request)
    res.headers["X-Content-Type-Options"] = "nosniff"
    res.headers["Referrer-Policy"] = "no-referrer"
    res.headers["X-Frame-Options"] = "DENY"
    if request.url.path.startswith("/api"):
        res.headers["Cache-Control"] = "no-store"
    if not request.url.path.startswith("/api/docs"):
        res.headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*"
    return res


@app.exception_handler(Exception)
async def unexpected(_req: Request, exc: Exception):
    log.error("request failed", exc_info=exc)
    return JSONResponse({"detail": "Something went wrong. Details are in Diagnostics."}, 500)


@app.get("/api/health")
async def health():
    return {"status": "ok", "app": "interview-assistant", "version": APP_VERSION}


@app.post("/api/shutdown")
async def shutdown(request: Request):
    """Used by stop.ps1. A browser page cannot call it, because browsers always send an origin."""
    if request.headers.get("origin"):
        return JSONResponse({"detail": "Use stop.ps1"}, 403)
    server = getattr(app.state, "server", None)
    if server:
        server.should_exit = True
    return {"ok": True}


@app.websocket("/ws/interviews/{sid}")
async def live_socket(ws: WebSocket, sid: str):
    if not _local_origin(ws.headers):
        await ws.close(4403)
        return
    await ws.accept()
    q = hub.subscribe(sid)

    async def send():
        while True:
            await ws.send_text(json.dumps(await q.get(), ensure_ascii=False))

    sender = asyncio.create_task(send())
    try:
        while True:  # the client only sends keep-alives
            await ws.receive_text()
    except WebSocketDisconnect:
        pass
    finally:
        sender.cancel()
        await asyncio.gather(sender, return_exceptions=True)
        hub.unsubscribe(sid, q)


@app.websocket("/ws/ingest/{sid}")
async def ingest_socket(ws: WebSocket, sid: str):
    """Other local tools push normalized events here. Each message is acknowledged after
    it is saved, so a sender can repeat anything that was not acknowledged."""
    if not _local_origin(ws.headers):
        await ws.close(4403)
        return
    await ws.accept()
    with tx() as s:
        sess = s.get(InterviewSession, sid)
        problem = "Interview not found" if sess is None else "" if sess.consent_confirmed_at else "Consent is not confirmed for this interview"
    if problem:
        await ws.send_json({"error": problem})
        await ws.close(4404)
        return
    try:
        while True:
            try:
                data = json.loads(await ws.receive_text())
                items = data if isinstance(data, list) else data.get("events", [data])
                events = parsers.from_dicts(items)
                await ws.send_json({"ok": True, "received": len(events), "changed": runner.store(sid, events)})
            except (ValueError, ValidationError, AttributeError) as e:
                await ws.send_json({"error": f"Not a transcript event: {type(e).__name__}"})
    except (WebSocketDisconnect, LookupError):
        pass


app.include_router(admin.r)
app.include_router(interviews.r)

if (FRONTEND_DIST / "assets").is_dir():
    app.mount("/assets", StaticFiles(directory=FRONTEND_DIST / "assets"), name="assets")


@app.get("/{path:path}", include_in_schema=False)
async def spa(path: str):
    index = FRONTEND_DIST / "index.html"
    if path.startswith(("api/", "ws/")) or not index.is_file():
        return JSONResponse({"detail": "Not found" if index.is_file() else "The frontend is not built. Run setup.ps1."}, 404)
    return FileResponse(index, headers={"Cache-Control": "no-cache"})


def run() -> None:
    import uvicorn

    server = uvicorn.Server(uvicorn.Config(app, host=HOST, port=PORT, log_level=os.environ.get("INTERVIEW_ASSISTANT_LOG", "warning"), timeout_graceful_shutdown=5))
    app.state.server = server
    server.run()


if __name__ == "__main__":
    run()
