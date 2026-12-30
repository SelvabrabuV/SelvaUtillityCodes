"""Renders the assessment. One list of blocks feeds every document format."""
from __future__ import annotations

import json
import re
from pathlib import Path
from xml.sax.saxutils import escape

from docx import Document
from docx.shared import Pt
from openpyxl import Workbook
from openpyxl.styles import Alignment, Font, PatternFill
from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.units import mm
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle

from ..config import sub_dir

VARIANTS = {"full": "Full assessment", "portal": "Recruitment portal feedback", "internal": "Internal technical assessment", "l2": "L2 handover"}
PATTERN_LABELS = {
    "repeated_generic_answers": "Several answers stayed general", "constraint_not_addressed": "A stated constraint was not addressed",
    "returns_to_same_explanation": "Returned to the same explanation", "cannot_explain_own_decision": "A stated decision was not explained",
    "terms_without_detail": "Terms used without implementation detail", "unexplained_design_change": "The described design changed without explanation",
    "ownership_question_not_answered": "Questions about the personal part stayed open",
}
Block = tuple  # ("h1"|"h2"|"p", text) | ("ul", [text]) | ("table", [header, *rows])


def _t(ts: str) -> str:
    return ts[11:19] if ts else ""


def rating_text(r: dict) -> str:
    return f"{r['rating']:g}" if r["state"] == "assessed" else "Not assessed"


def blocks(f: dict, n: dict, variant: str) -> list[Block]:
    s, c, m = f["session"], f["candidate"], f["matrix"]
    title = f"{VARIANTS[variant]}: {c['name']}"
    head = [("h1", title), ("p", f"{s['applied_role'] or s['role_name']} · {s['round']} · {s['interview_date']}")]
    decision = s["decision_label"] or "Not selected"
    if variant == "portal":
        return head + [("p", n["portal_feedback"]), ("p", f"Outcome: {decision}")]
    result = "No approved ratings yet." if m["weighted"] is None else (
        f"Weighted result {m['weighted']:g} of 5 for {m['role']}, from approved ratings that cover {m['coverage_percent']}% of the role's weights.")
    if variant == "internal":
        rated = [r for r in m["rows"] if r["state"] == "assessed"]
        return head + [("p", n["internal_assessment"]), ("h2", "Ratings"), ("p", result)] + (
            [("table", [["Competency", "Rating", "Comment"]] + [[r["name"], rating_text(r), r["comments"]] for r in rated])] if rated else []) + [("p", f"Outcome: {decision}. {s['decision_notes']}".strip())]
    l2 = [f"{q['question']} ({q['reason']})" for q in n["l2_questions"]]
    if variant == "l2":
        return head + [("p", n["l2_handover"]), ("h2", "Questions for L2"), ("ul", l2 or ["None recorded."]), ("h2", "Unverified claims"),
                       ("ul", [f"{x['ref']}: {x['statement']}" for x in f["claims"] if x["verification_status"] in ("unverified", "needs_clarification")][:20] or ["None."])]

    def points(items):
        return ("ul", [p["text"] + (f" — \"{p['quote']}\" ({_t(p['timestamp'])})" if p.get("quote") else "") for p in items] or ["None recorded."])

    out = head + [("h2", "1. Candidate profile and reported experience"), ("p", "As stated by the candidate."), ("ul", [
        f"{k}: {v}" for k, v in (("Total IT experience", c["total_experience"]), ("Salesforce experience", c["salesforce_experience"]), ("Cloud experience", c["cloud_experience"]),
                                 ("Industry", c["industry_experience"]), ("Certifications", ", ".join(c["certifications"])), ("Technologies", ", ".join(c["technologies"]))) if v] or ["Nothing recorded."])]
    topics = list(dict.fromkeys(q["topic"] for q in f["questions"] if q["topic"]))
    out += [("h2", "2. Interview scope"), ("p", f"Duration {s['elapsed'] / 60:.0f} minutes, {len(f['questions'])} questions marked as asked. Panel: {s['interview_panel'] or 'not recorded'}."),
            ("p", f"Topics: {', '.join(topics) or 'not recorded'}. Not covered: {', '.join(n['not_covered']) or 'nothing noted'}.")]
    out += [("h2", "3. Demonstrated technical strengths"), points(n["strengths"]), ("h2", "4. Observed technical gaps"), points(n["gaps"]),
            ("h2", "5. Project ownership evidence"), points(n["ownership"]), ("h2", "6. Architecture depth"), ("p", n["architecture_depth"] or "Not described.")]
    for v in n.get("role_views", []):
        out += [("p", f"{v['role']}: demonstrated {'; '.join(v['demonstrated']) or 'nothing recorded'}. Not demonstrated: {'; '.join(v['not_demonstrated']) or 'nothing recorded'}.")]
    out += [("h2", "7. Contradictions and clarifications"), ("ul", [
        f"{x['topic'] or 'Statement'}: \"{x['earlier'].get('quote', '')}\" ({_t(x['earlier'].get('timestamp', ''))}) and \"{x['later'].get('quote', '')}\" ({_t(x['later'].get('timestamp', ''))}). "
        + (f"Clarified: {x['candidate_clarification']}" if x["candidate_clarification"] else {"open": "Not clarified.", "unresolved": "Asked, not resolved."}.get(x["status"], "Not a conflict.")) for x in f["checks"]] or ["None."])]
    out += [("h2", "8. Unverified claims"), ("ul", [f"{x['ref']}: {x['statement']}" for x in f["claims"] if x["verification_status"] in ("unverified", "needs_clarification")] or ["None."])]
    out += [("h2", "9. Competency matrix"), ("p", result), ("table", [["Competency", "Weight", "Rating", "Evidence", "Comment"]] + [
        [r["name"], f"{r['weight']:g}", rating_text(r), r["confidence"], r["comments"]] for r in m["rows"] if r["weight"] or r["state"] == "assessed"])]
    out += [("h2", "10. Interviewer interpretations"), ("ul", ([s["interviewer_notes"]] if s["interviewer_notes"] else []) + [i["text"] or i["quote"] for i in f["interpretations"]] + [
        f"{PATTERN_LABELS.get(o['text'], o['text'])}. Other possible reasons: {'; '.join(o['data'].get('alternative_explanations', []))}." for o in f["observations"]] or ["None recorded."])]
    out += [("h2", "11. Recommended L2 validation questions"), ("ul", l2 or ["None recorded."]), ("h2", "12. Interviewer-selected decision"), ("p", f"{decision}. {s['decision_notes']}".strip())]
    return out


def to_markdown(bl: list[Block]) -> str:
    out = []
    for kind, v in bl:
        if kind in ("h1", "h2"):
            out.append(("# " if kind == "h1" else "## ") + v)
        elif kind == "p":
            out.append(v)
        elif kind == "ul":
            out.append("\n".join("- " + i.replace("\n", " ") for i in v))
        else:
            esc = [[str(c).replace("|", "\\|").replace("\n", " ") for c in r] for r in v]
            out.append("\n".join(["| " + " | ".join(esc[0]) + " |", "|" + " --- |" * len(esc[0])] + ["| " + " | ".join(r) + " |" for r in esc[1:]]))
    return "\n\n".join(out) + "\n"


def to_text(bl: list[Block]) -> str:
    out = []
    for kind, v in bl:
        if kind == "h1":
            out.append(f"{v}\n{'=' * len(v)}")
        elif kind == "h2":
            out.append(f"{v}\n{'-' * len(v)}")
        elif kind == "p":
            out.append(v)
        elif kind == "ul":
            out.append("\n".join("- " + i for i in v))
        else:
            out.append("\n".join("  ".join(f"{h}: {c}" for h, c in zip(v[0], r) if str(c)) for r in v[1:]))
    return "\n\n".join(out) + "\n"


_CTRL = re.compile(r"[\x00-\x08\x0b\x0c\x0e-\x1f]")


def write_docx(bl: list[Block], path: Path) -> None:
    d = Document()
    d.styles["Normal"].font.name, d.styles["Normal"].font.size = "Calibri", Pt(10.5)
    for kind, v in bl:
        if kind in ("h1", "h2"):
            d.add_heading(_CTRL.sub("", v), 1 if kind == "h1" else 2)
        elif kind == "p":
            d.add_paragraph(_CTRL.sub("", v))
        elif kind == "ul":
            for i in v:
                d.add_paragraph(_CTRL.sub("", i), style="List Bullet")
        else:
            t = d.add_table(rows=0, cols=len(v[0]), style="Light Grid Accent 1")
            for r in v:
                for cell, val in zip(t.add_row().cells, r):
                    cell.text = _CTRL.sub("", str(val))
    d.save(path)


def _font() -> tuple[str, str]:
    fonts = Path("C:/Windows/Fonts")
    try:
        if "ReportSans" not in pdfmetrics.getRegisteredFontNames():
            pdfmetrics.registerFont(TTFont("ReportSans", fonts / "arial.ttf"))
            pdfmetrics.registerFont(TTFont("ReportSans-Bold", fonts / "arialbd.ttf"))
        return "ReportSans", "ReportSans-Bold"
    except Exception:
        return "Helvetica", "Helvetica-Bold"


def write_pdf(bl: list[Block], path: Path) -> None:
    reg, bold = _font()
    p = ParagraphStyle("p", fontName=reg, fontSize=9.5, leading=13.5, spaceAfter=5)
    h1 = ParagraphStyle("h1", parent=p, fontName=bold, fontSize=16, leading=20, spaceAfter=6)
    h2 = ParagraphStyle("h2", parent=p, fontName=bold, fontSize=11.5, leading=15, spaceBefore=8, spaceAfter=4, keepWithNext=True)
    li = ParagraphStyle("li", parent=p, leftIndent=12, bulletIndent=2, spaceAfter=3)
    small = ParagraphStyle("s", parent=p, fontSize=8, leading=10.5, spaceAfter=0)
    width, story = A4[0] - 36 * mm, []

    def para(t, style, **k):
        return Paragraph(escape(_CTRL.sub("", str(t))).replace("\n", "<br/>"), style, **k)

    for kind, v in bl:
        if kind in ("h1", "h2"):
            story.append(para(v, h1 if kind == "h1" else h2))
        elif kind == "p":
            story.append(para(v, p))
        elif kind == "ul":
            story += [para(i, li, bulletText="•") for i in v]
        else:
            share = {5: [.26, .09, .13, .11, .41], 3: [.3, .14, .56]}[len(v[0])]
            t = Table([[para(c, small) for c in r] for r in v], colWidths=[width * x for x in share], repeatRows=1)
            t.setStyle(TableStyle([("GRID", (0, 0), (-1, -1), .4, colors.HexColor("#b8c0cc")), ("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#e8ecf2")), ("VALIGN", (0, 0), (-1, -1), "TOP")]))
            story += [t, Spacer(1, 6)]
    SimpleDocTemplate(str(path), pagesize=A4, leftMargin=18 * mm, rightMargin=18 * mm, topMargin=16 * mm, bottomMargin=16 * mm, title=bl[0][1]).build(story)


def put(cell, value) -> None:
    """Write a value. Text that starts with '=' stays text, never a formula."""
    cell.value = _CTRL.sub("", value) if isinstance(value, str) else value
    if isinstance(value, str) and value[:1] in "=+-@" and value:
        cell.data_type = "s"
        cell.quotePrefix = True


def write_xlsx(f: dict, n: dict, path: Path) -> None:
    wb = Workbook()
    ws = wb.active
    ws.title = "Assessment"
    s, m = f["session"], f["matrix"]
    top = [("Candidate", f["candidate"]["name"]), ("Role", s["applied_role"] or s["role_name"]), ("Round", s["round"]), ("Date", s["interview_date"]),
           ("Weighted result", m["weighted"] if m["weighted"] is not None else "Not assessed"), ("Coverage of role weights", f"{m['coverage_percent']}%"),
           ("Outcome", s["decision_label"] or "Not selected"), ("Feedback", n.get("portal_feedback", ""))]
    for i, (k, v) in enumerate(top, 1):
        ws.cell(i, 1, k).font = Font(bold=True)
        put(ws.cell(i, 2), v)
    r0 = len(top) + 2
    for c, h in enumerate(["Competency", "Weight", "Rating (1-5)", "Evidence", "Comments"], 1):
        cell = ws.cell(r0, c, h)
        cell.font, cell.fill = Font(bold=True), PatternFill("solid", fgColor="E8ECF2")
    for i, r in enumerate((x for x in m["rows"] if x["weight"] or x["state"] == "assessed"), r0 + 1):
        for c, v in enumerate([r["name"], r["weight"], r["rating"] if r["state"] == "assessed" else "Not assessed", r["confidence"], r["comments"]], 1):
            put(ws.cell(i, c), v)
            ws.cell(i, c).alignment = Alignment(wrap_text=True, vertical="top")
    for col, w in zip("ABCDE", (34, 40, 14, 12, 70)):
        ws.column_dimensions[col].width = w
    ws.freeze_panes = ws.cell(r0 + 1, 1)
    wb.save(path)


def out_path(f: dict, variant: str, ext: str) -> Path:
    folder = sub_dir("exports") / f["session"]["id"]
    folder.mkdir(exist_ok=True)
    name = re.sub(r"[^\w .-]+", "", f["candidate"]["name"]).strip(" .")[:80] or "candidate"
    return folder / f"{VARIANTS.get(variant, variant)} - {name}.{ext}"


def write(f: dict, n: dict, variant: str, fmt: str) -> Path:
    path = out_path(f, variant, fmt)
    if fmt == "json":
        path.write_text(json.dumps({"facts": f, "narrative": n}, ensure_ascii=False, indent=2), encoding="utf-8")
        return path
    if fmt == "xlsx":
        write_xlsx(f, n, path)
        return path
    bl = blocks(f, n, variant)
    if fmt == "md":
        path.write_text(to_markdown(bl), encoding="utf-8")
    elif fmt == "txt":
        path.write_text(to_text(bl), encoding="utf-8")
    elif fmt == "docx":
        write_docx(bl, path)
    elif fmt == "pdf":
        write_pdf(bl, path)
    else:
        raise ValueError("Unknown export format")
    return path
