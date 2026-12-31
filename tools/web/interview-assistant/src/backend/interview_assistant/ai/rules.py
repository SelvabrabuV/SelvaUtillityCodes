"""Offline engine. Works without any model: topic detection from keywords, questions from
the branching banks, and claims copied word for word. It never judges technical
correctness; it says so instead."""
from __future__ import annotations

import re
from collections import Counter
from dataclasses import dataclass, field
from functools import lru_cache

from ..config import content_yaml


def topics() -> list[dict]:
    return content_yaml("topics.yaml")


def topic_name(key: str) -> str:
    return next((t["name"] for t in topics() if t["key"] == key), key)


def topic_competency(key: str) -> str:
    return next((t["competency"] for t in topics() if t["key"] == key), "platform")


@lru_cache(maxsize=2048)
def _word(term: str) -> re.Pattern:
    return re.compile(rf"(?<!\w){re.escape(term)}s?(?!\w)", re.I)


def has(term: str, text: str) -> bool:
    return bool(_word(term).search(text))


def topic_scores(text: str) -> Counter:
    scores: Counter = Counter()
    for t in topics():
        for kw in t["keywords"]:
            n = len(_word(kw).findall(text))
            if n:
                scores[t["key"]] += min(n, 3) * (1.5 if " " in kw else 1)
    return scores


def detect_topic(latest: str, previous: str = "") -> str:
    """Stay on the previous topic unless the latest answer clearly moved on."""
    scores = topic_scores(latest)
    if previous:
        scores[previous] += 0.75
    return scores.most_common(1)[0][0] if scores else previous


_SENT = re.compile(r"(?<=[.!?])\s+")
_DID = r"(?:built|build|designed|implemented|developed|wrote|created|configured|led|owned|migrated|integrated|used|chose|deployed|architected|handled|introduced|set up|decided|agreed|defined|went live)"
_PERSONAL = re.compile(rf"\b(?:i|i've|i have|i personally)\s+(?:\w+\s+){{0,2}}{_DID}\b|\bmy (?:role|responsibility|part)\b", re.I)
_TEAM = re.compile(rf"\b(?:we|our team|the team)\s+(?:\w+\s+){{0,2}}(?:{_DID}|use|never|did not|didn't)\b", re.I)
_NEG = re.compile(r"\b(?:never|did not|didn't|not|no|without|avoided|rejected|instead of|wasn't|weren't|don't)\b", re.I)
_CORRECTION = re.compile(
    r"\b(?:sorry|correction|let me correct|i misspoke|to correct|i meant|actually,? (?:it|that|we) was|earlier i said|"
    r"(?:different|another|other|previous|second) (?:project|client|phase|release))\b", re.I)


@dataclass
class FoundClaim:
    text: str
    ownership: str
    line: int
    topic: str
    terms: dict[str, bool] = field(default_factory=dict)  # term -> affirmed?
    corrects: bool = False  # the candidate openly corrects an earlier statement


def _terms(sentence: str) -> dict[str, bool]:
    out: dict[str, bool] = {}
    for t in topics():
        for kw in t["keywords"]:
            m = _word(kw).search(sentence)
            if m:
                before = sentence[max(0, m.start() - 45):m.start()]
                out[_ALIASES.get(kw, kw)] = not _NEG.search(before)
    return out


_ALIASES = {"cdc": "change data capture", "platform event": "platform events", "zero-copy": "zero copy", "ldv": "large data volume"}


def find_claims(lines: list[tuple[int, str]]) -> list[FoundClaim]:
    found = []
    for no, text in lines:
        for sentence in _SENT.split(text):
            sentence = sentence.strip()
            if len(sentence) < 25:
                continue
            own = "personal" if _PERSONAL.search(sentence) else "team" if _TEAM.search(sentence) else ""
            terms = _terms(sentence)
            if own and terms:
                found.append(FoundClaim(sentence, own, no, detect_topic(sentence), terms, bool(_CORRECTION.search(text))))
    return found


def find_conflict(claim: FoundClaim, earlier: list[tuple[str, str]]) -> tuple[str, str] | None:
    """(earlier claim id, term) when one statement affirms a term and the other denies it."""
    if claim.corrects:
        return None
    for claim_id, statement in reversed(earlier):
        for term, affirmed in _terms(statement).items():
            if term in claim.terms and claim.terms[term] != affirmed:
                return claim_id, term
    return None


@dataclass
class BankPick:
    bank: str
    branch: dict

    @property
    def ref(self) -> str:
        return f"{self.bank}/{self.branch['id']}"

    def to_question(self, kind: str, reason: str) -> dict:
        b = self.branch
        return {
            "kind": kind, "origin": "bank", "bank_ref": self.ref, "question": b["q"], "reason": reason,
            "expected_answer": list(b.get("strong", [])), "common_incomplete": list(b.get("weak", [])),
            "follow_up": b.get("then", ""), "difficulty": int(b.get("diff", 3)), "level": int(b.get("level", 1)),
            "competency": b.get("comp", ""), "topic": b.get("topic", ""), "minutes": float(b.get("min", 4)), "evidence": [],
        }


@dataclass
class PickContext:
    banks: list[dict]           # enabled banks: {key, topics, favorite, branches}
    role_banks: list[str]
    topic: str
    level: int
    difficulty: int
    said: str                   # everything the candidate said so far
    latest: str
    used_refs: set[str]
    rejected: Counter           # bank_ref -> negative votes
    liked: Counter
    covered: Counter            # competency -> number of assessed answers
    skipped_topics: list[str]
    minutes_left: float


def pick(ctx: PickContext, *, kind: str | None = None, exclude: set[str] = frozenset(), competency: str | None = None) -> BankPick | None:
    best: tuple[float, BankPick] | None = None
    mentioned = set(topic_scores(ctx.latest))
    for bank in ctx.banks:
        btopics = bank.get("topics", [])
        if btopics and all(t in ctx.skipped_topics for t in btopics):
            continue
        base = 0.0
        if ctx.topic and ctx.topic in btopics:
            base += 6 - btopics.index(ctx.topic)
        if mentioned & set(btopics):
            base += 2.5
        if bank["key"] in ctx.role_banks:
            base += 1.5
        if bank.get("favorite"):
            base += 1
        for b in bank.get("branches", []):
            p = BankPick(bank["key"], {**b, "topic": btopics[0] if btopics else ""})
            if p.ref in ctx.used_refs or p.ref in exclude or (kind and b.get("kind") != kind):
                continue
            when = b.get("when") or []
            hit_now = any(has(w, ctx.latest) for w in when)
            if when and not hit_now and not any(has(w, ctx.said) for w in when):
                continue
            score = base + (6 if hit_now else 1 if when else 0)
            score -= 1.3 * abs(int(b.get("level", 1)) - ctx.level)
            score -= 0.5 * abs(int(b.get("diff", 3)) - ctx.difficulty)
            score -= 1.5 * ctx.rejected[p.ref] - 0.7 * ctx.liked[p.ref]
            score -= 0.3 * min(ctx.covered[b.get("comp", "")], 4)
            if competency:
                score += 5 if b.get("comp") == competency else 0
            if float(b.get("min", 4)) > ctx.minutes_left:
                score -= 3
            if best is None or score > best[0]:
                best = (score, p)
    return best[1] if best else None


def difficulty_of(text: str) -> int:
    return min(5, max(1, 1 + len(topic_scores(text))))


def extract_resume(text: str) -> dict:
    """Plain pattern matching; the interviewer completes the rest."""
    lines = [ln.strip() for ln in text.splitlines() if ln.strip()]

    def years(*words: str) -> str:
        for w in words:
            m = re.search(rf"(\d{{1,2}}(?:\.\d)?\+?)\s*(?:years?|yrs?)[^.\n\d]{{0,60}}{w}", text, re.I) or re.search(
                rf"{w}[^.\n\d]{{0,40}}(\d{{1,2}}(?:\.\d)?\+?)\s*(?:years?|yrs?)", text, re.I)
            if m:
                return f"{m.group(1)} years"
        return ""

    certs = []
    for ln in lines:
        if re.search(r"certifi", ln, re.I) and len(ln) < 160:
            for part in re.split(r"[|;•·]|,(?![^(]*\))", ln):
                part = part.strip(" -*•\t")
                if re.search(r"certified|administrator|architect|consultant|developer|associate|specialist", part, re.I) and not re.fullmatch(r"certifications?:?", part, re.I):
                    certs.append(re.sub(r"^certifications?:\s*", "", part, flags=re.I))
    techs = []
    for t in topics():
        if any(has(k, text) for k in t["keywords"]):
            techs.append(t["name"])
    projects = []
    marks = [i for i, ln in enumerate(lines) if re.match(r"(?:project|client|engagement)(?:\s*(?:name|title|\d+|#\d+))?\s*[:\-–]\s*\S", ln, re.I)]
    for n, i in enumerate(marks[:8]):
        end = marks[n + 1] if n + 1 < len(marks) else min(len(lines), i + 14)
        body = lines[i + 1:end]
        role = next((re.sub(r"^\w[\w ]*?[:\-–]\s*", "", b) for b in body if re.match(r"role|position|designation", b, re.I)), "")
        projects.append({
            "name": re.sub(r"^[^:\-–]+[:\-–]\s*", "", lines[i])[:200], "candidate_responsibility": role,
            "implementation_scope": "\n".join(b for b in body if not re.match(r"role|position|designation", b, re.I))[:2500],
            "technology_landscape": ", ".join(t["name"] for t in topics() if any(has(k, "\n".join(body)) for k in t["keywords"])),
            "business_problem": "", "architecture_decisions": "", "claimed_achievements": "",
            "validation_questions": [
                "Which part of this project did you personally build, and which object or component was the hardest?",
                "What was the transaction or data volume, and what broke first?",
                "Which alternative design did you reject, and why?",
            ],
            "missing_details": [m for m, w in (("Data or transaction volume", r"\d[\d,.]*\s*(?:k|m|million|lakh|records|users|transactions)"),
                                               ("Own role in design decisions", r"\bdesigned|architect"), ("Production incidents and support", r"incident|production support|hypercare"))
                                if not re.search(w, "\n".join(body), re.I)],
        })
    return {
        "name": "", "total_experience": years("experience", "IT", "total"), "salesforce_experience": years("salesforce", "sfdc"),
        "cloud_experience": "", "industry_experience": "", "certifications": list(dict.fromkeys(certs))[:20], "technologies": techs,
        "responsibilities": [], "projects": projects,
    }


def extract_job(text: str) -> dict:
    lines = [ln.strip(" -*•\t") for ln in text.splitlines() if ln.strip()]
    reqs = [ln for ln in lines if 15 < len(ln) < 260 and (topic_scores(ln) or re.search(r"experience|must|knowledge|ability|years", ln, re.I))]
    return {"title": lines[0][:120] if lines else "", "seniority": "", "requirements": reqs[:20]}
