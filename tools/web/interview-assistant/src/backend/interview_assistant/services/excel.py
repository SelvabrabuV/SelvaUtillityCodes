"""Fills a copy of the interviewer's own assessment workbook. The original is only read.

Cells are found by their labels, because the sheet's rows differ slightly between copies.
Every rating and comment cell in the skill table is rewritten or cleared, so nothing from a
previous candidate can remain when an already filled sheet is imported as the template."""
from __future__ import annotations

import hashlib
import re
import zipfile
from copy import copy
from pathlib import Path

from openpyxl import load_workbook
from openpyxl.cell.cell import MergedCell
from openpyxl.utils import get_column_letter

from ..config import sub_dir
from .export import put

ROW_RULES = [  # first match wins; compared with the row label
    (r"sales cloud", "skill-sales-cloud"), (r"service cloud", "skill-service-cloud"), (r"community|experience cloud", "skill-experience-cloud"),
    (r"marketing cloud", "skill-marketing-cloud"), (r"commerce", "skill-commerce-cloud"), (r"\bcpq\b", "skill-cpq"), (r"billing", "skill-billing"),
    (r"financial", "skill-fsc"), (r"field service", "skill-field-service"), (r"^health cloud(?!.*(appointment|wearable))", "skill-health-cloud"),
    (r"^chat|live agent", "skill-chat"), (r"\bcti\b|voice", "skill-cti"), (r"einstein|agentforce", "skill-einstein"), (r"mulesoft", "skill-mulesoft"),
    (r"tableau", "skill-tableau"), (r"^integrations?\b", "skill-integrations"), (r"lightning comp|aura", "skill-aura"), (r"^lwc|lightning web", "skill-lwc"),
    (r"ui/?ux", "skill-uiux"), (r"visual ?force", "skill-visualforce"), (r"batch apex", "skill-batch-apex"), (r"^apex", "skill-apex"),
    (r"data migration", "skill-data-migration"), (r"devops", "skill-devops-tools"), (r"code migration", "skill-code-migration"),
    (r"release management", "skill-release-management"), (r"^communication", "communication"), (r"clear thinking", "skill-clear-thinking"),
    (r"problem solving", "skill-problem-solving"), (r"team spirit", "skill-team-spirit"), (r"team management", "skill-team-management"),
]
CELL_RULES = [  # label at the start of a cell -> value written after it
    (r"candidate name\s*:", "candidate_name"), (r"total experience\s*:", "experience"), (r"position interviewed for\s*:", "position"),
    (r"interview date\s*:", "date"), (r"overall rating\s*:", "overall"),
]
VALUES = {
    "candidate_name": "Candidate name", "experience": "Experience", "position": "Position", "date": "Interview date", "overall": "Overall rating",
    "feedback": "Overall feedback", "decision": "Decision", "panel": "Interview panel", "round": "Round",
}


def _text(cell) -> str:
    return str(cell.value).strip() if cell.value is not None else ""


def compatibility(path: Path) -> list[str]:
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
    checks = [("xl/charts/", "charts"), ("xl/drawings/", "shapes or pictures"), ("xl/externalLinks/", "links to other workbooks"),
              ("xl/ctrlProps/", "form controls"), ("xl/pivotTables/", "pivot tables"), ("xl/activeX/", "ActiveX controls")]
    return [f"The workbook has {what}. These may not survive in the filled copy; compare one export with the original." for prefix, what in checks if any(n.startswith(prefix) for n in names)]


def detect(path: Path) -> dict:
    """Propose a mapping. The interviewer can edit it."""
    wb = load_workbook(path)
    best: dict | None = None
    for ws in wb.worksheets:
        m = {"sheet": ws.title, "label_col": "A", "rating_col": "B", "comment_col": "C", "rows": [], "cells": []}
        header = end = None
        for row in ws.iter_rows(max_row=min(ws.max_row, 400), max_col=min(ws.max_column, 30)):
            for c in row:
                t = _text(c)
                if not t:
                    continue
                if header is None and re.fullmatch(r"skill", t, re.I):
                    header, m["label_col"] = c.row, c.column_letter
                    for o in ws[c.row]:
                        if re.match(r"rating", _text(o), re.I):
                            m["rating_col"] = o.column_letter
                        elif re.match(r"comment", _text(o), re.I):
                            m["comment_col"] = o.column_letter
                for rx, key in CELL_RULES:
                    if hit := re.match(rx, t, re.I):
                        right = ws.cell(c.row, c.column + 1)
                        value = _text(right)
                        if not t[hit.end():].strip() and value and not any(re.match(r, value, re.I) for r, _ in CELL_RULES):
                            # The label stands alone and the value is in the next cell.
                            m["cells"].append({"cell": right.coordinate, "value": key, "prefix": ""})
                        else:
                            m["cells"].append({"cell": c.coordinate, "value": key, "prefix": t[: hit.end()] + " "})
                if header and end is None and re.match(r"overall feedback", t, re.I):
                    end = c.row
                    m["cells"].append({"cell": f"{c.column_letter}{c.row + 1}", "value": "feedback", "prefix": ""})
                if re.match(r"decision", t, re.I) or re.match(r"interview panel", t, re.I):
                    nxt = f"{get_column_letter(c.column + 1)}{c.row}"
                    m["cells"].append({"cell": nxt, "value": "decision" if t[0] in "dD" else "panel", "prefix": ""})
        if header:
            for r in range(header + 1, end or min(ws.max_row, header + 120) + 1):
                label = _text(ws[f"{m['label_col']}{r}"])
                if label and r != end:
                    key = next((k for rx, k in ROW_RULES if re.search(rx, label.replace("�", "-"), re.I)), "")
                    m["rows"].append({"row": r, "label": label, "competency": key})
        if best is None or len(m["rows"]) + len(m["cells"]) > len(best["rows"]) + len(best["cells"]):
            best = m
    if not best or not (best["rows"] or best["cells"]):
        raise ValueError("No assessment table was recognised. Expected a column headed 'Skill' with ratings next to it.")
    return best


def import_template(filename: str, data: bytes) -> tuple[Path, str, dict, list[str]]:
    ext = Path(filename).suffix.lower()
    if ext not in (".xlsx", ".xlsm"):
        raise ValueError("Use an .xlsx or .xlsm workbook. Open an .xlsb file in Excel and save it as .xlsx first.")
    digest = hashlib.sha256(data).hexdigest()
    path = sub_dir("templates") / f"{digest[:16]}{ext}"
    path.write_bytes(data)
    try:
        mapping, warnings = detect(path), compatibility(path)
    except (zipfile.BadZipFile, KeyError) as e:
        path.unlink(missing_ok=True)
        raise ValueError("The file is not a readable Excel workbook.") from e
    except ValueError:
        path.unlink(missing_ok=True)
        raise
    ws = load_workbook(path)[mapping["sheet"]]
    mapped = {c["cell"] for c in mapping["cells"]}
    first = min((r["row"] for r in mapping["rows"]), default=1) - 1  # the header row
    kept = [c.coordinate for row in ws.iter_rows(max_row=max(first - 1, 1), min_col=2, max_col=26) for c in row if _text(c) and c.coordinate not in mapped]
    if kept:
        warnings.append(f"These cells keep their text in every copy; check that none is about a candidate: {', '.join(kept[:12])}")
    if any(_text(ws[f"{mapping['rating_col']}{r['row']}"]) for r in mapping["rows"]):
        warnings.append("This sheet already holds ratings for someone. They are cleared in every filled copy.")
    un = [r["label"] for r in mapping["rows"] if not r["competency"]]
    if un:
        warnings.append(f"{len(un)} rows are not mapped and stay empty: {', '.join(un[:6])}{'…' if len(un) > 6 else ''}")
    return path, digest, mapping, warnings


def values(f: dict, n: dict) -> dict:
    s, c, m = f["session"], f["candidate"], f["matrix"]
    exp = "; ".join(x for x in (f"{c['total_experience']} IT" if c["total_experience"] else "", f"{c['salesforce_experience']} Salesforce" if c["salesforce_experience"] else "") if x)
    return {
        "candidate_name": c["name"], "experience": exp, "position": s["applied_role"] or s["role_name"], "date": s["interview_date"],
        "overall": f"{m['weighted']:g}/5" if m["weighted"] is not None else "Not assessed", "feedback": n.get("portal_feedback", ""),
        "decision": s["decision_label"], "panel": s["interview_panel"], "round": s["round"],
    }


def _anchor(ws, ref: str):
    cell = ws[ref]
    if isinstance(cell, MergedCell):
        for rng in ws.merged_cells.ranges:
            if ref in rng:
                return ws.cell(rng.min_row, rng.min_col)
    return cell


def fill(template: Path, mapping: dict, f: dict, n: dict, out: Path) -> list[str]:
    """Write the copy, reopen it and compare its structure with the template."""
    if out.resolve() == template.resolve():
        raise ValueError("The template must not be overwritten.")
    before = hashlib.sha256(template.read_bytes()).hexdigest()
    wb = load_workbook(template, keep_vba=template.suffix == ".xlsm", rich_text=True)
    ws, vals = wb[mapping["sheet"]], values(f, n)
    scores = {r["key"]: r for r in f["matrix"]["rows"]}

    def write(ref: str, value) -> None:
        cell = _anchor(ws, ref)
        if cell.data_type == "f" and not (isinstance(value, str) and value):
            return  # keep the workbook's own formulas
        put(cell, value)

    for r in mapping["rows"]:
        sc = scores.get(r.get("competency") or "")
        done = bool(sc and sc["state"] == "assessed")
        rating = (int(sc["rating"]) if float(sc["rating"]).is_integer() else sc["rating"]) if done else None
        for col, v in ((mapping["rating_col"], rating), (mapping["comment_col"], (sc["comments"] or None) if done else None)):
            if not isinstance(ws[f"{col}{r['row']}"], MergedCell):
                write(f"{col}{r['row']}", v)
    for c in mapping["cells"]:
        write(c["cell"], f"{c.get('prefix', '')}{vals.get(c['value'], '')}".strip() or None)
    wb.save(out)
    return verify(template, out) + ([] if hashlib.sha256(template.read_bytes()).hexdigest() == before else ["The template changed during export."])


def verify(template: Path, out: Path) -> list[str]:
    a, b, problems = load_workbook(template), load_workbook(out), []
    seen: dict[tuple[int, int], bool] = {}

    def same_style(c, o) -> bool:
        key = (c.style_id, o.style_id)
        if key not in seen:  # copy() unwraps openpyxl's proxies, which do not compare by value
            seen[key] = all(copy(getattr(c, p)) == copy(getattr(o, p)) for p in ("font", "fill", "border", "alignment", "number_format"))
        return seen[key]

    if a.sheetnames != b.sheetnames:
        problems.append("Sheet names differ.")
    for x in a.worksheets:
        y = b[x.title] if x.title in b.sheetnames else None
        if y is None:
            continue
        if {str(r) for r in x.merged_cells.ranges} != {str(r) for r in y.merged_cells.ranges}:
            problems.append(f"{x.title}: merged cells differ.")
        if {k: d.width for k, d in x.column_dimensions.items()} != {k: d.width for k, d in y.column_dimensions.items()}:
            problems.append(f"{x.title}: column widths differ.")
        for row in x.iter_rows():
            for c in row:
                o = y[c.coordinate]
                if c.data_type == "f" and o.data_type != "f":
                    problems.append(f"{x.title}!{c.coordinate}: a formula was replaced.")
                if c.has_style and not same_style(c, o):
                    problems.append(f"{x.title}!{c.coordinate}: formatting differs.")
    return problems[:20]
