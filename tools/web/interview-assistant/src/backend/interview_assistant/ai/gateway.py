"""The only path to a model: privacy gate, limits, redaction, cache, retry, usage log."""
from __future__ import annotations

import asyncio
import hashlib
import random
import time
from dataclasses import dataclass, field
from typing import Generic, TypeVar

from pydantic import BaseModel, ValidationError
from sqlalchemy import func, select

from ..config import CONTENT_DIR
from ..db import tx
from ..models import AIAnalysisResult, InterviewSession, ModelUsage, PromptVersion, uid
from ..services import settings as settings_service
from . import providers
from .providers import LLMRequest, LLMResult, ProviderError
from .redaction import Redactor
from .schemas import strict_schema

T = TypeVar("T", bound=BaseModel)
PROMPT_DIR = CONTENT_DIR / "prompts"


class AIUnavailable(Exception):
    """No model answer. `reason` is shown to the interviewer; callers fall back to rules."""

    def __init__(self, reason: str, analysis_id: str | None = None):
        super().__init__(reason)
        self.reason = reason
        self.analysis_id = analysis_id


@dataclass
class Answer(Generic[T]):
    data: T
    analysis_id: str
    provider: str
    model: str
    latency_ms: int
    cached: bool = False
    warnings: list[str] = field(default_factory=list)


def load_prompt(name: str) -> tuple[str, str]:
    """Prompt text plus the id of its stored version."""
    text = (PROMPT_DIR / "_shared.md").read_text(encoding="utf-8") + "\n" + (PROMPT_DIR / f"{name}.md").read_text(encoding="utf-8")
    digest = hashlib.sha256(text.encode()).hexdigest()
    with tx() as s:
        row = s.scalar(select(PromptVersion).where(PromptVersion.name == name, PromptVersion.content_hash == digest))
        if row is None:
            row = PromptVersion(id=uid(), name=name, content_hash=digest, content=text)
            s.add(row)
        return text, row.id


def availability(session: InterviewSession | None = None) -> tuple[bool, str]:
    """(usable, reason). Reason is empty when a model may be called."""
    cfg = settings_service.get()
    ai = cfg.ai
    if ai.provider == "rules":
        return False, "Offline rules are selected."
    external = providers.is_external(ai)
    if external and (cfg.privacy.local_only or (session is not None and session.local_only)):
        return False, "Local-only mode is on, so nothing is sent to an external provider."
    if external and not cfg.privacy.external_ai_acknowledged:
        return False, "Sending transcript text to an external AI provider has not been allowed in Settings."
    if ai.provider != "custom" and not providers.secrets_store.get_key(ai.provider):
        return False, "No API key is stored for the selected provider."
    return True, ""


def session_usage(session_id: str) -> dict:
    with tx() as s:
        t, c, n = s.execute(
            select(
                func.coalesce(func.sum(ModelUsage.input_tokens + ModelUsage.output_tokens), 0),
                func.coalesce(func.sum(ModelUsage.cost_usd), 0.0),
                func.count(),
            ).where(ModelUsage.session_id == session_id)
        ).one()
    return {"tokens": int(t), "cost_usd": float(c), "calls": n}


def _cost(model: str, r: LLMResult) -> float | None:
    p = (providers.catalogue().get("prices") or {}).get(model)
    if not p:
        return None
    fresh = max(0, r.input_tokens - r.cached_tokens)
    return (fresh * p["input"] + r.cached_tokens * p.get("cached", p["input"]) + r.output_tokens * p["output"]) / 1_000_000


async def run(
    task: str,
    schema: type[T],
    user: str,
    *,
    session: InterviewSession | None = None,
    candidate_name: str = "",
    deep: bool = False,
    trigger: str = "auto",
    upto: int = 0,
    max_tokens: int = 8000,
    use_cache: bool = True,
) -> Answer[T]:
    cfg = settings_service.get()
    ok, reason = availability(session)
    if not ok:
        raise AIUnavailable(reason)
    sid = session.id if session else None
    if sid:
        used = session_usage(sid)
        if cfg.ai.session_token_limit and used["tokens"] >= cfg.ai.session_token_limit:
            raise AIUnavailable("This session has reached its token limit (Settings, AI).")
        if cfg.ai.session_cost_limit_usd and used["cost_usd"] >= cfg.ai.session_cost_limit_usd:
            raise AIUnavailable("This session has reached its cost limit (Settings, AI).")

    system, prompt_id = load_prompt(task)
    model = providers.model_for(cfg.ai, deep)
    external = providers.is_external(cfg.ai)
    red = Redactor(cfg.privacy.redact_pii and external, [candidate_name] if candidate_name else [], cfg.privacy.redact_terms)
    user_out = red.redact(user)
    key = hashlib.sha256("\x00".join([cfg.ai.provider, model, str(deep), system, user_out]).encode()).hexdigest()

    if use_cache:
        with tx() as s:
            hit = s.scalar(
                select(AIAnalysisResult).where(
                    AIAnalysisResult.cache_key == key, AIAnalysisResult.status == "ok", AIAnalysisResult.session_id == sid
                ).limit(1)
            )
            if hit:
                return Answer(schema.model_validate(hit.result), hit.id, hit.provider, hit.model, 0, cached=True)

    analysis_id, started = uid(), time.perf_counter()
    req = LLMRequest(
        system, user_out, strict_schema(schema), task, model, deep,
        cfg.ai.deep_timeout_seconds if deep else cfg.ai.timeout_seconds, max_tokens,
    )
    total, attempts = LLMResult(None), 0

    def elapsed() -> int:
        return int((time.perf_counter() - started) * 1000)

    def record(status: str, result: dict | None = None, error: str = "") -> None:
        with tx() as s:
            if sid and s.get(InterviewSession, sid) is None:
                return  # the session was deleted while the call ran
            s.add(AIAnalysisResult(
                id=analysis_id, session_id=sid, task=task, mode="deep" if deep else "fast", trigger=trigger,
                provider=cfg.ai.provider, model=model, prompt_version_id=prompt_id, cache_key=key, upto=upto,
                status=status, result=result or {}, error=error, latency_ms=elapsed(),
            ))
            s.add(ModelUsage(
                session_id=sid, task=task, provider=cfg.ai.provider, model=model, input_tokens=total.input_tokens,
                cached_tokens=total.cached_tokens, output_tokens=total.output_tokens, cost_usd=_cost(model, total),
                latency_ms=elapsed(), attempts=attempts, status=status,
            ))

    def add_usage(u: LLMResult | None) -> None:
        if u:
            total.input_tokens += u.input_tokens
            total.cached_tokens += u.cached_tokens
            total.output_tokens += u.output_tokens

    try:
        provider = None
        while True:
            attempts += 1
            try:
                provider = provider or providers.make_provider(cfg.ai)
                res = await provider.complete(req)
                add_usage(res)
                data = schema.model_validate(red.restore(res.data))
                record("ok", data.model_dump())
                return Answer(data, analysis_id, cfg.ai.provider, model, elapsed())
            except ValidationError as e:
                err = ProviderError(f"The answer did not match the expected structure ({e.error_count()} problems).", retryable=attempts < 2)
            except ProviderError as e:
                add_usage(e.usage)
                err = e
            if not err.retryable or attempts >= cfg.ai.max_attempts:
                record("error", error=str(err))
                raise AIUnavailable(str(err), analysis_id)
            await asyncio.sleep(min(err.retry_after or 0.6 * 2 ** (attempts - 1) + random.random() * 0.3, 20))
    except asyncio.CancelledError:
        record("cancelled")
        raise
