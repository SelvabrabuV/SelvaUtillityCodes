"""Checks applied to every model answer, independent of the prompt:
quotes must exist in the transcript, and conduct accusations are removed."""
from __future__ import annotations

import re
import unicodedata
from typing import Iterable

_ACCUSE = re.compile(
    r"\b(?:cheat\w*|lying|liar|lied|dishonest\w*|decept\w*|deceiv\w*|fraud\w*|fabricat\w*|plagiar\w*|"
    r"proxy (?:candidate|interview\w*)|outside (?:help|assistance)|misconduct|untrustworthy|"
    r"(?:reading|reads?) (?:\w+ ){0,3}(?:from|off) (?:a|the|their|his|her|another) (?:\w+ )?(?:screen|script|notes?|window)|"
    r"(?:strong|heavy|thick|poor|bad|broken) (?:accent|english|grammar)|nervous\w*|personality disorder)\b"
    r"|\bcandidate\b[^.!?]{0,40}\b(?:using|used|uses|assisted by|help from|fed by|copied from)\b[^.!?]{0,20}"
    r"\b(?:ai|chatgpt|gpt|copilot|llm|second screen|someone|another person)\b",
    re.I,
)
# Security vocabulary that is legitimate in a Salesforce discussion.
_ALLOWED = re.compile(r"fraud (?:detection|management|prevention|case|rule|team|analytics)|fabric\b|data fabric", re.I)


def is_accusation(text: str) -> bool:
    return bool(_ACCUSE.search(_ALLOWED.sub(" ", text or "")))


def scrub_text(text: str) -> tuple[str, int]:
    """Drop sentences that accuse the candidate. Returns (clean text, removed count)."""
    if not is_accusation(text):
        return text, 0
    out, removed = [], 0
    for para in text.split("\n"):
        keep = []
        for sentence in re.split(r"(?<=[.!?])\s+", para):
            if is_accusation(sentence):
                removed += 1
            else:
                keep.append(sentence)
        out.append(" ".join(keep))
    return "\n".join(out).strip(), removed


def scrub_list(items: Iterable[str]) -> list[str]:
    return [i for i in items if i and i.strip() and not is_accusation(i)]


def norm(text: str) -> str:
    text = unicodedata.normalize("NFKC", text or "").lower()
    return " ".join(re.sub(r"[^\w]+", " ", text).split())


def quote_matches(quote: str, source: str) -> bool:
    q = norm(quote)
    return len(q) >= 3 and f" {q} " in f" {norm(source)} "
