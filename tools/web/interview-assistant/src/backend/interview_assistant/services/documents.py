"""Text from PDF, DOCX and plain-text files. File content is data and is never executed."""
from __future__ import annotations

import hashlib
import io
import zipfile
from pathlib import Path

from docx import Document
from docx.table import Table
from docx.text.paragraph import Paragraph
from pypdf import PdfReader
from sqlalchemy import select
from sqlalchemy.orm import Session

from ..config import sub_dir
from ..models import Resume

MAX_BYTES = 20 * 1024 * 1024


class BadDocument(ValueError):
    pass


def docx_text(data: bytes) -> str:
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        if sum(i.file_size for i in z.infolist()) > 200 * 1024 * 1024:
            raise BadDocument("The document is too large when unpacked.")
    doc, out = Document(io.BytesIO(data)), []
    for item in doc.iter_inner_content():
        if isinstance(item, Paragraph):
            out.append(item.text)
        elif isinstance(item, Table):
            for row in item.rows:
                cells = []
                for c in row.cells:
                    t = c.text.strip()
                    if t and (not cells or cells[-1] != t):
                        cells.append(t)
                out.append(" | ".join(cells))
    return "\n".join(out)


def decode(data: bytes) -> str:
    for enc in ("utf-8-sig", "utf-16") if data[:2] in (b"\xff\xfe", b"\xfe\xff") else ("utf-8-sig", "cp1252"):
        try:
            return data.decode(enc)
        except UnicodeDecodeError:
            continue
    return data.decode("utf-8", errors="replace")


def extract(filename: str, data: bytes) -> str:
    if len(data) > MAX_BYTES:
        raise BadDocument("The file is larger than 20 MB.")
    ext = Path(filename).suffix.lower()
    try:
        if ext == ".pdf":
            text = "\n".join(p.extract_text() or "" for p in PdfReader(io.BytesIO(data)).pages)
            if len(text.strip()) < 30:
                raise BadDocument("This PDF has no readable text (it may be a scan). Paste the text instead.")
        elif ext == ".docx":
            text = docx_text(data)
        elif ext in (".txt", ".md", ".text"):
            text = decode(data)
        else:
            raise BadDocument("Use a PDF, DOCX or text file.")
    except BadDocument:
        raise
    except Exception as e:
        raise BadDocument(f"The file could not be read: {type(e).__name__}.") from e
    return text.replace("\x00", "").strip()


def store(candidate_id: str, filename: str, data: bytes) -> tuple[str, str]:
    digest = hashlib.sha256(data).hexdigest()
    path = sub_dir("attachments") / f"{candidate_id}_{digest[:12]}{Path(filename).suffix.lower()}"
    path.write_bytes(data)
    return str(path), digest


def remove_files(s: Session, candidate_id: str) -> None:
    root = sub_dir("attachments").resolve()
    for r in s.scalars(select(Resume).where(Resume.candidate_id == candidate_id)):
        if r.file_path:
            p = Path(r.file_path).resolve()
            if p.is_relative_to(root):
                p.unlink(missing_ok=True)
