import { useEffect, useState } from "react";
import { get, del, post } from "../lib/api";
import { SPEAKERS, time } from "../lib/format";
import { attempt, useLive } from "../lib/store";
import type { LiveState, Speaker } from "../lib/types";
import { Badge, Button, Check, Dialog, Field, Input, Notice, Select, Textarea } from "./ui";

export const KINDS: Record<string, string> = {
  smeargle_db: "Smeargle, from its database (read only)", smeargle_rest: "Smeargle, from its local service", file: "A transcript file that keeps growing", rest: "A local web address that returns the transcript", websocket: "A local WebSocket",
};
const STATUS: Record<string, string> = { starting: "Connecting", connected: "Connected", reconnecting: "Reconnecting", waiting: "Starts with the interview", stopped: "Stopped", error: "Failed" };

export function ConsentDialog({ open, onClose, onDone }: { open: boolean; onClose: () => void; onDone: () => void }) {
  const id = useLive((s) => s.id);
  const [ok, setOk] = useState(false);
  const confirm = async () => { if ((await attempt(post(`/interviews/${id}/consent/true`))) !== undefined) onDone(); };
  return (
    <Dialog title="Before you start" open={open} onClose={onClose}>
      <div className="space-y-4">
        <p>Tell everyone in the call that the conversation is being transcribed and what the notes are used for. Interview Assistant stores the text on this computer. It does not record audio.</p>
        <Check label="Every participant knows about the transcription and agreed to it" checked={ok} onChange={setOk} />
        <Button look="primary" disabled={!ok} onClick={confirm}>Confirm and continue</Button>
      </div>
    </Dialog>
  );
}

export function SourcesDialog({ open, onClose, st, needConsent }: { open: boolean; onClose: () => void; st: LiveState; needConsent: () => void }) {
  const { id, lines, reload } = useLive();
  const [kind, setKind] = useState("smeargle_db");
  const [target, setTarget] = useState("");
  const [sessions, setSessions] = useState<{ id: string; label: string }[]>([]);
  const [pick, setPick] = useState("");
  const [problem, setProblem] = useState("");
  const [pasted, setPasted] = useState("");
  useEffect(() => {
    if (!open) return;
    void get<{ sessions: Record<string, string | number>[]; error: string }>("/transcription/smeargle").then((r) => {
      setProblem(r.error);
      setSessions(r.sessions.map((s) => ({ id: String(s.id), label: `${new Date(String(s.updated_at ?? s.created_at)).toLocaleString()}, ${s.segment_count} lines${s.status === "active" ? ", running" : ""}` })));
    }).catch(() => {});
  }, [open]);
  const labels = [...new Map(lines.filter((l) => l.speaker_label).map((l) => [l.speaker_label, l.speaker])).entries()];
  const connect = async () => {
    if (!st.session.consent_confirmed_at) return needConsent();
    await attempt(post(`/interviews/${id}/sources`, { kind, smeargle_session_id: pick, ...(kind === "file" ? { path: target } : { url: target }) }), "Source added");
  };
  const load = async (form: FormData) => {
    const r = await attempt(post<{ lines: number; changed: number }>(`/interviews/${id}/transcript/import`, form));
    if (r) { await attempt(reload(), `${r.changed} new lines from ${r.lines}`); setPasted(""); }
  };
  return (
    <Dialog title="Transcript sources" open={open} onClose={onClose}>
      <div className="space-y-5">
        {st.sources.length > 0 && <ul className="divide-y divide-line rounded border border-line">{st.sources.map((s) => (
          <li key={s.id} className="flex flex-wrap items-center gap-2 px-3 py-2"><span className="flex-1">{KINDS[s.kind] ?? (s.kind === "paste" ? "Pasted text" : "Imported file")}{s.last_error && <span className="block text-bad">{s.last_error}</span>}</span>
            {s.last_event_at && <span className="text-dim">Last line {time(s.last_event_at)}</span>}
            {KINDS[s.kind] && <Badge tone={s.status === "connected" ? "good" : s.status === "reconnecting" ? "warn" : "dim"}>{STATUS[s.status] ?? s.status}</Badge>}
            {s.active && <Button size="sm" onClick={() => attempt(del(`/interviews/${id}/sources/${s.id}`))}>Stop</Button>}</li>))}</ul>}
        <div className="space-y-3">
          <h3 className="font-semibold">Follow a live transcript</h3>
          <Select aria-label="Kind of source" value={kind} onChange={(e) => { setKind(e.target.value); setTarget(""); }}>{Object.entries(KINDS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</Select>
          {kind.startsWith("smeargle") ? (
            <Field label="Smeargle session" hint={problem ? <span className="text-bad">{problem}</span> : "Newest running session is the best choice during a call."}>
              <Select value={pick} onChange={(e) => setPick(e.target.value)}><option value="">Newest session</option>{sessions.map((s) => <option key={s.id} value={s.id}>{s.label}</option>)}</Select>
            </Field>
          ) : <Field label={kind === "file" ? "File path" : "Address"} hint={kind === "file" ? "TXT, VTT, SRT or JSON" : "Only addresses on this computer are accepted."}><Input value={target} placeholder={kind === "file" ? "C:\\Transcripts\\call.vtt" : kind === "rest" ? "http://127.0.0.1:5000/transcript" : "ws://127.0.0.1:5000/events"} onChange={(e) => setTarget(e.target.value)} /></Field>}
          <Button look="primary" onClick={connect}>Connect</Button>
        </div>
        <div className="space-y-3 border-t border-line pt-4">
          <h3 className="font-semibold">Import a finished transcript</h3>
          <input type="file" aria-label="Transcript file" accept=".txt,.vtt,.srt,.json,.md,.docx" onChange={(e) => { const f = e.target.files?.[0]; if (f) { const d = new FormData(); d.append("file", f); void load(d); e.target.value = ""; } }} />
          <Textarea aria-label="Pasted transcript" placeholder="Or paste it here, for example from Teams" value={pasted} onChange={(e) => setPasted(e.target.value)} />
          <Button disabled={!pasted.trim()} onClick={() => { const d = new FormData(); d.append("pasted", pasted); void load(d); }}>Import the pasted text</Button>
        </div>
        {labels.length > 0 && <div className="space-y-2 border-t border-line pt-4"><h3 className="font-semibold">Who is who</h3>
          {labels.some(([, s]) => s === "unknown") && <Notice>Choose the candidate, otherwise their answers are not analysed.</Notice>}
          {labels.map(([label, speaker]) => <div key={label} className="flex items-center gap-2"><span className="flex-1">{label}</span>
            <Select aria-label={`Role of ${label}`} className="w-48" value={speaker} onChange={(e) => attempt(post(`/interviews/${id}/speakers`, { label, speaker: e.target.value as Speaker }))}>{Object.entries(SPEAKERS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</Select></div>)}
        </div>}
      </div>
    </Dialog>
  );
}
