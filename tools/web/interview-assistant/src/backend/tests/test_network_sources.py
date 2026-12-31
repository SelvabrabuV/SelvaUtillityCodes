"""REST, Smeargle REST and WebSocket sources against real local servers."""
import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest
from conftest import configure, go_live, new_interview, state, wait
from websockets.sync.server import serve


@pytest.fixture
def web():
    routes = {}

    class H(BaseHTTPRequestHandler):
        def do_GET(self):
            body = routes.get(self.path)
            self.send_response(200 if body is not None else 503)
            self.end_headers()
            self.wfile.write(json.dumps(body).encode())

        def log_message(self, *a):
            pass

    srv = ThreadingHTTPServer(("127.0.0.1", 0), H)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    yield f"http://127.0.0.1:{srv.server_port}", routes
    srv.shutdown()


def connect(client, body):
    configure(client, transcription={"poll_seconds": 0.3}, ai={"provider": "rules"})
    sid = new_interview(client)
    client.post(f"/api/interviews/{sid}/consent/true")
    r = client.post(f"/api/interviews/{sid}/sources", json=body)
    assert r.status_code == 201, r.text
    go_live(client, sid)
    return sid, lambda: client.get(f"/api/interviews/{sid}/live").json()["transcript"]


def test_rest_source_recovers_after_an_outage(client, web):
    url, routes = web
    sid, lines = connect(client, {"kind": "rest", "url": f"{url}/t"})
    wait(lambda: state(client, sid)["sources"][0]["status"] == "reconnecting")
    routes["/t"] = {"events": [{"event_id": "a", "speaker": "candidate", "text": "First answer", "timestamp": "2026-12-01T10:00:00Z"}]}
    wait(lambda: len(lines()) == 1)
    routes["/t"]["events"].append({"id": "b", "speaker_name": "Asha", "content": "Second answer", "offset": 4})
    wait(lambda: len(lines()) == 2)
    assert state(client, sid)["sources"][0]["status"] == "connected"


def test_smeargle_rest_picks_the_running_session_and_follows_edits(client, web):
    url, routes = web
    routes["/api/transcripts"] = {"sessions": [{"id": "old", "status": "completed", "updatedAt": "2026-12-02"}, {"id": "now", "status": "active", "updatedAt": "2026-12-01"}]}
    seg = {"id": "s1", "timestamp": "00:01", "text": "How did you build it?", "speaker": "Me", "offsetSec": 1.5}
    routes["/api/transcripts/now"] = {"session": {"id": "now", "createdAt": "2026-12-01T10:00:00.000Z"}, "chunks": [], "segments": [seg]}
    _, lines = connect(client, {"kind": "smeargle_rest", "url": url})
    wait(lambda: len(lines()) == 1)
    assert lines()[0]["speaker"] == "interviewer" and lines()[0]["timestamp"] == "2026-12-01T10:00:01.500Z"
    routes["/api/transcripts/now"]["segments"] = [seg | {"text": "How did you design it?"}]
    wait(lambda: lines()[0]["text"] == "How did you design it?")
    routes["/api/transcripts/now"]["segments"] = []
    wait(lambda: lines()[0]["retracted"])


def test_websocket_source_reconnects_without_duplicates(client):
    connections = []

    def handler(ws):
        connections.append(1)
        ws.send(json.dumps({"event_id": "a", "speaker": "candidate", "text": "First answer", "timestamp": "2026-12-01T10:00:00Z"}))
        ws.send("not json")
        if len(connections) == 1:
            return  # drops the connection
        ws.send(json.dumps([{"event_id": "b", "speaker": "candidate", "text": "Second answer", "timestamp": "2026-12-01T10:00:05Z"}]))
        for _ in ws:
            pass

    with serve(handler, "127.0.0.1", 0) as srv:
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        _, lines = connect(client, {"kind": "websocket", "url": f"ws://127.0.0.1:{srv.socket.getsockname()[1]}"})
        wait(lambda: len(lines()) == 2, timeout=15)
        assert [x["text"] for x in lines()] == ["First answer", "Second answer"]
        srv.shutdown()
