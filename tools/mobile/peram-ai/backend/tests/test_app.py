from __future__ import annotations

import ssl

import pytest

from peram.config import load
from peram.db import Database
from peram.schemas import Candidate, VisionResult
from peram.search import ProviderFailure
from peram.tls import ensure_certificate
from peram.vision import clean
from tests.conftest import JPEG_WITH_EXIF, photo_body, search_body


def candidate(**extra) -> Candidate:
    base = {"name": "Mixer", "brand": "", "model": "", "variant": "", "pack_size": "", "family": "electrical", "features": [], "confidence": "medium"}
    return Candidate(**{**base, **extra})


class FakeVision:
    id = "fake"

    def __init__(self, result=None, failure=None):
        self.result, self.failure, self.calls = result, failure, 0

    async def identify(self, images):
        self.calls += 1
        if self.failure:
            raise self.failure
        return self.result, 100, 20


def test_every_data_route_needs_a_paired_phone(make):
    client = make()
    assert client.get("/v1/health", headers={"Authorization": ""}).status_code == 200
    for header in ("", "Bearer wrong", "Basic abc"):
        h = {"Authorization": header}
        assert client.get("/v1/status", headers=h).status_code == 401
        assert client.post("/v1/search", json=search_body(), headers=h).status_code == 401
        assert client.post("/v1/identify", json=photo_body(), headers=h).status_code == 401
        assert client.delete("/v1/sessions/session-0001", headers=h).status_code == 401


def test_revoked_phone_is_cut_off_and_tokens_are_hashed(make, tmp_path):
    client = make()
    db = Database(tmp_path / "peram.db")
    token = client.headers["authorization"].split()[1]
    assert token not in (tmp_path / "peram.db").read_bytes().decode("latin-1")
    assert db.revoke(1)
    db.close()
    assert client.get("/v1/status").status_code == 401


def test_rate_limit(make):
    client = make(requests_per_minute=2)
    assert [client.get("/v1/status").status_code for _ in range(3)] == [200, 200, 429]


def test_status_shows_setup_without_secrets(make):
    res = make(search_provider="serpapi", serpapi_key="secret-key-value", vision_provider="anthropic").get("/v1/status")
    assert res.json()["search"]["ready"] is True
    assert res.json()["vision"]["ready"] is False
    assert "secret-key-value" not in res.text


def test_settings_repr_hides_keys(tmp_path):
    env = tmp_path / ".env"
    env.write_text("SERPAPI_API_KEY=secret-key-value\nPERAM_PORT=9000\n", encoding="utf-8")
    settings = load(env)
    assert settings.port == 9000
    assert "secret-key-value" not in repr(settings)


def test_photo_needs_consent_and_clean_metadata(make):
    vision = FakeVision(VisionResult(visible_text=[], candidates=[candidate()]))
    client = make(vision=vision)
    assert client.post("/v1/identify", json=photo_body(consent=False)).status_code == 422
    assert client.post("/v1/identify", json=photo_body(JPEG_WITH_EXIF)).status_code == 422
    assert client.post("/v1/identify", json=photo_body("bm90IGEganBlZw==")).status_code == 422
    assert vision.calls == 0
    assert client.post("/v1/identify", json=photo_body()).json()["candidates"][0]["name"] == "Mixer"


def test_photo_limits_and_honest_failures(make):
    vision = FakeVision(failure=ProviderFailure("declined", "The photo service declined this photo."))
    client = make(vision=vision, vision_per_session=1)
    assert client.post("/v1/identify", json=photo_body()).json()["status"] == "declined"
    assert client.post("/v1/identify", json=photo_body()).json()["status"] == "session_limit"
    assert vision.calls == 1


def test_photo_without_provider(make):
    assert make().post("/v1/identify", json=photo_body()).json()["status"] == "not_configured"


def test_model_output_is_checked_against_visible_text():
    result = clean(VisionResult(visible_text=["ACME", "HL 7756/00"], candidates=[
        candidate(brand="Acme", model="HL7756/00", features=["3 jars", "genuine leather", "price ₹500", "premium finish"]),
        candidate(brand="Philips", model="XX999"), candidate(name=" "), candidate(name="Fourth")]))
    first, second = result.candidates
    assert (first.brand, first.model, first.features) == ("Acme", "HL7756/00", ["3 jars"])
    assert (second.brand, second.model) == ("", "")


def test_large_bodies_are_refused(make):
    assert make().post("/v1/search", content=b"x" * 9_000_001).status_code == 413


def test_migrations_run_once(tmp_path):
    for _ in range(2):
        db = Database(tmp_path / "x.db")
        assert db.conn.execute("PRAGMA user_version").fetchone()[0] == 1
        db.close()


def test_certificate_is_kept_and_loads(tmp_path):
    cert, key, pin = ensure_certificate(tmp_path)
    assert ensure_certificate(tmp_path)[2] == pin and len(pin) == 64
    ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(cert, key)


@pytest.mark.live
def test_live_search():
    import asyncio
    import os

    import httpx

    from peram.search import SerpApiShopping

    settings = load()
    if os.environ.get("PERAM_LIVE_TEST") != "1" or not settings.serpapi_key:
        pytest.skip("needs PERAM_LIVE_TEST=1 and SERPAPI_API_KEY; uses one search from your plan")

    async def go():
        async with httpx.AsyncClient() as client:
            return await SerpApiShopping(settings.serpapi_key, client, 25).search("philips hl7756 mixer grinder", "2026-01-01T00:00:00+00:00")

    found = asyncio.run(go())
    assert found.offers and all(o.url.startswith("https://") for o in found.offers)
