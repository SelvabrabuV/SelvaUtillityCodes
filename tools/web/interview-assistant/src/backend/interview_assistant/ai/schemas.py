"""Structured response contracts. The provider gets the JSON schema; the answer is then
validated again with these models."""
from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator


class M(BaseModel):
    model_config = ConfigDict(extra="ignore")


class Ref(M):
    line: int
    quote: str


class QuestionOut(M):
    question: str
    reason: str
    expected_answer: list[str]
    common_incomplete: list[str]
    follow_up: str
    difficulty: int
    level: int
    competency: str
    topic: str
    evidence: list[Ref]
    minutes: float
    bank_ref: str

    @field_validator("difficulty")
    @classmethod
    def _d(cls, v: int) -> int:
        return min(5, max(1, v))

    @field_validator("level")
    @classmethod
    def _l(cls, v: int) -> int:
        return min(6, max(1, v))


Classification = Literal[
    "correct_detailed", "correct_incomplete", "questionable", "incorrect",
    "generic", "off_question", "needs_context", "insufficient_evidence",
]


class LiveQuestions(M):
    current_topic: str
    subtopic: str
    answer_classification: Classification
    classification_reason: str
    competency: str
    correct_points: list[str]
    missing_points: list[str]
    technical_concerns: list[str]
    architecture_considerations: list[str]
    alternative_approaches: list[str]
    evidence_references: list[Ref]
    requires_documentation_check: bool
    recommended_question: QuestionOut
    technical_probe: QuestionOut
    behavioral_probe: QuestionOut


class ClaimOut(M):
    project: str
    topic: str
    statement: str
    line: int
    quote: str
    ownership: Literal["personal", "team", "unclear"]
    related_refs: list[str]


class ConsistencyOut(M):
    topic: str
    earlier: Ref
    later: Ref
    explanation: str
    clarification_question: str


class EvidenceOut(M):
    kind: Literal["strength", "gap", "ownership"]
    competency: str
    text: str
    line: int
    quote: str


class ObservationOut(M):
    pattern: Literal[
        "repeated_generic_answers", "constraint_not_addressed", "returns_to_same_explanation",
        "cannot_explain_own_decision", "terms_without_detail", "unexplained_design_change",
        "ownership_question_not_answered",
    ]
    evidence: list[Ref]
    alternative_explanations: list[str]
    clarification_question: str
    validation_exercise: str


class PendingOut(M):
    item: str
    competency: str


class LiveEvidence(M):
    claims: list[ClaimOut]
    consistency_checks: list[ConsistencyOut]
    evidence: list[EvidenceOut]
    observations: list[ObservationOut]
    knowledge_gaps: list[str]
    pending_validation: list[PendingOut]


class SummaryOut(M):
    summary: str


class ProjectOut(M):
    name: str
    business_problem: str
    technology_landscape: str
    candidate_responsibility: str
    implementation_scope: str
    architecture_decisions: str
    claimed_achievements: str
    validation_questions: list[str]
    missing_details: list[str]


class ResumeOut(M):
    name: str
    total_experience: str
    salesforce_experience: str
    cloud_experience: str
    industry_experience: str
    certifications: list[str]
    technologies: list[str]
    responsibilities: list[str]
    projects: list[ProjectOut]


class JobOut(M):
    title: str
    seniority: str
    requirements: list[str]


class FocusArea(M):
    topic: str
    reason: str
    competency: str


class AgendaItem(M):
    minutes: int
    topic: str


class PreparationOut(M):
    focus_areas: list[FocusArea]
    claims_to_validate: list[str]
    agenda: list[AgendaItem]
    opening_questions: list[QuestionOut]


class CompetencyItem(M):
    competency: str
    suggested_rating: float | None
    reason: str
    positives: list[str]
    missing: list[str]
    additional_validation: list[str]
    evidence: list[Ref]

    @field_validator("suggested_rating")
    @classmethod
    def _half(cls, v: float | None) -> float | None:
        return None if v is None else min(5.0, max(1.0, round(v * 2) / 2))


class CompetencyOut(M):
    items: list[CompetencyItem]


class ReportPoint(M):
    text: str
    line: int
    quote: str


class RoleView(M):
    role: str
    demonstrated: list[str]
    not_demonstrated: list[str]


class L2Question(M):
    question: str
    reason: str


class ReportOut(M):
    strengths: list[ReportPoint]
    gaps: list[ReportPoint]
    ownership: list[ReportPoint]
    not_covered: list[str]
    architecture_depth: str
    role_views: list[RoleView]
    l2_questions: list[L2Question]
    portal_feedback: str
    internal_assessment: str
    l2_handover: str


class SourceRef(M):
    document_id: str
    quote: str


class ExplainOut(M):
    verdict: Literal["correct", "partly_correct", "incorrect", "depends", "cannot_tell"]
    explanation: str
    when_it_would_be_right: str
    sources: list[SourceRef]
    verified: bool
    uncertainty: str


_DROP = {"title", "default", "minLength", "maxLength", "minimum", "maximum", "format", "pattern"}


def strict_schema(model: type[BaseModel]) -> dict[str, Any]:
    """JSON schema in the strict dialect: all properties required, nothing extra."""

    def clean(node: Any, in_props: bool = False) -> Any:
        if isinstance(node, list):
            return [clean(x) for x in node]
        if not isinstance(node, dict):
            return node
        out = {k: clean(v, k in ("properties", "$defs")) for k, v in node.items() if in_props or k not in _DROP}
        if not in_props and out.get("type") == "object":
            out["additionalProperties"] = False
            out["required"] = list(out.get("properties", {}))
        return out

    return clean(model.model_json_schema())
