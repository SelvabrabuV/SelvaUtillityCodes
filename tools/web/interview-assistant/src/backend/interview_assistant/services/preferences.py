"""Interviewer preferences and feedback. This is application memory: it changes what is
retrieved and configured. No model is trained."""
from __future__ import annotations

from collections import Counter

from sqlalchemy import select
from sqlalchemy.orm import Session

from ..models import FeedbackHistory, InterviewerPreference

KEYS = {
    "interview_style": "Preferred interview style",
    "follow_ups": "Follow-ups I often use",
    "role_expectations": "What I expect per role",
    "feedback_wording": "Preferred feedback wording",
    "avoid": "Questions or topics I do not want",
}
NEGATIVE = {"too_generic", "technically_incorrect", "already_asked", "irrelevant"}
VERDICTS = {"useful", "too_easy", "too_difficult", "corrected"} | NEGATIVE


def get_all(s: Session) -> dict:
    stored = {p.key: p.value for p in s.scalars(select(InterviewerPreference))}
    return {k: stored.get(k, "") for k in KEYS}


def lessons(s: Session, limit: int = 15) -> list[FeedbackHistory]:
    return list(s.scalars(
        select(FeedbackHistory).where(FeedbackHistory.lesson != "").order_by(FeedbackHistory.created_at.desc()).limit(limit)
    ))


def for_prompt(s: Session) -> str:
    """Only text the interviewer wrote for reuse. Nothing about other candidates."""
    out = [f"{KEYS[k]}: {v}" for k, v in get_all(s).items() if v]
    out += [f"Lesson from feedback ({f.verdict}): {f.lesson}" for f in lessons(s)]
    recent = Counter(v for (v,) in s.execute(select(FeedbackHistory.verdict).order_by(FeedbackHistory.created_at.desc()).limit(60)))
    if recent["too_generic"] >= 3:
        out.append("The interviewer often marks questions as too generic: tie each one to a detail the candidate gave.")
    if recent["too_easy"] > recent["too_difficult"] + 2:
        out.append("The interviewer tends to want harder questions.")
    if recent["too_difficult"] > recent["too_easy"] + 2:
        out.append("The interviewer tends to want easier questions.")
    return "\n".join(out)


def bank_votes(s: Session) -> tuple[Counter, Counter]:
    bad, good = Counter(), Counter()
    for ref, verdict in s.execute(select(FeedbackHistory.bank_ref, FeedbackHistory.verdict).where(FeedbackHistory.bank_ref != "")):
        # "Already asked" is about one session, not about the quality of the question.
        if verdict in NEGATIVE - {"already_asked"}:
            bad[ref] += 1
        elif verdict == "useful":
            good[ref] += 1
    return bad, good
