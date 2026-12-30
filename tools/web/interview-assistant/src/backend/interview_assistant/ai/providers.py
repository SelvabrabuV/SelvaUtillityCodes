"""Model providers behind one interface. Every provider returns parsed JSON."""
from __future__ import annotations

import json
from dataclasses import dataclass
from typing import Any, Protocol
from urllib.parse import urlparse

import anthropic
import openai

from .. import secrets_store
from ..config import AISettings, content_yaml


@dataclass
class LLMRequest:
    system: str
    user: str
    schema: dict[str, Any]
    schema_name: str
    model: str
    deep: bool
    timeout: float
    max_tokens: int = 8000


@dataclass
class LLMResult:
    data: Any
    input_tokens: int = 0
    cached_tokens: int = 0
    output_tokens: int = 0


class ProviderError(Exception):
    def __init__(self, message: str, *, retryable: bool = False, retry_after: float | None = None, usage: LLMResult | None = None):
        super().__init__(message)
        self.retryable = retryable
        self.retry_after = retry_after
        self.usage = usage


class Provider(Protocol):
    async def complete(self, req: LLMRequest) -> LLMResult: ...


def _parse(text: str, usage: LLMResult) -> LLMResult:
    try:
        usage.data = json.loads(text)
    except (json.JSONDecodeError, TypeError) as e:
        raise ProviderError("The model's answer was not valid JSON.", retryable=True, usage=usage) from e
    return usage


def _retry_after(e: Any) -> float | None:
    try:
        return float(e.response.headers.get("retry-after"))
    except (AttributeError, TypeError, ValueError):
        return None


class OpenAIProvider:
    """OpenAI, and any OpenAI-compatible endpoint (Gemini's, Ollama, LM Studio)."""

    def __init__(self, label: str, api_key: str, base_url: str | None = None, *, native: bool = True):
        self.label, self.native = label, native
        self.client = openai.AsyncOpenAI(api_key=api_key, base_url=base_url, max_retries=0)

    async def complete(self, req: LLMRequest) -> LLMResult:
        body: dict[str, Any] = {
            "model": req.model,
            "messages": [{"role": "system", "content": req.system}, {"role": "user", "content": req.user}],
            "response_format": {"type": "json_schema", "json_schema": {"name": req.schema_name, "schema": req.schema, "strict": True}},
        }
        if self.native:
            # Hidden reasoning counts against this limit, so leave room for it.
            body["max_completion_tokens"] = req.max_tokens * 2
            body["reasoning_effort"] = "medium" if req.deep else "low"
        else:
            body["max_tokens"] = req.max_tokens
        client = self.client.with_options(timeout=req.timeout)
        try:
            try:
                res = await client.chat.completions.create(**body)
            except openai.BadRequestError as e:
                if "reasoning_effort" not in str(e) or "reasoning_effort" not in body:
                    raise
                body.pop("reasoning_effort")  # models without reasoning reject it
                res = await client.chat.completions.create(**body)
        except openai.APITimeoutError as e:
            raise ProviderError(f"{self.label} did not answer within {req.timeout:.0f} s.", retryable=True) from e
        except openai.APIConnectionError as e:
            raise ProviderError(f"Cannot reach {self.label}.", retryable=True) from e
        except openai.AuthenticationError as e:
            raise ProviderError(f"{self.label} rejected the API key.") from e
        except openai.RateLimitError as e:
            quota = "insufficient_quota" in (getattr(e, "code", None) or str(e))
            raise ProviderError(f"{self.label}: {'quota used up' if quota else 'rate limit reached'}.", retryable=not quota, retry_after=_retry_after(e)) from e
        except openai.APIStatusError as e:
            raise ProviderError(f"{self.label} returned {e.status_code}: {e.message[:300]}", retryable=e.status_code >= 500) from e
        u = res.usage
        details = getattr(u, "prompt_tokens_details", None)
        usage = LLMResult(None, u.prompt_tokens or 0, getattr(details, "cached_tokens", 0) or 0, u.completion_tokens or 0) if u else LLMResult(None)
        if not res.choices:
            raise ProviderError(f"{self.label} returned no answer.", retryable=True, usage=usage)
        choice = res.choices[0]
        if getattr(choice.message, "refusal", None):
            raise ProviderError(f"{self.label} declined this request.", usage=usage)
        if choice.finish_reason == "length":
            raise ProviderError(f"{self.label} stopped at the output limit.", usage=usage)
        return _parse(choice.message.content or "", usage)


class AnthropicProvider:
    label = "Claude"

    def __init__(self, api_key: str | None):
        self.client = anthropic.AsyncAnthropic(api_key=api_key, max_retries=0)

    async def complete(self, req: LLMRequest) -> LLMResult:
        body: dict[str, Any] = {
            "model": req.model,
            "max_tokens": req.max_tokens * 2,
            "system": [{"type": "text", "text": req.system, "cache_control": {"type": "ephemeral"}}],
            "messages": [{"role": "user", "content": req.user}],
            "output_config": {"effort": "medium" if req.deep else "low", "format": {"type": "json_schema", "schema": req.schema}},
        }
        if "haiku" not in req.model:  # server-side fallback after a safety refusal
            body |= {"betas": ["server-side-fallback-2026-07-01"], "fallbacks": "default"}
        try:
            res = await self.client.with_options(timeout=req.timeout).beta.messages.create(**body)
        except anthropic.APITimeoutError as e:
            raise ProviderError(f"Claude did not answer within {req.timeout:.0f} s.", retryable=True) from e
        except anthropic.APIConnectionError as e:
            raise ProviderError("Cannot reach Claude.", retryable=True) from e
        except anthropic.AuthenticationError as e:
            raise ProviderError("Claude rejected the API key.") from e
        except anthropic.RateLimitError as e:
            raise ProviderError("Claude: rate limit reached.", retryable=True, retry_after=_retry_after(e)) from e
        except anthropic.APIStatusError as e:
            raise ProviderError(f"Claude returned {e.status_code}: {e.message[:300]}", retryable=e.status_code >= 500) from e
        u = res.usage
        cached = u.cache_read_input_tokens or 0
        usage = LLMResult(None, u.input_tokens + cached + (u.cache_creation_input_tokens or 0), cached, u.output_tokens)
        if res.stop_reason != "end_turn":
            raise ProviderError(f"Claude stopped early ({res.stop_reason}).", retryable=res.stop_reason == "schema_enforcement_failed", usage=usage)
        return _parse("".join(b.text for b in res.content if b.type == "text"), usage)


def catalogue() -> dict:
    return content_yaml("models.yaml")


def model_for(ai: AISettings, deep: bool) -> str:
    return (ai.deep_model if deep else ai.fast_model) or catalogue()["providers"][ai.provider]["deep" if deep else "fast"]


def is_external(ai: AISettings) -> bool:
    if ai.provider == "rules":
        return False
    if ai.provider == "custom":
        return (urlparse(ai.custom_base_url).hostname or "") not in ("127.0.0.1", "localhost", "::1")
    return True


def make_provider(ai: AISettings) -> Provider:
    key = secrets_store.get_key(ai.provider)
    if ai.provider == "custom":
        return OpenAIProvider("The local model", key or "not-needed", ai.custom_base_url, native=False)
    if not key:
        raise ProviderError(f"No API key is stored for {catalogue()['providers'][ai.provider]['label']}.")
    if ai.provider == "openai":
        return OpenAIProvider("OpenAI", key)
    if ai.provider == "gemini":
        return OpenAIProvider("Gemini", key, catalogue()["providers"]["gemini"]["base_url"], native=False)
    if ai.provider == "anthropic":
        return AnthropicProvider(key)
    raise ProviderError(f"Unknown provider {ai.provider}")
