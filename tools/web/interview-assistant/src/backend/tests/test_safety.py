"""Privacy, providers, access protection, storage and knowledge."""
import asyncio
import json
import sqlite3
import zipfile
from pathlib import Path

import httpx
import openai
import pytest
from conftest import configure, go_live, live_questions, new_interview, play, sample, state, wait
from fastapi.testclient import TestClient

from interview_assistant.ai import providers
from interview_assistant.ai.guardrails import is_accusation, quote_matches, scrub_text
from interview_assistant.ai.redaction import Redactor
from interview_assistant.ai.schemas import LiveQuestions, strict_schema


def data_dir(c) -> Path:
    return Path(c.get("/api/settings").json()["data_dir"])


# ---------- guardrails and redaction ----------

@pytest.mark.parametrize("text", ["The candidate is cheating", "Likely reading from a script", "Seems dishonest", "The candidate used ChatGPT for this", "Poor English", "He is nervous"])
def test_accusations_are_found(text):
    assert is_accusation(text)


@pytest.mark.parametrize("text", ["Built a fraud detection model", "The flow uses AI to classify cases", "Deployed using a script", "Read the replay ID from the database", "Uses Copilot actions in Agentforce", "Data fabric design"])
def test_normal_technical_text_stays(text):
    assert not is_accusation(text)


def test_scrub_keeps_the_other_sentences():
    assert scrub_text("Good depth. The candidate lied. Knows CDC.") == ("Good depth. Knows CDC.", 1)


def test_quotes_must_be_whole_words_in_the_source():
    assert quote_matches("we used “CDC”", "Then we used CDC, always") and not quote_matches("used CD", "we used CDC") and not quote_matches("", "x")


def test_redaction_is_reversible_and_keeps_technical_numbers():
    r = Redactor(True, ["Asha Example"], ["Contoso"])
    src = "Asha Example at Contoso, asha@example.com, +91 98765 43210, processed 10,000 records in 200 batches at 2026-12-01 [#12 10:00:30 candidate]"
    out = r.redact(src)
    assert not any(x in out for x in ("Asha", "Contoso", "asha@", "98765"))
    assert "10,000 records in 200 batches" in out and "[#12 10:00:30" in out
    assert r.restore(out) == src


def test_what_leaves_the_machine_is_redacted(client, ai):
    sid = new_interview(client, name="Asha Example")
    go_live(client, sid)
    play(client, sid, [{"speaker": "candidate", "text": "I am Asha, write to asha@example.com. I built the SAP integration with Change Data Capture.", "timestamp": "2026-12-01T10:00:00Z"}])
    sent = "".join(r.user + r.system for r in ai.requests)
    assert ai.requests and "Asha" not in sent and "asha@" not in sent
    assert "Asha" in client.get(f"/api/interviews/{sid}/live").json()["transcript"][0]["text"]


# ---------- privacy gate ----------

def test_nothing_is_sent_before_it_is_allowed(client, ai):
    for change in ({"external_ai_acknowledged": False}, {"external_ai_acknowledged": True, "local_only": True}):
        configure(client, privacy=change)
        sid = new_interview(client)
        go_live(client, sid)
        play(client, sid, sample("01")["events"][:2])
        assert ai.requests == [] and state(client, sid)["engine"]["mode"] == "rules"


def test_local_only_for_one_interview(client, ai):
    sid = new_interview(client, local_only=True)
    go_live(client, sid)
    play(client, sid, sample("01")["events"][:2])
    assert ai.requests == []


def test_new_provider_needs_a_new_permission(client, ai):
    assert configure(client, ai={"provider": "anthropic"})["settings"]["privacy"]["external_ai_acknowledged"] is False


def test_keys_are_never_returned_or_stored_in_the_database(client):
    client.put("/api/keys/openai", json={"key": "sk-super-secret-value"})
    r = client.get("/api/settings")
    assert "super-secret" not in r.text and r.json()["keys"]["openai"]
    assert "super-secret" not in client.get("/api/diagnostics").text
    for f in data_dir(client).rglob("*"):
        if f.is_file():
            assert b"super-secret" not in f.read_bytes(), f
    client.delete("/api/keys/openai")
    assert not client.get("/api/settings").json()["keys"]["openai"]


# ---------- access protection ----------

def test_other_sites_and_hosts_are_blocked(client):
    assert client.get("/api/settings", headers={"origin": "https://evil.example"}).status_code == 403
    assert client.get("/api/settings", headers={"host": "evil.example"}).status_code == 403
    assert client.get("/api/settings", headers={"sec-fetch-site": "cross-site"}).status_code == 403
    assert client.get("/api/settings", headers={"origin": "http://127.0.0.1:4140", "host": "127.0.0.1:4140"}).status_code == 200
    assert client.post("/api/shutdown", headers={"origin": "http://127.0.0.1:4140"}).status_code == 403


def test_websocket_from_another_site_is_refused(client):
    sid = new_interview(client)
    for path in (f"/ws/interviews/{sid}", f"/ws/ingest/{sid}"):
        with pytest.raises(Exception):
            with client.websocket_connect(path, headers={"origin": "https://evil.example"}) as ws:
                ws.receive_text()


def test_wrong_ids_and_input_are_clean_errors(client):
    sid = new_interview(client)
    assert client.get("/api/interviews/nope/live").status_code == 404
    assert client.patch(f"/api/interviews/{sid}", json={"status": "finalized"}).status_code == 422
    assert client.patch(f"/api/interviews/{sid}", json={"probing_level": 9}).status_code == 422
    assert client.get(f"/api/interviews/{sid}/search", params={"q": '" OR * NEAR('}).status_code == 200
    assert client.post(f"/api/interviews/{sid}/transcript/import", files={"file": ("x.json", b"{bad")}).status_code == 422


# ---------- providers ----------

SCHEMA = strict_schema(LiveQuestions)


def request(**kw):
    return providers.LLMRequest("sys", "user", SCHEMA, "live_questions", "m", False, 5, **kw)


def openai_with(handler):
    p = providers.OpenAIProvider("OpenAI", "k")
    p.client = openai.AsyncOpenAI(api_key="k", max_retries=0, http_client=httpx.AsyncClient(transport=httpx.MockTransport(handler)))
    return p


def chat(content, finish="stop", **message):
    return httpx.Response(200, json={"id": "1", "object": "chat.completion", "created": 1, "model": "m", "choices": [{"index": 0, "finish_reason": finish, "message": {"role": "assistant", "content": content, **message}}],
                                     "usage": {"prompt_tokens": 100, "completion_tokens": 20, "total_tokens": 120, "prompt_tokens_details": {"cached_tokens": 80}}})


def test_openai_request_and_usage():
    seen = {}

    def handler(req):
        seen.update(json.loads(req.content))
        return chat(json.dumps(live_questions()))

    res = asyncio.run(openai_with(handler).complete(request()))
    assert seen["response_format"]["json_schema"]["strict"] and seen["reasoning_effort"] == "low"
    assert (res.input_tokens, res.cached_tokens, res.output_tokens) == (100, 80, 20)
    LiveQuestions.model_validate(res.data)


def test_model_without_reasoning_is_retried_without_it():
    calls = []

    def handler(req):
        body = json.loads(req.content)
        calls.append(body)
        return httpx.Response(400, json={"error": {"message": "Unsupported parameter: reasoning_effort"}}) if "reasoning_effort" in body else chat("{}")

    asyncio.run(openai_with(handler).complete(request()))
    assert len(calls) == 2


@pytest.mark.parametrize("response,retryable,text", [
    (httpx.Response(401, json={"error": {"message": "bad"}}), False, "rejected the API key"),
    (httpx.Response(429, headers={"retry-after": "7"}, json={"error": {"message": "slow"}}), True, "rate limit"),
    (httpx.Response(429, json={"error": {"message": "x", "code": "insufficient_quota"}}), False, "quota"),
    (httpx.Response(503, json={"error": {"message": "down"}}), True, "503"),
    (chat("not json"), True, "valid JSON"), (chat("{}", finish="length"), False, "output limit"), (chat(None, refusal="no"), False, "declined"),
])
def test_provider_errors_are_classified(response, retryable, text):
    with pytest.raises(providers.ProviderError, match=text) as e:
        asyncio.run(openai_with(lambda _r: response).complete(request()))
    assert e.value.retryable is retryable


def test_claude_request_shape():
    import anthropic
    import httpx2  # the Anthropic SDK's own HTTP library

    seen = {}

    def handler(req):
        seen.update(json.loads(req.content))
        return httpx2.Response(200, json={"id": "m", "type": "message", "role": "assistant", "model": "m", "stop_reason": "end_turn", "stop_sequence": None,
                                         "content": [{"type": "text", "text": "{\"ok\": true}"}], "usage": {"input_tokens": 10, "output_tokens": 5, "cache_read_input_tokens": 90, "cache_creation_input_tokens": 0}})

    p = providers.AnthropicProvider("k")
    p.client = anthropic.AsyncAnthropic(api_key="k", max_retries=0, http_client=httpx2.AsyncClient(transport=httpx2.MockTransport(handler)))
    res = asyncio.run(p.complete(request()))
    assert res.data == {"ok": True} and res.input_tokens == 100 and res.cached_tokens == 90
    assert seen["output_config"]["format"]["type"] == "json_schema" and "temperature" not in seen


def test_schemas_are_strict_for_every_task():
    from interview_assistant.ai import schemas

    def walk(n):
        if isinstance(n, dict):
            if n.get("type") == "object":
                assert n["additionalProperties"] is False and set(n["required"]) == set(n["properties"])
            for v in n.values():
                walk(v)
        elif isinstance(n, list):
            for v in n:
                walk(v)

    for name in ("LiveQuestions", "LiveEvidence", "SummaryOut", "ResumeOut", "JobOut", "PreparationOut", "CompetencyOut", "ReportOut", "ExplainOut", "QuestionOut"):
        walk(strict_schema(getattr(schemas, name)))


def test_malformed_model_answer_is_retried_then_falls_back(client, ai):
    ai.answers["live_questions"] = {"nonsense": 1}
    sid = new_interview(client)
    go_live(client, sid)
    play(client, sid, sample("01")["events"][:2])
    assert len(ai.of("live_questions")) == 2 and state(client, sid)["engine"]["mode"] == "rules"


# ---------- storage ----------

def test_delete_removes_everything(client):
    sid = new_interview(client)
    cid = client.get(f"/api/interviews/{sid}").json()["session"]["candidate_id"]
    client.post(f"/api/candidates/{cid}/resume", files={"file": ("r.txt", b"Salesforce developer, Apex. 5 years of experience")})
    play(client, sid, sample("01")["events"], analyse=False)
    client.post(f"/api/interviews/{sid}/lifecycle/start")
    q = state(client, sid)["questions"][0]["id"]
    client.post(f"/api/questions/{q}/feedback/give", json={"verdict": "useful", "comment": "Asha said so", "lesson": "Ask for numbers"})
    assert client.delete(f"/api/interviews/{sid}").status_code == 200
    con = sqlite3.connect(data_dir(client) / "interview-assistant.db")
    tables = [t for (t,) in con.execute("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE '%fts%'")]
    for t in tables:
        cols = [c[1] for c in con.execute(f"PRAGMA table_info({t})")]
        for col, v in (("session_id", sid), ("candidate_id", cid)):
            if col in cols:
                assert con.execute(f"SELECT COUNT(*) FROM {t} WHERE {col}=?", (v,)).fetchone()[0] == 0, t
    assert con.execute("SELECT comment, lesson FROM feedback_history").fetchall() == [("", "Ask for numbers")]
    assert con.execute("SELECT COUNT(*) FROM transcript_fts WHERE transcript_fts MATCH 'idempotency'").fetchone()[0] == 0
    con.close()
    assert not [f for f in (data_dir(client) / "attachments").rglob("*") if f.is_file()]


def test_retention_deletes_only_old_finished_interviews(client):
    from interview_assistant.db import tx
    from interview_assistant.models import InterviewSession
    from interview_assistant.services.sessions import purge_expired

    old, fresh, open_ = new_interview(client), new_interview(client), new_interview(client)
    with tx() as s:
        for i, st, end in ((old, "finalized", "2020-01-01T00:00:00.000Z"), (fresh, "review", None), (open_, "live", "2020-01-01T00:00:00.000Z")):
            r = s.get(InterviewSession, i)
            r.status, r.ended_at = st, end
    with tx() as s:
        assert purge_expired(s, 0) == 0 and purge_expired(s, 30) == 1
        assert s.get(InterviewSession, old) is None and s.get(InterviewSession, open_)


def test_backup_and_restore(client):
    from interview_assistant.main import app
    from interview_assistant.services import backup

    keep = new_interview(client, name="Kept Person")
    path = Path(client.post("/api/backup").json()["path"])
    gone = new_interview(client, name="Later Person")
    client.__exit__(None, None, None)
    safety = backup.restore(path)
    assert safety.is_file() and safety != path
    with TestClient(app) as again:
        assert [i["id"] for i in again.get("/api/interviews").json()] == [keep]
    assert gone
    client.__enter__()


def test_foreign_or_unsafe_backup_is_refused(client, tmp_path):
    from interview_assistant.services import backup

    bad = tmp_path / "bad.zip"
    with zipfile.ZipFile(bad, "w") as z:
        z.writestr("other.txt", "x")
    with pytest.raises(ValueError):
        backup.restore(bad)
    with zipfile.ZipFile(bad, "w") as z:
        z.writestr("manifest.json", '{"app":"interview-assistant"}')
        z.writestr("interview-assistant.db", "x")
        z.writestr("../evil.txt", "x")
    with pytest.raises(ValueError, match="unsafe"):
        backup.restore(bad)


def test_migration_matches_the_models(client):
    from alembic.autogenerate import compare_metadata
    from alembic.migration import MigrationContext

    from interview_assistant import db
    from interview_assistant.models import Base

    with db._engine.connect() as con:
        ctx = MigrationContext.configure(con, opts={"include_object": lambda _o, name, kind, *_: not (kind == "table" and "fts" in name)})
        assert compare_metadata(ctx, Base.metadata) == []


# ---------- knowledge ----------

DOC = "Change events are stored in the event bus for a limited retention window. A subscriber can replay events that are still in the window."


def add_doc(c, **kw):
    return c.post("/api/knowledge", data={"title": "Event retention", "kind": "official", "source_url": "https://developer.salesforce.com/docs/x", "release": "Winter 27", "content": DOC, **kw})


def test_official_documents_need_an_official_address(client):
    assert add_doc(client).status_code == 201
    for url in ("", "https://example.com/x", "https://salesforce.com.evil.example/x"):
        assert add_doc(client, source_url=url).status_code == 422


def test_explanation_only_cites_real_passages(client, ai):
    doc = add_doc(client).json()["id"]
    base = {"verdict": "partly_correct", "explanation": "Events expire.", "opposing_view": "", "verified": True, "recommended_check": "", "platform_facts": [], "recommendations": [], "ai_analysis": []}
    from interview_assistant.ai.schemas import ExplainOut
    fields = {k: base.get(k, "") for k in ExplainOut.model_fields if k != "sources"}

    def answer(src):
        out = {}
        for k, f in ExplainOut.model_fields.items():
            ann = str(f.annotation)
            out[k] = src if k == "sources" else True if "bool" in ann else [] if "list" in ann else fields.get(k) or "x"
        import typing
        for k, f in ExplainOut.model_fields.items():
            if typing.get_origin(f.annotation) is typing.Literal:
                out[k] = typing.get_args(f.annotation)[0]
        return out

    ai.answers["explain"] = answer([{"document_id": doc, "quote": "stored in the event bus for a limited retention window"}, {"document_id": "made-up", "quote": "x y z"}])
    r = client.post("/api/explain", json={"statement": "Change events are kept forever on the event bus"}).json()
    assert r["verified"] is True and len(r["sources"]) == 1
    ai.answers["explain"] = answer([{"document_id": doc, "quote": "kept for exactly ninety days"}])
    r = client.post("/api/explain", json={"statement": "Change events are kept for ninety days on the event bus"}).json()
    assert r["verified"] is False and r["sources"] == []


def test_bank_and_role_edits_survive_a_restart(client):
    from interview_assistant.main import app

    b = next(x for x in client.get("/api/banks").json() if x["key"] == "sap-bidirectional")
    data = {**b["data"], "name": "My SAP questions"}
    data.pop("key", None)
    assert client.put("/api/banks/sap-bidirectional", json=data).status_code == 200
    client.__exit__(None, None, None)
    with TestClient(app) as again:
        assert next(x for x in again.get("/api/banks").json() if x["key"] == "sap-bidirectional")["name"] == "My SAP questions"
        again.post("/api/banks/sap-bidirectional/reset")
        assert next(x for x in again.get("/api/banks").json() if x["key"] == "sap-bidirectional")["name"] != "My SAP questions"
    client.__enter__()


def test_diagnostics_reports_healthy_storage(client):
    d = client.get("/api/diagnostics").json()
    assert d["database"]["check"] == "ok" and d["database"]["journal"] == "wal" and wait(lambda: d["log"])
