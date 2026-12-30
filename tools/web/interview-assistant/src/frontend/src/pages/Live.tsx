import { Bookmark, Columns3, Keyboard, Pause, PictureInPicture2, Play, Search, Square } from "lucide-react";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { Group, Panel, Separator, useDefaultLayout, type PanelImperativeHandle } from "react-resizable-panels";
import { ConsentDialog, SourcesDialog } from "../components/Sources";
import { QuestionCard } from "../components/QuestionCard";
import { Badge, Bullets, Button, cn, Dialog, Empty, Input, Notice, Section, Select, Textarea } from "../components/ui";
import { get, patch, post } from "../lib/api";
import { CLASSES, clock, LEVELS, PATTERNS, SPEAKERS, time, VERIFY } from "../lib/format";
import { actionFor, SHORTCUTS, type Action } from "../lib/shortcuts";
import { applyLook, attempt, useLive, useReference, useUI } from "../lib/store";
import type { Answer, Check, Line, LiveState, Note, Speaker } from "../lib/types";

const CONTROLS: [Action, string][] = [["harder", "Harder"], ["easier", "Easier"], ["next_level", "Go deeper"], ["challenge", "Challenge architecture"], ["ownership", "Check ownership"], ["behavioral", "Behavioural"], ["earlier_claim", "Earlier claim"], ["failure", "Failure scenario"]];

function useClock() {
  const { state, clockBase } = useLive();
  const [, tick] = useState(0);
  const running = !!state?.session.running_since;
  useEffect(() => {
    if (!running) return;
    const t = setInterval(() => tick((n) => n + 1), 1000);
    return () => clearInterval(t);
  }, [running]);
  return clockBase.elapsed + (running ? (Date.now() - clockBase.at) / 1000 : 0);
}
const shown = (st: LiveState, kind: string) => st.questions.findLast((q) => q.kind === kind && q.status === "suggested");

function Status({ st }: { st: LiveState }) {
  const connected = useLive((s) => s.connected);
  const on = st.sources.filter((s) => s.active && s.status === "connected" && s.kind !== "import" && s.kind !== "paste");
  const trouble = st.sources.find((s) => s.active && s.status === "reconnecting");
  return (
    <>
      {!connected && <Badge tone="bad">Reconnecting to Interview Assistant</Badge>}
      {on.length > 0 && st.session.status === "live" && <Badge tone="bad"><span className="pulse mr-1 inline-block size-2 rounded-full bg-bad" />Transcription on</Badge>}
      {trouble && <Badge tone="warn">Transcript source is reconnecting</Badge>}
      {st.engine.running ? <Badge tone="accent"><span className="pulse">Analysing</span></Badge> : <Badge tone={st.engine.mode === "ai" ? "good" : "dim"}>{st.engine.mode === "ai" ? "AI on" : "Offline rules"}</Badge>}
    </>
  );
}

// ---------- left ----------
function LeftPanel({ st, onLine }: { st: LiveState; onLine: (pk: number) => void }) {
  const { session } = useLive();
  const topics = useReference((s) => s.data?.topics) ?? [];
  const seconds = useClock();
  const s = st.session;
  const open = st.follow_ups.filter((f) => f.status === "open");
  const visited = new Set(st.answers.map((a) => a.topic));
  const name = (k: string) => topics.find((t) => t.key === k)?.name ?? k;
  return (
    <div className="h-full overflow-y-auto bg-panel" data-testid="pane-left">
      <div className="border-b border-line p-3">
        <p className="text-[1.05rem] font-semibold">{s.candidate_name}</p>
        <p className="text-dim">{s.applied_role || s.role_name} · {s.round}</p>
        <p className="mt-1.5 text-2xl font-semibold tabular-nums">{clock(seconds)} <span className="text-base font-normal text-dim">of {s.planned_minutes} min</span></p>
        <div className="mt-1.5 h-1 rounded bg-raised"><div className={cn("h-1 rounded", seconds / 60 > s.planned_minutes ? "bg-bad" : "bg-accent")} style={{ width: `${Math.min(100, seconds / 0.6 / s.planned_minutes)}%` }} /></div>
        <p className="mt-2 text-[0.9rem] text-dim">{[st.candidate.total_experience && `${st.candidate.total_experience} IT`, st.candidate.salesforce_experience && `${st.candidate.salesforce_experience} Salesforce`].filter(Boolean).join(" · ")}</p>
      </div>
      <Section title="Pending" count={open.length}>
        {open.length === 0 && <Empty>Nothing is waiting.</Empty>}
        {open.map((f) => (
          <div key={f.id} className="flex items-start gap-2">
            <input type="checkbox" className="mt-1 accent-(--accent)" aria-label={`Resolved: ${f.item}`} checked={false} onChange={() => attempt(patch(`/follow-ups/${f.id}`, { status: "resolved" }))} />
            <span>{f.item} {f.kind === "l2" && <Badge tone="accent">L2</Badge>}</span>
          </div>
        ))}
      </Section>
      <Section title="Coverage" count={`${st.coverage.filter((c) => c.weight && c.confidence !== "none").length} of ${st.coverage.filter((c) => c.weight).length}`}>
        {st.coverage.filter((c) => c.weight).sort((a, b) => b.weight - a.weight).map((c) => (
          <div key={c.key} className="flex items-center justify-between gap-2">
            <span>{c.name}</span>
            <Badge tone={c.confidence === "none" ? "dim" : c.confidence === "low" ? "warn" : "good"}>{c.confidence === "none" ? "Not assessed" : c.confidence}</Badge>
          </div>
        ))}
      </Section>
      <Section title="Claims" count={st.claims.length}>
        {st.claims.length === 0 && <Empty>Statements about real work appear here.</Empty>}
        {[...st.claims].reverse().map((c) => (
          <div key={c.id} className="space-y-1 border-l-2 border-line pl-2">
            <button className="text-left hover:text-accent" onClick={() => c.event_pk && onLine(c.event_pk)}><span className="text-dim">{c.ref}</span> {c.statement}</button>
            <div className="flex flex-wrap gap-1.5">
              <Select aria-label={`Status of ${c.ref}`} className="w-auto py-0.5 text-[0.84rem]" value={c.verification_status} onChange={(e) => attempt(patch(`/claims/${c.id}`, { verification_status: e.target.value }))}>
                {Object.entries(VERIFY).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
              </Select>
              <Select aria-label={`Ownership of ${c.ref}`} className="w-auto py-0.5 text-[0.84rem]" value={c.ownership} onChange={(e) => attempt(patch(`/claims/${c.id}`, { ownership: e.target.value }))}>
                <option value="personal">Own work</option><option value="team">Team</option><option value="unclear">Unclear</option>
              </Select>
            </div>
          </div>
        ))}
      </Section>
      <Section title="Topics" open={false}>
        <p className="text-dim">Visited: {[...visited].filter(Boolean).map(name).join(", ") || "none yet"}</p>
        {s.skipped_topics.map((t) => (
          <div key={t} className="flex items-center justify-between"><span>{name(t)} <span className="text-dim">skipped</span></span>
            <Button size="sm" onClick={() => session({ skipped_topics: s.skipped_topics.filter((x) => x !== t) })}>Bring back</Button></div>
        ))}
      </Section>
    </div>
  );
}

// ---------- centre ----------
function LineRow({ l, active, onEdit }: { l: Line; active: boolean; onEdit: (l: Line) => void }) {
  const id = useLive((s) => s.id);
  const change = (body: object) => attempt(patch(`/interviews/${id}/transcript/${l.id}`, body));
  const candidate = l.speaker === "candidate";
  return (
    <div id={`line-${l.id}`} data-line className={cn("group flex gap-2 border-l-3 px-3 py-1.5", candidate ? "border-l-accent" : l.speaker === "unknown" ? "border-l-warn" : "border-l-line", active && "bg-accent-soft", l.retracted && "opacity-60")}>
      <div className="min-w-0 flex-1">
        <div className="flex items-center gap-2 text-[0.82rem] text-dim">
          <select aria-label="Speaker" className={cn("max-w-44 rounded bg-transparent font-semibold", candidate ? "text-accent" : l.speaker === "unknown" ? "text-warn" : "text-ink")} value={l.speaker}
            onChange={(e) => change({ speaker: e.target.value as Speaker, apply_to_label: !!l.speaker_label })}>
            {Object.entries(SPEAKERS).map(([k, v]) => <option key={k} value={k}>{v}{l.speaker_label ? ` (${l.speaker_label})` : ""}</option>)}
          </select>
          <span className="tabular-nums">{time(l.timestamp)}</span>
          {l.text_corrected && <span>corrected</span>}{l.retracted && <span>removed at the source</span>}
        </div>
        <p className={cn("whitespace-pre-wrap", !l.is_final && "text-dim italic", l.retracted && "line-through")}>{l.text}</p>
      </div>
      <div className={cn("flex shrink-0 items-start gap-0.5 opacity-0 group-focus-within:opacity-100 group-hover:opacity-100", l.bookmarked && "opacity-100")}>
        <Button look="ghost" size="icon" aria-label="Bookmark" aria-pressed={l.bookmarked} onClick={() => change({ bookmarked: !l.bookmarked })}><Bookmark className={cn("size-4", l.bookmarked && "fill-(--accent) text-accent")} /></Button>
        <Button look="ghost" size="sm" onClick={() => onEdit(l)}>Edit</Button>
      </div>
    </div>
  );
}

function EditLine({ line, onClose }: { line: Line; onClose: () => void }) {
  const id = useLive((s) => s.id);
  const [text, setText] = useState(line.text);
  const [only, setOnly] = useState(line.speaker);
  const [history, setHistory] = useState<{ id: number; text: string; reason: string }[]>([]);
  useEffect(() => { void get<typeof history>(`/interviews/${id}/transcript/${line.id}/revisions`).then(setHistory).catch(() => {}); }, [id, line.id]);
  const act = async (work: Promise<unknown>, done: string) => { if ((await attempt(work, done)) !== undefined) onClose(); };
  const evidence = (kind: string) => act(post(`/interviews/${id}/evidence`, { kind, event_pk: line.id }), "Saved as evidence");
  return (
    <Dialog open title="Transcript line" onClose={onClose}>
      <div className="space-y-3">
        <Textarea aria-label="Text" rows={5} value={text} onChange={(e) => setText(e.target.value)} />
        <div className="flex flex-wrap items-center gap-2">
          <span>Speaker of this line only</span>
          <Select aria-label="Speaker of this line" className="w-auto" value={only} onChange={(e) => setOnly(e.target.value as Speaker)}>{Object.entries(SPEAKERS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</Select>
          <Button look="primary" onClick={() => act(patch(`/interviews/${id}/transcript/${line.id}`, { ...(text !== line.text && { text }), ...(only !== line.speaker && { speaker: only }) }), "Correction saved")}>Save correction</Button>
        </div>
        <div className="flex flex-wrap gap-2 border-t border-line pt-3">
          <Button size="sm" onClick={() => evidence("strength")}>Strength</Button><Button size="sm" onClick={() => evidence("gap")}>Gap</Button><Button size="sm" onClick={() => evidence("ownership")}>Ownership evidence</Button>
          <Button size="sm" onClick={() => act(post(`/interviews/${id}/claims`, { statement: line.text, event_pk: line.id }), "Added to the claims")}>Add as claim</Button>
        </div>
        {history.length > 0 && <details><summary>Earlier versions ({history.length})</summary>{history.map((h) => <p key={h.id} className="mt-1 text-dim">{h.text}</p>)}</details>}
      </div>
    </Dialog>
  );
}

function CenterPanel({ st, focus, onLine, searchRef, noteRef }: {
  st: LiveState; focus: number | null; onLine: (pk: number | null) => void; searchRef: React.RefObject<HTMLInputElement | null>; noteRef: React.RefObject<HTMLTextAreaElement | null>;
}) {
  const { lines, id, question, session } = useLive();
  const [q, setQ] = useState("");
  const [hits, setHits] = useState<Set<number> | null>(null);
  const [marked, setMarked] = useState(false);
  const [edit, setEdit] = useState<Line | null>(null);
  const [typed, setTyped] = useState("");
  const [who, setWho] = useState<Speaker>("candidate");
  const [notes, setNotes] = useState(st.session.interviewer_notes);
  const box = useRef<HTMLDivElement>(null);
  const stick = useRef(true);
  const [behind, setBehind] = useState(false);
  const current = st.questions.find((x) => x.id === st.session.current_question_id);

  useEffect(() => {
    if (!q.trim()) { setHits(null); return; }
    const t = setTimeout(() => void get<{ ids: number[] }>(`/interviews/${id}/search?q=${encodeURIComponent(q)}`).then((r) => setHits(new Set(r.ids))).catch(() => {}), 200);
    return () => clearTimeout(t);
  }, [q, id, lines.length]);
  useEffect(() => {
    if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight;
    else if (lines.length) setBehind(true);
  }, [lines]);
  useEffect(() => {
    if (focus === null) return;
    setQ(""); setMarked(false);
    const t = setTimeout(() => document.getElementById(`line-${focus}`)?.scrollIntoView({ block: "center" }), 60);
    return () => clearTimeout(t);
  }, [focus]);

  const list = lines.filter((l) => (!hits || hits.has(l.id)) && (!marked || l.bookmarked));
  const add = async () => {
    if (!typed.trim()) return;
    if ((await attempt(post(`/interviews/${id}/transcript/events`, [{ speaker: who, text: typed.trim(), timestamp: new Date().toISOString() }]))) !== undefined) setTyped("");
  };
  return (
    <div className="flex h-full min-w-0 flex-col bg-panel" data-testid="pane-centre">
      <div className="border-b border-line bg-raised px-3 py-2">
        {current ? (
          <div className="flex items-start gap-3">
            <p className="min-w-0 flex-1"><span className="block text-[0.82rem] font-semibold text-accent">Current question</span><span className="font-medium">{current.question}</span></p>
            <Button size="sm" onClick={() => question(current.id, "resolve")}>Resolved</Button>
          </div>
        ) : <p className="text-dim">No question is marked as asked. Press Ask on a suggestion, or type your own in the box on the right.</p>}
      </div>
      <div className="flex items-center gap-2 border-b border-line px-3 py-1.5">
        <Search className="size-4 shrink-0 text-dim" />
        <input ref={searchRef} aria-label="Search the transcript" placeholder="Search the transcript" className="min-w-0 flex-1 bg-transparent py-1 outline-none" value={q} onChange={(e) => setQ(e.target.value)} onKeyDown={(e) => e.key === "Escape" && setQ("")} />
        {hits && <span className="text-dim">{list.length} found</span>}
        <Button look="ghost" size="sm" aria-pressed={marked} className={marked ? "text-accent" : ""} onClick={() => setMarked(!marked)}><Bookmark className="size-4" />Bookmarks</Button>
      </div>
      <div className="relative min-h-0 flex-1">
        <div ref={box} className="h-full overflow-y-auto py-2" data-testid="transcript" onScroll={(e) => {
          const b = e.currentTarget;
          stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 60;
          if (stick.current) setBehind(false);
        }}>
          {list.map((l) => <LineRow key={l.id} l={l} active={focus === l.id} onEdit={setEdit} />)}
          {lines.length === 0 && <div className="p-6 text-center text-dim">No transcript yet. Connect a source, import a file, or type lines below.</div>}
          {lines.length > 0 && list.length === 0 && <p className="p-6 text-center text-dim">No matching lines.</p>}
        </div>
        {behind && <Button size="sm" look="primary" className="absolute bottom-2 left-1/2 -translate-x-1/2 shadow" onClick={() => { stick.current = true; setBehind(false); onLine(null); box.current?.scrollTo({ top: box.current.scrollHeight }); }}>Jump to the latest</Button>}
      </div>
      <div className="flex gap-1.5 border-t border-line p-2">
        <Select aria-label="Speaker for the typed line" className="w-auto" value={who} onChange={(e) => setWho(e.target.value as Speaker)}>{(["candidate", "interviewer", "interviewer2"] as const).map((k) => <option key={k} value={k}>{SPEAKERS[k]}</option>)}</Select>
        <Input aria-label="Type a transcript line" placeholder="Type or paste what was said" value={typed} onChange={(e) => setTyped(e.target.value)} onKeyDown={(e) => e.key === "Enter" && add()} />
        <Button onClick={add}>Add</Button>
      </div>
      <details className="border-t border-line" open>
        <summary className="px-3 py-1.5 font-semibold">My notes</summary>
        <div className="px-2 pb-2"><textarea ref={noteRef} aria-label="My notes" rows={3} className="w-full resize-y rounded border border-line bg-panel px-2 py-1.5" placeholder="Saved automatically" value={notes} onChange={(e) => setNotes(e.target.value)}
          onBlur={() => notes !== st.session.interviewer_notes && session({ interviewer_notes: notes })} /></div>
      </details>
      {edit && <EditLine line={edit} onClose={() => setEdit(null)} />}
    </div>
  );
}

// ---------- right ----------
function AnswerView({ a, onLine }: { a: Answer; onLine: (pk: number) => void }) {
  const cls = CLASSES[a.interviewer_classification || a.classification] ?? CLASSES.insufficient_evidence;
  const list = (t: string, items: string[]) => items.length > 0 && <div><b>{t}</b><Bullets items={items} /></div>;
  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-center gap-2">
        <Badge tone={cls.tone}>{cls.label}</Badge>
        <Select aria-label="Change the assessment of this answer" className="w-auto py-0.5 text-[0.84rem]" value={a.interviewer_classification} onChange={(e) => attempt(patch(`/answers/${a.id}`, { interviewer_classification: e.target.value }), "Your assessment is used")}>
          <option value="">Suggested</option>{Object.entries(CLASSES).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}
        </Select>
        {a.requires_documentation_check && <Badge tone="warn">Check the documentation</Badge>}
      </div>
      <p className="text-dim">{a.classification_reason}</p>
      {list("Covered", a.correct_points)}{list("Missing", a.missing_points)}{list("Concerns", a.technical_concerns)}{list("Architecture points", a.considerations)}{list("Other valid approaches", a.alternatives)}
      {a.evidence.map((e, i) => <button key={i} className="block text-left text-dim underline decoration-line underline-offset-2" onClick={() => e.event_pk && onLine(e.event_pk)}>“{e.quote}” {time(e.timestamp)}</button>)}
    </div>
  );
}
function CheckView({ c, onLine }: { c: Check; onLine: (pk: number) => void }) {
  const [reply, setReply] = useState(c.candidate_clarification);
  const settle = (status: string) => attempt(patch(`/checks/${c.id}`, { status, candidate_clarification: reply }));
  const quote = (label: string, r: Check["earlier"]) => <button className="block text-left" onClick={() => r.event_pk && onLine(r.event_pk)}><span className="text-dim">{label} {time(r.timestamp)}:</span> “{r.quote}”</button>;
  return (
    <div className="space-y-1.5 rounded border border-line p-2.5">
      {quote("Earlier", c.earlier)}{quote("Later", c.later)}
      <p className="text-dim">{c.explanation}</p>
      <p><b>Ask: </b>{c.clarification_question}</p>
      {c.status === "open" ? (
        <>
          <Input aria-label="Candidate's clarification" placeholder="What the candidate clarified" value={reply} onChange={(e) => setReply(e.target.value)} />
          <div className="flex flex-wrap gap-1.5"><Button size="sm" onClick={() => settle("clarified")}>Clarified</Button><Button size="sm" onClick={() => settle("not_a_conflict")}>Not a conflict</Button><Button size="sm" onClick={() => settle("unresolved")}>Still open</Button></div>
        </>
      ) : <p className="text-dim">{c.status === "clarified" ? `Clarified: ${c.candidate_clarification || "yes"}` : c.status === "unresolved" ? "Asked, still open" : "Not a conflict"}</p>}
    </div>
  );
}
function ObservationView({ n }: { n: Note }) {
  return (
    <div className="space-y-1.5 rounded border border-line p-2.5">
      <p className="font-medium">{PATTERNS[n.text] ?? n.text}</p>
      {n.data.evidence?.map((e, i) => <p key={i} className="text-dim">“{e.quote}” {time(e.timestamp)}</p>)}
      <p><b>Could also mean: </b>{n.data.alternative_explanations?.join("; ")}</p>
      <p><b>Neutral question: </b>{n.data.clarification_question}</p>
      {n.data.validation_exercise && <p><b>Exercise: </b>{n.data.validation_exercise}</p>}
      <div className="flex gap-1.5">{n.status === "accepted" ? <Badge tone="good">Kept for the internal report</Badge> : <Button size="sm" onClick={() => attempt(patch(`/evidence/${n.id}`, { status: "accepted" }))}>Keep</Button>}
        <Button size="sm" onClick={() => attempt(patch(`/evidence/${n.id}`, { status: "dismissed" }))}>Dismiss</Button></div>
    </div>
  );
}
function RightPanel({ st, onLine, run }: { st: LiveState; onLine: (pk: number) => void; run: (a: Action) => void }) {
  const { session, busy, id } = useLive();
  const topics = useReference((s) => s.data?.topics) ?? [];
  const [own, setOwn] = useState("");
  const s = st.session;
  const auto = topics.find((t) => t.key === s.current_topic)?.name;
  const last = st.answers.at(-1);
  const obs = st.evidence.filter((e) => e.kind === "observation" && e.status !== "dismissed");
  const checks = st.checks;
  const [r, t, b] = ["recommended", "technical", "behavioral"].map((k) => shown(st, k));
  const askOwn = async () => { if (own.trim() && (await attempt(post(`/interviews/${id}/questions`, { question: own.trim() }))) !== undefined) setOwn(""); };
  return (
    <div className="h-full overflow-y-auto bg-panel" data-testid="pane-right">
      <div className="space-y-2 border-b border-line p-3">
        <div className="flex flex-wrap items-center gap-2">
          <Select aria-label="Topic" className="min-w-0 flex-1" value={s.topic_override} onChange={(e) => session({ topic_override: e.target.value })}>
            <option value="">{auto ? `Topic: ${auto}${s.current_subtopic ? `, ${s.current_subtopic}` : ""}` : "Topic: detected automatically"}</option>
            {topics.map((x) => <option key={x.key} value={x.key}>{x.name} (set by me)</option>)}
          </Select>
          <Select aria-label="Probing level" className="w-auto" value={s.probing_level} onChange={(e) => session({ probing_level: Number(e.target.value) })}>{LEVELS.map((l, i) => <option key={l} value={i + 1}>{i + 1}. {l}</option>)}</Select>
        </div>
        {st.engine.notice && <Notice tone="dim">{st.engine.notice}</Notice>}
        {st.engine.warnings.map((w) => <Notice key={w}>{w}</Notice>)}
      </div>
      <div className="space-y-2.5 p-3">
        {r ? <QuestionCard key={r.id} q={r} lead onLine={onLine} /> : <Empty>{s.status === "draft" || s.status === "ready" ? "Start the interview to get suggestions." : "No suggestion yet."}</Empty>}
        <div className="flex flex-wrap gap-1.5" aria-label="Question controls">
          {CONTROLS.map(([a, label]) => <Button key={a} size="sm" disabled={!!busy} onClick={() => run(a)}>{busy === a ? "Working…" : label}</Button>)}
          <Button size="sm" onClick={() => run("skip_topic")}>Skip topic</Button>
        </div>
        {t && <QuestionCard key={t.id} q={t} onLine={onLine} />}{b && <QuestionCard key={b.id} q={b} onLine={onLine} />}
        <div className="flex gap-1.5"><Input aria-label="Your own question" placeholder="Your own question" value={own} onChange={(e) => setOwn(e.target.value)} onKeyDown={(e) => e.key === "Enter" && askOwn()} /><Button onClick={askOwn}>Ask</Button></div>
      </div>
      <Section title="Latest answer">{last ? <AnswerView a={last} onLine={onLine} /> : <Empty>Appears after the first answer.</Empty>}</Section>
      <Section title="Consistency" count={checks.filter((c) => c.status === "open").length}>{checks.length ? checks.map((c) => <CheckView key={c.id} c={c} onLine={onLine} />) : <Empty>No statements need clarification.</Empty>}</Section>
      {s.knowledge_gaps.length > 0 && <Section title="Knowledge gaps" count={s.knowledge_gaps.length}><Bullets items={s.knowledge_gaps} /></Section>}
      <Section title="Observations" count={obs.length} open={obs.length > 0}>
        <p className="text-[0.88rem] text-dim">Patterns in the answers, not judgements. They do not affect the rating.</p>
        {obs.map((o) => <ObservationView key={o.id} n={o} />)}
      </Section>
      {s.rolling_summary && <Section title="Summary so far" open={false}><p className="whitespace-pre-wrap">{s.rolling_summary}</p></Section>}
      <Section title="Cost and speed" open={false}>
        <p className="text-dim">{st.usage.calls} AI calls, {st.usage.tokens.toLocaleString()} tokens, about ${st.usage.cost_usd.toFixed(3)}{st.usage.unpriced_calls ? ` (${st.usage.unpriced_calls} calls have no price configured)` : ""}. {st.usage.median_latency_ms !== null && `Typical answer time ${(st.usage.median_latency_ms / 1000).toFixed(1)} s.`}</p>
        <Button size="sm" onClick={() => attempt(post(`/interviews/${id}/analyse/deep`), "Deep analysis started")}>Run a deep analysis</Button>
      </Section>
    </div>
  );
}

// ---------- compact window ----------
export function Compact({ st, run }: { st: LiveState; run: (a: Action) => void }) {
  const { question, busy } = useLive();
  const seconds = useClock();
  const [i, setI] = useState(0);
  const kinds = ["recommended", "technical", "behavioral"];
  const q = shown(st, kinds[i]);
  const open = st.checks.find((c) => c.status === "open");
  return (
    <div className="flex h-screen flex-col gap-2 overflow-y-auto bg-panel p-3" data-testid="compact">
      <div className="flex flex-wrap items-center gap-2"><b className="tabular-nums">{clock(seconds)}</b><Status st={st} />
        <span className="ml-auto flex gap-1">{["Next", "Technical", "Behavioural"].map((l, n) => <Button key={l} size="sm" look={i === n ? "primary" : "plain"} onClick={() => setI(n)}>{l}</Button>)}</span></div>
      {q ? <><p className="text-[1.1rem] leading-snug font-semibold">{q.question}</p><Bullets items={q.expected_answer.slice(0, 3)} className="text-dim" /></> : <Empty>No suggestion yet.</Empty>}
      {open && <Notice><b>Clarify: </b>{open.clarification_question}</Notice>}
      <div className="mt-auto flex flex-wrap gap-1.5">
        <Button size="sm" look="primary" disabled={!q} onClick={() => q && question(q.id, "ask")}>Ask</Button>
        <Button size="sm" disabled={!!busy} onClick={() => useLive.getState().control("another", kinds[i])}>Another</Button>
        <Button size="sm" disabled={!!busy} onClick={() => run("harder")}>Harder</Button><Button size="sm" disabled={!!busy} onClick={() => run("easier")}>Easier</Button><Button size="sm" disabled={!!busy} onClick={() => run("ownership")}>Ownership</Button><Button size="sm" disabled={!!busy} onClick={() => run("failure")}>Failure</Button>
        <Button size="sm" disabled={!q} onClick={() => q && question(q.id, "save_l2")}>Save for L2</Button>
      </div>
    </div>
  );
}
function useCompact(id: string) {
  const [win, setWin] = useState<Window | null>(null);
  const toggle = useCallback(async () => {
    if (win) { win.close(); setWin(null); return; }
    const pip = (window as unknown as { documentPictureInPicture?: { requestWindow(o: object): Promise<Window> } }).documentPictureInPicture;
    if (pip) {
      try {
        const w = await pip.requestWindow({ width: 440, height: 330 });
        for (const n of document.querySelectorAll('style, link[rel="stylesheet"]')) w.document.head.append(n.cloneNode(true));
        applyLook(w.document);
        w.addEventListener("pagehide", () => setWin(null));
        setWin(w);
        return;
      } catch { /* fall through to a normal window */ }
    }
    if (!window.open(`#/live/${id}/compact`, `interview-assistant-compact-${id}`, "popup,width=460,height=360")) useUI.getState().toast("The browser blocked the small window. Allow pop-ups for this page.", true);
  }, [win, id]);
  useEffect(() => () => win?.close(), [win]);
  return { win, toggle };
}

// ---------- page ----------
export function Live({ id, compact }: { id: string; compact?: boolean }) {
  const live = useLive();
  const { state: st, error } = live;
  const [focus, setFocus] = useState<number | null>(null);
  const [help, setHelp] = useState(false);
  const [sources, setSources] = useState(false);
  const [consent, setConsent] = useState(false);
  const left = useRef<PanelImperativeHandle>(null);
  const right = useRef<PanelImperativeHandle>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const noteRef = useRef<HTMLTextAreaElement>(null);
  const layout = useDefaultLayout({ id: "interview-assistant-live", storage: localStorage });
  const { win, toggle } = useCompact(id);

  useEffect(() => useLive.getState().open(id), [id]);
  const run = useCallback((a: Action) => {
    const s = useLive.getState();
    if (!s.state) return;
    const q = shown(s.state, "recommended");
    const flip = (p: PanelImperativeHandle | null) => (p?.isCollapsed() ? p.expand() : p?.collapse());
    const sess = s.state.session;
    switch (a) {
      case "ask": case "save_l2": if (q) void s.question(q.id, a); break;
      case "skip_topic": if (q) void s.question(q.id, a); break;
      case "resolve": if (sess.current_question_id) void s.question(sess.current_question_id, "resolve"); break;
      case "analyse": void attempt(post(`/interviews/${s.id}/analyse/fast`)); break;
      case "search": searchRef.current?.focus(); break;
      case "note": noteRef.current?.focus(); break;
      case "bookmark": { const l = s.lines.findLast((x) => x.speaker === "candidate"); if (l) void attempt(patch(`/interviews/${s.id}/transcript/${l.id}`, { bookmarked: !l.bookmarked }), l.bookmarked ? "Bookmark removed" : "Latest answer bookmarked"); break; }
      case "compact": void toggle(); break;
      case "pause": if (sess.status === "live" || sess.status === "paused") void s.lifecycle(sess.status === "live" ? "pause" : "resume"); break;
      case "left": flip(left.current); break;
      case "right": flip(right.current); break;
      case "help": setHelp((h) => !h); break;
      default: void s.control(a);
    }
  }, [toggle]);
  useEffect(() => {
    const on = (e: KeyboardEvent) => { const a = actionFor(e); if (a) { e.preventDefault(); if (!e.repeat) run(a); } };
    addEventListener("keydown", on);
    win?.addEventListener("keydown", on);
    return () => { removeEventListener("keydown", on); win?.removeEventListener("keydown", on); };
  }, [run, win]);
  const goto = useCallback((pk: number | null) => { setFocus(null); if (pk !== null) setTimeout(() => setFocus(pk)); }, []);
  const s = st?.session;
  const ai = useMemo(() => st?.engine.mode === "ai", [st?.engine.mode]);
  if (error) return <div className="p-8"><Notice tone="bad">{error}</Notice></div>;
  if (!st || !s) return <p className="p-8 text-dim">Loading the interview…</p>;
  if (compact) return <Compact st={st} run={run} />;

  const begin = () => (s.consent_confirmed_at ? void live.lifecycle(s.status === "paused" ? "resume" : "start") : setConsent(true));
  const end = async () => { if (await live.lifecycle("end")) location.hash = `#/review/${id}`; };
  return (
    <div className="flex h-full min-h-0 flex-col">
      <div className="flex flex-wrap items-center gap-2 border-b border-line bg-panel px-3 py-1.5">
        {s.status === "live" ? <><Button size="sm" onClick={() => run("pause")}><Pause className="size-4" />Pause</Button><Button size="sm" look="danger" onClick={end}><Square className="size-3.5" />End</Button></>
          : <Button size="sm" look="primary" onClick={begin}><Play className="size-4" />{s.status === "paused" ? "Continue" : s.status === "review" ? "Continue the interview" : "Start"}</Button>}
        {s.status === "paused" && <Button size="sm" onClick={end}>End</Button>}
        <Button size="sm" onClick={() => setSources(true)}>Transcript sources</Button>
        <Status st={st} />
        {ai && <span className="text-[0.86rem] text-warn">Transcript text is sent to your AI provider</span>}
        <span className="ml-auto flex gap-1">
          <Button look="ghost" size="sm" title="Panels (Alt+[ and Alt+])" onClick={() => { run("left"); }}><Columns3 className="size-4" />Panels</Button>
          <Button look="ghost" size="sm" aria-pressed={!!win} onClick={toggle}><PictureInPicture2 className="size-4" />Compact</Button>
          <Button look="ghost" size="sm" onClick={() => setHelp(true)}><Keyboard className="size-4" />Shortcuts</Button>
        </span>
      </div>
      <Group orientation="horizontal" className="min-h-0 flex-1" defaultLayout={layout.defaultLayout} onLayoutChanged={layout.onLayoutChanged}>
        <Panel id="left" panelRef={left} defaultSize="22%" minSize="200px" maxSize="40%" collapsible collapsedSize={0}><LeftPanel st={st} onLine={goto} /></Panel>
        <Separator className="w-1.5 bg-line/60 hover:bg-accent data-[separator=active]:bg-accent" />
        <Panel id="centre" defaultSize="42%" minSize="320px"><CenterPanel key={id} st={st} focus={focus} onLine={goto} searchRef={searchRef} noteRef={noteRef} /></Panel>
        <Separator className="w-1.5 bg-line/60 hover:bg-accent data-[separator=active]:bg-accent" />
        <Panel id="right" panelRef={right} defaultSize="36%" minSize="300px" maxSize="60%" collapsible collapsedSize={0}><RightPanel st={st} onLine={goto} run={run} /></Panel>
      </Group>
      {win && createPortal(<Compact st={st} run={run} />, win.document.body)}
      <Dialog title="Keyboard shortcuts" open={help} onClose={() => setHelp(false)}>
        <dl className="grid grid-cols-[auto_1fr_auto_1fr] gap-x-3 gap-y-1.5">{SHORTCUTS.map((k) => <div key={k.key} className="contents"><dt><kbd className="rounded border border-line bg-raised px-1.5">Alt+{k.key.toUpperCase()}</kbd></dt><dd>{k.label}</dd></div>)}</dl>
      </Dialog>
      <SourcesDialog open={sources} onClose={() => setSources(false)} st={st} needConsent={() => setConsent(true)} />
      <ConsentDialog open={consent} onClose={() => setConsent(false)} onDone={() => { setConsent(false); if (s.status !== "live" && !sources) void live.lifecycle(s.status === "paused" ? "resume" : "start"); }} />
    </div>
  );
}
