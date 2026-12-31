import json
import sqlite3

import pytest
from conftest import configure, go_live, new_interview, sample, state, wait
from fastapi.testclient import TestClient

from interview_assistant.ingest.parsers import parse


def lines(c, sid):
    return c.get(f"/api/interviews/{sid}/live").json()["transcript"]


def push(c, sid, *ev):
    r = c.post(f"/api/interviews/{sid}/transcript/events", json=list(ev))
    assert r.status_code == 200, r.text
    return r.json()["changed"]


def ev(i, text, **kw):
    return {"event_id": f"e{i}", "speaker": "candidate", "timestamp": f"2026-12-01T10:00:{i:02d}Z", "text": text, "is_final": True, "sequence": i, **kw}


def test_duplicates_are_stored_once(client):
    sid, events = new_interview(client), sample("01")["events"]
    assert push(client, sid, *events) == len(events)
    assert push(client, sid, *events) == 0
    assert len(lines(client, sid)) == len(events)


def test_partial_then_final_and_late_partial(client):
    sid = new_interview(client)
    push(client, sid, ev(1, "We used", is_final=False))
    push(client, sid, ev(1, "We used platform events.", is_final=True))
    push(client, sid, ev(1, "We used plat", is_final=False))
    (row,) = lines(client, sid)
    assert row["text"] == "We used platform events." and row["is_final"]


def test_out_of_order_events_are_shown_in_time_order(client):
    sid = new_interview(client)
    push(client, sid, ev(3, "third"), ev(1, "first"), ev(2, "second"))
    assert [x["text"] for x in lines(client, sid)] == ["first", "second", "third"]


def test_upstream_edit_makes_a_revision_and_own_correction_wins(client):
    sid = new_interview(client)
    push(client, sid, ev(1, "We used see dee see"))
    push(client, sid, ev(1, "We used CDC"))
    row = lines(client, sid)[0]
    assert row["text"] == "We used CDC" and row["revision"] == 1
    client.patch(f"/api/interviews/{sid}/transcript/{row['id']}", json={"text": "We used Change Data Capture"})
    push(client, sid, ev(1, "We used C.D.C."))
    assert lines(client, sid)[0]["text"] == "We used Change Data Capture"
    history = client.get(f"/api/interviews/{sid}/transcript/{row['id']}/revisions").json()
    assert [h["text"] for h in history][:2] == ["We used see dee see", "We used CDC"]


def test_removed_upstream_is_kept_and_marked(client):
    sid = new_interview(client)
    push(client, sid, ev(1, "Something important"))
    push(client, sid, {"event_id": "e1", "deleted": True})
    row = lines(client, sid)[0]
    assert row["retracted"] and row["text"] == "Something important"


def test_speaker_mapping_applies_to_old_and_new_lines(client):
    sid, events = new_interview(client), sample("10")["events"]
    push(client, sid, *events[:2])
    assert {x["speaker"] for x in lines(client, sid)} == {"unknown"}
    client.post(f"/api/interviews/{sid}/speakers", json={"label": "Speaker 2", "speaker": "candidate"})
    assert [x["speaker"] for x in lines(client, sid)] == ["unknown", "candidate"]


def test_single_line_correction_leaves_the_others(client):
    sid = new_interview(client)
    push(client, sid, ev(1, "Hello there", speaker_label="Speaker 1"), ev(2, "Second line", speaker_label="Speaker 1"))
    pk = lines(client, sid)[0]["id"]
    client.patch(f"/api/interviews/{sid}/transcript/{pk}", json={"speaker": "interviewer"})
    assert [x["speaker"] for x in lines(client, sid)] == ["interviewer", "candidate"]


def test_everything_survives_a_restart(client):
    from interview_assistant.main import app

    sid, events = new_interview(client), sample("01")["events"]
    go_live(client, sid)
    push(client, sid, *events[:4])
    client.__exit__(None, None, None)
    with TestClient(app) as again:
        assert len(lines(again, sid)) == 4
        s = state(again, sid)["session"]
        assert s["status"] == "live" and s["running_since"]
        push(again, sid, *events)  # the sender repeats everything after reconnecting
        assert len(lines(again, sid)) == len(events)
    client.__enter__()


def test_search_uses_word_stems_and_stays_in_the_session(client):
    a, b = new_interview(client), new_interview(client, name="Other Person")
    push(client, a, ev(1, "We reconciled the customers nightly"))
    push(client, b, ev(1, "We reconciled invoices"))
    ids = client.get(f"/api/interviews/{a}/search", params={"q": "reconcile"}).json()["ids"]
    assert ids == [lines(client, a)[0]["id"]]
    push(client, a, ev(2, "A nightly reconciliation compared the counts"))
    for typed, n in (("recon", 2), ("reconcile", 2), ("nightly count", 1), ("nightly missing", 0), ("  ", 0)):
        assert len(client.get(f"/api/interviews/{a}/search", params={"q": typed}).json()["ids"]) == n, typed


@pytest.mark.parametrize("name,text,speaker,first", [
    ("t.vtt", "WEBVTT\n\n00:00:01.000 --> 00:00:03.000\n<v Asha Example>Hello &amp; welcome</v>\n\n00:00:04.000 --> 00:00:05.000\n<v Ravi>Hi</v>\n", "Asha Example", "Hello & welcome"),
    ("t.srt", "1\n00:00:01,000 --> 00:00:03,000\nAsha: Hello there\n\n2\n00:00:04,000 --> 00:00:05,000\nRavi: Hi\n", "Asha", "Hello there"),
    ("t.txt", "Asha: Hello there\nRavi: Hi\n", "Asha", "Hello there"),
    ("t.txt", "[00:00:01.000] Hello there\n[00:00:04.400] Hi\n", "", "Hello there"),
    ("t.txt", "Asha Example   0:12\nHello there\n\nRavi   0:20\nHi\n", "Asha Example", "Hello there"),
    ("t.json", json.dumps({"segments": [{"id": "a", "speaker": "Asha", "text": "Hello there", "start": 1.5}, {"id": "b", "text": "Hi"}]}), "", "Hello there"),
    ("t.txt", "# Smeargle transcript\nsession: x\ndate: 2026-09-30 · 12:43:29–13:13:21 (UTC+05:30)\n\n## Speaker 1\n12:43:30 Hello there\n12:43:36 Hi\n", "Speaker 1", "Hello there"),
])
def test_transcript_formats(name, text, speaker, first):
    out = parse(name, text.encode())
    assert len(out) == 2 and out[0].text == first and out[0].speaker_label == speaker
    assert out[0].timestamp is None or out[0].timestamp <= (out[1].timestamp or "9")


def test_smeargle_markdown_time_is_utc():
    out = parse("t.md", "# Smeargle transcript\ndate: 2026-09-30 · 12:43:29 (UTC+05:30)\n## Me\n12:43:30 Hello\n".encode())
    assert out[0].timestamp == "2026-09-30T07:13:30.000Z"


def test_sample_files_can_be_imported(client):
    from conftest import SAMPLES

    sid, f = new_interview(client), next(SAMPLES.glob("04*.json"))
    r = client.post(f"/api/interviews/{sid}/transcript/import", files={"file": (f.name, f.read_bytes())})
    assert r.json()["changed"] == 8 and [x["speaker"] for x in lines(client, sid)][:2] == ["interviewer", "candidate"]


def test_importing_the_same_file_twice_adds_nothing(client):
    sid = new_interview(client)
    for expected in (2, 0):
        r = client.post(f"/api/interviews/{sid}/transcript/import", files={"file": ("t.txt", b"Asha: Hello there\nRavi: Hi\n")})
        assert r.json()["changed"] == expected


def make_smeargle(path, rows):
    con = sqlite3.connect(path)
    con.executescript("""PRAGMA journal_mode=WAL;
      CREATE TABLE sessions (id TEXT PRIMARY KEY, status TEXT, created_at TEXT, updated_at TEXT, duration_sec REAL, source TEXT, engine TEXT);
      CREATE TABLE transcript_segments (session_id TEXT, segment_id TEXT, chunk_id INT, seq INT, offset_sec REAL, spoken_at TEXT, speaker TEXT, text TEXT, created_at TEXT, updated_at TEXT, PRIMARY KEY(session_id, segment_id));
      INSERT INTO sessions VALUES ('s1','active','2026-12-01T10:00:00.000Z','2026-12-01T10:00:00.000Z',0,'meeting','whisper');""")
    for r in rows:
        add_segment(con, *r)
    return con


def add_segment(con, i, speaker, text, updated=None):
    t = f"2026-12-01T10:00:{i:02d}.000Z"
    con.execute("INSERT OR REPLACE INTO transcript_segments VALUES ('s1',?,1,?,?,'',?,?,?,?)", (f"seg{i}", i, i, speaker, text, t, updated or t))
    con.commit()


def test_smeargle_database_live_read_only(client, tmp_path):
    db = tmp_path / "smeargle.db"
    con = make_smeargle(db, [(1, "Me", "How did you do it?"), (2, "Speaker 1", "I built it with Apex.")])
    configure(client, transcription={"smeargle_db_path": str(db), "poll_seconds": 0.3})
    sid = new_interview(client)
    assert client.get("/api/transcription/smeargle").json()["sessions"][0]["segment_count"] == 2
    body = {"kind": "smeargle_db"}
    assert client.post(f"/api/interviews/{sid}/sources", json=body).status_code == 409  # consent first
    client.post(f"/api/interviews/{sid}/consent/true")
    assert client.post(f"/api/interviews/{sid}/sources", json=body).status_code == 201
    go_live(client, sid)
    wait(lambda: len(lines(client, sid)) == 2)
    assert [x["speaker"] for x in lines(client, sid)] == ["interviewer", "unknown"]
    add_segment(con, 3, "Speaker 1", "It ran every night.")
    add_segment(con, 2, "Speaker 1", "I built it with Batch Apex.", "2026-12-01T10:01:00.000Z")
    wait(lambda: len(lines(client, sid)) == 3 and "Batch" in lines(client, sid)[1]["text"])
    assert state(client, sid)["sources"][0]["status"] == "connected"
    con.execute("DELETE FROM transcript_segments WHERE segment_id='seg3'")
    con.commit()
    wait(lambda: lines(client, sid)[2]["retracted"])
    con.close()


def test_smeargle_connection_cannot_write(tmp_path):
    from interview_assistant.ingest.adapters import open_readonly

    make_smeargle(tmp_path / "s.db", [(1, "Me", "Hi")]).close()
    con = open_readonly(str(tmp_path / "s.db"))
    with pytest.raises(sqlite3.OperationalError):
        con.execute("DELETE FROM transcript_segments")
    con.close()


def test_missing_source_reports_and_recovers(client, tmp_path):
    configure(client, transcription={"poll_seconds": 0.3})
    sid, f = new_interview(client), tmp_path / "live.txt"
    client.post(f"/api/interviews/{sid}/consent/true")
    client.post(f"/api/interviews/{sid}/sources", json={"kind": "file", "path": str(f)})
    go_live(client, sid)
    wait(lambda: state(client, sid)["sources"][0]["status"] == "reconnecting")
    f.write_text("Asha: I built the interface.\nAsha: It ran for tw", encoding="utf-8")
    wait(lambda: len(lines(client, sid)) == 2)
    assert not lines(client, sid)[1]["is_final"]
    f.write_text("Asha: I built the interface.\nAsha: It ran for two years.\n", encoding="utf-8")
    wait(lambda: lines(client, sid)[1]["is_final"] and lines(client, sid)[1]["text"] == "It ran for two years.")
    assert len(lines(client, sid)) == 2


def test_ingest_socket_acknowledges_after_saving(client):
    sid = new_interview(client)
    with client.websocket_connect(f"/ws/ingest/{sid}") as ws:
        assert "Consent" in ws.receive_json()["error"]
    client.post(f"/api/interviews/{sid}/consent/true")
    with client.websocket_connect(f"/ws/ingest/{sid}") as ws:
        ws.send_text(json.dumps(ev(1, "First line")))
        assert ws.receive_json() == {"ok": True, "received": 1, "changed": 1}
        ws.send_text("not json")
        assert "error" in ws.receive_json()
        ws.send_text(json.dumps(ev(1, "First line")))
        assert ws.receive_json()["changed"] == 0


def test_live_socket_pushes_new_lines(client):
    sid = new_interview(client)
    with client.websocket_connect(f"/ws/interviews/{sid}") as ws:
        push(client, sid, ev(1, "Hello"))
        msg = ws.receive_json()
        assert msg["type"] == "transcript" and msg["data"][0]["text"] == "Hello"


def test_only_local_sources_are_accepted(client):
    sid = new_interview(client)
    client.post(f"/api/interviews/{sid}/consent/true")
    for kind, url in (("rest", "http://example.com/x"), ("websocket", "wss://example.com"), ("smeargle_rest", "http://10.0.0.5:4130")):
        assert client.post(f"/api/interviews/{sid}/sources", json={"kind": kind, "url": url}).status_code == 422
