from __future__ import annotations

import json
import shutil
import sys
import time
from pathlib import Path

import keyring
import pytest
from fastapi.testclient import TestClient
from keyring.backend import KeyringBackend

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "src" / "backend"))

from interview_assistant.ai import providers  # noqa: E402
from interview_assistant.ai.providers import LLMResult  # noqa: E402

SAMPLES = ROOT / "samples"


class MemoryKeyring(KeyringBackend):
    priority = 1

    def __init__(self):
        self.d = {}

    def get_password(self, s, u):
        return self.d.get((s, u))

    def set_password(self, s, u, p):
        self.d[(s, u)] = p

    def delete_password(self, s, u):
        self.d.pop((s, u), None)


@pytest.fixture(scope="session")
def migrated(tmp_path_factory):
    """One database, migrated and seeded once per worker. Tests start from a copy."""
    from interview_assistant.db import close_db, init_db, tx
    from interview_assistant.services import seed

    path = tmp_path_factory.mktemp("template")
    with pytest.MonkeyPatch.context() as m:
        m.setenv("INTERVIEW_ASSISTANT_DATA_DIR", str(path))
        init_db()
        with tx() as s:
            seed.seed(s)
        close_db()
    return path / "interview-assistant.db"


@pytest.fixture(autouse=True)
def isolated(tmp_path, monkeypatch, request):
    """No test touches the real data folder, credential store or environment keys."""
    monkeypatch.setenv("INTERVIEW_ASSISTANT_DATA_DIR", str(tmp_path / "data"))
    for v in ("OPENAI_API_KEY", "ANTHROPIC_API_KEY", "GEMINI_API_KEY", "INTERVIEW_ASSISTANT_CUSTOM_API_KEY"):
        monkeypatch.delenv(v, raising=False)
    monkeypatch.setattr(keyring.core, "_keyring_backend", MemoryKeyring())
    if "client" in request.fixturenames:
        (tmp_path / "data").mkdir()
        shutil.copy(request.getfixturevalue("migrated"), tmp_path / "data" / "interview-assistant.db")


@pytest.fixture
def client():
    from interview_assistant.main import app

    with TestClient(app) as c:
        yield c


def sample(name: str) -> dict:
    return json.loads(next(SAMPLES.glob(f"{name}*.json")).read_text(encoding="utf-8"))


def new_interview(c, role="technical-architect", name="Asha Example", **kw) -> str:
    res = c.post("/api/interviews", json={"candidate": {"name": name}, "role_key": role, **kw})
    assert res.status_code == 201, res.text
    return res.json()["id"]


def configure(c, **groups) -> dict:
    cfg = c.get("/api/settings").json()["settings"]
    for g, vals in groups.items():
        cfg[g].update(vals)
    res = c.put("/api/settings", json=cfg)
    assert res.status_code == 200, res.text
    return res.json()


def state(c, sid) -> dict:
    return c.get(f"/api/interviews/{sid}/live").json()["state"]


def wait(fn, timeout=8.0):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        v = fn()
        if v:
            return v
        time.sleep(0.03)
    raise AssertionError("condition was not reached in time")


def go_live(c, sid):
    assert c.post(f"/api/interviews/{sid}/lifecycle/start").status_code == 200


def play(c, sid, events, analyse=True):
    """Send a sample, then wait until the analysis has caught up."""
    assert c.post(f"/api/interviews/{sid}/transcript/events", json=events).status_code == 200
    if analyse:
        c.post(f"/api/interviews/{sid}/analyse/fast")
        wait(lambda: not state(c, sid)["engine"]["running"])


def question(text="How did your retry avoid a second customer in SAP?", line=1, quote="", **kw):
    return {
        "question": text, "reason": "Follows the answer.", "expected_answer": ["Idempotency key"], "common_incomplete": ["Retry three times"], "follow_up": "Where is the key kept?",
        "difficulty": 3, "level": 2, "competency": "recovery", "topic": "integration", "evidence": [{"line": line, "quote": quote}] if quote else [], "minutes": 4, "bank_ref": "", **kw}


def live_questions(**kw):
    return {
        "current_topic": "integration", "subtopic": "Synchronization", "answer_classification": "correct_incomplete", "classification_reason": "Covers ownership, not failure handling.",
        "competency": "integration", "correct_points": ["Field ownership"], "missing_points": ["Replay"], "technical_concerns": [], "architecture_considerations": [], "alternative_approaches": [],
        "evidence_references": [], "requires_documentation_check": False, "recommended_question": question(),
        "technical_probe": question("Which fields did the change event carry?"), "behavioral_probe": question("Which part of the mapping did you write yourself?"), **kw}


def live_evidence(**kw):
    return {"claims": [], "consistency_checks": [], "evidence": [], "observations": [], "knowledge_gaps": [], "pending_validation": [], **kw}


class FakeAI:
    """Stands in for a provider. `answers` maps a task to data, an exception or a function."""

    def __init__(self):
        self.answers = {"live_questions": live_questions(), "live_evidence": live_evidence(), "summary": {"summary": "Summary (#1)."}}
        self.requests = []
        self.delay = 0.0

    async def complete(self, req):
        import asyncio

        self.requests.append(req)
        if self.delay:
            await asyncio.sleep(self.delay)
        a = self.answers[req.schema_name]
        a = a(req) if callable(a) else a
        if isinstance(a, Exception):
            raise a
        return LLMResult(a, 1000, 200, 300)

    def of(self, task):
        return [r for r in self.requests if r.schema_name == task]


@pytest.fixture
def ai(client, monkeypatch):
    fake = FakeAI()
    monkeypatch.setattr(providers, "make_provider", lambda cfg: fake)
    client.put("/api/keys/openai", json={"key": "test-key-123456"})
    configure(client, ai={"provider": "openai", "max_attempts": 2}, privacy={"external_ai_acknowledged": True}, analysis={"debounce_seconds": 0.2, "min_answer_chars": 10})
    return fake
