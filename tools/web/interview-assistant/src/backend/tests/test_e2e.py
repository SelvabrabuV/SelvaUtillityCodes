"""The whole app in a real browser: real server process, real frontend, offline rules.

Uses the installed Edge or Chrome through Playwright; no browser is downloaded. Skipped
when the frontend is not built. Screenshots go to INTERVIEW_ASSISTANT_SHOTS when it is set."""
import json
import os
import re
import socket
import subprocess
import sys
import time
from pathlib import Path

import httpx
import pytest
from conftest import ROOT, SAMPLES, sample

sync_api = pytest.importorskip("playwright.sync_api")
expect = sync_api.expect
pytestmark = pytest.mark.skipif(not (ROOT / "src/frontend/dist/index.html").is_file(), reason="frontend is not built")


class Server:
    def __init__(self, data: Path):
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            self.port = s.getsockname()[1]
        self.url = f"http://127.0.0.1:{self.port}"
        self.env = os.environ | {"INTERVIEW_ASSISTANT_PORT": str(self.port), "INTERVIEW_ASSISTANT_DATA_DIR": str(data), "PYTHON_KEYRING_BACKEND": "keyring.backends.null.Keyring"}
        self.api = httpx.Client(base_url=self.url + "/api", trust_env=False, timeout=30)
        self.start()

    def start(self):
        self.proc = subprocess.Popen([sys.executable, "-m", "interview_assistant.main"], cwd=ROOT / "src/backend", env=self.env)
        for _ in range(200):
            try:
                if self.api.get("/health").status_code == 200:
                    return
            except httpx.HTTPError:
                time.sleep(0.1)
        raise RuntimeError("the server did not start")

    def kill(self):
        self.proc.kill()
        self.proc.wait(10)

    def close(self):
        if self.proc.poll() is None:
            self.api.post("/shutdown")
            try:
                self.proc.wait(10)
            except subprocess.TimeoutExpired:
                self.kill()
        self.api.close()


@pytest.fixture
def server(tmp_path):
    s = Server(tmp_path / "data")
    cfg = s.api.get("/settings").json()["settings"]
    cfg["ai"]["provider"], cfg["analysis"]["debounce_seconds"] = "rules", 0.3
    assert s.api.put("/settings", json=cfg).status_code == 200
    yield s
    s.close()


@pytest.fixture
def page(server):
    with sync_api.sync_playwright() as p:
        try:
            browser = p.chromium.launch(channel="msedge")
        except sync_api.Error:
            browser = p.chromium.launch(channel="chrome")
        ctx = browser.new_context(viewport={"width": 1366, "height": 768}, accept_downloads=True)
        pg = ctx.new_page()
        pg.problems = []
        pg.on("pageerror", lambda e: pg.problems.append(str(e)))
        pg.on("console", lambda m: pg.problems.append(m.text) if m.type == "error" and "WebSocket" not in m.text and "ERR_CONNECTION" not in m.text else None)
        pg.set_default_timeout(8000)
        yield pg
        problems = list(pg.problems)
        browser.close()
        assert problems == []


def shot(page, name):
    if os.environ.get("INTERVIEW_ASSISTANT_SHOTS"):
        page.screenshot(path=str(Path(os.environ["INTERVIEW_ASSISTANT_SHOTS"]) / f"{name}.png"))


def create(server, role="technical-architect", name="Asha Example"):
    r = server.api.post("/interviews", json={"candidate": {"name": name}, "role_key": role, "interview_date": "2026-12-31"})
    return r.json()["id"]


def send(server, sid, events):
    assert server.api.post(f"/interviews/{sid}/transcript/events", json=events).status_code == 200


def no_overflow(page):
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")


def test_whole_interview_from_registration_to_export(page, server, tmp_path):
    page.goto(server.url)
    page.get_by_role("button", name="New interview").click()
    page.get_by_label("Candidate name").fill("Asha Example")
    page.get_by_label("Role profile").select_option(label="Technical Architect")
    page.get_by_role("button", name="Create").click()
    page.get_by_label("Resume file").set_input_files(str(SAMPLES / "sample-resume.txt"))
    expect(page.locator("summary", has_text="Customer hub for a manufacturer")).to_be_visible()
    page.get_by_role("button", name="Prepare the interview").click()
    expect(page.get_by_role("heading", name="Plan")).to_be_visible()
    shot(page, "1-prepare")

    page.get_by_role("button", name="Go to the interview").click()
    page.get_by_role("button", name="Start", exact=True).click()
    go = page.get_by_role("button", name="Confirm and continue")
    expect(go).to_be_disabled()
    page.get_by_label("Every participant knows").check()
    go.click()
    expect(page.get_by_role("button", name="Pause")).to_be_visible()
    lead = page.locator('[data-kind="recommended"]')
    expect(lead).to_be_visible()
    expect(page.locator("article[data-kind]")).to_have_count(3)

    sid = page.url.rsplit("/", 1)[1]
    send(server, sid, sample("04")["events"])
    expect(page.locator("[data-line]")).to_have_count(8)
    expect(page.get_by_text("Were those two different projects or phases")).to_be_visible()
    shot(page, "2-live-1366")
    no_overflow(page)

    text = lead.locator("p").first.inner_text()
    lead.get_by_role("button", name="Ask", exact=True).click()
    expect(page.get_by_test_id("pane-centre").get_by_text(text)).to_be_visible()
    page.get_by_role("button", name="Not a conflict").click()
    expect(page.get_by_text("Not a conflict", exact=True)).to_be_visible()
    page.get_by_label("My notes").fill("Good on eventing")
    page.get_by_label("Type a transcript line").fill("I built the retry queue with a custom object.")
    page.get_by_label("Type a transcript line").press("Enter")
    expect(page.locator("[data-line]")).to_have_count(9)

    page.get_by_role("button", name="End").click()
    row = page.locator('[data-score="integration"]')
    row.get_by_label("Rating for").select_option("4")
    expect(page.get_by_test_id("weighted")).to_have_text("4 of 5")
    row.get_by_label("Comment for").fill("Explained eventing in two projects.")
    row.get_by_label("Comment for").blur()
    shot(page, "3-ratings")
    page.get_by_role("tab", name="Assessment").click()
    page.get_by_role("button", name="Generate the assessment").click()
    portal = page.get_by_label("Recruitment portal feedback")
    expect(portal).to_have_value(re.compile("interviewed for"))
    shot(page, "4-assessment")
    with page.expect_download() as d:
        page.get_by_role("button", name="DOCX").click()
    assert d.value.suggested_filename.endswith(".docx") and Path(d.value.path()).stat().st_size > 5000
    page.get_by_role("tab", name="Decision").click()
    assert page.get_by_role("radio", checked=True).count() == 0
    page.get_by_role("radio", name="Proceed to L2").click()
    page.get_by_role("button", name="Finalize the interview").click()
    expect(page.get_by_text("Finalized")).to_be_visible()
    assert server.api.get(f"/interviews/{sid}").json()["session"]["interviewer_notes"] == "Good on eventing"


def test_shortcuts_compact_panels_and_themes(page, server):
    sid = create(server)
    server.api.post(f"/interviews/{sid}/lifecycle/start")
    send(server, sid, sample("01")["events"])
    page.goto(f"{server.url}/#/live/{sid}")
    lead = page.locator('[data-kind="recommended"] p').first
    expect(lead).to_be_visible()
    expect(page.get_by_text("Analysing")).to_have_count(0)
    before = lead.inner_text()
    page.keyboard.press("Alt+h")
    expect(lead).not_to_have_text(before)
    page.keyboard.press("Alt+[")
    page.wait_for_function("document.querySelector('#left').offsetWidth === 0")
    page.keyboard.press("Alt+[")
    page.wait_for_function("document.querySelector('#left').offsetWidth > 150")
    page.keyboard.press("Alt+s")
    page.keyboard.type("reconcile")
    expect(page.locator("[data-line]")).to_have_count(1)
    page.keyboard.press("Escape")
    expect(page.locator("[data-line]")).to_have_count(8)
    page.keyboard.press("Alt+/")
    expect(page.get_by_role("dialog")).to_contain_text("Challenge the architecture")
    page.keyboard.press("Escape")
    page.get_by_role("button", name="Compact").click()
    page.wait_for_function("documentPictureInPicture.window?.document.body.innerText.includes('Save for L2')")
    small = "documentPictureInPicture.window.document.body.innerText"
    text = page.evaluate(small)
    page.evaluate("[...documentPictureInPicture.window.document.querySelectorAll('button')].find(b => b.textContent === 'Failure').click()")
    page.wait_for_function(f"(old) => {small}.split('\\n').slice(5).join() !== old.split('\\n').slice(5).join()", arg=text)
    page.get_by_role("button", name="Compact").click()
    page.get_by_label("Theme").select_option("dark")
    page.get_by_role("button", name="Larger text").click()
    page.set_viewport_size({"width": 1920, "height": 1080})
    no_overflow(page)
    shot(page, "5-live-dark-1920")
    assert page.evaluate("document.documentElement.dataset.theme") == "dark"
    page.reload()
    assert page.evaluate("getComputedStyle(document.documentElement).fontSize") == "15px"
    page.set_viewport_size({"width": 460, "height": 360})
    page.goto(f"{server.url}/#/live/{sid}/compact")
    expect(page.get_by_test_id("compact").get_by_role("button", name="Ask")).to_be_visible()
    no_overflow(page)
    shot(page, "6-compact")


def test_server_crash_and_reconnect_loses_nothing(page, server):
    sid, events = create(server), sample("01")["events"]
    server.api.post(f"/interviews/{sid}/lifecycle/start")
    send(server, sid, events[:4])
    page.goto(f"{server.url}/#/live/{sid}")
    expect(page.locator("[data-line]")).to_have_count(4)
    server.kill()  # hard stop, as in a crash
    expect(page.get_by_text("Reconnecting to Interview Assistant")).to_be_visible()
    server.start()
    send(server, sid, events)
    expect(page.get_by_text("Reconnecting to Interview Assistant")).to_have_count(0, timeout=15000)
    expect(page.locator("[data-line]")).to_have_count(8)
    expect(page.get_by_role("button", name="Pause")).to_be_visible()


def test_growing_file_and_speaker_mapping(page, server, tmp_path):
    sid = create(server)
    f = tmp_path / "live.txt"
    f.write_text("Speaker 1: How did you deploy your changes?\n", encoding="utf-8")
    page.goto(f"{server.url}/#/live/{sid}")
    page.get_by_role("button", name="Transcript sources").click()
    page.get_by_label("Kind of source").select_option("file")
    page.get_by_label("File path").fill(str(f))
    page.get_by_role("button", name="Connect").click()
    page.get_by_label("Every participant knows").check()
    page.get_by_role("button", name="Confirm and continue").click()
    page.get_by_role("button", name="Connect").click()
    expect(page.get_by_text("Starts with the interview")).to_be_visible()
    page.keyboard.press("Escape")
    page.get_by_role("button", name="Start", exact=True).click()
    expect(page.get_by_text("Transcription on")).to_be_visible()
    with f.open("a", encoding="utf-8") as h:
        h.write("Speaker 2: I set up the pipeline with Git and Copado for the whole team.\n")
    expect(page.locator("[data-line]")).to_have_count(2)
    page.locator("[data-line]").nth(1).get_by_label("Speaker").select_option("candidate")
    expect(page.get_by_test_id("pane-left").get_by_text("I set up the pipeline")).to_be_visible()


@pytest.mark.parametrize("path,text", [("banks", "Scenario A"), ("roles", "Weights"), ("knowledge", "Check a statement"), ("templates", "Workbook"), ("settings", "Local-only mode"), ("diagnostics", "The database is healthy")])
def test_other_pages(page, server, path, text):
    page.goto(f"{server.url}/#/{path}")
    expect(page.get_by_text(text).first).to_be_visible()
    no_overflow(page)
    shot(page, f"7-{path}")


def test_bank_editing_and_template_import(page, server):
    page.goto(f"{server.url}/#/banks")
    page.get_by_role("button", name="Add question").click()
    page.get_by_role("dialog").get_by_label("Question", exact=True).fill("Which dashboard told you the interface was down?")
    page.get_by_role("dialog").get_by_label("A good answer covers").fill("Names an alert\nNames an owner")
    page.get_by_role("button", name="Save question").click()
    expect(page.get_by_role("dialog")).to_have_count(0)
    expect(page.get_by_role("listitem").filter(has_text="Which dashboard told you")).to_be_visible()
    banks = server.api.get("/banks").json()
    new = next(b for x in banks for b in x["data"]["branches"] if b["q"].startswith("Which dashboard told"))
    assert new["strong"] == ["Names an alert", "Names an owner"]
    page.goto(f"{server.url}/#/templates")
    page.get_by_label("Workbook").set_input_files(str(SAMPLES / "sample-assessment-matrix.xlsx"))
    expect(page.get_by_text("already holds ratings")).to_be_visible()
    expect(page.get_by_label("Row 36, Apex")).to_have_value("skill-apex")
    assert json.dumps(server.api.get("/templates").json()["templates"][0]["mapping"])
