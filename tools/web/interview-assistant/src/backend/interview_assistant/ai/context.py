"""Builds the prompt text from independent context layers.

Stable layers come first so providers can cache them; the conversation comes last.
Older transcript is reached through the claim list, the running summary and full-text
retrieval, so a statement from minute 5 is available in minute 45."""
from __future__ import annotations

from dataclasses import dataclass, field

from sqlalchemy import select
from sqlalchemy.orm import Session

from ..db import search_transcript
from ..models import (
    Candidate, CandidateClaim, CandidateProject, CompetencyDefinition, ConsistencyCheck, FollowUpPlan,
    InterviewSession, JobDescription, Question, Resume, RoleProfile, TranscriptEvent,
)
from ..services import preferences, sessions
from . import rules


@dataclass
class Snapshot:
    """Detached copy of what one analysis run needs."""
    session: InterviewSession
    candidate: Candidate
    role: RoleProfile
    stable: str
    volatile: str
    new_events: list[TranscriptEvent] = field(default_factory=list)
    latest_answer: str = ""
    upto: int = 0
    lines: dict[int, TranscriptEvent] = field(default_factory=dict)


def block(name: str, body: str) -> str:
    body = (body or "").strip().replace("</data>", "< /data>")
    return f'<data name="{name}">\n{body}\n</data>' if body else ""


def line(e: TranscriptEvent) -> str:
    who = e.speaker if e.speaker != "unknown" else f"unknown ({e.speaker_label or '?'})"
    return f"[#{e.ingest_no} {e.timestamp[11:19]} {who}] {e.text}"


def bullets(items) -> str:
    return "\n".join(f"- {i}" for i in items if i)


def stable_layers(s: Session, sess: InterviewSession, cand: Candidate, role: RoleProfile) -> str:
    comps = s.scalars(select(CompetencyDefinition).where(CompetencyDefinition.category == "core").order_by(CompetencyDefinition.position)).all()
    jd = s.get(JobDescription, sess.job_description_id) if sess.job_description_id else None
    projects = s.scalars(select(CandidateProject).where(CandidateProject.candidate_id == cand.id).order_by(CandidateProject.position)).all()
    profile = [
        f"Total IT experience: {cand.total_experience}", f"Salesforce experience: {cand.salesforce_experience}",
        f"Cloud experience: {cand.cloud_experience}", f"Industry: {cand.industry_experience}",
        f"Certifications: {', '.join(cand.certifications)}", f"Technologies: {', '.join(cand.technologies)}",
        f"Interview: round {sess.round}, role {sess.applied_role or role.name}, expected seniority {sess.expected_seniority or 'not given'}",
    ]
    proj = []
    for p in projects:
        fields = [("Problem", p.business_problem), ("Technology", p.technology_landscape), ("Own responsibility", p.candidate_responsibility),
                  ("Scope", p.implementation_scope[:700]), ("Decisions", p.architecture_decisions), ("Achievements", p.claimed_achievements),
                  ("Missing details", "; ".join(p.missing_details))]
        proj.append(f"Project: {p.name}\n" + "\n".join(f"  {k}: {v}" for k, v in fields if v))
    parts = [
        "Topic keys: " + ", ".join(f"{t['key']} ({t['name']})" for t in rules.topics()),
        "Competency keys: " + ", ".join(f"{c.key} ({c.name})" for c in comps),
        block("candidate_profile_as_claimed", "\n".join(x for x in profile if not x.endswith(": "))),
        block("role_expectations", f"{role.name}: {role.description}\n{bullets(role.expectations)}\nWeights: {role.weights}"),
        block("job_description", (bullets(jd.requirements) if jd.requirements else jd.content[:4000]) if jd else ""),
        block("project_claims_from_resume", "\n".join(proj)),
        block("interviewer_preferences", preferences.for_prompt(s)),
        f"Interviewer's instructions for this session: {sess.interviewer_instructions.strip()}" if sess.interviewer_instructions.strip() else "",
    ]
    return "\n\n".join(p for p in parts if p)


def build(s: Session, session_id: str, *, after: int, recent_chars: int, deep: bool = False) -> Snapshot:
    sess = s.get(InterviewSession, session_id)
    cand, role = s.get(Candidate, sess.candidate_id), s.get(RoleProfile, sess.role_key)
    events = s.scalars(
        select(TranscriptEvent).where(
            TranscriptEvent.session_id == session_id, TranscriptEvent.is_final.is_(True), TranscriptEvent.retracted.is_(False)
        ).order_by(TranscriptEvent.timestamp, TranscriptEvent.sequence, TranscriptEvent.ingest_no)
    ).all()
    lines = {e.ingest_no: e for e in events}
    new = [e for e in events if e.ingest_no > after]
    upto = max((e.ingest_no for e in events), default=after)

    budget, recent = recent_chars * (4 if deep else 1), []
    for e in reversed(events):
        budget -= len(e.text) + 40
        if budget < 0 and recent and e.ingest_no <= after:
            break
        recent.append(e)
    recent.reverse()
    first_recent = {e.ingest_no for e in recent}

    # The latest answer: candidate lines since the interviewer last spoke, at most one window.
    answer: list[TranscriptEvent] = []
    room = recent_chars
    for e in reversed(events):
        if e.speaker == "candidate":
            room -= len(e.text)
            if room < 0 and answer:
                break
            answer.append(e)
        elif answer and e.speaker in ("interviewer", "interviewer2"):
            break
    answer.reverse()
    latest = " ".join(e.text for e in answer)

    older = []
    if latest:
        for pk in search_transcript(s, session_id, latest, limit=24 if deep else 12):
            e = s.get(TranscriptEvent, pk)
            if e and e.ingest_no not in first_recent:
                older.append(e)
        older = sorted(older[: 16 if deep else 6], key=lambda e: e.ingest_no)

    claims = s.scalars(select(CandidateClaim).where(CandidateClaim.session_id == session_id).order_by(CandidateClaim.created_at)).all()
    checks = s.scalars(select(ConsistencyCheck).where(ConsistencyCheck.session_id == session_id)).all()
    questions = s.scalars(select(Question).where(Question.session_id == session_id).order_by(Question.created_at)).all()
    pending = s.scalars(select(FollowUpPlan).where(FollowUpPlan.session_id == session_id, FollowUpPlan.status == "open")).all()
    current = s.get(Question, sess.current_question_id) if sess.current_question_id else None
    left = sessions.minutes_left(sess)

    volatile = [
        block("running_summary", sess.rolling_summary),
        block("claims_so_far", "\n".join(f"{c.ref} [{c.ownership}, {c.verification_status}] {c.project}: {c.statement}" for c in claims[-120:])),
        block("open_or_settled_consistency_checks", "\n".join(f"[{c.status}] {c.topic}: {c.explanation} {c.candidate_clarification}" for c in checks)),
        block("knowledge_gaps", bullets(sess.knowledge_gaps)),
        block("pending_validation", bullets(p.item for p in pending)),
        block("competency_coverage", sessions.coverage_text(s, session_id, role)),
        block("questions_asked", bullets(q.question for q in questions if q.status in ("asked", "resolved"))),
        block("questions_skipped_or_rejected", bullets(q.question for q in questions if q.status in ("skipped", "rejected"))),
        block("questions_shown_before", bullets(q.question for q in questions[-12:] if q.status in ("suggested", "superseded"))),
        block("earlier_related_lines", "\n".join(line(e) for e in older)),
        block("recent_conversation", "\n".join(line(e) for e in recent)),
        f"NEW lines start at #{min((e.ingest_no for e in new), default=upto + 1)}.",
        block("current_question", current.question if current else ""),
        block("latest_candidate_answer", latest),
        f"Current topic: {sess.topic_override or sess.current_topic or 'not known yet'}"
        + (" (set by the interviewer, keep it)" if sess.topic_override else ""),
        f"Skipped topics: {', '.join(sess.skipped_topics)}" if sess.skipped_topics else "",
        f"Probing level: {sess.probing_level} of 6. Wanted difficulty: {sess.difficulty} of 5. Minutes left: {left:.0f}.",
    ]
    stable = stable_layers(s, sess, cand, role)
    s.expunge_all()
    return Snapshot(sess, cand, role, stable, "\n\n".join(v for v in volatile if v), new, latest, upto, lines)


def resume_text(s: Session, candidate_id: str) -> str:
    r = s.scalar(select(Resume).where(Resume.candidate_id == candidate_id).order_by(Resume.created_at.desc()).limit(1))
    return r.content if r else ""
