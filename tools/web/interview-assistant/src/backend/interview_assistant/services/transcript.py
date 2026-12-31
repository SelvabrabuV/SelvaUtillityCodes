"""Stores normalized transcript events. Rules:
- the same event id with the same content is ignored (duplicate, reconnect, restart)
- a final line never goes back to partial
- changed text creates a revision; the interviewer's own correction always wins
- a line removed upstream is marked, not deleted"""
from __future__ import annotations

import uuid
from datetime import datetime, timezone

from pydantic import BaseModel, Field, field_validator
from sqlalchemy import func, select
from sqlalchemy.orm import Session

from ..models import InterviewSession, TranscriptEvent, TranscriptRevision, TranscriptSource, now, uid
from . import settings

SPEAKERS = ("interviewer", "interviewer2", "candidate", "unknown")


class IncomingEvent(BaseModel):
    """The normalized transcript event. Extra keys from other tools are ignored."""
    session_id: str | None = None
    event_id: str | None = None
    speaker: str = "unknown"
    speaker_label: str = ""
    timestamp: str | None = None
    text: str = Field("", max_length=20000)
    is_final: bool = True
    sequence: int | None = None
    deleted: bool = False

    @field_validator("timestamp")
    @classmethod
    def _utc(cls, v: str | None) -> str | None:
        if not v:
            return None
        dt = datetime.fromisoformat(v.replace("Z", "+00:00"))
        dt = dt.astimezone(timezone.utc)  # naive values are taken as local time
        return dt.isoformat(timespec="milliseconds").replace("+00:00", "Z")


def stable_id(*parts) -> str:
    return str(uuid.uuid5(uuid.NAMESPACE_URL, "interview-assistant:" + "\x1f".join(str(p) for p in parts)))


def _event_uuid(session_id: str, source_id: str | None, e: IncomingEvent) -> str:
    if e.event_id:
        try:
            return str(uuid.UUID(e.event_id))
        except ValueError:
            return stable_id(session_id, source_id or "", e.event_id)
    if e.sequence is not None:
        return stable_id(session_id, source_id or "", "seq", e.sequence)
    return stable_id(session_id, source_id or "", e.timestamp or "", e.speaker_label or e.speaker, e.text)


def resolve_speaker(e: IncomingEvent, speaker_map: dict) -> tuple[str, str]:
    label = (e.speaker_label or (e.speaker if e.speaker not in SPEAKERS else "")).strip()
    mapped = speaker_map.get(label) or speaker_map.get(e.speaker)
    if mapped in SPEAKERS:
        return mapped, label
    if e.speaker in SPEAKERS and e.speaker != "unknown":
        return e.speaker, label
    if label and label.lower() in {x.lower() for x in settings.get().transcription.interviewer_labels}:
        return "interviewer", label
    return "unknown", label


def ingest(s: Session, session_id: str, events: list[IncomingEvent], source: TranscriptSource | None = None) -> list[TranscriptEvent]:
    """Returns the rows that were added or changed."""
    sess = s.get(InterviewSession, session_id)
    if sess is None:
        raise LookupError("Interview not found")
    changed: list[TranscriptEvent] = []
    source_id = source.id if source else None
    smap = dict(source.speaker_map or {}) if source else {}
    for e in events:
        eid = _event_uuid(session_id, source_id, e)
        row = s.scalar(select(TranscriptEvent).where(TranscriptEvent.session_id == session_id, TranscriptEvent.event_id == eid))
        body = " ".join(e.text.split())
        if e.deleted:
            if row and not row.retracted:
                row.retracted = True
                changed.append(row)
            continue
        if not body:
            continue
        speaker, label = resolve_speaker(e, smap)
        if row is None:
            sess.ingest_counter += 1
            row = TranscriptEvent(
                session_id=session_id, event_id=eid, source_id=source_id, speaker=speaker, speaker_label=label,
                timestamp=e.timestamp or now(), text=body, original_text=body, is_final=e.is_final,
                sequence=e.sequence if e.sequence is not None else sess.ingest_counter, ingest_no=sess.ingest_counter,
            )
            s.add(row)
            s.flush()
            changed.append(row)
            continue
        if row.is_final and not e.is_final:
            continue  # a late partial must not replace the final text
        dirty = False
        if row.original_text != body:
            if row.is_final:
                s.add(TranscriptRevision(event_pk=row.id, text=row.text, speaker=row.speaker, reason="source_update"))
                row.revision += 1
            row.original_text = body
            if not row.text_corrected:
                row.text = body
            dirty = True
        if e.is_final and not row.is_final:
            row.is_final = dirty = True
        if row.retracted:
            row.retracted, dirty = False, True
        if not row.speaker_corrected and (row.speaker_label != label or row.speaker != speaker):
            row.speaker, row.speaker_label, dirty = speaker, label, True
        if dirty:
            changed.append(row)
    if source and changed:
        source.last_event_at = now()
    return changed


def correct(s: Session, session_id: str, event_pk: int, *, text: str | None = None, speaker: str | None = None,
            apply_to_label: bool = False, bookmarked: bool | None = None) -> list[TranscriptEvent]:
    row = s.get(TranscriptEvent, event_pk)
    if row is None or row.session_id != session_id:
        raise LookupError("Transcript line not found")
    changed = [row]
    if bookmarked is not None:
        row.bookmarked = bookmarked
    if text is not None and text.strip() and text.strip() != row.text:
        s.add(TranscriptRevision(event_pk=row.id, text=row.text, speaker=row.speaker, reason="interviewer"))
        row.text, row.text_corrected, row.revision = text.strip(), True, row.revision + 1
    if speaker is not None:
        if speaker not in SPEAKERS:
            raise ValueError("Unknown speaker")
        targets = [row]
        if apply_to_label and row.speaker_label:
            targets = list(s.scalars(select(TranscriptEvent).where(
                TranscriptEvent.session_id == session_id, TranscriptEvent.speaker_label == row.speaker_label,
                (TranscriptEvent.speaker_corrected.is_(False)) | (TranscriptEvent.id == row.id),
            )))
            for src in s.scalars(select(TranscriptSource).where(TranscriptSource.session_id == session_id)):
                src.speaker_map = {**(src.speaker_map or {}), row.speaker_label: speaker}
        first = None
        for t in targets:
            if t.speaker == speaker:
                continue
            s.add(TranscriptRevision(event_pk=t.id, text=t.text, speaker=t.speaker, reason="speaker"))
            t.speaker = speaker
            t.speaker_corrected = not apply_to_label or t.id == row.id and not row.speaker_label
            first = min(first or t.ingest_no, t.ingest_no)
            if t is not row:
                changed.append(t)
        if first is not None:  # analyse the relabelled lines again
            sess = s.get(InterviewSession, session_id)
            sess.analyzed_upto = min(sess.analyzed_upto, first - 1)
    return changed


def listing(s: Session, session_id: str) -> list[dict]:
    return [r.to_dict() for r in s.scalars(
        select(TranscriptEvent).where(TranscriptEvent.session_id == session_id)
        .order_by(TranscriptEvent.timestamp, TranscriptEvent.sequence, TranscriptEvent.ingest_no)
    )]


def add_source(s: Session, session_id: str, kind: str, config: dict, *, active: bool) -> TranscriptSource:
    # Speakers already identified in this interview carry over to a new source.
    smap: dict = {}
    for old in s.scalars(select(TranscriptSource).where(TranscriptSource.session_id == session_id).order_by(TranscriptSource.created_at)):
        smap |= old.speaker_map or {}
    src = TranscriptSource(id=uid(), session_id=session_id, kind=kind, config=config, speaker_map=smap | config.pop("speaker_map", {}),
                           active=active, status="starting" if active else "done")
    s.add(src)
    s.flush()
    return src


def count_final(s: Session, session_id: str) -> int:
    return s.scalar(select(func.count()).select_from(TranscriptEvent).where(TranscriptEvent.session_id == session_id, TranscriptEvent.is_final.is_(True)))
