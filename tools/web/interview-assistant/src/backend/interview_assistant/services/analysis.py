"""One-off analysis outside the live loop: resume, job description, preparation, ratings,
report narrative and explanations. Each has an offline fallback."""
from __future__ import annotations


from sqlalchemy import select

from ..ai import context, gateway, rules
from ..ai.engine import _bank_questions, verified
from ..ai.gateway import AIUnavailable
from ..ai.guardrails import norm, quote_matches, scrub_list, scrub_text
from ..ai.schemas import CompetencyOut, ExplainOut, JobOut, PreparationOut, ResumeOut
from ..db import tx
from ..models import (
    Candidate, CandidateClaim, CandidateProject, CompetencyDefinition, EvidenceNote, InterviewSession, JobDescription, KBDocument, RoleProfile,
    TranscriptEvent, uid,
)
from . import kb, scoring


async def analyse_resume(candidate_id: str) -> dict:
    """Fills empty profile fields and adds project claims. Never overwrites typed values."""
    with tx() as s:
        cand, text = s.get(Candidate, candidate_id), context.resume_text(s, candidate_id)
        name = cand.name
    if not text:
        raise ValueError("Upload or paste a resume first.")
    notice = ""
    try:
        ans = await gateway.run("resume", ResumeOut, context.block("resume", text[:60000]), candidate_name=name, trigger="resume", max_tokens=12000)
        data = ans.data.model_dump()
    except AIUnavailable as e:
        data, notice = rules.extract_resume(text), f"{e.reason} The resume was read with simple patterns; please check and complete it."
    with tx() as s:
        cand = s.get(Candidate, candidate_id)
        for f in ("total_experience", "salesforce_experience", "cloud_experience", "industry_experience"):
            if not getattr(cand, f) and data.get(f):
                setattr(cand, f, data[f][:500])
        for f in ("certifications", "technologies", "responsibilities"):
            setattr(cand, f, list(dict.fromkeys([*getattr(cand, f), *data.get(f, [])]))[:40])
        have = [p.name for p in s.scalars(select(CandidateProject).where(CandidateProject.candidate_id == candidate_id))]
        added = 0
        for p in data["projects"]:
            if p["name"] and not any(norm(p["name"]) == norm(h) for h in have):
                s.add(CandidateProject(id=uid(), candidate_id=candidate_id, position=len(have) + added, **p))
                added += 1
    return {"notice": notice, "projects_added": added}


async def analyse_job(job_id: str) -> str:
    with tx() as s:
        text = s.get(JobDescription, job_id).content
    notice = ""
    try:
        data = (await gateway.run("job_description", JobOut, context.block("job_description", text[:30000]), trigger="jd", max_tokens=3000)).data.model_dump()
    except AIUnavailable as e:
        data, notice = rules.extract_job(text), e.reason
    with tx() as s:
        jd = s.get(JobDescription, job_id)
        jd.requirements, jd.title = data["requirements"], jd.title or data["title"][:200]
    return notice


async def prepare(session_id: str) -> dict:
    with tx() as s:
        snap = context.build(s, session_id, after=0, recent_chars=1000)
    notice = ""
    try:
        ans = await gateway.run("preparation", PreparationOut, f"{snap.stable}\n\nPlanned minutes: {snap.session.planned_minutes}", session=snap.session,
                                candidate_name=snap.candidate.name, deep=True, trigger="prepare")
        prep = ans.data.model_dump()
        prep["claims_to_validate"] = scrub_list(prep["claims_to_validate"])
    except AIUnavailable as e:
        notice = e.reason
        with tx() as s:
            role = s.get(RoleProfile, snap.session.role_key)
            names = {d.key: d.name for d in s.scalars(select(CompetencyDefinition))}
            projects = list(s.scalars(select(CandidateProject).where(CandidateProject.candidate_id == snap.candidate.id).order_by(CandidateProject.position)))
            top = sorted((role.weights or {}).items(), key=lambda kv: -kv[1])[:5]
            openers = _bank_questions(s, session_id, " ".join(snap.candidate.technologies))
            m = snap.session.planned_minutes
            talk = max(10, m - 15)
            total = sum(w for _, w in top) or 1
            prep = {
                "focus_areas": [{"topic": names.get(k, k), "reason": f"Weight {w} for {role.name}.", "competency": k} for k, w in top],
                "claims_to_validate": [f"{p.name}: {q}" for p in projects[:4] for q in p.validation_questions[:1]] + [f"{p.name}: {d[0].lower() + d[1:]} not stated" for p in projects[:3] for d in p.missing_details],
                "agenda": [{"minutes": 5, "topic": "Introduction and consent"}] + [{"minutes": round(talk * w / total), "topic": names.get(k, k)} for k, w in top]
                + [{"minutes": 10, "topic": "Candidate questions and closing"}],
                "opening_questions": [{k: v for k, v in q.items() if k != "kind"} for q in openers],
            }
    prep["notice"] = notice
    with tx() as s:
        sess = s.get(InterviewSession, session_id)
        sess.preparation = prep
        if sess.status == "draft":
            sess.status = "ready"
    return prep


def full_record(s, session_id: str, limit_chars: int = 240_000) -> tuple[str, dict[int, TranscriptEvent]]:
    """Whole transcript plus register, for the final review."""
    events = list(s.scalars(select(TranscriptEvent).where(
        TranscriptEvent.session_id == session_id, TranscriptEvent.is_final.is_(True), TranscriptEvent.retracted.is_(False),
    ).order_by(TranscriptEvent.timestamp, TranscriptEvent.sequence)))
    text = "\n".join(context.line(e) for e in events)
    note = ""
    if len(text) > limit_chars:  # very long interview: keep start and end, the summary covers the middle
        text = text[: limit_chars // 2] + "\n[... middle left out, see running summary ...]\n" + text[-limit_chars // 2:]
        note = "The transcript was longer than one request allows; the middle was covered by the running summary and the claim list."
    sess = s.get(InterviewSession, session_id)
    claims = s.scalars(select(CandidateClaim).where(CandidateClaim.session_id == session_id).order_by(CandidateClaim.created_at))
    notes = s.scalars(select(EvidenceNote).where(EvidenceNote.session_id == session_id, EvidenceNote.status != "dismissed", EvidenceNote.kind != "observation"))
    parts = [
        context.block("running_summary", sess.rolling_summary), context.block("interviewer_notes", sess.interviewer_notes),
        context.block("claims", "\n".join(f"{c.ref} [{c.ownership}, {c.verification_status}] {c.statement} {c.clarification}" for c in claims)),
        context.block("evidence_notes", "\n".join(f"[{n.kind}, {n.competency or 'general'}, by {n.origin}] {n.text or n.quote}" for n in notes)),
        context.block("full_transcript", text), note,
    ]
    return "\n\n".join(p for p in parts if p), {e.ingest_no: e for e in events}


async def suggest_ratings(session_id: str) -> str:
    """Provisional suggestions. They count only after the interviewer approves them."""
    with tx() as s:
        snap = context.build(s, session_id, after=0, recent_chars=1000)
        record, lines = full_record(s, session_id)
        s.expunge_all()
    try:
        ans = await gateway.run("competency", CompetencyOut, f"{snap.stable}\n\n{record}", session=snap.session, candidate_name=snap.candidate.name,
                                deep=True, trigger="competency", max_tokens=12000)
    except AIUnavailable as e:
        return f"{e.reason} No ratings are suggested offline; rate from the evidence shown."
    with tx() as s:
        keys = {d.key for d in s.scalars(select(CompetencyDefinition))}
        for i in ans.data.items:
            if i.competency not in keys:
                continue
            ev = verified(i.evidence, lines)
            row = scoring.get_or_create(s, session_id, i.competency)
            row.suggested_rating = i.suggested_rating if ev else None  # no quote, no rating
            row.suggestion_reason = scrub_text(i.reason)[0] if ev else "Not enough verified evidence for a suggestion."
            row.positives, row.missing = scrub_list(i.positives), scrub_list(i.missing)
            row.additional_validation, row.evidence = scrub_list(i.additional_validation), ev
    return ""


async def explain(session_id: str | None, statement: str) -> dict:
    with tx() as s:
        hits = kb.search(s, statement, 8)
        docs = {h["doc_id"]: s.get(KBDocument, h["doc_id"]) for h in hits}
        sess = s.get(InterviewSession, session_id) if session_id else None
        name = s.get(Candidate, sess.candidate_id).name if sess else ""
        s.expunge_all()
    listing = [{"id": d.id, "title": d.title, "kind": d.kind, "source_url": d.source_url, "release": d.release, "last_verified_at": d.last_verified_at} for d in docs.values()]
    body = "\n\n".join(context.block(f"document id={h['doc_id']} kind={docs[h['doc_id']].kind} title={docs[h['doc_id']].title} release={docs[h['doc_id']].release}", h["body"]) for h in hits)
    try:
        ans = await gateway.run("explain", ExplainOut, f"{body}\n\n<request>\n{statement}\n</request>", session=sess, candidate_name=name, deep=True, trigger="explain", max_tokens=4000)
    except AIUnavailable as e:
        return {"notice": e.reason, "matches": [h | {"title": docs[h["doc_id"]].title} for h in hits], "documents": listing}
    out = ans.data.model_dump()
    out["sources"] = [x for x in out["sources"] if x["document_id"] in docs and quote_matches(x["quote"], docs[x["document_id"]].content)]
    # "Verified" is decided here: an official document must contain the quoted words.
    out["verified"] = any(docs[x["document_id"]].kind == "official" for x in out["sources"])
    return out | {"documents": listing, "notice": ""}


