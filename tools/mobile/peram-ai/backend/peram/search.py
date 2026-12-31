"""Price search adapters. An adapter returns only what the provider returned: nothing is filled in or guessed."""
from __future__ import annotations

import asyncio
import hashlib
import re
from dataclasses import dataclass
from decimal import Decimal
from typing import Any, Protocol
from urllib.parse import urlsplit

import httpx

from .schemas import Offer, SourceStatus


class ProviderFailure(Exception):
    def __init__(self, status: SourceStatus, message: str) -> None:
        super().__init__(message)
        self.status: SourceStatus = status
        self.message = message


@dataclass
class Found:
    offers: list[Offer]
    dropped: int


class SearchProvider(Protocol):
    id: str

    async def search(self, query: str, retrieved_at: str) -> Found: ...


_RUPEES = re.compile(r"^\s*(?:₹|Rs\.?|INR)\s*([0-9][0-9,]*(?:\.[0-9]{1,2})?)(.*)$", re.IGNORECASE | re.DOTALL)
_AMOUNT = re.compile(r"(?:₹|Rs\.?|INR)\s*([0-9][0-9,]*(?:\.[0-9]{1,2})?)", re.IGNORECASE)
_USED = re.compile(r"\b(used|second[- ]?hand|pre[- ]?owned)\b", re.IGNORECASE)
_REFURBISHED = re.compile(r"\b(refurbished|renewed|open[- ]box)\b", re.IGNORECASE)
_CONDITIONAL = re.compile(r"(/\s*mo|per month|\bemi\b|exchange|membership|with card|coupon)", re.IGNORECASE)


def paise(text: str) -> int:
    return int(Decimal(text.replace(",", "")) * 100)


def delivery(text: Any) -> tuple[str, int | None]:
    """Only a plainly stated charge counts. "Delivery by Friday" says nothing about cost, so it stays unknown."""
    if not isinstance(text, str):
        return "UNKNOWN", None
    amount = _AMOUNT.search(text)
    # "Free delivery on orders over ₹499" is a condition, not a stated charge.
    if re.search(r"\b(over|above|minimum|orders?)\b", text, re.IGNORECASE):
        return "UNKNOWN", None
    if amount:
        return "AMOUNT", paise(amount.group(1))
    return ("INCLUDED", None) if re.search(r"\bfree\b", text, re.IGNORECASE) else ("UNKNOWN", None)


class SerpApiShopping:
    """Google Shopping results for India through SerpApi. https://serpapi.com/google-shopping-api"""

    id = "serpapi_google_shopping"
    url = "https://serpapi.com/search.json"

    def __init__(self, key: str, client: httpx.AsyncClient, timeout: float) -> None:
        self.key, self.client, self.timeout = key, client, timeout

    async def search(self, query: str, retrieved_at: str) -> Found:
        body = await self._get({"engine": "google_shopping", "q": query, "gl": "in", "hl": "en", "google_domain": "google.co.in", "api_key": self.key})
        error = body.get("error")
        if error and "hasn't returned any results" not in str(error):
            raise ProviderFailure("provider_error", "The price search service could not run this search.")
        offers, dropped = [], 0
        for item in body.get("shopping_results") or []:
            offer = self._offer(item, retrieved_at)
            if offer is None:
                dropped += 1
            else:
                offers.append(offer)
        return Found(offers, dropped)

    async def _get(self, params: dict[str, str]) -> dict:
        """One retry for a dropped connection or a server error, inside one overall deadline."""
        try:
            async with asyncio.timeout(self.timeout):
                for attempt in (0, 1):
                    try:
                        res = await self.client.get(self.url, params=params)
                    except httpx.TimeoutException:
                        raise ProviderFailure("timeout", "The price search took too long.") from None
                    except httpx.TransportError:
                        if attempt:
                            raise ProviderFailure("provider_error", "The price search service cannot be reached.") from None
                        await asyncio.sleep(0.4)
                        continue
                    if res.status_code >= 500 and not attempt:
                        await asyncio.sleep(0.4)
                        continue
                    return self._read(res)
        except TimeoutError:
            raise ProviderFailure("timeout", "The price search took too long.") from None
        raise ProviderFailure("provider_error", "The price search service is not answering.")

    @staticmethod
    def _read(res: httpx.Response) -> dict:
        if res.status_code == 401:
            raise ProviderFailure("bad_credentials", "The price search key was refused.")
        if res.status_code == 429:
            raise ProviderFailure("quota_exhausted", "The price search plan has no searches left right now.")
        if res.status_code != 200:
            raise ProviderFailure("provider_error", f"The price search service answered {res.status_code}.")
        try:
            body = res.json()
        except ValueError:
            raise ProviderFailure("provider_error", "The price search answer could not be read.") from None
        if not isinstance(body, dict):
            raise ProviderFailure("provider_error", "The price search answer could not be read.")
        return body

    def _offer(self, item: Any, retrieved_at: str) -> Offer | None:
        """None unless the entry has a title, a real https link and a rupee price that agrees with itself."""
        if not isinstance(item, dict):
            return None
        title, link, price = item.get("title"), item.get("product_link") or item.get("link"), item.get("price")
        if not (isinstance(title, str) and title.strip() and isinstance(link, str) and isinstance(price, str)):
            return None
        parts = urlsplit(link)
        if parts.scheme != "https" or not parts.hostname:
            return None
        match = _RUPEES.match(price)
        if not match:
            return None
        amount = paise(match.group(1))
        stated = item.get("extracted_price")
        if amount <= 0 or not isinstance(stated, (int, float)) or abs(round(stated * 100) - amount) > 1:
            return None
        text = f"{title} {item.get('second_hand_condition') or ''}"
        condition = "REFURBISHED" if _REFURBISHED.search(text) else "USED" if _USED.search(text) else "NEW"
        status, charge = delivery(item.get("delivery"))
        extras = [str(e) for e in item.get("extensions") or []] if isinstance(item.get("extensions"), list) else []
        conditional = bool(_CONDITIONAL.search(" ".join([match.group(2), *extras])) or item.get("installment"))
        seller = item.get("source")
        return Offer(
            id=hashlib.sha256(f"{self.id}|{seller}|{title}|{amount}".encode()).hexdigest()[:20],
            source_id=self.id, title=title.strip()[:200], seller=seller.strip()[:80] if isinstance(seller, str) and seller.strip() else None,
            url=link, item_paise=amount, delivery_status=status, delivery_paise=charge, condition=condition,
            conditional_discount=conditional, retrieved_at=retrieved_at,
        )
