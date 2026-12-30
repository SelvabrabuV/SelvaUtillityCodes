"""Candidates, interviews, transcript, live controls, claims and scoring."""
from __future__ import annotations

from typing import Any, Literal

from fastapi import APIRouter, Body, File, Form, HTTPException, UploadFile
from pydantic import BaseModel, Field
from sqlalchemy import or_, select, text
from starlette.concurrency import run_in_threadpool

from ..ai import engine, rules
from ..ai.guardrails import is_accusation
from ..db import search_transcript, tx
from ..ingest import adapters, parsers, runner
from ..models import (
    Answer, Candidate, CandidateClaim, CandidateProject, CompetencyDefinition, ConsistencyCheck, EvidenceNote, FeedbackHistory, FollowUpPlan,
    InterviewSession, JobDescription, Question, Resume, RoleProfile, TranscriptEvent, TranscriptRevision, TranscriptSource, now, uid,
)
from ..services import analysis, documents, hub, preferences, scoring, sessions, settings, transcript

r = APIRouter(prefix="/api")


def need(s, model, key, session_id: str | None = None):
    row = s.get(model, key)
    if row is None or (session_id is not None and row.session_id != session_id):
        raise HTTPException(404, "Not found")
    return row


def patch(row, data: dict, allowed: set[str]) -> None:
    bad = set(data) - allowed
    if bad:
        raise HTTPException(422, f"These fields cannot be changed: {', '.join(sorted(bad))}")
    for k, v in data.items():
        setattr(row, k, v)


# ---------- candidates ----------

class CandidateIn(BaseModel):
    name: str = Field(min_length=1, max_length=200)
    total_experience: str = ""
    salesforce_experience: str = ""
    cloud_experience: str = ""
    industry_experience: str = ""
    certifications: list[str] = []
    technologies: list[str] = []
    responsibilities: list[str] = []
    notes: str = ""


class ProjectIn(BaseModel):
    name: str = ""
    business_problem: str = ""
    technology_landscape: str = ""
    candidate_responsibility: str = ""
    implementation_scope: str = ""
    architecture_decisions: str = ""
    claimed_achievements: str = ""
    validation_questions: list[str] = []
    missing_details: list[str] = []
    verification_status: Literal["unverified", "supported", "partly_supported", "not_supported"] = "unverified"


class InterviewIn(BaseModel):
    role_key: str
    round: str = "L1"
    applied_role: str = ""
    expected_seniority: str = ""
    interview_date: str = ""
    interview_panel: str = ""
    planned_minutes: int = Field(60, ge=5, le=480)
    interviewer_instructions: str = ""
    local_only: bool = False


class NewInterview(InterviewIn):
    candidate: CandidateIn


@r.get("/interviews")
async def list_interviews(q: str = "", status: str = ""):
    with tx() as s:
        stmt = select(InterviewSession).join(Candidate).order_by(InterviewSession.created_at.desc())
        if status:
            stmt = stmt.where(InterviewSession.status == status)
        if q:
            stmt = stmt.where(or_(Candidate.name.ilike(f"%{q}%"), InterviewSession.applied_role.ilike(f"%{q}%")))
        out = []
        for x in s.scalars(stmt.limit(500)):
            m = scoring.matrix(s, x.id)
            out.append({k: v for k, v in sessions.session_dict(s, x).items() if k in (
                "id", "candidate_id", "candidate_name", "round", "applied_role", "role_name", "role_key", "status", "interview_date", "decision", "decision_label", "elapsed", "planned_minutes", "created_at")}
                | {"weighted": m["weighted"], "coverage_percent": m["coverage_percent"], "core": {i["key"]: i["rating"] for i in m["rows"] if i["category"] == "core" and i["state"] == "assessed"}})
        return out


@r.get("/history")
async def history():
    """Looking back over finished interviews: outcomes, coverage and own question habits."""
    rows = [x for x in await list_interviews() if x["status"] in ("review", "finalized")]
    with tx() as s:
        names = {d.key: d.name for d in s.scalars(select(CompetencyDefinition).where(CompetencyDefinition.category == "core").order_by(CompetencyDefinition.position))}
        fb = [dict(x._mapping) for x in s.execute(text("SELECT verdict, COUNT(*) AS n FROM feedback_history GROUP BY verdict ORDER BY n DESC"))]
        asked = [dict(x._mapping) for x in s.execute(text("SELECT competency, COUNT(*) AS n FROM questions WHERE asked_at IS NOT NULL GROUP BY competency ORDER BY n DESC"))]
    outcomes: dict[str, int] = {}
    for x in rows:
        outcomes[x["decision_label"] or "Not selected"] = outcomes.get(x["decision_label"] or "Not selected", 0) + 1
    comp = [{"key": k, "name": n, "assessed": sum(k in x["core"] for x in rows), "of": len(rows)} for k, n in names.items()]
    return {"interviews": len(rows), "outcomes": outcomes, "competencies": comp, "feedback": fb, "questions_by_competency": asked}


@r.post("/interviews", status_code=201)
async def create_interview(body: NewInterview):
    with tx() as s:
        need(s, RoleProfile, body.role_key)
        cand = Candidate(id=uid(), **body.candidate.model_dump())
        s.add(cand)
        s.flush()
        sess = InterviewSession(id=uid(), candidate_id=cand.id, **body.model_dump(exclude={"candidate"}))
        s.add(sess)
        return {"id": sess.id, "candidate_id": cand.id}


@r.get("/interviews/{sid}")
async def get_interview(sid: str):
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        cand = s.get(Candidate, sess.candidate_id)
        jd = s.get(JobDescription, sess.job_description_id) if sess.job_description_id else None
        return {
            "session": sessions.session_dict(s, sess), "candidate": cand.to_dict(), "job": jd.to_dict() if jd else None,
            "projects": [p.to_dict() for p in s.scalars(select(CandidateProject).where(CandidateProject.candidate_id == cand.id).order_by(CandidateProject.position))],
            "resumes": [x.to_dict("file_path") for x in s.scalars(select(Resume).where(Resume.candidate_id == cand.id).order_by(Resume.created_at.desc()))],
        }


@r.patch("/interviews/{sid}")
async def update_interview(sid: str, data: dict[str, Any] = Body()):
    allowed = set(InterviewIn.model_fields) | {"interviewer_notes", "decision", "decision_notes", "probing_level", "difficulty", "topic_override", "skipped_topics"}
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        if sess.status == "finalized":
            raise HTTPException(409, "This interview is finalized. Reopen it to make changes.")
        clean = InterviewIn.model_validate({**{k: getattr(sess, k) for k in InterviewIn.model_fields}, **{k: v for k, v in data.items() if k in InterviewIn.model_fields}}).model_dump()
        need(s, RoleProfile, clean["role_key"])
        if "decision" in data and data["decision"] not in ("", *sessions.OUTCOMES):
            raise HTTPException(422, "Unknown outcome")
        for k, top in (("probing_level", 6), ("difficulty", 5)):
            if k in data and not (isinstance(data[k], int) and 1 <= data[k] <= top):
                raise HTTPException(422, f"{k} must be between 1 and {top}")
        patch(sess, {k: clean.get(k, v) for k, v in data.items()}, allowed)
        if "decision" in data:
            sess.decided_at = now() if data["decision"] else None
    engine.publish_state(sid)
    return {"ok": True}


@r.delete("/interviews/{sid}")
async def delete_interview(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
    await runner.stop_session(sid, deactivate=True)
    await engine.drop(sid)
    with tx() as s:
        sessions.delete_session(s, sid)
    return {"ok": True}


@r.patch("/candidates/{cid}")
async def update_candidate(cid: str, body: CandidateIn):
    with tx() as s:
        patch(need(s, Candidate, cid), body.model_dump(), set(CandidateIn.model_fields))
    return {"ok": True}


@r.post("/candidates/{cid}/resume")
async def add_resume(cid: str, file: UploadFile | None = File(None), pasted: str = Form("")):
    try:
        if file is not None:
            data = await file.read(documents.MAX_BYTES + 1)
            name = file.filename or "resume.txt"
            content = await run_in_threadpool(documents.extract, name, data)
        elif pasted.strip():
            name, data, content = "pasted.txt", pasted.encode(), pasted.strip()
        else:
            raise HTTPException(422, "Choose a file or paste the resume text.")
    except documents.BadDocument as e:
        raise HTTPException(422, str(e)) from e
    with tx() as s:
        need(s, Candidate, cid)
        path, digest = documents.store(cid, name, data)
        s.add(Resume(id=uid(), candidate_id=cid, filename=name, file_path=path, sha256=digest, content=content))
    return await analysis.analyse_resume(cid)


@r.post("/candidates/{cid}/projects", status_code=201)
async def add_project(cid: str, body: ProjectIn):
    with tx() as s:
        need(s, Candidate, cid)
        n = len(s.scalars(select(CandidateProject.id).where(CandidateProject.candidate_id == cid)).all())
        p = CandidateProject(id=uid(), candidate_id=cid, position=n, **body.model_dump())
        s.add(p)
        return {"id": p.id}


@r.put("/projects/{pid}")
async def update_project(pid: str, body: ProjectIn):
    with tx() as s:
        patch(need(s, CandidateProject, pid), body.model_dump(), set(ProjectIn.model_fields))
    return {"ok": True}


@r.delete("/projects/{pid}")
async def delete_project(pid: str):
    with tx() as s:
        s.delete(need(s, CandidateProject, pid))
    return {"ok": True}


@r.post("/interviews/{sid}/job")
async def set_job(sid: str, file: UploadFile | None = File(None), pasted: str = Form("")):
    try:
        content = await run_in_threadpool(documents.extract, file.filename or "", await file.read(documents.MAX_BYTES + 1)) if file is not None else pasted.strip()
    except documents.BadDocument as e:
        raise HTTPException(422, str(e)) from e
    if not content:
        raise HTTPException(422, "Choose a file or paste the job description.")
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        jd = JobDescription(id=uid(), filename=(file.filename or "") if file else "", content=content, title="")
        s.add(jd)
        s.flush()
        sess.job_description_id = jd.id
        jid = jd.id
    return {"notice": await analysis.analyse_job(jid)}


@r.post("/interviews/{sid}/prepare")
async def prepare(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
    return await analysis.prepare(sid)


# ---------- lifecycle and live state ----------

@r.post("/interviews/{sid}/lifecycle/{action}")
async def lifecycle(sid: str, action: Literal["start", "pause", "resume", "end", "finalize", "reopen"]):
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        try:
            sessions.transition(sess, action)
        except sessions.Conflict as e:
            raise HTTPException(409, str(e)) from e
        ids = [x.id for x in s.scalars(select(TranscriptSource).where(TranscriptSource.session_id == sid, TranscriptSource.active.is_(True)))]
        # The opening questions from the preparation become the first suggestions.
        has_q = s.scalar(select(Question.id).where(Question.session_id == sid).limit(1))
    if action in ("start", "resume"):
        for i in ids:
            runner.start(i)
        if not has_q:
            with tx() as s:
                engine._add_questions(s, sid, engine._bank_questions(s, sid, ""), None, engine.KINDS)
    elif action in ("pause", "end"):
        await runner.stop_session(sid, deactivate=action == "end")
    if action == "end" and settings.get().analysis.auto:
        engine.engine_for(sid).start("end")
    engine.publish_state(sid)
    return {"ok": True}


@r.get("/interviews/{sid}/live")
async def live(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
        state = sessions.live_state(s, sid)
        lines = transcript.listing(s, sid)
    state["engine"] = engine.engines[sid].status() if sid in engine.engines else engine.idle_status(sid)
    return {"state": state, "transcript": lines}


@r.post("/interviews/{sid}/consent/{given}")
async def consent(sid: str, given: bool):
    with tx() as s:
        need(s, InterviewSession, sid).consent_confirmed_at = now() if given else None
    if not given:
        await runner.stop_session(sid, deactivate=True)
    engine.publish_state(sid)
    return {"ok": True}


# ---------- transcript ----------

class SourceIn(BaseModel):
    kind: Literal["smeargle_db", "smeargle_rest", "rest", "websocket", "file"]
    url: str = ""
    path: str = ""
    smeargle_session_id: str = ""


@r.get("/transcription/smeargle")
async def smeargle_list():
    try:
        return {"sessions": await run_in_threadpool(adapters.smeargle_sessions, settings.get().transcription.smeargle_db_path), "error": ""}
    except adapters.SourceError as e:
        return {"sessions": [], "error": str(e)}


@r.post("/interviews/{sid}/sources", status_code=201)
async def add_source(sid: str, body: SourceIn):
    t = settings.get().transcription
    cfg = {
        "smeargle_db": {"path": body.path or t.smeargle_db_path, "smeargle_session_id": body.smeargle_session_id},
        "smeargle_rest": {"url": body.url or t.smeargle_url, "smeargle_session_id": body.smeargle_session_id},
        "rest": {"url": body.url}, "websocket": {"url": body.url}, "file": {"path": body.path.strip().strip('"')},
    }[body.kind]
    try:
        if body.kind in ("rest", "websocket", "smeargle_rest"):
            adapters._require_local(cfg["url"], ("ws", "wss") if body.kind == "websocket" else ("http", "https"))
    except ValueError as e:
        raise HTTPException(422, str(e)) from e
    if body.kind == "file" and not cfg["path"]:
        raise HTTPException(422, "Enter the path of the transcript file.")
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        if not sess.consent_confirmed_at:
            raise HTTPException(409, "Confirm that all participants agreed to the transcription first.")
        if sess.status == "finalized":
            raise HTTPException(409, "This interview is finalized.")
        src = transcript.add_source(s, sid, body.kind, cfg, active=True)
        source_id, live_now = src.id, sess.status == "live"
        if not live_now:
            src.status = "waiting"
    if live_now:
        runner.start(source_id)
    engine.publish_state(sid)
    return {"id": source_id}


@r.delete("/interviews/{sid}/sources/{source_id}")
async def stop_source(sid: str, source_id: str):
    with tx() as s:
        src = need(s, TranscriptSource, source_id, sid)
        src.active, src.status = False, "stopped"
    await runner.stop(source_id)
    engine.publish_state(sid)
    return {"ok": True}


@r.post("/interviews/{sid}/transcript/events")
async def push_events(sid: str, events: list[transcript.IncomingEvent] = Body(max_length=2000)):
    """For other local tools and for typing lines by hand."""
    with tx() as s:
        need(s, InterviewSession, sid)
    return {"changed": runner.store(sid, events)}


@r.post("/interviews/{sid}/transcript/import")
async def import_transcript(sid: str, file: UploadFile | None = File(None), pasted: str = Form("")):
    name, data = (file.filename or "transcript.txt", await file.read(documents.MAX_BYTES + 1)) if file is not None else ("pasted.txt", pasted.encode())
    if len(data) > documents.MAX_BYTES:
        raise HTTPException(422, "The file is larger than 20 MB.")
    try:
        events = await run_in_threadpool(parsers.parse, name, data)
    except documents.BadDocument as e:
        raise HTTPException(422, str(e)) from e
    if not events:
        raise HTTPException(422, "No transcript lines were found.")
    # Ids follow the content, so importing the same file twice adds nothing.
    seen: dict[str, int] = {}
    for e in events:
        k = f"{e.speaker_label}|{e.speaker}|{e.text}"
        seen[k] = seen.get(k, 0) + 1
        if not e.event_id or e.event_id.startswith("line-"):
            e.event_id = transcript.stable_id(sid, "import", k, seen[k])
    with tx() as s:
        need(s, InterviewSession, sid)
        src = transcript.add_source(s, sid, "import" if file is not None else "paste", {"name": name}, active=False)
        source_id = src.id
    changed = runner.store(sid, events, source_id, analyse=False)
    engine.publish_state(sid)
    return {"lines": len(events), "changed": changed, "labels": sorted({e.speaker_label for e in events if e.speaker_label})}


class LinePatch(BaseModel):
    text: str | None = None
    speaker: Literal["interviewer", "interviewer2", "candidate", "unknown"] | None = None
    apply_to_label: bool = False
    bookmarked: bool | None = None


@r.patch("/interviews/{sid}/transcript/{pk}")
async def patch_line(sid: str, pk: int, body: LinePatch):
    with tx() as s:
        try:
            rows = transcript.correct(s, sid, pk, **body.model_dump())
        except LookupError as e:
            raise HTTPException(404, str(e)) from e
        out = [x.to_dict() for x in rows]
        live_now = s.get(InterviewSession, sid).status == "live"
    hub.publish(sid, "transcript", out)
    if body.speaker == "candidate" and live_now:
        engine.engine_for(sid).on_events(rows)
    engine.publish_state(sid)
    return {"changed": len(out)}


class LabelMap(BaseModel):
    label: str = Field(min_length=1)
    speaker: Literal["interviewer", "interviewer2", "candidate", "unknown"]


@r.post("/interviews/{sid}/speakers")
async def map_label(sid: str, body: LabelMap):
    with tx() as s:
        row = s.scalar(select(TranscriptEvent).where(TranscriptEvent.session_id == sid, TranscriptEvent.speaker_label == body.label).limit(1))
        if row is None:
            raise HTTPException(404, "No line has this speaker name")
        pk = row.id
    return await patch_line(sid, pk, LinePatch(speaker=body.speaker, apply_to_label=True))


@r.get("/interviews/{sid}/transcript/{pk}/revisions")
async def revisions(sid: str, pk: int):
    with tx() as s:
        need(s, TranscriptEvent, pk, sid)
        return [x.to_dict() for x in s.scalars(select(TranscriptRevision).where(TranscriptRevision.event_pk == pk).order_by(TranscriptRevision.id))]


@r.get("/interviews/{sid}/search")
async def search(sid: str, q: str):
    with tx() as s:
        need(s, InterviewSession, sid)
        return {"ids": search_transcript(s, sid, q, 500, typed=True)}


# ---------- analysis and questions ----------

@r.post("/interviews/{sid}/analyse/{mode}")
async def analyse(sid: str, mode: Literal["fast", "deep"]):
    with tx() as s:
        need(s, InterviewSession, sid)
    engine.engine_for(sid).start("manual", deep=mode == "deep")
    engine.publish_state(sid)
    return {"ok": True}


@r.post("/interviews/{sid}/generate/{action}")
async def generate(sid: str, action: str, slot: str = "recommended"):
    if action not in engine.REQUESTS:
        raise HTTPException(404, "Unknown control")
    with tx() as s:
        need(s, InterviewSession, sid)
    try:
        return (await engine.generate(sid, action, slot)).to_dict()
    except sessions.Conflict as e:
        raise HTTPException(409, str(e)) from e


class ManualQuestion(BaseModel):
    question: str = Field(min_length=3)
    competency: str = ""


@r.post("/interviews/{sid}/questions", status_code=201)
async def manual_question(sid: str, body: ManualQuestion):
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        q = Question(id=uid(), session_id=sid, kind="manual", origin="manual", status="asked", question=body.question, competency=body.competency,
                     topic=sess.current_topic, asked_at=now(), asked_ingest_no=sess.ingest_counter)
        s.add(q)
        sess.current_question_id = q.id
    engine.publish_state(sid)
    return {"id": q.id}


@r.post("/questions/{qid}/{action}")
async def question_action(qid: str, action: Literal["ask", "skip", "save_l2", "resolve", "skip_topic"]):
    with tx() as s:
        q = need(s, Question, qid)
        sess = s.get(InterviewSession, q.session_id)
        sid, rerun, refill = sess.id, False, ()
        if action == "ask":
            q.status, q.asked_at, q.asked_ingest_no = "asked", now(), sess.ingest_counter
            sess.current_question_id = q.id
        elif action == "resolve":
            q.status = "resolved"
            for f in s.scalars(select(FollowUpPlan).where(FollowUpPlan.question_id == qid)):
                f.status = "resolved"
            if sess.current_question_id == qid:
                sess.current_question_id = None
        else:
            was_shown = q.status == "suggested"
            if action == "save_l2":
                q.status = "saved_l2"
                if not s.scalar(select(FollowUpPlan.id).where(FollowUpPlan.question_id == qid)):
                    s.add(FollowUpPlan(id=uid(), session_id=sid, question_id=qid, kind="l2", item=q.question, reason=q.reason, competency=q.competency))
            else:
                q.status = "skipped"
            if action == "skip_topic":
                topic = q.topic if q.topic in {t["key"] for t in rules.topics()} else sess.topic_override or sess.current_topic
                if topic and topic not in sess.skipped_topics:
                    sess.skipped_topics = [*sess.skipped_topics, topic]
                if topic in (sess.current_topic, sess.topic_override):
                    sess.current_topic = sess.topic_override = ""
                rerun = True
            if was_shown and q.kind in engine.KINDS:
                refill = (q.kind,)
        s.flush()
        if refill:  # keep three suggestions on screen
            engine._add_questions(s, sid, engine._bank_questions(s, sid, "", refill), None, refill)
    if rerun:
        engine.engine_for(sid).start("skip_topic")
    engine.publish_state(sid)
    return {"ok": True}


class Feedback(BaseModel):
    verdict: str
    comment: str = ""
    lesson: str = Field("", max_length=400)


@r.post("/questions/{qid}/feedback/give")
async def question_feedback(qid: str, body: Feedback):
    if body.verdict not in preferences.VERDICTS:
        raise HTTPException(422, "Unknown feedback")
    with tx() as s:
        q = need(s, Question, qid)
        sid = q.session_id
        s.add(FeedbackHistory(id=uid(), session_id=sid, target_kind="question", target_id=qid, verdict=body.verdict, comment=body.comment,
                              lesson=body.lesson, bank_ref=q.bank_ref, competency=q.competency, topic=q.topic, difficulty=q.difficulty))
        shown = q.status == "suggested"
        kind = q.kind
        if shown and body.verdict in preferences.NEGATIVE:
            q.status = "rejected"
            s.flush()
            if kind in engine.KINDS:
                engine._add_questions(s, sid, engine._bank_questions(s, sid, "", (kind,)), None, (kind,))
    if shown and body.verdict in ("too_easy", "too_difficult"):
        try:
            await engine.generate(sid, "harder" if body.verdict == "too_easy" else "easier", kind)
        except sessions.Conflict:
            pass
    engine.publish_state(sid)
    return {"ok": True}


class AnswerPatch(BaseModel):
    interviewer_classification: Literal["", "correct_detailed", "correct_incomplete", "questionable", "incorrect", "generic", "off_question", "needs_context", "insufficient_evidence"] = ""
    interviewer_comment: str = ""
    lesson: str = Field("", max_length=400)


@r.patch("/answers/{aid}")
async def correct_answer(aid: str, body: AnswerPatch):
    with tx() as s:
        a = need(s, Answer, aid)
        a.interviewer_classification, a.interviewer_comment = body.interviewer_classification, body.interviewer_comment
        s.add(FeedbackHistory(id=uid(), session_id=a.session_id, target_kind="answer", target_id=aid, verdict="corrected", comment=body.interviewer_comment,
                              lesson=body.lesson, competency=a.competency, topic=a.topic))
        sid = a.session_id
    engine.publish_state(sid)
    return {"ok": True}


# ---------- claims, checks, notes, follow-ups ----------

class ClaimIn(BaseModel):
    statement: str = Field(min_length=3)
    project: str = ""
    topic: str = ""
    event_pk: int | None = None
    ownership: Literal["personal", "team", "unclear"] = "unclear"


@r.post("/interviews/{sid}/claims", status_code=201)
async def add_claim(sid: str, body: ClaimIn):
    with tx() as s:
        sess = need(s, InterviewSession, sid)
        e = need(s, TranscriptEvent, body.event_pk, sid) if body.event_pk else None
        sess.claim_counter += 1
        s.add(CandidateClaim(id=uid(), session_id=sid, ref=f"C{sess.claim_counter:03d}", origin="manual", quote=e.text if e else "", timestamp=e.timestamp if e else "", **body.model_dump()))
    engine.publish_state(sid)
    return {"ok": True}


@r.patch("/claims/{cid}")
async def patch_claim(cid: str, data: dict[str, Any] = Body()):
    options = {"verification_status": ("unverified", "supported", "partly_supported", "not_supported", "needs_clarification"),
               "resolution_status": ("open", "resolved"), "ownership": ("personal", "team", "unclear")}
    for k, allowed in options.items():
        if k in data and data[k] not in allowed:
            raise HTTPException(422, f"Unknown value for {k}")
    with tx() as s:
        c = need(s, CandidateClaim, cid)
        patch(c, data, {"statement", "project", "topic", "clarification", *options})
        sid = c.session_id
    engine.publish_state(sid)
    return {"ok": True}


class CheckPatch(BaseModel):
    status: Literal["open", "clarified", "not_a_conflict", "unresolved"]
    candidate_clarification: str = ""


@r.patch("/checks/{cid}")
async def patch_check(cid: str, body: CheckPatch):
    with tx() as s:
        c = need(s, ConsistencyCheck, cid)
        c.status, c.candidate_clarification = body.status, body.candidate_clarification
        for i in (c.claim_a_id, c.claim_b_id):
            claim = s.get(CandidateClaim, i) if i else None
            if claim and body.status in ("clarified", "not_a_conflict"):
                claim.clarification, claim.resolution_status = body.candidate_clarification, "resolved"
                if claim.verification_status == "needs_clarification":
                    claim.verification_status = "unverified"
        sid = c.session_id
    engine.publish_state(sid)
    return {"ok": True}


class NoteIn(BaseModel):
    kind: Literal["note", "strength", "gap", "ownership"] = "note"
    text: str = ""
    event_pk: int | None = None
    competency: str = ""


@r.post("/interviews/{sid}/evidence", status_code=201)
async def add_note(sid: str, body: NoteIn):
    with tx() as s:
        need(s, InterviewSession, sid)
        e = need(s, TranscriptEvent, body.event_pk, sid) if body.event_pk else None
        if not e and not body.text.strip():
            raise HTTPException(422, "Write a note or choose a transcript line.")
        s.add(EvidenceNote(id=uid(), session_id=sid, origin="interviewer", quote=e.text if e else "", timestamp=e.timestamp if e else now(), status="accepted", **body.model_dump()))
        if e:
            e.bookmarked = True
            hub.publish(sid, "transcript", [e.to_dict()])
    engine.publish_state(sid)
    return {"ok": True}


@r.patch("/evidence/{eid}")
async def patch_note(eid: str, data: dict[str, Any] = Body()):
    if data.get("status", "open") not in ("open", "accepted", "dismissed"):
        raise HTTPException(422, "Unknown status")
    with tx() as s:
        n = need(s, EvidenceNote, eid)
        patch(n, data, {"status", "text", "competency", "kind"} if n.kind != "observation" else {"status"})
        sid = n.session_id
    engine.publish_state(sid)
    return {"ok": True}


class FollowUpIn(BaseModel):
    item: str = Field(min_length=3)
    kind: Literal["pending", "l2"] = "pending"
    reason: str = ""
    competency: str = ""


@r.post("/interviews/{sid}/follow-ups", status_code=201)
async def add_follow_up(sid: str, body: FollowUpIn):
    with tx() as s:
        need(s, InterviewSession, sid)
        s.add(FollowUpPlan(id=uid(), session_id=sid, **body.model_dump()))
    engine.publish_state(sid)
    return {"ok": True}


@r.patch("/follow-ups/{fid}")
async def patch_follow_up(fid: str, data: dict[str, Any] = Body()):
    if data.get("status", "open") not in ("open", "resolved", "dropped") or data.get("kind", "l2") not in ("pending", "l2"):
        raise HTTPException(422, "Unknown value")
    with tx() as s:
        f = need(s, FollowUpPlan, fid)
        patch(f, data, {"status", "kind", "item", "reason"})
        sid = f.session_id
    engine.publish_state(sid)
    return {"ok": True}


# ---------- scoring ----------

@r.get("/interviews/{sid}/scores")
async def scores(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
        return scoring.matrix(s, sid)


class ScoreIn(BaseModel):
    rating: float | None = None
    comments: str = ""
    approved: bool = False


@r.put("/interviews/{sid}/scores/{key}")
async def set_score(sid: str, key: str, body: ScoreIn):
    if not scoring.valid_rating(body.rating):
        raise HTTPException(422, "Ratings go from 1 to 5 in half points.")
    if body.approved and body.rating is None:
        raise HTTPException(422, "Choose a rating before you approve it.")
    if is_accusation(body.comments):
        raise HTTPException(422, "Rating comments go into recruitment feedback, so describe the technical evidence only. Keep other remarks in your notes.")
    with tx() as s:
        if need(s, InterviewSession, sid).status == "finalized":
            raise HTTPException(409, "This interview is finalized.")
        need(s, CompetencyDefinition, key)
        row = scoring.get_or_create(s, sid, key)
        row.rating, row.comments, row.approved = body.rating, body.comments, body.approved
        out = scoring.matrix(s, sid) if s.flush() is None else None
    engine.publish_state(sid)
    return out


@r.post("/interviews/{sid}/scores/suggest")
async def suggest(sid: str):
    with tx() as s:
        need(s, InterviewSession, sid)
    notice = await analysis.suggest_ratings(sid)
    with tx() as s:
        return scoring.matrix(s, sid) | {"notice": notice}


class ExplainIn(BaseModel):
    statement: str = Field(min_length=5, max_length=4000)
    session_id: str | None = None


@r.post("/explain")
async def explain(body: ExplainIn):
    return await analysis.explain(body.session_id, body.statement)
