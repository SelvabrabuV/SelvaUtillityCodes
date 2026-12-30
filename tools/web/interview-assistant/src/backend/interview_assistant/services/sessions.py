"""Interview lifecycle, timer, coverage and the live state sent to the browser."""
from __future__ import annotations

import shutil
import time
from collections import defaultdict
from datetime import datetime, timezone

from sqlalchemy import delete, select, text, update
from sqlalchemy.orm import Session

from ..config import sub_dir
from ..models import (
    AIAnalysisResult, Answer, Candidate, CandidateClaim, CompetencyDefinition, CompetencyScore, ConsistencyCheck,
    EvidenceNote, FeedbackHistory, FollowUpPlan, InterviewSession, ModelUsage, Question, RoleProfile, TranscriptSource, now,
)

OUTCOMES = {
    "proceed": "Proceed", "proceed_l2": "Proceed to L2", "hold": "Hold for further validation",
    "other_role": "Consider another role", "reject": "Reject", "incomplete": "Assessment incomplete",
}


class Conflict(ValueError):
    """The request does not fit the current state."""


def _parse(ts: str) -> datetime:
    return datetime.fromisoformat(ts.replace("Z", "+00:00"))


def elapsed(sess: InterviewSession) -> float:
    run = (datetime.now(timezone.utc) - _parse(sess.running_since)).total_seconds() if sess.running_since else 0
    return sess.elapsed_seconds + max(0.0, run)


def minutes_left(sess: InterviewSession) -> float:
    return max(0.0, sess.planned_minutes - elapsed(sess) / 60)


def transition(sess: InterviewSession, action: str) -> None:
    if action in ("start", "resume"):
        if sess.status == "finalized":
            raise Conflict("This interview is finalized. Reopen it first.")
        sess.status = "live"
        sess.started_at = sess.started_at or now()
        sess.running_since = sess.running_since or now()
        sess.ended_at = None
    elif action in ("pause", "end"):
        if sess.status not in ("live", "paused"):
            raise Conflict("The interview is not running.")
        sess.elapsed_seconds = elapsed(sess)
        sess.running_since = None
        sess.status = "paused" if action == "pause" else "review"
        if action == "end":
            sess.ended_at = now()
    elif action == "finalize":
        if sess.status != "review":
            raise Conflict("End the interview before you finalize it.")
        if not sess.decision:
            raise Conflict("Select an outcome first.")
        sess.status = "finalized"
    elif action == "reopen":
        if sess.status != "finalized":
            raise Conflict("Only a finalized interview can be reopened.")
        sess.status = "review"
    else:
        raise Conflict(f"Unknown action {action}")


ASSESSED = {"correct_detailed", "correct_incomplete", "questionable", "incorrect", "generic"}


def coverage(s: Session, session_id: str, role: RoleProfile) -> list[dict]:
    """Evidence per core competency. No evidence means 'not assessed', never a low score."""
    answers, notes = defaultdict(int), defaultdict(int)
    for a in s.scalars(select(Answer).where(Answer.session_id == session_id)):
        if (a.interviewer_classification or a.classification) in ASSESSED or a.evidence:
            answers[a.competency] += 1
    for n in s.scalars(select(EvidenceNote).where(EvidenceNote.session_id == session_id, EvidenceNote.status != "dismissed", EvidenceNote.kind != "observation")):
        notes[n.competency] += 1
    scores = {c.competency_key: c for c in s.scalars(select(CompetencyScore).where(CompetencyScore.session_id == session_id))}
    out = []
    for d in s.scalars(select(CompetencyDefinition).where(CompetencyDefinition.category == "core").order_by(CompetencyDefinition.position)):
        n = answers[d.key] + 0.5 * notes[d.key]
        sc = scores.get(d.key)
        out.append({
            "key": d.key, "name": d.name, "weight": (role.weights or {}).get(d.key, 0), "answers": answers[d.key], "evidence": notes[d.key],
            "confidence": "none" if n == 0 else "low" if n < 2 else "medium" if n < 4 else "high",
            "rating": sc.rating if sc and sc.approved else None,
        })
    return out


def coverage_text(s: Session, session_id: str, role: RoleProfile) -> str:
    return "\n".join(f"{c['key']}: evidence {c['confidence']}, role weight {c['weight']}" for c in coverage(s, session_id, role) if c["weight"])


def session_dict(s: Session, sess: InterviewSession) -> dict:
    cand = s.get(Candidate, sess.candidate_id)
    role = s.get(RoleProfile, sess.role_key)
    return sess.to_dict() | {
        "elapsed": elapsed(sess), "candidate_name": cand.name if cand else "", "role_name": role.name if role else "",
        "decision_label": OUTCOMES.get(sess.decision, ""),
    }


def live_state(s: Session, session_id: str) -> dict:
    sess = s.get(InterviewSession, session_id)
    role = s.get(RoleProfile, sess.role_key)

    def rows(model, *extra, order=None):
        q = select(model).where(model.session_id == session_id, *extra)
        return [r.to_dict() for r in s.scalars(q.order_by(order if order is not None else model.created_at))]

    usage = s.execute(text(
        "SELECT COALESCE(SUM(input_tokens+output_tokens),0), COALESCE(SUM(cost_usd),0), COUNT(*), "
        "SUM(CASE WHEN cost_usd IS NULL AND status='ok' THEN 1 ELSE 0 END) FROM model_usage WHERE session_id=:i"), {"i": session_id}).one()
    lat = [r for (r,) in s.execute(select(AIAnalysisResult.latency_ms).where(
        AIAnalysisResult.session_id == session_id, AIAnalysisResult.task == "live_questions", AIAnalysisResult.status == "ok",
    ).order_by(AIAnalysisResult.created_at.desc()).limit(20))]
    return {
        # Lets a window ignore a state that arrives late. Keeps rising across restarts.
        "at": time.monotonic(),
        "session": session_dict(s, sess),
        "candidate": s.get(Candidate, sess.candidate_id).to_dict(),
        "coverage": coverage(s, session_id, role),
        "questions": rows(Question, Question.status.in_(("suggested", "asked", "saved_l2", "skipped", "resolved"))),
        "answers": rows(Answer),
        "claims": rows(CandidateClaim),
        "checks": rows(ConsistencyCheck),
        "evidence": rows(EvidenceNote),
        "follow_ups": rows(FollowUpPlan),
        "sources": rows(TranscriptSource),
        "usage": {"tokens": usage[0], "cost_usd": usage[1], "calls": usage[2], "unpriced_calls": usage[3] or 0,
                  "last_latency_ms": lat[0] if lat else None, "median_latency_ms": sorted(lat)[len(lat) // 2] if lat else None},
    }


def purge_expired(s: Session, days: int) -> int:
    """Delete finished interviews older than the retention period."""
    if days <= 0:
        return 0
    rows = s.execute(text(
        "SELECT id FROM interview_sessions WHERE status IN ('review','finalized') "
        "AND julianday('now') - julianday(COALESCE(ended_at, updated_at)) > :d"), {"d": days}).all()
    for (sid,) in rows:
        delete_session(s, sid)
    return len(rows)


def delete_session(s: Session, session_id: str) -> None:
    sess = s.get(InterviewSession, session_id)
    if not sess:
        return
    cand_id = sess.candidate_id
    shutil.rmtree(sub_dir("exports") / sess.id, ignore_errors=True)
    s.execute(delete(ModelUsage).where(ModelUsage.session_id == session_id))
    # The vote stays useful; a comment may mention the candidate.
    s.execute(update(FeedbackHistory).where(FeedbackHistory.session_id == session_id).values(comment="", target_id=""))
    s.delete(sess)
    s.flush()
    others = s.scalar(select(InterviewSession.id).where(InterviewSession.candidate_id == cand_id).limit(1))
    if others is None:
        delete_candidate(s, cand_id)


def delete_candidate(s: Session, candidate_id: str) -> None:
    from .documents import remove_files

    remove_files(s, candidate_id)
    cand = s.get(Candidate, candidate_id)
    if cand:
        s.delete(cand)
