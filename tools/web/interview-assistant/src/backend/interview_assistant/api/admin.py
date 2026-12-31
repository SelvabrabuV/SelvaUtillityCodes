"""Reports, exports, templates, question banks, knowledge, settings and diagnostics."""
from __future__ import annotations

import re
from collections import deque
from pathlib import Path
from typing import Any, Literal

from fastapi import APIRouter, Body, File, Form, HTTPException, UploadFile
from fastapi.responses import FileResponse
from pydantic import BaseModel, Field
from sqlalchemy import func, select, text
from starlette.concurrency import run_in_threadpool

from .. import secrets_store
from ..ai import providers, rules
from ..ai.gateway import PROMPT_DIR, availability
from ..ai.guardrails import is_accusation
from ..config import APP_VERSION, AppSettings, data_dir, db_path
from ..db import tx
from ..models import (
    AIAnalysisResult, AssessmentReport, CompetencyDefinition, ExcelTemplate, FeedbackHistory, InterviewSession, KBDocument, ModelUsage, PromptVersion,
    QuestionBank, RoleProfile, TranscriptSource, now, uid,
)
from ..services import backup, documents, excel, export, kb, preferences, report, seed, sessions, settings
from .interviews import need

r = APIRouter(prefix="/api")


# ---------- report ----------

def _bundle(s, sid: str) -> dict:
    row = report.latest(s, sid)
    return {"report": row.to_dict() if row else None, "facts": report.facts(s, sid)}


@r.get("/interviews/{sid}/report")
async def get_report(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
        return _bundle(s, sid)


@r.post("/interviews/{sid}/report/generate")
async def generate_report(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
    await report.generate(sid)
    with tx() as s:
        return _bundle(s, sid)


@r.put("/reports/{rid}")
async def edit_report(rid: str, data: dict[str, str] = Body()):
    if set(data) - set(report.TEXT_FIELDS):
        raise HTTPException(422, "Only the written sections can be edited.")
    if any(is_accusation(data.get(k, "")) for k in ("portal_feedback", "l2_handover")):
        raise HTTPException(422, "Recruitment feedback must describe technical evidence, not suspected conduct. Please reword it.")
    with tx() as s:
        row = need(s, AssessmentReport, rid)
        row.data, row.edited = {**row.data, **data}, True
    return {"ok": True}


@r.get("/interviews/{sid}/export")
async def export_file(sid: str, fmt: Literal["xlsx", "docx", "pdf", "md", "json", "txt"], variant: Literal["full", "portal", "internal", "l2"] = "full"):
    with tx() as s:
        need(s, InterviewSession, sid)
        b = _bundle(s, sid)
        if b["report"] is None:
            raise HTTPException(409, "Generate the assessment first.")
    path = await run_in_threadpool(export.write, b["facts"], b["report"]["data"], variant, fmt)
    return FileResponse(path, filename=path.name)


@r.get("/interviews/{sid}/export/workbook")
async def export_workbook(sid: str, template_id: str):
    with tx() as s:
        need(s, InterviewSession, sid)
        t = need(s, ExcelTemplate, template_id)
        b = _bundle(s, sid)
        tpl, mapping, name = Path(t.file_path), t.mapping, t.name
    if not tpl.is_file():
        raise HTTPException(409, "The stored template file is missing. Import it again.")
    out = export.out_path(b["facts"], "SFDC Assessment Matrix", tpl.suffix.lstrip("."))
    narrative = b["report"]["data"] if b["report"] else {}
    problems = await run_in_threadpool(excel.fill, tpl, mapping, b["facts"], narrative, out)
    headers = {"X-Interview-Assistant-Warnings": re.sub(r"[^\x20-\x7e]", "?", " | ".join(problems))} if problems else {}
    return FileResponse(out, filename=out.name, headers=headers | {"X-Interview-Assistant-Template": re.sub(r"[^\x20-\x7e]", "?", name)})


# ---------- excel templates ----------

@r.get("/templates")
async def templates():
    with tx() as s:
        return {"templates": [t.to_dict("file_path") for t in s.scalars(select(ExcelTemplate).order_by(ExcelTemplate.created_at.desc()))], "values": excel.VALUES}


@r.post("/templates", status_code=201)
async def add_template(file: UploadFile = File()):
    data = await file.read(documents.MAX_BYTES + 1)
    if len(data) > documents.MAX_BYTES:
        raise HTTPException(422, "The file is larger than 20 MB.")
    try:
        path, digest, mapping, warnings = await run_in_threadpool(excel.import_template, file.filename or "", data)
    except ValueError as e:
        raise HTTPException(422, str(e)) from e
    with tx() as s:
        t = ExcelTemplate(id=uid(), name=file.filename, file_path=str(path), sha256=digest, mapping=mapping, warnings=warnings)
        s.add(t)
        return t.to_dict("file_path")


@r.put("/templates/{tid}")
async def update_template(tid: str, data: dict[str, Any] = Body()):
    ref = re.compile(r"[A-Z]{1,3}[1-9]\d{0,6}")
    m = data.get("mapping")
    if m is not None and not (isinstance(m.get("rows"), list) and all(ref.fullmatch(str(c.get("cell", ""))) and c.get("value") in excel.VALUES for c in m.get("cells", []))):
        raise HTTPException(422, "Each mapped cell needs an address such as B12 and a known value.")
    with tx() as s:
        t = need(s, ExcelTemplate, tid)
        if m is not None:
            t.mapping = {**t.mapping, **m}
        if data.get("name"):
            t.name = str(data["name"])
    return {"ok": True}


@r.delete("/templates/{tid}")
async def delete_template(tid: str):
    with tx() as s:
        t = need(s, ExcelTemplate, tid)
        others = s.scalar(select(func.count()).select_from(ExcelTemplate).where(ExcelTemplate.file_path == t.file_path))
        if others == 1:
            Path(t.file_path).unlink(missing_ok=True)
        s.delete(t)
    return {"ok": True}


# ---------- roles, competencies, banks ----------

@r.get("/reference")
async def reference():
    with tx() as s:
        return {
            "roles": [x.to_dict() for x in s.scalars(select(RoleProfile))],
            "competencies": [x.to_dict() for x in s.scalars(select(CompetencyDefinition).order_by(CompetencyDefinition.position))],
            "topics": [{k: t[k] for k in ("key", "name", "competency")} for t in rules.topics()], "outcomes": sessions.OUTCOMES,
        }


class RoleIn(BaseModel):
    name: str = Field(min_length=1)
    description: str = ""
    expectations: list[str] = []
    weights: dict[str, float] = {}
    question_banks: list[str] = []


@r.put("/roles/{key}")
async def save_role(key: str, body: RoleIn):
    if not re.fullmatch(r"[a-z0-9-]{2,60}", key):
        raise HTTPException(422, "Use lowercase letters, digits and dashes for the role key.")
    with tx() as s:
        keys = {k for (k,) in s.execute(select(CompetencyDefinition.key))}
        if set(body.weights) - keys or any(not 0 <= w <= 100 for w in body.weights.values()):
            raise HTTPException(422, "Weights need a known competency and a value from 0 to 100.")
        row = s.get(RoleProfile, key) or RoleProfile(key=key)
        for k, v in body.model_dump().items():
            setattr(row, k, v)
        row.customized = True
        s.add(row)
    return {"ok": True}


@r.post("/roles/{key}/reset")
async def reset_role(key: str):
    with tx() as s:
        need(s, RoleProfile, key).customized = False
        s.flush()
        seed.seed(s)
    return {"ok": True}


@r.get("/banks")
async def banks():
    with tx() as s:
        return [b.to_dict() for b in s.scalars(select(QuestionBank).order_by(QuestionBank.name))]


class Branch(BaseModel):
    id: str = Field(pattern=r"^[a-z0-9-]{1,60}$")
    level: int = Field(1, ge=1, le=6)
    diff: int = Field(3, ge=1, le=5)
    comp: str = "platform"
    kind: Literal["technical", "behavioral"] = "technical"
    min: float = Field(4, gt=0, le=60)
    q: str = Field(min_length=3)
    strong: list[str] = []
    weak: list[str] = []
    then: str = ""
    when: list[str] = []
    verify: bool = False


class BankIn(BaseModel):
    name: str = Field(min_length=1)
    topics: list[str] = []
    initial: str = ""
    not_sufficient: list[str] = []
    branches: list[Branch] = []


@r.put("/banks/{key}")
async def save_bank(key: str, body: BankIn):
    if not re.fullmatch(r"[a-z0-9-]{2,80}", key):
        raise HTTPException(422, "Use lowercase letters, digits and dashes for the bank key.")
    ids = [b.id for b in body.branches]
    if len(ids) != len(set(ids)):
        raise HTTPException(422, "Every question in a bank needs its own id.")
    with tx() as s:
        row = s.get(QuestionBank, key) or QuestionBank(key=key, enabled=True)
        row.name, row.customized, row.data = body.name, True, {"key": key, **body.model_dump()}
        s.add(row)
    return {"ok": True}


@r.patch("/banks/{key}")
async def bank_flags(key: str, data: dict[str, bool] = Body()):
    with tx() as s:
        b = need(s, QuestionBank, key)
        for k in ("enabled", "favorite"):
            if k in data:
                setattr(b, k, data[k])
    return {"ok": True}


@r.post("/banks/{key}/reset")
async def reset_bank(key: str):
    if key not in seed.builtin_banks():
        raise HTTPException(409, "Only built-in banks can be reset.")
    with tx() as s:
        need(s, QuestionBank, key).customized = False
        s.flush()
        seed.seed(s)
    return {"ok": True}


# ---------- knowledge ----------

@r.get("/knowledge")
async def knowledge(q: str = ""):
    with tx() as s:
        docs = [d.to_dict("content") | {"chars": len(d.content)} for d in s.scalars(select(KBDocument).order_by(KBDocument.title))]
        return {"documents": docs, "kinds": kb.KINDS, "matches": kb.search(s, q, 12) if q else []}


@r.post("/knowledge", status_code=201)
async def add_knowledge(title: str = Form(min_length=1), kind: str = Form("personal"), source_url: str = Form(""), release: str = Form(""), content: str = Form(""), file: UploadFile | None = File(None)):
    try:
        body = await run_in_threadpool(documents.extract, file.filename or "", await file.read(documents.MAX_BYTES + 1)) if file is not None else content.strip()
        if not body:
            raise HTTPException(422, "Add a file or paste the text.")
        with tx() as s:
            d = kb.save(s, KBDocument(id=uid(), title=title.strip(), kind=kind, source_url=source_url.strip(), release=release.strip(), content=body, last_verified_at=now()))
            return d.to_dict("content")
    except ValueError as e:
        raise HTTPException(422, str(e)) from e


@r.get("/knowledge/{did}")
async def read_knowledge(did: str):
    with tx() as s:
        return need(s, KBDocument, did).to_dict()


@r.post("/knowledge/{did}/verified")
async def mark_verified(did: str, release: str = Body("", embed=True)):
    with tx() as s:
        d = need(s, KBDocument, did)
        d.last_verified_at, d.release = now(), release or d.release
    return {"ok": True}


@r.delete("/knowledge/{did}")
async def delete_knowledge(did: str):
    with tx() as s:
        need(s, KBDocument, did)
        kb.delete(s, did)
    return {"ok": True}


# ---------- preferences ----------

@r.get("/preferences")
async def get_preferences():
    with tx() as s:
        return {"labels": preferences.KEYS, "values": preferences.get_all(s), "lessons": [f.to_dict() for f in preferences.lessons(s, 100)]}


@r.put("/preferences")
async def put_preferences(data: dict[str, str] = Body()):
    from ..models import InterviewerPreference

    if set(data) - set(preferences.KEYS):
        raise HTTPException(422, "Unknown preference")
    with tx() as s:
        for k, v in data.items():
            s.merge(InterviewerPreference(key=k, value=v))
    return {"ok": True}


@r.delete("/preferences/lessons/{fid}")
async def delete_lesson(fid: str):
    with tx() as s:
        need(s, FeedbackHistory, fid).lesson = ""
    return {"ok": True}


# ---------- settings ----------

@r.get("/settings")
async def get_settings():
    cfg = settings.get()
    ok, reason = availability()
    cat = providers.catalogue()
    return {
        "settings": cfg.model_dump(), "providers": cat["providers"], "prices": cat.get("prices", {}),
        "keys": {p: secrets_store.key_source(p) for p in secrets_store.ENV_VARS},
        "active": {"usable": ok, "reason": reason, "external": providers.is_external(cfg.ai), "provider": cfg.ai.provider, "label": cat["providers"][cfg.ai.provider]["label"],
                   "fast_model": providers.model_for(cfg.ai, False), "deep_model": providers.model_for(cfg.ai, True)},
        "data_dir": str(data_dir()), "version": APP_VERSION,
    }


@r.put("/settings")
async def put_settings(body: AppSettings):
    if body.ai.provider not in providers.catalogue()["providers"]:
        raise HTTPException(422, "Unknown AI provider")
    if body.ai.provider != settings.get().ai.provider or body.ai.custom_base_url != settings.get().ai.custom_base_url:
        # A different recipient needs a new decision.
        if providers.is_external(body.ai) and body.privacy.external_ai_acknowledged == settings.get().privacy.external_ai_acknowledged:
            body.privacy.external_ai_acknowledged = False
    settings.save(body)
    return await get_settings()


@r.put("/keys/{provider}")
async def put_key(provider: str, key: str = Body(embed=True, min_length=8)):
    try:
        secrets_store.set_key(provider, key)
    except ValueError as e:
        raise HTTPException(404, str(e)) from e
    except Exception as e:
        raise HTTPException(500, "Windows Credential Manager did not accept the key.") from e
    return {"source": secrets_store.key_source(provider)}


@r.delete("/keys/{provider}")
async def delete_key(provider: str):
    secrets_store.delete_key(provider)
    return {"source": secrets_store.key_source(provider)}


@r.post("/settings/test-ai")
async def test_ai():
    """One tiny request without interview content."""
    cfg = settings.get()
    if cfg.ai.provider == "rules":
        return {"ok": True, "detail": "Offline rules need no connection."}
    try:
        p = providers.make_provider(cfg.ai)
        schema = {"type": "object", "properties": {"ok": {"type": "boolean"}}, "required": ["ok"], "additionalProperties": False}
        res = await p.complete(providers.LLMRequest("Reply with the requested JSON.", "Set ok to true.", schema, "ping", providers.model_for(cfg.ai, False), False, 30, 1000))
        return {"ok": bool(res.data.get("ok")), "detail": f"{providers.model_for(cfg.ai, False)} answered."}
    except providers.ProviderError as e:
        return {"ok": False, "detail": str(e)}


@r.get("/prompts")
async def prompts():
    with tx() as s:
        versions = dict(s.execute(select(PromptVersion.name, func.count()).group_by(PromptVersion.name)).all())
    return [{"name": f.stem, "content": f.read_text(encoding="utf-8"), "versions": versions.get(f.stem, 0)} for f in sorted(PROMPT_DIR.glob("*.md"))]


@r.put("/prompts/{name}")
async def save_prompt(name: str, content: str = Body(embed=True, min_length=20)):
    path = PROMPT_DIR / f"{name}.md"
    if not re.fullmatch(r"[a-z_]+", name) or not path.is_file():
        raise HTTPException(404, "Unknown prompt")
    path.write_text(content.replace("\r\n", "\n"), encoding="utf-8", newline="\n")
    return {"ok": True}


# ---------- data and diagnostics ----------

@r.post("/backup")
async def make_backup():
    path = await run_in_threadpool(backup.create)
    return {"path": str(path), "bytes": path.stat().st_size}


log_lines: deque[str] = deque(maxlen=300)


@r.get("/diagnostics")
async def diagnostics():
    with tx() as s:
        lat = [dict(x._mapping) for x in s.execute(text(
            "SELECT task, mode, COUNT(*) AS n, CAST(AVG(latency_ms) AS INT) AS avg_ms, MAX(latency_ms) AS max_ms FROM ai_analysis_results WHERE status='ok' GROUP BY task, mode ORDER BY task"))]
        status = dict(s.execute(select(AIAnalysisResult.status, func.count()).group_by(AIAnalysisResult.status)).all())
        errors = [x.to_dict("result") for x in s.scalars(select(AIAnalysisResult).where(AIAnalysisResult.status == "error").order_by(AIAnalysisResult.created_at.desc()).limit(10))]
        usage = [dict(x._mapping) for x in s.execute(
            select(ModelUsage.provider, ModelUsage.model, func.count().label("calls"), func.sum(ModelUsage.input_tokens).label("input"), func.sum(ModelUsage.cached_tokens).label("cached"),
                   func.sum(ModelUsage.output_tokens).label("output"), func.sum(ModelUsage.cost_usd).label("cost_usd")).group_by(ModelUsage.provider, ModelUsage.model))]
        srcs = [x.to_dict() for x in s.scalars(select(TranscriptSource).where(TranscriptSource.active.is_(True)))]
        integrity = s.execute(text("PRAGMA quick_check")).scalar()
        mode = s.execute(text("PRAGMA journal_mode")).scalar()
    return {"version": APP_VERSION, "database": {"path": str(db_path()), "bytes": db_path().stat().st_size, "check": integrity, "journal": mode},
            "latency": lat, "analysis_status": status, "errors": errors, "usage": usage, "sources": srcs, "log": list(log_lines)}
