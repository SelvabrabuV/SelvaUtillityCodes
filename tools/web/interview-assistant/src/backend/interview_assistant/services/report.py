"""Final assessment. Facts, ratings and the decision come from the database; a model (or the
offline template) only writes the narrative, and the guardrails check it."""
from __future__ import annotations

from sqlalchemy import func, select

from ..ai import context, gateway
from ..ai.engine import verified
from ..ai.gateway import AIUnavailable
from ..ai.guardrails import is_accusation, scrub_text
from ..ai.schemas import Ref, ReportOut
from ..db import tx
from ..models import (
    AssessmentReport, Candidate, CandidateClaim, ConsistencyCheck, EvidenceNote, FollowUpPlan, InterviewSession, Question, RoleProfile, uid,
)
from . import scoring, sessions
from .analysis import full_record

TEXT_FIELDS = ("architecture_depth", "portal_feedback", "internal_assessment", "l2_handover")
CLASS_LABELS = {
    "correct_detailed": "Correct and detailed", "correct_incomplete": "Correct but incomplete", "questionable": "Technically questionable",
    "incorrect": "Incorrect", "generic": "Generic", "off_question": "Did not answer the question", "needs_context": "Needs more context",
    "insufficient_evidence": "Not enough evidence",
}


def _join(items: list[str]) -> str:
    items = [i.strip().rstrip(".") for i in items if i.strip()]
    return items[0] if len(items) == 1 else ", ".join(items[:-1]) + " and " + items[-1] if items else ""


def _low(name: str) -> str:
    """Competency name inside a sentence; product names keep their capital."""
    return name if name.startswith(("Salesforce", "DevOps")) else name[:1].lower() + name[1:]


def offline_narrative(s, session_id: str) -> dict:
    sess = s.get(InterviewSession, session_id)
    role = s.get(RoleProfile, sess.role_key)
    m = scoring.matrix(s, session_id)
    rated = [r for r in m["rows"] if r["state"] == "assessed"]
    notes = list(s.scalars(select(EvidenceNote).where(EvidenceNote.session_id == session_id, EvidenceNote.status != "dismissed")))

    def points(kind):
        return [{"text": n.text or n.quote, "quote": n.quote, "event_pk": n.event_pk, "timestamp": n.timestamp} for n in notes if n.kind == kind]

    strong = [r for r in rated if r["rating"] >= 3.5]
    weak = [r for r in rated if r["rating"] <= 2.5]
    strengths = points("strength") + [{"text": f"{r['name']} ({r['rating']:g}/5). {r['comments']}".strip(), "quote": "", "event_pk": None, "timestamp": ""} for r in strong]
    gaps = points("gap") + [{"text": f"{r['name']} ({r['rating']:g}/5). {r['comments']}".strip(), "quote": "", "event_pk": None, "timestamp": ""} for r in weak]
    open_core = [r["name"] for r in m["rows"] if r["weight"] and r["state"] == "not_assessed"]
    plans = list(s.scalars(select(FollowUpPlan).where(FollowUpPlan.session_id == session_id, FollowUpPlan.status == "open")))
    unsure = list(s.scalars(select(ConsistencyCheck).where(ConsistencyCheck.session_id == session_id, ConsistencyCheck.status.in_(("open", "unresolved")))))
    l2 = [{"question": p.item, "reason": p.reason or "Left open in this round."} for p in plans] + [
        {"question": c.clarification_question, "reason": f"Two statements about {c.topic or 'the design'} were not reconciled."} for c in unsure]
    first = f"The candidate was interviewed for {sess.applied_role or role.name}."
    bits = [first]
    if strong:
        bits.append(f"The discussion showed solid capability in {_join([_low(r['name']) for r in strong])}.")
    if weak:
        bits.append(f"Depth was not established in {_join([_low(r['name']) for r in weak])}.")
    for r in weak[:2]:
        if r["comments"]:
            bits.append(r["comments"].rstrip(".") + ".")
    if open_core:
        bits.append(f"Not covered in this round: {_join([_low(n) for n in open_core[:6]])}.")
    detail = [first] + [f"{r['name']}: {r['rating']:g}/5. {r['comments']}".strip() for r in rated]
    if sess.interviewer_notes:
        detail.append(sess.interviewer_notes)
    return {
        "strengths": strengths, "gaps": gaps, "ownership": points("ownership"), "not_covered": open_core, "architecture_depth": "",
        "role_views": [], "l2_questions": l2, "portal_feedback": " ".join(bits), "internal_assessment": "\n".join(detail),
        "l2_handover": "\n".join(([f"Proven: {_join([_low(r['name']) for r in strong])}."] if strong else [])
                                 + ([f"Open: {_join([_low(r['name']) for r in weak] + [_low(n) for n in open_core])}."] if weak or open_core else [])
                                 + [f"Ask: {q['question']}" for q in l2[:6]]),
    }


def scrub_narrative(n: dict) -> tuple[dict, int]:
    removed = 0
    for f in TEXT_FIELDS:
        n[f], k = scrub_text(n.get(f) or "")
        removed += k
    for f in ("strengths", "gaps", "ownership"):
        keep = [p for p in n[f] if not is_accusation(p["text"])]
        removed += len(n[f]) - len(keep)
        n[f] = keep
    keep = [q for q in n["l2_questions"] if not is_accusation(q["question"] + " " + q["reason"])]
    removed += len(n["l2_questions"]) - len(keep)
    n["l2_questions"] = keep
    return n, removed


async def generate(session_id: str) -> str:
    with tx() as s:
        snap = context.build(s, session_id, after=0, recent_chars=1000)
        record, lines = full_record(s, session_id)
        m = scoring.matrix(s, session_id)
        s.expunge_all()
    ratings = "\n".join(f"{r['name']}: {r['rating'] if r['state'] == 'assessed' else 'not assessed'} {r['comments'] if r['approved'] else ''}" for r in m["rows"] if r["weight"] or r["state"] == "assessed")
    outcome = sessions.OUTCOMES.get(snap.session.decision, "not selected yet")
    warnings, provider = [], "rules"
    try:
        user = "\n\n".join([snap.stable, context.block("approved_ratings", ratings), context.block("interviewer_decision", f"{outcome}. {snap.session.decision_notes}"), record])
        ans = await gateway.run("report", ReportOut, user, session=snap.session, candidate_name=snap.candidate.name, deep=True, trigger="report", max_tokens=14000)
        provider = ans.provider
        n = ans.data.model_dump()
        for f in ("strengths", "gaps", "ownership"):
            good = []
            for p in n[f]:
                v = verified([Ref(line=p["line"], quote=p["quote"])], lines)
                if v:
                    good.append({"text": p["text"], "quote": p["quote"], "event_pk": v[0]["event_pk"], "timestamp": v[0]["timestamp"]})
            if len(good) < len(n[f]):
                warnings.append(f"{len(n[f]) - len(good)} point(s) under {f} had no matching quote and were left out.")
            n[f] = good
    except AIUnavailable as e:
        warnings.append(f"{e.reason} The text was assembled from your ratings and notes.")
        with tx() as s:
            n = offline_narrative(s, session_id)
    n, removed = scrub_narrative(n)
    if removed:
        warnings.append(f"{removed} sentence(s) about suspected conduct were removed.")
    with tx() as s:
        version = (s.scalar(select(func.max(AssessmentReport.version)).where(AssessmentReport.session_id == session_id)) or 0) + 1
        row = AssessmentReport(id=uid(), session_id=session_id, version=version, data=n, warnings=warnings, provider=provider)
        s.add(row)
        return row.id


def latest(s, session_id: str) -> AssessmentReport | None:
    return s.scalar(select(AssessmentReport).where(AssessmentReport.session_id == session_id).order_by(AssessmentReport.version.desc()).limit(1))


def facts(s, session_id: str) -> dict:
    """Everything in the report that is not narrative. Always current."""
    sess = s.get(InterviewSession, session_id)
    cand, role = s.get(Candidate, sess.candidate_id), s.get(RoleProfile, sess.role_key)
    asked = list(s.scalars(select(Question).where(Question.session_id == session_id, Question.status.in_(("asked", "resolved")), Question.asked_at.is_not(None)).order_by(Question.asked_at)))
    claims = list(s.scalars(select(CandidateClaim).where(CandidateClaim.session_id == session_id).order_by(CandidateClaim.created_at)))
    checks = list(s.scalars(select(ConsistencyCheck).where(ConsistencyCheck.session_id == session_id).order_by(ConsistencyCheck.created_at)))
    obs = list(s.scalars(select(EvidenceNote).where(EvidenceNote.session_id == session_id, EvidenceNote.kind == "observation", EvidenceNote.status == "accepted")))
    return {
        "session": sessions.session_dict(s, sess), "candidate": cand.to_dict(), "role": role.to_dict(), "matrix": scoring.matrix(s, session_id),
        "questions": [q.to_dict() for q in asked], "claims": [c.to_dict() for c in claims], "checks": [c.to_dict() for c in checks],
        "observations": [o.to_dict() for o in obs],
        "interpretations": [n.to_dict() for n in s.scalars(select(EvidenceNote).where(EvidenceNote.session_id == session_id, EvidenceNote.kind == "note", EvidenceNote.status != "dismissed"))],
    }
