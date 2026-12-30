"""Transcript files: Teams VTT/DOCX, VTT, SRT, JSON/JSONL, TXT, Smeargle Markdown."""
from __future__ import annotations

import html
import json
import re
from datetime import datetime, timedelta, timezone
from pathlib import Path

from ..services.documents import BadDocument, decode, docx_text
from ..services.transcript import IncomingEvent

_CUE = re.compile(r"(?:(\d+):)?(\d{1,2}):(\d{2})[.,](\d{1,3})\s*-->")
_VOICE = re.compile(r"<v(?:\.[^ >]*)?\s+([^>]+)>", re.I)
_CLOCK = r"(?:(\d{1,2}):)?(\d{1,2}):(\d{2})(?:\.\d+)?"
_LABEL = re.compile(r"^([^\W\d_][\w .,'()&/-]{0,60}?)\s*:\s+(\S.*)$")
_BRACKET = re.compile(rf"^\[{_CLOCK}\]\s*(.*)$")
_TEAMS_HEAD = re.compile(rf"^([^\W\d_][^\n]{{1,70}}?)\s{{1,6}}{_CLOCK}$")
_SMEARGLE_LINE = re.compile(r"^(\d{2}):(\d{2}):(\d{2})\s+(.*)$")


def _at(base: datetime, h, m, s, ms=0) -> str:
    return (base + timedelta(hours=int(h or 0), minutes=int(m), seconds=int(s), milliseconds=int(ms))).isoformat()


def _event(label: str, text: str, ts: str | None, i: int) -> IncomingEvent:
    return IncomingEvent(speaker_label=label.strip(), text=text, timestamp=ts, sequence=i, event_id=f"line-{i}")


def _cues(text: str, base: datetime) -> list[IncomingEvent]:
    out: list[IncomingEvent] = []
    label = ""
    for part in re.split(r"\r?\n\s*\r?\n", text):
        m = _CUE.search(part)
        if not m:
            continue
        body = part[part.index("\n", m.start()) + 1:] if "\n" in part[m.start():] else ""
        ts = _at(base, m[1], m[2], m[3], m[4].ljust(3, "0"))
        for chunk in re.split(r"(?=<v[ .])", body):
            v = _VOICE.search(chunk)
            clean = " ".join(html.unescape(re.sub(r"<[^>]+>", "", chunk)).split())
            if not clean:
                continue
            speaker = html.unescape(v[1]) if v else ""
            if not v and (lm := _LABEL.match(clean)):
                speaker, clean = lm[1], lm[2]
            label = speaker or label
            out.append(_event(label, clean, ts, len(out)))
    return out


def _json(text: str, base: datetime) -> list[IncomingEvent]:
    try:
        data = json.loads(text)
    except json.JSONDecodeError:
        data = [json.loads(ln) for ln in text.splitlines() if ln.strip()]
    if isinstance(data, dict):
        data = next((data[k] for k in ("events", "segments", "transcript", "entries", "results") if isinstance(data.get(k), list)), [data])
    return from_dicts(data, base)


def from_dicts(items: list, base: datetime | None = None) -> list[IncomingEvent]:
    """Accepts the normalized event and common field names of other tools."""
    base, out = base or datetime.now(timezone.utc), []
    for i, d in enumerate(items):
        if not isinstance(d, dict):
            continue

        def pick(*names):
            return next((d[n] for n in names if d.get(n) not in (None, "")), None)

        text = pick("text", "content", "utterance", "transcript")
        if not isinstance(text, str) and not d.get("deleted"):
            continue
        ts = pick("timestamp", "created_at", "time", "startDateTime")
        off = pick("offset_sec", "offsetSec", "start", "offset")
        if not (isinstance(ts, str) and re.match(r"\d{4}-\d\d-\d\dT", ts)):
            ts = _at(base, 0, 0, int(float(off)), int(float(off) % 1 * 1000)) if isinstance(off, (int, float)) else None
        seq = pick("sequence", "seq", "index")
        out.append(IncomingEvent(
            event_id=str(pick("event_id", "id", "segment_id") or f"line-{i}"), speaker=str(d.get("speaker") or "unknown"),
            speaker_label=str(pick("speaker_label", "speakerName", "speaker_name") or ""), timestamp=ts, text=text or "",
            is_final=bool(d.get("is_final", d.get("isFinal", True))), sequence=int(seq) if isinstance(seq, (int, float)) else i,
            deleted=bool(d.get("deleted")),
        ))
    return out


def _smeargle(text: str) -> list[IncomingEvent]:
    m = re.search(r"^date: (\d{4}-\d\d-\d\d).*?\(UTC([+-])(\d\d):(\d\d)\)", text, re.M)
    if m:
        off = timedelta(hours=int(m[3]), minutes=int(m[4])) * (1 if m[2] == "+" else -1)
        day = datetime.fromisoformat(m[1]).replace(tzinfo=timezone(off))
    else:
        day = datetime.now().astimezone().replace(hour=0, minute=0, second=0, microsecond=0)
    out, label, prev = [], "", None
    for ln in text.splitlines():
        if ln.startswith("## "):
            label = ln[3:].strip()
        elif lm := _SMEARGLE_LINE.match(ln):
            secs = int(lm[1]) * 3600 + int(lm[2]) * 60 + int(lm[3])
            if prev is not None and secs < prev - 43200:  # past midnight
                day += timedelta(days=1)
            prev = secs
            out.append(_event(label, lm[4], (day + timedelta(seconds=secs)).isoformat(), len(out)))
    return out


def _plain(text: str, base: datetime) -> list[IncomingEvent]:
    out: list[IncomingEvent] = []
    label, ts = "", None
    for raw in text.splitlines():
        ln = raw.strip()
        if not ln or ln.upper() == "WEBVTT":
            continue
        if m := _TEAMS_HEAD.match(ln):  # "Name   0:12" then text on the next lines
            label, ts = m[1].strip(), _at(base, m[2], m[3], m[4])
            continue
        if m := _BRACKET.match(ln):
            ts, ln = _at(base, m[1], m[2], m[3]), m[4]
        if m := _LABEL.match(ln):
            label, ln = m[1].strip(), m[2]
        if ln:
            out.append(_event(label, ln, ts, len(out)))
    if all(e.timestamp is None for e in out):
        for i, e in enumerate(out):  # keep the order of the file
            e.timestamp = IncomingEvent(timestamp=(base + timedelta(milliseconds=i)).isoformat()).timestamp
    return out


def parse(filename: str, data: bytes, base: datetime | None = None) -> list[IncomingEvent]:
    ext = Path(filename).suffix.lower()
    base = base or datetime.now(timezone.utc)
    try:
        if ext == ".docx":
            return _plain(docx_text(data), base)
        text = decode(data)
        if text.startswith("# Smeargle transcript"):
            return _smeargle(text)
        if ext in (".vtt", ".srt") or (ext == ".txt" and _CUE.search(text)):
            return _cues(text.replace("\r\n", "\n"), base)
        if ext in (".json", ".jsonl", ".ndjson"):
            return _json(text, base)
        if ext in (".txt", ".md", ""):
            return _plain(text, base)
    except (ValueError, KeyError, json.JSONDecodeError) as e:
        raise BadDocument(f"The transcript could not be read: {e}") from e
    raise BadDocument("Use a TXT, VTT, SRT, JSON or DOCX transcript.")
