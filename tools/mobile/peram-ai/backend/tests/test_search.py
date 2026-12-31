"""All provider answers here are SYNTHETIC."""
from __future__ import annotations

import asyncio
import logging

import httpx
import pytest

from peram.app import quiet_http_logs
from peram.search import Found, ProviderFailure, SerpApiShopping, delivery
from tests.conftest import SESSION, search_body

GOOD = {"title": "Acme Mixer 750 W", "product_link": "https://www.google.co.in/search?ibp=oshop&prds=1", "source": "Example Store", "price": "₹3,499.00", "extracted_price": 3499.0, "delivery": "Free delivery"}
KEY = "secret-key-value"


def provider(handler, timeout: float = 2.0) -> SerpApiShopping:
    return SerpApiShopping(KEY, httpx.AsyncClient(transport=httpx.MockTransport(handler), timeout=timeout), timeout)


def run(handler, timeout: float = 2.0) -> Found:
    return asyncio.run(provider(handler, timeout).search("acme mixer", "2026-12-31T00:00:00+00:00"))


def answer(*items) -> Found:
    return run(lambda _: httpx.Response(200, json={"shopping_results": list(items)}))


def test_offer_keeps_source_link_and_integer_paise():
    offer = answer(GOOD).offers[0]
    assert (offer.item_paise, offer.seller, offer.url) == (349900, "Example Store", GOOD["product_link"])
    assert (offer.delivery_status, offer.condition) == ("INCLUDED", "NEW")


@pytest.mark.parametrize("change", [
    {"product_link": None}, {"product_link": "javascript:alert(1)"}, {"product_link": "http://plain.test/x"},
    {"price": "$34.99", "extracted_price": 34.99}, {"price": None}, {"price": "₹0", "extracted_price": 0},
    {"extracted_price": 349.0}, {"extracted_price": None}, {"title": ""},
])
def test_entries_without_a_real_rupee_price_and_link_are_dropped(change):
    found = answer({**GOOD, **change})
    assert (found.offers, found.dropped) == ([], 1)


@pytest.mark.parametrize(("text", "expected"), [
    ("Free delivery", ("INCLUDED", None)), ("Free next-day delivery", ("INCLUDED", None)), ("+ ₹49.00 delivery", ("AMOUNT", 4900)),
    ("Delivery by Fri", ("UNKNOWN", None)), ("Free delivery on orders over ₹499", ("UNKNOWN", None)), (None, ("UNKNOWN", None)),
])
def test_delivery_is_never_guessed(text, expected):
    assert delivery(text) == expected


def test_used_and_conditional_prices_are_marked():
    assert answer({**GOOD, "title": "Acme Mixer (Refurbished)"}).offers[0].condition == "REFURBISHED"
    assert answer({**GOOD, "second_hand_condition": "used"}).offers[0].condition == "USED"
    assert answer({**GOOD, "price": "₹3,499.00/mo"}).offers[0].conditional_discount
    assert answer({**GOOD, "extensions": ["₹500 off with exchange"]}).offers[0].conditional_discount


@pytest.mark.parametrize(("code", "status"), [(401, "bad_credentials"), (429, "quota_exhausted"), (403, "provider_error"), (500, "provider_error")])
def test_provider_errors_have_a_plain_status(code, status):
    with pytest.raises(ProviderFailure) as e:
        run(lambda _: httpx.Response(code))
    assert e.value.status == status


def test_one_retry_after_a_server_error():
    calls = []

    def handler(_):
        calls.append(1)
        return httpx.Response(503) if len(calls) == 1 else httpx.Response(200, json={"shopping_results": [GOOD]})

    assert len(run(handler).offers) == 1
    assert len(calls) == 2


def test_slow_provider_times_out():
    async def handler(_):
        await asyncio.sleep(5)

    with pytest.raises(ProviderFailure) as e:
        run(handler, timeout=0.1)
    assert e.value.status == "timeout"


def test_key_and_query_stay_out_of_logs(caplog):
    quiet_http_logs()
    caplog.set_level(logging.INFO)
    answer(GOOD)
    with pytest.raises(ProviderFailure):
        run(lambda _: httpx.Response(500))
    assert KEY not in caplog.text and "acme" not in caplog.text


class Fake:
    id = "fake"

    def __init__(self, failure: ProviderFailure | None = None) -> None:
        self.calls: list[str] = []
        self.failure = failure

    async def search(self, query, retrieved_at):
        self.calls.append(query)
        if self.failure:
            raise self.failure
        return answer_sync(retrieved_at)


def answer_sync(retrieved_at):
    offer = provider(lambda _: None)._offer(GOOD, retrieved_at)
    return Found([offer], 0)


def test_results_echo_session_and_revision_and_are_cached(make):
    fake = Fake()
    client = make(search=fake)
    first = client.post("/v1/search", json=search_body()).json()
    second = client.post("/v1/search", json=search_body(revision=4, queries=["ACME  mixer"])).json()
    assert (first["session_id"], first["revision"], first["cached"]) == (SESSION, 3, False)
    assert (second["revision"], second["cached"]) == (4, True)
    assert first["offers"][0]["retrieved_at"] == second["offers"][0]["retrieved_at"]
    assert len(fake.calls) == 1


def test_session_and_month_limits_stop_calls(make):
    fake = Fake()
    client = make(search=fake, search_per_session=2, search_per_month=3)

    def status(session, query):
        return client.post("/v1/search", json=search_body(session_id=session, queries=[query])).json()["sources"][0]["status"]

    assert [status(SESSION, q) for q in ("one", "two", "three")] == ["ok", "ok", "session_limit"]
    assert [status("session-0002", q) for q in ("four", "five")] == ["ok", "budget_limit"]
    assert len(fake.calls) == 3


def test_two_queries_cannot_slip_past_the_limit(make):
    fake = Fake()
    client = make(search=fake, search_per_session=1)
    reply = client.post("/v1/search", json=search_body(queries=["one one", "two two"])).json()
    assert [x["status"] for x in reply["sources"]] == ["ok", "session_limit"]
    assert len(reply["offers"]) == 1


def test_failure_is_reported_and_not_cached(make):
    fake = Fake(ProviderFailure("timeout", "The price search took too long."))
    client = make(search=fake)
    for _ in range(2):
        reply = client.post("/v1/search", json=search_body()).json()
        assert (reply["offers"], reply["sources"][0]["status"]) == ([], "timeout")
    assert len(fake.calls) == 2


@pytest.mark.parametrize(("chosen", "status"), [("none", "not_configured"), ("serpapi", "missing_credentials")])
def test_missing_setup_is_an_honest_empty_answer(make, chosen, status):
    reply = make(search_provider=chosen).post("/v1/search", json=search_body()).json()
    assert reply["offers"] == []
    assert reply["sources"][0]["status"] == status


@pytest.mark.parametrize("extra", [{"seller_quote": 850000}, {"budget": 5000}, {"location": "Thanjavur"}])
def test_quote_budget_and_location_are_refused(make, extra):
    res = make(search=Fake()).post("/v1/search", json=search_body(**extra))
    assert res.status_code == 422
    assert "850000" not in res.text


def test_deleting_a_session_removes_its_results(make):
    fake = Fake()
    client = make(search=fake)
    client.post("/v1/search", json=search_body())
    assert client.delete(f"/v1/sessions/{SESSION}").status_code == 204
    db = client.app.state.db
    assert db.conn.execute("SELECT COUNT(*) FROM search_cache").fetchone()[0] == 0
    assert db.conn.execute("SELECT COUNT(*) FROM usage WHERE session_id IS NOT NULL").fetchone()[0] == 0
    assert db.count("search") == 1
