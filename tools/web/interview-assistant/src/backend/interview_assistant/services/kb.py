"""Local reference library with full-text search."""
from __future__ import annotations

import re
from urllib.parse import urlparse

from sqlalchemy import text
from sqlalchemy.orm import Session

from ..db import fts_query
from ..models import KBDocument, uid

OFFICIAL_HOSTS = ("salesforce.com", "force.com", "mulesoft.com", "tableau.com")
KINDS = {"official": "Verified platform documentation", "architecture": "Architecture recommendation", "personal": "Interviewer's own notes"}


def is_official_url(url: str) -> bool:
    host = (urlparse(url).hostname or "").lower()
    return any(host == h or host.endswith("." + h) for h in OFFICIAL_HOSTS)


def chunks(content: str, size: int = 1400) -> list[str]:
    out, cur = [], ""
    for para in re.split(r"\n\s*\n", content):
        for piece in [para[i:i + size] for i in range(0, len(para), size)] or [""]:
            if cur and len(cur) + len(piece) > size:
                out.append(cur)
                cur = ""
            cur = f"{cur}\n\n{piece}".strip()
    return out + ([cur] if cur else [])


def save(s: Session, doc: KBDocument) -> KBDocument:
    if doc.kind not in KINDS:
        raise ValueError("Unknown document type")
    if doc.kind == "official" and not is_official_url(doc.source_url):
        raise ValueError("Official documents need their Salesforce or MuleSoft source address.")
    doc.id = doc.id or uid()
    s.add(doc)
    s.flush()
    s.execute(text("DELETE FROM kb_fts WHERE doc_id=:i"), {"i": doc.id})
    for c in chunks(doc.content):
        s.execute(text("INSERT INTO kb_fts(doc_id, title, body) VALUES (:i, :t, :b)"), {"i": doc.id, "t": doc.title, "b": c})
    return doc


def delete(s: Session, doc_id: str) -> None:
    s.execute(text("DELETE FROM kb_fts WHERE doc_id=:i"), {"i": doc_id})
    s.execute(text("DELETE FROM kb_documents WHERE id=:i"), {"i": doc_id})


def search(s: Session, query: str, limit: int = 8) -> list[dict]:
    q = fts_query(query)
    if not q:
        return []
    return [dict(r._mapping) for r in s.execute(text("SELECT doc_id, body FROM kb_fts WHERE kb_fts MATCH :q ORDER BY rank LIMIT :n"), {"q": q, "n": limit})]
