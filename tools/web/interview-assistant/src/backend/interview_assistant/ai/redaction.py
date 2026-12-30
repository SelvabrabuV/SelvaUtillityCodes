"""Reversible PII redaction for text that leaves the machine. Placeholders in the
answer are turned back locally, so quotes still match the transcript."""
from __future__ import annotations

import re

_PATTERNS = [
    ("EMAIL", re.compile(r"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")),
    ("URL", re.compile(r"(?:https?://|www\.|linkedin\.com/)[^\s)>\]]+", re.I)),
    ("ID", re.compile(r"\b(?:[A-Z]{5}\d{4}[A-Z]|\d{4}[ -]\d{4}[ -]\d{4}(?:[ -]\d{4})?|\d{3}-\d{2}-\d{4})\b")),
    ("PHONE", re.compile(r"(?<![\w#.])(?:\+\d{1,3}[ -]?)?(?:\(\d{2,5}\)[ -]?)?(?:\d{5}[ -]\d{5}|\d{3,5}[ -]?\d{3}[ -]?\d{3,4})(?!\w|\.\d)")),
]


class Redactor:
    def __init__(self, enabled: bool = True, names: list[str] | None = None, terms: list[str] | None = None):
        self.enabled = enabled
        self._to: dict[str, str] = {}
        self._from: dict[str, str] = {}
        self._words: list[tuple[re.Pattern, str]] = []
        if not enabled:
            return
        for name in names or []:
            parts = [name.strip()] + [p for p in name.split() if len(p) > 2]
            for p in parts:
                if p:
                    self._words.append((re.compile(rf"\b{re.escape(p)}\b", re.I), "[CANDIDATE]"))
        if names and names[0].strip():
            self._from["[CANDIDATE]"] = names[0].strip()
        for i, term in enumerate(t for t in (terms or []) if t.strip()):
            tag = f"[TERM_{i + 1}]"
            self._words.append((re.compile(rf"(?<!\w){re.escape(term.strip())}(?!\w)", re.I), tag))
            self._from[tag] = term.strip()

    def redact(self, text: str) -> str:
        if not self.enabled or not text:
            return text
        for kind, pattern in _PATTERNS:
            text = pattern.sub(lambda m, k=kind: self._tag(k, m.group(0)), text)
        for pattern, tag in self._words:
            text = pattern.sub(tag, text)
        return text

    def _tag(self, kind: str, value: str) -> str:
        if value not in self._to:
            tag = f"[{kind}_{sum(1 for t in self._from if t.startswith(f'[{kind}_')) + 1}]"
            self._to[value] = tag
            self._from[tag] = value
        return self._to[value]

    def restore(self, value):
        if isinstance(value, str):
            for tag, original in self._from.items():
                value = value.replace(tag, original)
            return value
        if isinstance(value, list):
            return [self.restore(v) for v in value]
        if isinstance(value, dict):
            return {k: self.restore(v) for k, v in value.items()}
        return value
