import * as Tabs from "@radix-ui/react-tabs";
import { useCallback, useEffect, useState } from "react";
import { Badge, Bullets, Button, Card, Check, cn, Empty, Field, Notice, Page, Select, Textarea } from "../components/ui";
import { download, get, patch, post, put } from "../lib/api";
import { PATTERNS, time } from "../lib/format";
import { attempt, useReference } from "../lib/store";
import type { Matrix, Ref, ScoreRow, Session } from "../lib/types";
import { useData } from "../lib/useData";

const RATINGS = [1, 1.5, 2, 2.5, 3, 3.5, 4, 4.5, 5];

function Score({ r, id, locked, onChange }: { r: ScoreRow; id: string; locked: boolean; onChange: (m: Matrix) => void }) {
  const [comments, setComments] = useState(r.comments);
  const save = async (x: Partial<Pick<ScoreRow, "rating" | "approved" | "comments">>) => {
    const body = { rating: r.rating, approved: r.approved, comments, ...x };
    if (body.rating === null) body.approved = false;
    const m = await attempt(put<Matrix>(`/interviews/${id}/scores/${r.key}`, body));
    if (m) onChange(m);
  };
  return (
    <div className="grid gap-x-4 gap-y-1.5 border-b border-line py-3 last:border-0 md:grid-cols-[minmax(11rem,1fr)_14rem_2fr]" data-score={r.key}>
      <div><p className="font-medium">{r.name}</p><p className="text-[0.86rem] text-dim">{r.weight ? `Weight ${r.weight}. ` : ""}{r.confidence === "none" ? "No evidence collected" : `Evidence: ${r.confidence}`}</p></div>
      <div className="space-y-1.5">
        <Select aria-label={`Rating for ${r.name}`} disabled={locked} value={r.rating ?? ""} onChange={(e) => save(e.target.value ? { rating: Number(e.target.value), approved: true } : { rating: null, approved: false })}>
          <option value="">Not assessed</option>{RATINGS.map((n) => <option key={n} value={n}>{n}</option>)}
        </Select>
        {r.suggested_rating !== null && !r.approved && <Button size="sm" disabled={locked} onClick={() => save({ rating: r.suggested_rating, approved: true })}>Approve the suggested {r.suggested_rating}</Button>}
      </div>
      <div className="space-y-1.5">
        <Textarea aria-label={`Comment for ${r.name}`} className="min-h-0" rows={2} disabled={locked} placeholder="Evidence for the rating" value={comments} onChange={(e) => setComments(e.target.value)} onBlur={() => comments !== r.comments && save({})} />
        {(r.suggestion_reason || r.evidence.length > 0) && <details><summary className="text-accent">Suggested by the analysis</summary><div className="mt-1 space-y-1 text-[0.94rem]"><p>{r.suggestion_reason}</p>
          {r.positives.length > 0 && <div><b>Shown</b><Bullets items={r.positives} /></div>}{r.missing.length > 0 && <div><b>Missing</b><Bullets items={r.missing} /></div>}
          {r.additional_validation.length > 0 && <div><b>Still to check</b><Bullets items={r.additional_validation} /></div>}{r.evidence.map((e, i) => <p key={i} className="text-dim">“{e.quote}” {time(e.timestamp)}</p>)}</div></details>}
      </div>
    </div>
  );
}

interface Narrative {
  strengths: (Ref & { text: string })[]; gaps: (Ref & { text: string })[]; ownership: (Ref & { text: string })[]; not_covered: string[]; architecture_depth: string; role_views: { role: string; demonstrated: string[]; not_demonstrated: string[] }[];
  l2_questions: { question: string; reason: string }[]; portal_feedback: string; internal_assessment: string; l2_handover: string;
}
interface Bundle { report: { id: string; version: number; data: Narrative; warnings: string[]; provider: string } | null; facts: { observations: { id: string; text: string }[]; claims: { id: string; ref: string; statement: string; verification_status: string }[] } }
const TEXTS: [keyof Narrative, string, string][] = [["portal_feedback", "Recruitment portal feedback", "Short, no candidate name, technical evidence only."], ["internal_assessment", "Internal technical assessment", "For the panel."], ["l2_handover", "L2 handover", "What is proven, what is open, what to ask."], ["architecture_depth", "Architecture depth", ""]];

function Report({ id, locked, onGenerated }: { id: string; locked: boolean; onGenerated: () => void }) {
  const { data, setData } = useData<Bundle>(`/interviews/${id}/report`);
  const { data: tpl } = useData<{ templates: { id: string; name: string }[] }>("/templates");
  const [busy, setBusy] = useState(false);
  const [variant, setVariant] = useState("full");
  const [template, setTemplate] = useState("");
  const [warn, setWarn] = useState("");
  const make = async () => { setBusy(true); const r = await attempt(post<Bundle>(`/interviews/${id}/report/generate`)); if (r) { setData(r); onGenerated(); } setBusy(false); };
  const rep = data?.report;
  const n = rep?.data;
  const points = (t: string, items: (Ref & { text: string })[]) => <div><h3 className="font-medium">{t}</h3>{items.length ? <ul className="list-disc space-y-1 pl-4.5">{items.map((p, i) => <li key={i}>{p.text}{p.quote && <span className="block text-dim">“{p.quote}” {time(p.timestamp)}</span>}</li>)}</ul> : <Empty>None recorded.</Empty>}</div>;
  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-3"><Button look="primary" disabled={busy || locked} onClick={make}>{busy ? "Writing the assessment…" : rep ? "Generate a new version" : "Generate the assessment"}</Button>{rep && <span className="text-dim">Version {rep.version}, {rep.provider === "rules" ? "assembled from your ratings and notes" : "written with AI from the evidence"}</span>}</div>
      {!rep && <Empty>Rate the competencies you assessed first. The assessment uses your approved ratings and the collected evidence.</Empty>}
      {rep?.warnings.map((w, i) => <Notice key={i}>{w}</Notice>)}
      {rep && n && <>
        <Card title="Export">
          <div className="flex flex-wrap items-end gap-2">
            <Field label="Content"><Select value={variant} onChange={(e) => setVariant(e.target.value)}><option value="full">Full assessment</option><option value="portal">Portal feedback</option><option value="internal">Internal assessment</option><option value="l2">L2 handover</option></Select></Field>
            {["docx", "pdf", "xlsx", "md", "txt", "json"].map((f) => <Button key={f} onClick={() => attempt(download(`/interviews/${id}/export?fmt=${f}&variant=${variant}`))}>{f.toUpperCase()}</Button>)}
          </div>
          <div className="flex flex-wrap items-end gap-2 border-t border-line pt-3">
            {tpl?.templates.length ? <><Field label="Your Excel template"><Select value={template || tpl.templates[0].id} onChange={(e) => setTemplate(e.target.value)}>{tpl.templates.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}</Select></Field>
              <Button look="primary" onClick={async () => setWarn((await attempt(download(`/interviews/${id}/export/workbook?template_id=${template || tpl.templates[0].id}`))) ?? "")}>Fill a copy of the template</Button></> : <p>To fill your own assessment matrix, <a className="text-accent underline" href="#/templates">import it once</a>.</p>}
          </div>
          {warn && <Notice>Compare the copy with the original. {warn}</Notice>}
        </Card>
        <div className="grid gap-4 lg:grid-cols-2">{TEXTS.map(([k, l, h]) => <Card key={`${rep.id}${k}`} title={l} actions={<Button size="sm" onClick={() => attempt(navigator.clipboard.writeText(n[k] as string), "Copied")}>Copy</Button>}>
          {h && <p className="text-dim">{h}</p>}<Textarea aria-label={l} rows={7} disabled={locked} defaultValue={n[k] as string} onBlur={async (e) => { const v = e.target.value; if (v !== n[k] && (await attempt(put(`/reports/${rep.id}`, { [k]: v }), "Saved")) !== undefined) setData({ ...data!, report: { ...rep, data: { ...n, [k]: v } } }); }} /></Card>)}</div>
        <Card title="Evidence"><div className="grid gap-5 lg:grid-cols-2">{points("Strengths", n.strengths)}{points("Gaps", n.gaps)}{points("Project ownership", n.ownership)}
          <div><h3 className="font-medium">Not covered</h3>{n.not_covered.length ? <Bullets items={n.not_covered} /> : <Empty>Nothing noted.</Empty>}</div>
          <div><h3 className="font-medium">Questions for L2</h3>{n.l2_questions.length ? <ul className="list-disc space-y-1 pl-4.5">{n.l2_questions.map((q, i) => <li key={i}>{q.question} <span className="text-dim">{q.reason}</span></li>)}</ul> : <Empty>None recorded.</Empty>}</div>
          <div><h3 className="font-medium">Unverified claims</h3><Bullets items={data!.facts.claims.filter((c) => ["unverified", "needs_clarification"].includes(c.verification_status)).map((c) => `${c.ref}: ${c.statement}`)} /></div>
          {n.role_views?.map((v) => <div key={v.role}><h3 className="font-medium">{v.role}</h3><Bullets items={v.demonstrated} />{v.not_demonstrated.length > 0 && <p className="text-dim">Not shown: {v.not_demonstrated.join("; ")}</p>}</div>)}
          {data!.facts.observations.length > 0 && <div><h3 className="font-medium">Observations you kept (internal only)</h3><Bullets items={data!.facts.observations.map((o) => PATTERNS[o.text] ?? o.text)} /></div>}</div></Card>
      </>}
    </div>
  );
}

export function Review({ id }: { id: string }) {
  const [s, setS] = useState<Session | null>(null);
  const [m, setM] = useState<Matrix | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [all, setAll] = useState(false);
  const outcomes = useReference((x) => x.data?.outcomes) ?? {};
  const load = useCallback(async () => {
    try { setS((await get<{ session: Session }>(`/interviews/${id}`)).session); setM(await get<Matrix>(`/interviews/${id}/scores`)); } catch (e) { setError((e as Error).message); }
  }, [id]);
  useEffect(() => { void load(); }, [load]);
  if (error) return <Page title="Review"><Notice tone="bad">{error}</Notice></Page>;
  if (!s || !m) return <p className="p-8 text-dim">Loading…</p>;
  const locked = s.status === "finalized";
  const step = async (a: string) => { await attempt(post(`/interviews/${id}/lifecycle/${a}`)); void load(); };
  const suggest = async () => { setBusy(true); const r = await attempt(post<Matrix>(`/interviews/${id}/scores/suggest`)); if (r) setM(r); setBusy(false); };
  const tab = "border-b-2 border-transparent px-3 py-2 text-dim data-[state=active]:border-accent data-[state=active]:font-semibold data-[state=active]:text-ink";
  const rows = (cat: string) => m.rows.filter((r) => r.category === cat && (cat === "skill" || all || r.weight > 0 || r.rating !== null));
  return (
    <Page title={s.candidate_name} sub={`${s.applied_role || s.role_name}, ${s.round}, ${s.interview_date}`} actions={locked ? <><Badge tone="good">Finalized</Badge><Button onClick={() => step("reopen")}>Reopen</Button></> : undefined}>
      {["live", "paused"].includes(s.status) && <Notice>The interview is still running. You can rate now and finish later.</Notice>}
      <div className="grid gap-3 sm:grid-cols-3">
        <Card><p className="text-dim">Weighted result</p><p className="text-2xl font-semibold" data-testid="weighted">{m.weighted === null ? "Not assessed" : `${m.weighted} of 5`}</p></Card>
        <Card><p className="text-dim">Role weights covered by it</p><p className="text-2xl font-semibold">{m.coverage_percent}%</p></Card>
        <Card><p className="text-dim">Competencies rated</p><p className="text-2xl font-semibold">{m.assessed} of {m.core_total}</p></Card>
      </div>
      <Tabs.Root defaultValue="ratings">
        <Tabs.List className="flex border-b border-line">{[["ratings", "Ratings"], ["skills", "Skill matrix"], ["report", "Assessment"], ["decision", "Decision"]].map(([k, l]) => <Tabs.Trigger key={k} value={k} className={tab}>{l}</Tabs.Trigger>)}</Tabs.List>
        <Tabs.Content value="ratings" className="pt-4"><Card title={`Ratings for ${m.role}`} actions={<Button size="sm" disabled={busy || locked} onClick={suggest}>{busy ? "Analysing…" : "Suggest ratings"}</Button>}>
          {m.notice && <Notice>{m.notice}</Notice>}<p className="text-dim">Topics that were not covered stay “Not assessed” and do not lower the result. Suggestions count only after you approve them.</p>
          {rows("core").map((r) => <Score key={r.key + r.comments} r={r} id={id} locked={locked} onChange={setM} />)}
          <Check label="Show competencies without a weight for this role" checked={all} onChange={setAll} /></Card></Tabs.Content>
        <Tabs.Content value="skills" className="pt-4"><Card title="Skills in your assessment matrix"><p className="text-dim">These rows go to the Excel template. They do not change the weighted result.</p>{rows("skill").map((r) => <Score key={r.key + r.comments} r={r} id={id} locked={locked} onChange={setM} />)}</Card></Tabs.Content>
        <Tabs.Content value="report" className="pt-4"><Report id={id} locked={locked} onGenerated={load} /></Tabs.Content>
        <Tabs.Content value="decision" className="pt-4"><Card title="Your decision">
          <p className="text-dim">Interview Assistant does not suggest or preselect an outcome.</p>
          <div className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3" role="radiogroup" aria-label="Outcome">{Object.entries(outcomes).map(([k, l]) => <button key={k} role="radio" aria-checked={s.decision === k} disabled={locked} className={cn("rounded border px-3 py-2.5 text-left font-medium", s.decision === k ? "border-accent bg-accent-soft text-accent" : "border-line hover:bg-raised")}
            onClick={async () => { await attempt(patch(`/interviews/${id}`, { decision: k })); void load(); }}>{l}</button>)}</div>
          <Field label="Reason"><Textarea key={s.status} disabled={locked} defaultValue={s.decision_notes} onBlur={(e) => e.target.value !== s.decision_notes && attempt(patch(`/interviews/${id}`, { decision_notes: e.target.value })).then(load)} /></Field>
          {!locked && s.status === "review" && <div><Button look="primary" disabled={!s.decision} onClick={() => step("finalize")}>Finalize the interview</Button></div>}
          {["draft", "ready", "live", "paused"].includes(s.status) && <p className="text-dim">End the interview on the Live page before you finalize it.</p>}</Card></Tabs.Content>
      </Tabs.Root>
    </Page>
  );
}
