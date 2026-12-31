"""Loads built-in roles, competencies and question banks. Rows edited in the app win."""
from __future__ import annotations

import yaml
from sqlalchemy.orm import Session

from ..config import CONTENT_DIR, content_yaml
from ..models import CompetencyDefinition, QuestionBank, RoleProfile


def builtin_banks() -> dict[str, dict]:
    out = {}
    for f in sorted((CONTENT_DIR / "question_banks").glob("*.yaml")):
        for doc in yaml.safe_load_all(f.read_text(encoding="utf-8")):
            if doc:
                out[doc["key"]] = doc
    return out


def seed(s: Session) -> None:
    comp = content_yaml("competencies.yaml")
    pos = 0
    for category in ("core", "skill"):
        for key, val in comp[category].items():
            name, desc = (val[0], val[1]) if isinstance(val, list) else (val, "")
            row = s.get(CompetencyDefinition, key) or CompetencyDefinition(key=key)
            row.name, row.description, row.category, row.position = name, desc, category, pos
            s.add(row)
            pos += 1
    for key, r in content_yaml("roles/roles.yaml").items():
        row = s.get(RoleProfile, key) or RoleProfile(key=key, customized=False)
        if not row.customized:
            row.name, row.description, row.expectations = r["name"], r["description"], r["expectations"]
            row.weights, row.question_banks = r["weights"], r["question_banks"]
        s.add(row)
    for key, data in builtin_banks().items():
        row = s.get(QuestionBank, key) or QuestionBank(key=key, customized=False, enabled=True, favorite=False)
        if not row.customized:
            row.name, row.data = data["name"], data
        s.add(row)
