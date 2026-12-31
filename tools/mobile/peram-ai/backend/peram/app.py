from __future__ import annotations

import asyncio
import hashlib
import logging
import time
from collections import defaultdict, deque
from collections.abc import AsyncIterator, Awaitable
from contextlib import asynccontextmanager
from datetime import timedelta
from typing import TypeVar

import httpx
from fastapi import Depends, FastAPI, HTTPException, Request, Response
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse

from . import schemas as s
from .config import Settings
from .db import Database, now
from .search import ProviderFailure, SearchProvider, SerpApiShopping
from .vision import ClaudeVision, VisionProvider, check_jpeg

log = logging.getLogger("peram")
MAX_BODY = 9_000_000
T = TypeVar("T")


def quiet_http_logs() -> None:
    """The provider key travels in the search URL, and these libraries log URLs at INFO."""
    for name in ("httpx", "httpcore", "httpx2", "httpcore2", "anthropic"):
        logging.getLogger(name).setLevel(logging.WARNING)


async def unless_disconnected(request: Request, work: Awaitable[T]) -> T:
    """Stops the provider call when the phone goes away or replaces the request with a newer one."""
    task = asyncio.ensure_future(work)
    try:
        while True:
            done, _ = await asyncio.wait({task}, timeout=0.25)
            if done:
                return task.result()
            if await request.is_disconnected():
                raise HTTPException(499, "cancelled")
    finally:
        task.cancel()


def create_app(settings: Settings, *, search: SearchProvider | None = None, vision: VisionProvider | None = None) -> FastAPI:
    quiet_http_logs()

    @asynccontextmanager
    async def lifespan(app: FastAPI) -> AsyncIterator[None]:
        app.state.db = Database(settings.data_dir / "peram.db")
        app.state.db.purge_old_cache(timedelta(hours=settings.cache_hours))
        async with httpx.AsyncClient(timeout=settings.timeout_seconds) as client:
            app.state.search = search or (
                SerpApiShopping(settings.serpapi_key, client, settings.timeout_seconds)
                if settings.search_provider == "serpapi" and settings.serpapi_key else None)
            app.state.vision = vision or (
                ClaudeVision(settings.anthropic_key, settings.vision_model, settings.timeout_seconds)
                if settings.vision_provider == "anthropic" and settings.anthropic_key else None)
            yield
        app.state.db.close()

    app = FastAPI(title="Peram AI gateway", version="1", lifespan=lifespan, docs_url=None, redoc_url=None, openapi_url=None)
    recent: dict[int, deque[float]] = defaultdict(deque)

    @app.middleware("http")
    async def limit_body(request: Request, call_next):
        # The app always sends a length, so a request without one is refused rather than read.
        length = request.headers.get("content-length")
        if request.method == "POST" and (length is None or not length.isdigit() or int(length) > MAX_BODY):
            return JSONResponse({"error": "too_large"}, status_code=413)
        return await call_next(request)

    @app.exception_handler(RequestValidationError)
    async def invalid(_: Request, e: RequestValidationError) -> JSONResponse:
        # Names the field only. The default handler would echo the rejected value back.
        return JSONResponse({"error": "invalid_request", "fields": [".".join(map(str, x["loc"])) for x in e.errors()]}, status_code=422)

    def device(request: Request) -> int:
        kind, _, token = request.headers.get("authorization", "").partition(" ")
        found = app.state.db.device_id(token) if kind.lower() == "bearer" and token else None
        if found is None:
            raise HTTPException(401, "Pair this phone again.")
        window, t = recent[found], time.monotonic()
        while window and t - window[0] > 60:
            window.popleft()
        if len(window) >= settings.requests_per_minute:
            raise HTTPException(429, "Too many requests.", headers={"Retry-After": "30"})
        window.append(t)
        return found

    def month_start():
        return now().replace(day=1, hour=0, minute=0, second=0, microsecond=0)

    def day_ago():
        return now() - timedelta(days=1)

    def unavailable(kind: str, chosen: str, needed: str) -> tuple[s.SourceStatus, str]:
        if chosen == "none":
            return "not_configured", f"{kind} is switched off on your computer. You can still add shop prices yourself."
        return "missing_credentials", f"{kind} needs {needed} on your computer. You can still add shop prices yourself."

    @app.get("/v1/health")
    async def health() -> dict:
        return {"ok": True, "schema_version": s.SCHEMA}

    @app.get("/v1/status", response_model=s.StatusResponse)
    async def status(_: int = Depends(device)) -> s.StatusResponse:
        db: Database = app.state.db
        return s.StatusResponse(
            search=s.ProviderStatus(
                id=settings.search_provider, ready=app.state.search is not None,
                message="A key is set. It is checked on the first search." if app.state.search else unavailable("Price search", settings.search_provider, "SERPAPI_API_KEY")[1],
                used=db.count("search", since=month_start()), limit=settings.search_per_month),
            vision=s.ProviderStatus(
                id=settings.vision_provider, ready=app.state.vision is not None,
                message="A key is set. It is checked on the first photo." if app.state.vision else unavailable("Photo reading", settings.vision_provider, "ANTHROPIC_API_KEY")[1],
                used=db.count("vision", since=day_ago()), limit=settings.vision_per_day),
        )

    @app.post("/v1/search", response_model=s.SearchResponse)
    async def run_search(body: s.SearchRequest, request: Request, _: int = Depends(device)) -> s.SearchResponse:
        db: Database = app.state.db
        provider: SearchProvider | None = app.state.search
        reply = s.SearchResponse(session_id=body.session_id, revision=body.revision, cached=False, offers=[], sources=[])
        if provider is None:
            code, message = unavailable("Price search", settings.search_provider, "SERPAPI_API_KEY")
            reply.sources.append(s.SourceReport(source_id=settings.search_provider, status=code, message=message))
            return reply

        async def one(query: str) -> tuple[list[s.Offer], s.SourceReport, bool]:
            def report(status: s.SourceStatus, message: str, offers: int = 0, dropped: int = 0) -> s.SourceReport:
                return s.SourceReport(source_id=provider.id, status=status, message=message, offers=offers, dropped=dropped)

            # India-wide search: the phone's location is never sent, so it is not part of the key.
            key = hashlib.sha256(f"{provider.id}|IN|{' '.join(query.lower().split())}".encode()).hexdigest()
            hit = db.cached(key, timedelta(hours=settings.cache_hours))
            if hit:
                db.link(body.session_id, key)
                offers = [s.Offer.model_validate(o) for o in hit[0]]
                return offers, report("ok" if offers else "no_results", "Saved result from earlier.", len(offers)), True
            if db.count("search", session_id=body.session_id) >= settings.search_per_session:
                return [], report("session_limit", "This item has used all its price searches."), False
            if db.count("search", since=month_start()) >= settings.search_per_month:
                return [], report("budget_limit", "Your monthly price search limit is reached."), False
            db.record("search", body.session_id)
            stamp = now().isoformat()
            try:
                found = await provider.search(query, stamp)
            except ProviderFailure as e:
                log.warning("search failed: %s", e.status)
                return [], report(e.status, e.message), False
            db.store(key, [o.model_dump() for o in found.offers], stamp)
            db.link(body.session_id, key)
            if not found.offers:
                return [], report("no_results", "No rupee prices were found for this search.", 0, found.dropped), False
            return found.offers, report("ok", "", len(found.offers), found.dropped), False

        results = await unless_disconnected(request, asyncio.gather(*(one(q) for q in body.queries)))
        unique = {o.id: o for offers, _, _ in results for o in offers}
        reply.offers = list(unique.values())
        reply.sources = [r for _, r, _ in results]
        reply.cached = all(c for _, _, c in results)
        return reply

    @app.post("/v1/identify", response_model=s.IdentifyResponse)
    async def identify(body: s.IdentifyRequest, request: Request, _: int = Depends(device)) -> s.IdentifyResponse:
        db: Database = app.state.db
        provider: VisionProvider | None = app.state.vision

        def reply(status: s.SourceStatus, message: str, **extra) -> s.IdentifyResponse:
            return s.IdentifyResponse(session_id=body.session_id, revision=body.revision, status=status, message=message, **extra)

        try:
            for image in body.images:
                check_jpeg(image)
        except ValueError as e:
            raise HTTPException(422, str(e)) from None
        if provider is None:
            return reply(*unavailable("Photo reading", settings.vision_provider, "ANTHROPIC_API_KEY"))
        if db.count("vision", session_id=body.session_id) >= settings.vision_per_session:
            return reply("session_limit", "This item has used all its photo readings.")
        if db.count("vision", since=day_ago()) >= settings.vision_per_day:
            return reply("budget_limit", "Your daily photo limit is reached.")
        usage = db.record("vision", body.session_id)
        try:
            result, tokens_in, tokens_out = await unless_disconnected(request, provider.identify(body.images))
        except ProviderFailure as e:
            log.warning("identify failed: %s", e.status)
            return reply(e.status, e.message)
        db.record_tokens(usage, tokens_in, tokens_out)
        if not result.candidates:
            return reply("no_results", "The photo did not show a clear product.", visible_text=result.visible_text)
        return reply("ok", "", visible_text=result.visible_text, candidates=result.candidates)

    @app.delete("/v1/sessions/{session_id}", status_code=204)
    async def forget(session_id: s.Id, _: int = Depends(device)) -> Response:
        app.state.db.forget_session(session_id)
        return Response(status_code=204)

    return app
