"""Database tables. See docs/DATABASE_DESIGN.md."""
from __future__ import annotations

import uuid
from datetime import datetime, timezone

from sqlalchemy import JSON, Boolean, Float, ForeignKey, Index, Integer, String, Text, UniqueConstraint
from sqlalchemy.orm import DeclarativeBase, Mapped, mapped_column


def now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def uid() -> str:
    return str(uuid.uuid4())


class Base(DeclarativeBase):
    def to_dict(self, *exclude: str) -> dict:
        return {c.key: getattr(self, c.key) for c in self.__mapper__.column_attrs if c.key not in exclude}


def pk() -> Mapped[str]:
    return mapped_column(String(36), primary_key=True, default=uid)


def fk(target: str, *, nullable=False, ondelete="CASCADE", index=True):
    return mapped_column(ForeignKey(target, ondelete=ondelete), nullable=nullable, index=index)


def txt(default=""):
    return mapped_column(Text, default=default, nullable=False)


def jlist():
    return mapped_column(JSON, default=list, nullable=False)


def jdict():
    return mapped_column(JSON, default=dict, nullable=False)


class Candidate(Base):
    __tablename__ = "candidates"
    id: Mapped[str] = pk()
    name: Mapped[str] = mapped_column(String(200), index=True)
    total_experience: Mapped[str] = txt()
    salesforce_experience: Mapped[str] = txt()
    cloud_experience: Mapped[str] = txt()
    certifications: Mapped[list] = jlist()
    technologies: Mapped[list] = jlist()
    responsibilities: Mapped[list] = jlist()
    industry_experience: Mapped[str] = txt()
    notes: Mapped[str] = txt()
    created_at: Mapped[str] = mapped_column(String(32), default=now)
    updated_at: Mapped[str] = mapped_column(String(32), default=now, onupdate=now)


class Resume(Base):
    __tablename__ = "resumes"
    id: Mapped[str] = pk()
    candidate_id: Mapped[str] = fk("candidates.id")
    filename: Mapped[str] = txt()
    file_path: Mapped[str] = txt()
    sha256: Mapped[str] = txt()
    content: Mapped[str] = txt()
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class CandidateProject(Base):
    """An editable project claim taken from the resume. A claim, not a fact."""
    __tablename__ = "candidate_projects"
    id: Mapped[str] = pk()
    candidate_id: Mapped[str] = fk("candidates.id")
    position: Mapped[int] = mapped_column(Integer, default=0)
    name: Mapped[str] = txt()
    business_problem: Mapped[str] = txt()
    technology_landscape: Mapped[str] = txt()
    candidate_responsibility: Mapped[str] = txt()
    implementation_scope: Mapped[str] = txt()
    architecture_decisions: Mapped[str] = txt()
    claimed_achievements: Mapped[str] = txt()
    validation_questions: Mapped[list] = jlist()
    missing_details: Mapped[list] = jlist()
    verification_status: Mapped[str] = mapped_column(String(20), default="unverified")


class JobDescription(Base):
    __tablename__ = "job_descriptions"
    id: Mapped[str] = pk()
    title: Mapped[str] = txt()
    filename: Mapped[str] = txt()
    content: Mapped[str] = txt()
    requirements: Mapped[list] = jlist()
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class RoleProfile(Base):
    __tablename__ = "role_profiles"
    key: Mapped[str] = mapped_column(String(60), primary_key=True)
    name: Mapped[str] = txt()
    description: Mapped[str] = txt()
    expectations: Mapped[list] = jlist()
    weights: Mapped[dict] = jdict()
    question_banks: Mapped[list] = jlist()
    customized: Mapped[bool] = mapped_column(Boolean, default=False)


class InterviewSession(Base):
    __tablename__ = "interview_sessions"
    id: Mapped[str] = pk()
    candidate_id: Mapped[str] = fk("candidates.id")
    job_description_id: Mapped[str | None] = fk("job_descriptions.id", nullable=True, ondelete="SET NULL")
    role_key: Mapped[str] = mapped_column(ForeignKey("role_profiles.key"), index=True)
    round: Mapped[str] = mapped_column(String(40), default="L1")
    applied_role: Mapped[str] = txt()
    expected_seniority: Mapped[str] = txt()
    interview_date: Mapped[str] = mapped_column(String(32), default="")
    interview_panel: Mapped[str] = txt()
    planned_minutes: Mapped[int] = mapped_column(Integer, default=60)
    status: Mapped[str] = mapped_column(String(20), default="draft", index=True)
    started_at: Mapped[str | None] = mapped_column(String(32))
    ended_at: Mapped[str | None] = mapped_column(String(32))
    running_since: Mapped[str | None] = mapped_column(String(32))
    elapsed_seconds: Mapped[float] = mapped_column(Float, default=0)
    probing_level: Mapped[int] = mapped_column(Integer, default=1)
    difficulty: Mapped[int] = mapped_column(Integer, default=3)
    current_topic: Mapped[str] = txt()
    current_subtopic: Mapped[str] = txt()
    topic_override: Mapped[str] = txt()
    skipped_topics: Mapped[list] = jlist()
    current_question_id: Mapped[str | None] = mapped_column(String(36))
    rolling_summary: Mapped[str] = txt()
    summary_upto: Mapped[int] = mapped_column(Integer, default=0)
    analyzed_upto: Mapped[int] = mapped_column(Integer, default=0)
    ingest_counter: Mapped[int] = mapped_column(Integer, default=0)
    claim_counter: Mapped[int] = mapped_column(Integer, default=0)
    knowledge_gaps: Mapped[list] = jlist()
    preparation: Mapped[dict] = jdict()
    interviewer_instructions: Mapped[str] = txt()
    interviewer_notes: Mapped[str] = txt()
    consent_confirmed_at: Mapped[str | None] = mapped_column(String(32))
    local_only: Mapped[bool] = mapped_column(Boolean, default=False)
    decision: Mapped[str] = mapped_column(String(40), default="")
    decision_notes: Mapped[str] = txt()
    decided_at: Mapped[str | None] = mapped_column(String(32))
    created_at: Mapped[str] = mapped_column(String(32), default=now, index=True)
    updated_at: Mapped[str] = mapped_column(String(32), default=now, onupdate=now)


class TranscriptSource(Base):
    __tablename__ = "transcript_sources"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    kind: Mapped[str] = mapped_column(String(30))
    config: Mapped[dict] = jdict()
    speaker_map: Mapped[dict] = jdict()
    active: Mapped[bool] = mapped_column(Boolean, default=True)
    status: Mapped[str] = mapped_column(String(20), default="starting")
    last_error: Mapped[str] = txt()
    last_event_at: Mapped[str | None] = mapped_column(String(32))
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class TranscriptEvent(Base):
    __tablename__ = "transcript_events"
    __table_args__ = (
        UniqueConstraint("session_id", "event_id", name="uq_event_per_session"),
        Index("ix_events_session_ingest", "session_id", "ingest_no"),
        Index("ix_events_session_time", "session_id", "timestamp", "sequence"),
    )
    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    session_id: Mapped[str] = fk("interview_sessions.id", index=False)
    event_id: Mapped[str] = mapped_column(String(36))
    source_id: Mapped[str | None] = fk("transcript_sources.id", nullable=True, ondelete="SET NULL")
    speaker: Mapped[str] = mapped_column(String(24), default="unknown")
    speaker_label: Mapped[str] = txt()
    speaker_corrected: Mapped[bool] = mapped_column(Boolean, default=False)
    timestamp: Mapped[str] = mapped_column(String(32))
    text: Mapped[str] = txt()
    original_text: Mapped[str] = txt()
    text_corrected: Mapped[bool] = mapped_column(Boolean, default=False)
    is_final: Mapped[bool] = mapped_column(Boolean, default=True)
    sequence: Mapped[int] = mapped_column(Integer, default=0)
    # Arrival order. Never changes, so late events are still picked up for analysis.
    ingest_no: Mapped[int] = mapped_column(Integer, default=0)
    revision: Mapped[int] = mapped_column(Integer, default=0)
    # Removed upstream. Kept and shown struck through; finalized text is never lost.
    retracted: Mapped[bool] = mapped_column(Boolean, default=False)
    bookmarked: Mapped[bool] = mapped_column(Boolean, default=False)
    received_at: Mapped[str] = mapped_column(String(32), default=now)


class TranscriptRevision(Base):
    __tablename__ = "transcript_revisions"
    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    event_pk: Mapped[int] = fk("transcript_events.id")
    text: Mapped[str] = txt()
    speaker: Mapped[str] = mapped_column(String(24), default="")
    reason: Mapped[str] = mapped_column(String(30), default="")
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class PromptVersion(Base):
    __tablename__ = "prompt_versions"
    id: Mapped[str] = pk()
    name: Mapped[str] = mapped_column(String(60), index=True)
    content_hash: Mapped[str] = mapped_column(String(64), index=True)
    content: Mapped[str] = txt()
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class AIAnalysisResult(Base):
    __tablename__ = "ai_analysis_results"
    id: Mapped[str] = pk()
    session_id: Mapped[str | None] = fk("interview_sessions.id", nullable=True)
    task: Mapped[str] = mapped_column(String(40), index=True)
    mode: Mapped[str] = mapped_column(String(10), default="fast")
    trigger: Mapped[str] = mapped_column(String(30), default="auto")
    provider: Mapped[str] = mapped_column(String(30), default="")
    model: Mapped[str] = mapped_column(String(80), default="")
    prompt_version_id: Mapped[str | None] = fk("prompt_versions.id", nullable=True, ondelete="SET NULL", index=False)
    cache_key: Mapped[str] = mapped_column(String(64), default="", index=True)
    upto: Mapped[int] = mapped_column(Integer, default=0)
    status: Mapped[str] = mapped_column(String(12), default="ok", index=True)
    result: Mapped[dict] = jdict()
    warnings: Mapped[list] = jlist()
    error: Mapped[str] = txt()
    latency_ms: Mapped[int] = mapped_column(Integer, default=0)
    created_at: Mapped[str] = mapped_column(String(32), default=now, index=True)


class Question(Base):
    __tablename__ = "questions"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    kind: Mapped[str] = mapped_column(String(20))  # recommended | technical | behavioral | manual
    status: Mapped[str] = mapped_column(String(20), default="suggested", index=True)
    origin: Mapped[str] = mapped_column(String(20), default="ai")  # ai | bank | manual
    bank_ref: Mapped[str] = mapped_column(String(120), default="")
    question: Mapped[str] = txt()
    reason: Mapped[str] = txt()
    expected_answer: Mapped[list] = jlist()
    common_incomplete: Mapped[list] = jlist()
    follow_up: Mapped[str] = txt()
    difficulty: Mapped[int] = mapped_column(Integer, default=3)
    level: Mapped[int] = mapped_column(Integer, default=1)
    competency: Mapped[str] = mapped_column(String(60), default="")
    topic: Mapped[str] = mapped_column(String(80), default="")
    evidence: Mapped[list] = jlist()
    minutes: Mapped[float] = mapped_column(Float, default=4)
    analysis_id: Mapped[str | None] = fk("ai_analysis_results.id", nullable=True, ondelete="SET NULL", index=False)
    asked_at: Mapped[str | None] = mapped_column(String(32))
    asked_ingest_no: Mapped[int | None] = mapped_column(Integer)
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class Answer(Base):
    __tablename__ = "answers"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    question_id: Mapped[str | None] = fk("questions.id", nullable=True, ondelete="SET NULL")
    analysis_id: Mapped[str | None] = fk("ai_analysis_results.id", nullable=True, ondelete="SET NULL", index=False)
    from_ingest: Mapped[int] = mapped_column(Integer, default=0)
    to_ingest: Mapped[int] = mapped_column(Integer, default=0)
    topic: Mapped[str] = mapped_column(String(80), default="")
    subtopic: Mapped[str] = txt()
    competency: Mapped[str] = mapped_column(String(60), default="")
    classification: Mapped[str] = mapped_column(String(40), default="insufficient_evidence")
    classification_reason: Mapped[str] = txt()
    correct_points: Mapped[list] = jlist()
    missing_points: Mapped[list] = jlist()
    technical_concerns: Mapped[list] = jlist()
    considerations: Mapped[list] = jlist()
    alternatives: Mapped[list] = jlist()
    evidence: Mapped[list] = jlist()
    requires_documentation_check: Mapped[bool] = mapped_column(Boolean, default=False)
    interviewer_classification: Mapped[str] = mapped_column(String(40), default="")
    interviewer_comment: Mapped[str] = txt()
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class CandidateClaim(Base):
    __tablename__ = "candidate_claims"
    __table_args__ = (UniqueConstraint("session_id", "ref", name="uq_claim_ref"),)
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    ref: Mapped[str] = mapped_column(String(12))
    origin: Mapped[str] = mapped_column(String(12), default="transcript")  # transcript | resume | manual
    project: Mapped[str] = txt()
    topic: Mapped[str] = txt()
    statement: Mapped[str] = txt()
    quote: Mapped[str] = txt()
    timestamp: Mapped[str] = mapped_column(String(32), default="")
    event_pk: Mapped[int | None] = fk("transcript_events.id", nullable=True, ondelete="SET NULL")
    ownership: Mapped[str] = mapped_column(String(12), default="unclear")  # personal | team | unclear
    verification_status: Mapped[str] = mapped_column(String(20), default="unverified")
    related: Mapped[list] = jlist()
    clarification: Mapped[str] = txt()
    resolution_status: Mapped[str] = mapped_column(String(20), default="open")
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class ConsistencyCheck(Base):
    __tablename__ = "consistency_checks"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    claim_a_id: Mapped[str | None] = fk("candidate_claims.id", nullable=True, ondelete="SET NULL")
    claim_b_id: Mapped[str | None] = fk("candidate_claims.id", nullable=True, ondelete="SET NULL")
    topic: Mapped[str] = txt()
    earlier: Mapped[dict] = jdict()   # {quote, sequence, timestamp, event_pk}
    later: Mapped[dict] = jdict()
    explanation: Mapped[str] = txt()
    clarification_question: Mapped[str] = txt()
    candidate_clarification: Mapped[str] = txt()
    status: Mapped[str] = mapped_column(String(20), default="open")  # open | clarified | not_a_conflict | unresolved
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class EvidenceNote(Base):
    __tablename__ = "evidence_notes"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    # note | strength | gap | ownership | observation
    kind: Mapped[str] = mapped_column(String(20), default="note")
    origin: Mapped[str] = mapped_column(String(12), default="interviewer")
    event_pk: Mapped[int | None] = fk("transcript_events.id", nullable=True, ondelete="SET NULL")
    timestamp: Mapped[str] = mapped_column(String(32), default="")
    quote: Mapped[str] = txt()
    text: Mapped[str] = txt()
    competency: Mapped[str] = mapped_column(String(60), default="", index=True)
    data: Mapped[dict] = jdict()
    status: Mapped[str] = mapped_column(String(12), default="open")  # open | accepted | dismissed
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class CompetencyDefinition(Base):
    __tablename__ = "competency_definitions"
    key: Mapped[str] = mapped_column(String(60), primary_key=True)
    name: Mapped[str] = txt()
    description: Mapped[str] = txt()
    category: Mapped[str] = mapped_column(String(20), default="core")  # core | skill
    position: Mapped[int] = mapped_column(Integer, default=0)


class CompetencyScore(Base):
    __tablename__ = "competency_scores"
    __table_args__ = (UniqueConstraint("session_id", "competency_key", name="uq_score"),)
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    competency_key: Mapped[str] = mapped_column(ForeignKey("competency_definitions.key"), index=True)
    # NULL rating means "Not assessed". It is never turned into zero.
    rating: Mapped[float | None] = mapped_column(Float)
    approved: Mapped[bool] = mapped_column(Boolean, default=False)
    comments: Mapped[str] = txt()
    suggested_rating: Mapped[float | None] = mapped_column(Float)
    suggestion_reason: Mapped[str] = txt()
    positives: Mapped[list] = jlist()
    missing: Mapped[list] = jlist()
    additional_validation: Mapped[list] = jlist()
    evidence: Mapped[list] = jlist()
    updated_at: Mapped[str] = mapped_column(String(32), default=now, onupdate=now)


class QuestionBank(Base):
    __tablename__ = "question_banks"
    key: Mapped[str] = mapped_column(String(80), primary_key=True)
    name: Mapped[str] = txt()
    enabled: Mapped[bool] = mapped_column(Boolean, default=True)
    favorite: Mapped[bool] = mapped_column(Boolean, default=False)
    customized: Mapped[bool] = mapped_column(Boolean, default=False)
    data: Mapped[dict] = jdict()
    updated_at: Mapped[str] = mapped_column(String(32), default=now, onupdate=now)


class FollowUpPlan(Base):
    __tablename__ = "follow_up_plans"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    question_id: Mapped[str | None] = fk("questions.id", nullable=True, ondelete="SET NULL")
    kind: Mapped[str] = mapped_column(String(12), default="pending")  # pending | l2
    item: Mapped[str] = txt()
    reason: Mapped[str] = txt()
    competency: Mapped[str] = mapped_column(String(60), default="")
    status: Mapped[str] = mapped_column(String(12), default="open")  # open | resolved | dropped
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class InterviewerPreference(Base):
    __tablename__ = "interviewer_preferences"
    key: Mapped[str] = mapped_column(String(60), primary_key=True)
    value: Mapped[dict | list | str] = mapped_column(JSON)
    updated_at: Mapped[str] = mapped_column(String(32), default=now, onupdate=now)


class FeedbackHistory(Base):
    """Feedback on a suggestion. `lesson` is the only text reused in other sessions and
    the interviewer writes it, so candidate details stay with their session."""
    __tablename__ = "feedback_history"
    id: Mapped[str] = pk()
    session_id: Mapped[str | None] = fk("interview_sessions.id", nullable=True, ondelete="SET NULL")
    target_kind: Mapped[str] = mapped_column(String(20))
    target_id: Mapped[str] = mapped_column(String(36), default="")
    verdict: Mapped[str] = mapped_column(String(30))
    comment: Mapped[str] = txt()
    lesson: Mapped[str] = txt()
    bank_ref: Mapped[str] = mapped_column(String(120), default="")
    competency: Mapped[str] = mapped_column(String(60), default="")
    topic: Mapped[str] = mapped_column(String(80), default="")
    difficulty: Mapped[int] = mapped_column(Integer, default=0)
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class AssessmentReport(Base):
    __tablename__ = "assessment_reports"
    id: Mapped[str] = pk()
    session_id: Mapped[str] = fk("interview_sessions.id")
    version: Mapped[int] = mapped_column(Integer, default=1)
    data: Mapped[dict] = jdict()
    warnings: Mapped[list] = jlist()
    provider: Mapped[str] = mapped_column(String(30), default="")
    edited: Mapped[bool] = mapped_column(Boolean, default=False)
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class ModelUsage(Base):
    __tablename__ = "model_usage"
    id: Mapped[int] = mapped_column(Integer, primary_key=True, autoincrement=True)
    session_id: Mapped[str | None] = fk("interview_sessions.id", nullable=True)
    task: Mapped[str] = mapped_column(String(40))
    provider: Mapped[str] = mapped_column(String(30))
    model: Mapped[str] = mapped_column(String(80))
    input_tokens: Mapped[int] = mapped_column(Integer, default=0)
    cached_tokens: Mapped[int] = mapped_column(Integer, default=0)
    output_tokens: Mapped[int] = mapped_column(Integer, default=0)
    cost_usd: Mapped[float | None] = mapped_column(Float)  # NULL = no price configured
    latency_ms: Mapped[int] = mapped_column(Integer, default=0)
    attempts: Mapped[int] = mapped_column(Integer, default=1)
    status: Mapped[str] = mapped_column(String(12), default="ok")
    created_at: Mapped[str] = mapped_column(String(32), default=now, index=True)


class ApplicationSetting(Base):
    __tablename__ = "application_settings"
    key: Mapped[str] = mapped_column(String(60), primary_key=True)
    value: Mapped[dict] = mapped_column(JSON)
    updated_at: Mapped[str] = mapped_column(String(32), default=now, onupdate=now)


class ExcelTemplate(Base):
    __tablename__ = "excel_templates"
    id: Mapped[str] = pk()
    name: Mapped[str] = txt()
    file_path: Mapped[str] = txt()
    sha256: Mapped[str] = txt()
    mapping: Mapped[dict] = jdict()
    warnings: Mapped[list] = jlist()
    is_default: Mapped[bool] = mapped_column(Boolean, default=False)
    created_at: Mapped[str] = mapped_column(String(32), default=now)


class KBDocument(Base):
    __tablename__ = "kb_documents"
    id: Mapped[str] = pk()
    title: Mapped[str] = txt()
    # official | architecture | personal
    kind: Mapped[str] = mapped_column(String(20), default="personal")
    source_url: Mapped[str] = txt()
    release: Mapped[str] = txt()
    retrieved_at: Mapped[str] = mapped_column(String(32), default=now)
    last_verified_at: Mapped[str | None] = mapped_column(String(32))
    content: Mapped[str] = txt()
    created_at: Mapped[str] = mapped_column(String(32), default=now)
