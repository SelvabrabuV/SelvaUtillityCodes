"""Scoring, final assessment, exports and the interviewer's own workbook."""
import hashlib
import io
import json
from pathlib import Path

import pytest
from conftest import SAMPLES, configure, go_live, new_interview, play, sample, state
from docx import Document
from openpyxl import load_workbook
from pypdf import PdfReader
from sample_template import build

SAMPLE_FILE = SAMPLES / "sample-resume.txt"
XLSX = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"


def rate(c, sid, key, rating, comments="", approved=True):
    return c.put(f"/api/interviews/{sid}/scores/{key}", json={"rating": rating, "comments": comments, "approved": approved})


def reviewed(c, n="01", role="technical-architect", ratings=(("integration", 4.5, "Explained idempotency and reconciliation."), ("scalability", 2, "No batch sizing."))):
    configure(c, ai={"provider": "rules"})
    sid = new_interview(c, role=role)
    go_live(c, sid)
    play(c, sid, sample(n)["events"])
    c.post(f"/api/interviews/{sid}/lifecycle/end")
    for k, r, t in ratings:
        assert rate(c, sid, k, r, t).status_code == 200
    return sid


def generate(c, sid):
    r = c.post(f"/api/interviews/{sid}/report/generate")
    assert r.status_code == 200, r.text
    return r.json()


def test_unrated_is_not_assessed_and_never_zero(client):
    sid = reviewed(client)
    m = client.get(f"/api/interviews/{sid}/scores").json()
    rows = {r["key"]: r for r in m["rows"]}
    w = {k: rows[k]["weight"] for k in ("integration", "scalability")}
    assert m["weighted"] == round((4.5 * w["integration"] + 2 * w["scalability"]) / sum(w.values()), 2)
    assert rows["leadership"]["state"] == "not_assessed" and rows["leadership"]["rating"] is None
    assert 0 < m["coverage_percent"] < 100


def test_only_approved_ratings_count_and_half_points_only(client):
    sid = new_interview(client)
    rate(client, sid, "integration", 5, approved=False)
    assert client.get(f"/api/interviews/{sid}/scores").json()["weighted"] is None
    assert rate(client, sid, "integration", 4.3).status_code == 422
    assert rate(client, sid, "integration", 0).status_code == 422
    assert rate(client, sid, "integration", None).status_code == 422
    assert rate(client, sid, "integration", 3, "The candidate was cheating").status_code == 422


def test_all_roles_have_expectations_and_weights(client):
    ref = client.get("/api/reference").json()
    assert len(ref["roles"]) == 9
    assert all(sum(r["weights"].values()) > 0 and r["expectations"] and r["question_banks"] for r in ref["roles"])


def test_ai_ratings_are_provisional_and_need_evidence(client, ai):
    ai.answers["competency"] = {"items": [
        {"competency": "integration", "suggested_rating": 4.5, "reason": "Good", "positives": ["Loop control"], "missing": [], "additional_validation": [], "evidence": [{"line": 4, "quote": "I used Change Data Capture for outbound"}]},
        {"competency": "security", "suggested_rating": 1, "reason": "Never mentioned it", "positives": [], "missing": [], "additional_validation": [], "evidence": []}]}
    sid = new_interview(client)
    go_live(client, sid)
    play(client, sid, sample("01")["events"])
    m = client.post(f"/api/interviews/{sid}/scores/suggest").json()
    rows = {r["key"]: r for r in m["rows"]}
    assert rows["integration"]["suggested_rating"] == 4.5 and rows["integration"]["state"] == "not_assessed"
    assert rows["security"]["suggested_rating"] is None and m["weighted"] is None


def test_no_report_before_it_is_requested(client):
    sid = reviewed(client)
    assert client.get(f"/api/interviews/{sid}/report").json()["report"] is None
    assert client.get(f"/api/interviews/{sid}/export", params={"fmt": "md"}).status_code == 409


@pytest.mark.parametrize("n", ["01", "02", "03", "04", "05", "06", "07", "08", "09", "10", "11"])
def test_report_for_every_sample(client, n):
    from interview_assistant.ai.guardrails import is_accusation

    sid = reviewed(client, n, ratings=(("integration", 3, "Depth in retries was not shown."),))
    data = generate(client, sid)["report"]["data"]
    everything = json.dumps(data)
    assert not is_accusation(everything)
    assert "Asha Example" not in data["portal_feedback"]
    assert "Not covered in this round" in data["portal_feedback"]
    for low in ("security 1", "leadership (1", "(0/5)"):
        assert low not in everything
    md = client.get(f"/api/interviews/{sid}/export", params={"fmt": "md"}).text
    assert all(f"## {i}. " in md for i in range(1, 13))
    assert "Not assessed" in md


def test_ai_report_drops_unsupported_points_and_accusations(client, ai):
    ai.answers["report"] = {
        "strengths": [{"text": "Safe retries", "line": 6, "quote": "Every request carried our Salesforce account ID as an idempotency key"}, {"text": "Knows Kafka", "line": 6, "quote": "Kafka is great"}],
        "gaps": [{"text": "The candidate was reading from a second screen", "line": 2, "quote": "we agreed ownership per field"}], "ownership": [], "not_covered": ["Security"],
        "architecture_depth": "Clear trade-offs.", "role_views": [], "l2_questions": [{"question": "How do you rotate credentials?", "reason": "Security was not covered"}],
        "portal_feedback": "Strong integration design. The candidate seems to be cheating. Security was not covered.", "internal_assessment": "Solid.", "l2_handover": "Ask about security."}
    sid = new_interview(client)
    go_live(client, sid)
    play(client, sid, sample("01")["events"])
    rep = generate(client, sid)["report"]
    assert [p["text"] for p in rep["data"]["strengths"]] == ["Safe retries"] and rep["data"]["gaps"] == []
    assert rep["data"]["portal_feedback"] == "Strong integration design. Security was not covered."
    assert len(rep["warnings"]) == 2


def test_report_edit_is_checked_and_versions_are_kept(client):
    sid = reviewed(client)
    rep = generate(client, sid)["report"]
    assert client.put(f"/api/reports/{rep['id']}", json={"portal_feedback": "Good depth."}).status_code == 200
    assert client.put(f"/api/reports/{rep['id']}", json={"portal_feedback": "The candidate cheated."}).status_code == 422
    assert client.get(f"/api/interviews/{sid}/report").json()["report"]["edited"]
    assert generate(client, sid)["report"]["version"] == 2


def test_lifecycle_needs_a_human_decision(client):
    sid = reviewed(client)
    assert client.post(f"/api/interviews/{sid}/lifecycle/finalize").status_code == 409
    assert client.patch(f"/api/interviews/{sid}", json={"decision": "hire_now"}).status_code == 422
    assert client.patch(f"/api/interviews/{sid}", json={"decision": "proceed_l2"}).status_code == 200
    assert client.post(f"/api/interviews/{sid}/lifecycle/finalize").status_code == 200
    assert rate(client, sid, "security", 3).status_code == 409
    assert client.patch(f"/api/interviews/{sid}", json={"decision": "reject"}).status_code == 409
    assert client.get("/api/history").json()["outcomes"] == {"Proceed to L2": 1}


@pytest.mark.parametrize("fmt", ["xlsx", "docx", "pdf", "md", "json", "txt"])
@pytest.mark.parametrize("variant", ["full", "portal", "internal", "l2"])
def test_every_export_opens_and_has_the_content(client, fmt, variant):
    sid = reviewed(client, ratings=(("integration", 4, "=HYPERLINK(\"x\") idempotency"),))
    client.patch(f"/api/interviews/{sid}", json={"decision": "hold", "interviewer_notes": "Tamil: வணக்கம் & <b>"})
    generate(client, sid)
    r = client.get(f"/api/interviews/{sid}/export", params={"fmt": fmt, "variant": variant})
    assert r.status_code == 200, r.text
    f = io.BytesIO(r.content)
    if fmt == "xlsx":
        ws = load_workbook(f).active
        cells = [c for row in ws.iter_rows() for c in row if c.value is not None]
        assert any(c.value == "Asha Example" for c in cells) and not any(c.data_type == "f" for c in cells)
        return
    text = {"docx": lambda: "\n".join(p.text for p in Document(f).paragraphs), "pdf": lambda: "\n".join(p.extract_text() for p in PdfReader(f).pages)}.get(fmt, lambda: r.text)()
    assert "Asha Example" in text
    if variant == "portal":
        assert "Hold for further validation" in text or fmt == "json"


def add_template(c, tmp_path):
    p = build(tmp_path / "matrix.xlsx")
    r = c.post("/api/templates", files={"file": ("matrix.xlsx", p.read_bytes(), XLSX)})
    assert r.status_code == 201, r.text
    return r.json()


def test_workbook_copy_is_filled_clean_and_faithful(client, tmp_path):
    t = add_template(client, tmp_path)
    assert any("already holds ratings" in w for w in t["warnings"])
    sid = reviewed(client, ratings=(("skill-apex", 4.5, "Bulk patterns"), ("skill-lwc", 3, "=1+1"), ("integration", 4, "Good")))
    client.patch(f"/api/interviews/{sid}", json={"decision": "proceed_l2", "interview_panel": "Panel One", "interview_date": "2026-12-31"})
    generate(client, sid)
    stored = next((Path(client.get("/api/settings").json()["data_dir"]) / "templates").iterdir())
    before = hashlib.sha256(stored.read_bytes()).hexdigest()
    r = client.get(f"/api/interviews/{sid}/export/workbook", params={"template_id": t["id"]})
    assert r.status_code == 200 and "x-interview-assistant-warnings" not in r.headers, r.headers
    assert hashlib.sha256(stored.read_bytes()).hexdigest() == before
    wb, src = load_workbook(io.BytesIO(r.content)), load_workbook(tmp_path / "matrix.xlsx")
    ws, old = wb["Sheet1"], src["Sheet1"]
    assert wb.sheetnames == ["Sheet1", "Guide"]
    everything = " ".join(str(c.value) for row in ws.iter_rows() for c in row if c.value is not None)
    assert "revious" not in everything and "2020" not in everything and "Someone" not in everything
    assert ws["A3"].value == "Position Interviewed For:" and ws["B3"].value == "Technical Architect"
    assert any("C6" in w for w in t["warnings"])
    assert ws["A2"].value == "Candidate Name: Asha Example" and ws["A5"].value.endswith("2026-12-31")
    assert (ws["B36"].value, ws["C36"].value) == (4.5, "Bulk patterns")
    assert ws["B32"].value == 3 and ws["C32"].value == "=1+1" and ws["C32"].data_type == "s"
    assert ws["B11"].value is None  # not assessed stays empty, not zero
    assert ws["B44"].value == "=AVERAGE(B31:B42)"
    assert ws["B55"].value == "Proceed to L2" and ws["B57"].value == "Panel One" and ws["A53"].value
    assert ws["B52"].value.startswith("Overall Rating: 4")
    assert {str(m) for m in ws.merged_cells.ranges} == {str(m) for m in old.merged_cells.ranges}
    assert ws["A9"].fill.fgColor.rgb == old["A9"].fill.fgColor.rgb and ws.column_dimensions["A"].width == old.column_dimensions["A"].width
    assert ws.row_dimensions[53].height == 90


def test_mapping_can_be_changed_and_is_checked(client, tmp_path):
    t = add_template(client, tmp_path)
    m = t["mapping"]
    m["cells"].append({"cell": "C3", "value": "round", "prefix": "Round: "})
    assert client.put(f"/api/templates/{t['id']}", json={"mapping": m}).status_code == 200
    sid = reviewed(client)
    r = client.get(f"/api/interviews/{sid}/export/workbook", params={"template_id": t["id"]})
    assert load_workbook(io.BytesIO(r.content))["Sheet1"]["C3"].value == "Round: L1"
    m["cells"][-1]["cell"] = "not a cell"
    assert client.put(f"/api/templates/{t['id']}", json={"mapping": m}).status_code == 422


@pytest.mark.parametrize("name,data", [("a.xlsb", b"x"), ("a.xlsx", b"not a zip")])
def test_unusable_templates_are_refused(client, name, data):
    assert client.post("/api/templates", files={"file": (name, data)}).status_code == 422


def test_resume_and_job_offline(client):
    configure(client, ai={"provider": "rules"})
    sid = new_interview(client)
    cid = client.get(f"/api/interviews/{sid}").json()["session"]["candidate_id"]
    r = client.post(f"/api/candidates/{cid}/resume", files={"file": ("resume.txt", SAMPLE_FILE.read_bytes())})
    assert r.status_code == 200 and r.json()["projects_added"] == 2 and "simple patterns" in r.json()["notice"]
    d = client.get(f"/api/interviews/{sid}").json()
    assert d["candidate"]["total_experience"] == "12 years" and d["candidate"]["salesforce_experience"] == "8 years"
    assert all(p["verification_status"] == "unverified" and p["validation_questions"] for p in d["projects"])
    assert "file_path" not in d["resumes"][0]
    client.post(f"/api/interviews/{sid}/job", data={"pasted": "Salesforce Technical Architect\nMust know integration with SAP and MuleSoft\nExperience with sharing and security"})
    p = client.post(f"/api/interviews/{sid}/prepare").json()
    assert p["focus_areas"] and p["claims_to_validate"] and p["opening_questions"]
    s = client.get(f"/api/interviews/{sid}").json()
    assert s["session"]["status"] == "ready" and len(s["job"]["requirements"]) >= 2


def test_finished_interview_shows_up_in_live_state(client):
    sid = reviewed(client)
    assert state(client, sid)["session"]["status"] == "review"
