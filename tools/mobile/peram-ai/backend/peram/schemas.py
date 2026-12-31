"""Versioned wire types. Unknown fields are refused, so a seller quote or budget cannot be sent by accident."""
from __future__ import annotations

from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field, StringConstraints

SCHEMA = 1
Id = Annotated[str, StringConstraints(pattern=r"^[A-Za-z0-9_-]{8,64}$")]
Query = Annotated[str, StringConstraints(strip_whitespace=True, min_length=3, max_length=120)]
FeeStatus = Literal["INCLUDED", "AMOUNT", "UNKNOWN"]
SourceStatus = Literal[
    "ok", "no_results", "not_configured", "missing_credentials", "bad_credentials", "timeout", "rate_limited",
    "quota_exhausted", "session_limit", "budget_limit", "provider_error", "declined",
]


class Strict(BaseModel):
    model_config = ConfigDict(extra="forbid")


class SearchRequest(Strict):
    schema_version: Literal[1]
    session_id: Id
    revision: int = Field(ge=0)
    queries: list[Query] = Field(min_length=1, max_length=2)


class Offer(Strict):
    id: str
    source_id: str
    title: str
    seller: str | None
    url: str
    item_paise: int = Field(gt=0)
    delivery_status: FeeStatus
    delivery_paise: int | None
    condition: Literal["NEW", "REFURBISHED", "USED"]
    conditional_discount: bool
    retrieved_at: str


class SourceReport(Strict):
    source_id: str
    status: SourceStatus
    message: str
    offers: int = 0
    dropped: int = 0
    scope: Literal["INDIA_ONLINE"] = "INDIA_ONLINE"


class SearchResponse(Strict):
    schema_version: Literal[1] = 1
    session_id: str
    revision: int
    cached: bool
    offers: list[Offer]
    sources: list[SourceReport]


class Image(Strict):
    media_type: Literal["image/jpeg"]
    data: Annotated[str, StringConstraints(max_length=2_800_000)]


class IdentifyRequest(Strict):
    schema_version: Literal[1]
    session_id: Id
    revision: int = Field(ge=0)
    consent: Literal[True]
    images: list[Image] = Field(min_length=1, max_length=3)


class Candidate(Strict):
    name: str
    brand: str
    model: str
    variant: str
    pack_size: str
    family: Literal["car_accessories", "furniture", "clothing", "household", "electrical", "repairs", "generic"]
    features: list[str]
    confidence: Literal["low", "medium", "high"]


class VisionResult(Strict):
    """What the model must return."""

    visible_text: list[str]
    candidates: list[Candidate]


class IdentifyResponse(Strict):
    schema_version: Literal[1] = 1
    session_id: str
    revision: int
    status: SourceStatus
    message: str
    visible_text: list[str] = []
    candidates: list[Candidate] = []


class ProviderStatus(Strict):
    id: str
    ready: bool
    message: str
    used: int
    limit: int


class StatusResponse(Strict):
    schema_version: Literal[1] = 1
    search: ProviderStatus
    vision: ProviderStatus
