from __future__ import annotations

from sqlalchemy import select
from sqlalchemy.orm import Session

from ..models import CompetencyDefinition, CompetencyScore, InterviewSession, RoleProfile, uid
from .sessions import coverage


def valid_rating(v: float | None) -> bool:
    return v is None or (1 <= v <= 5 and float(v * 2).is_integer())


def get_or_create(s: Session, session_id: str, key: str) -> CompetencyScore:
    row = s.scalar(select(CompetencyScore).where(CompetencyScore.session_id == session_id, CompetencyScore.competency_key == key))
    if row is None:
        row = CompetencyScore(id=uid(), session_id=session_id, competency_key=key, approved=False, comments="", suggestion_reason="",
                              positives=[], missing=[], additional_validation=[], evidence=[])
        s.add(row)
        s.flush()
    return row


def matrix(s: Session, session_id: str) -> dict:
    """Weighted result from approved ratings only. Unrated competencies are left out of the
    average and lower the coverage figure instead."""
    sess = s.get(InterviewSession, session_id)
    role = s.get(RoleProfile, sess.role_key)
    cov = {c["key"]: c for c in coverage(s, session_id, role)}
    scores = {r.competency_key: r for r in s.scalars(select(CompetencyScore).where(CompetencyScore.session_id == session_id))}
    rows, total, weight, all_weight = [], 0.0, 0.0, 0.0
    for d in s.scalars(select(CompetencyDefinition).order_by(CompetencyDefinition.position)):
        sc, w = scores.get(d.key), float((role.weights or {}).get(d.key, 0))
        rated = bool(sc and sc.approved and sc.rating is not None)
        all_weight += w
        if rated and w:
            total, weight = total + w * sc.rating, weight + w
        rows.append({
            "key": d.key, "name": d.name, "description": d.description, "category": d.category, "weight": w,
            "state": "assessed" if rated else "not_assessed",
            "rating": sc.rating if sc else None, "approved": bool(sc and sc.approved), "comments": sc.comments if sc else "",
            "suggested_rating": sc.suggested_rating if sc else None, "suggestion_reason": sc.suggestion_reason if sc else "",
            "positives": sc.positives if sc else [], "missing": sc.missing if sc else [],
            "additional_validation": sc.additional_validation if sc else [], "evidence": sc.evidence if sc else [],
            "confidence": cov.get(d.key, {}).get("confidence", "none"),
        })
    return {
        "rows": rows, "weighted": round(total / weight, 2) if weight else None,
        "coverage_percent": round(100 * weight / all_weight) if all_weight else 0,
        "assessed": sum(r["state"] == "assessed" and r["category"] == "core" for r in rows),
        "core_total": sum(r["category"] == "core" for r in rows), "role": role.name,
    }
