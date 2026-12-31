import { useState } from "react";
import { Badge, Bullets, Button, Card, Check, ConfirmButton, Empty, Field, Input, ListInput, Notice, Page, Select, Textarea } from "../components/ui";
import { del, patch, post, put } from "../lib/api";
import { VERIFY } from "../lib/format";
import { attempt, useReference } from "../lib/store";
import type { Candidate, Preparation, Session } from "../lib/types";
import { useData } from "../lib/useData";

export function NewInterview() {
  const roles = useReference((s) => s.data?.roles) ?? [];
  const [f, setF] = useState({ name: "", role_key: "", round: "L1", applied_role: "", interview_date: new Date().toLocaleDateString("sv"), interview_panel: "", planned_minutes: 60 });
  const role = f.role_key || roles[0]?.key || "";
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: k === "planned_minutes" ? Number(e.target.value) : e.target.value });
  const create = async () => {
    const { name, ...rest } = f;
    const r = await attempt(post<{ id: string }>("/interviews", { candidate: { name: name.trim() }, ...rest, role_key: role }));
    if (r) location.hash = `#/setup/${r.id}`;
  };
  return (
    <Page title="New interview">
      <Card><form className="grid gap-4 md:grid-cols-2" onSubmit={(e) => { e.preventDefault(); void create(); }}>
        <Field label="Candidate name"><Input autoFocus required value={f.name} onChange={set("name")} /></Field>
        <Field label="Role profile" hint={roles.find((r) => r.key === role)?.description}><Select value={role} onChange={set("role_key")}>{roles.map((r) => <option key={r.key} value={r.key}>{r.name}</option>)}</Select></Field>
        <Field label="Position applied for"><Input value={f.applied_role} placeholder="Leave empty to use the role profile" onChange={set("applied_role")} /></Field>
        <Field label="Round"><Input list="rounds" value={f.round} onChange={set("round")} /></Field><datalist id="rounds"><option value="L1" /><option value="L2" /><option value="Final" /></datalist>
        <Field label="Date"><Input type="date" value={f.interview_date} onChange={set("interview_date")} /></Field>
        <Field label="Planned minutes"><Input type="number" min={5} max={480} value={f.planned_minutes} onChange={set("planned_minutes")} /></Field>
        <Field label="Interview panel" className="md:col-span-2"><Input value={f.interview_panel} onChange={set("interview_panel")} /></Field>
        <div className="md:col-span-2"><Button type="submit" look="primary" disabled={!f.name.trim() || !role}>Create</Button></div>
      </form></Card>
    </Page>
  );
}

interface Project {
  id: string; name: string; business_problem: string; technology_landscape: string; candidate_responsibility: string; implementation_scope: string; architecture_decisions: string; claimed_achievements: string;
  validation_questions: string[]; missing_details: string[]; verification_status: string;
}
interface Data { session: Session; candidate: Candidate; projects: Project[]; resumes: { id: string; filename: string; content: string }[]; job: { title: string; requirements: string[]; content: string } | null }
const PROJECT_FIELDS: [keyof Project, string][] = [["business_problem", "Business problem"], ["technology_landscape", "Technology"], ["candidate_responsibility", "Own responsibility"], ["implementation_scope", "Scope"], ["architecture_decisions", "Architecture decisions"], ["claimed_achievements", "Claimed achievements"]];

function ProjectCard({ p, reload }: { p: Project; reload: () => void }) {
  const [v, setV] = useState(p);
  const save = async (next: Project) => { setV(next); const { id, name, business_problem, technology_landscape, candidate_responsibility, implementation_scope, architecture_decisions, claimed_achievements, validation_questions, missing_details, verification_status } = next;
    await attempt(put(`/projects/${id}`, { name, business_problem, technology_landscape, candidate_responsibility, implementation_scope, architecture_decisions, claimed_achievements, validation_questions, missing_details, verification_status })); };
  return (
    <details className="rounded border border-line" open={!p.name}>
      <summary className="flex flex-wrap items-center gap-2 px-3 py-2"><b className="flex-1">{v.name || "New project"}</b><Badge tone={v.verification_status === "supported" ? "good" : "dim"}>{v.verification_status === "unverified" ? "Claim, not verified" : VERIFY[v.verification_status]}</Badge></summary>
      <div className="grid gap-3 border-t border-line p-3 md:grid-cols-2">
        <Field label="Project"><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} onBlur={() => save(v)} /></Field>
        <Field label="Verification"><Select value={v.verification_status} onChange={(e) => save({ ...v, verification_status: e.target.value })}>{Object.entries(VERIFY).filter(([k]) => k !== "needs_clarification").map(([k, l]) => <option key={k} value={k}>{l}</option>)}</Select></Field>
        {PROJECT_FIELDS.map(([k, l]) => <Field key={k} label={l}><Textarea rows={2} value={v[k] as string} onChange={(e) => setV({ ...v, [k]: e.target.value })} onBlur={() => save(v)} /></Field>)}
        <Field label="Questions to validate it" hint="One per line"><ListInput value={v.validation_questions} onChange={(x) => save({ ...v, validation_questions: x })} /></Field>
        <Field label="Missing details" hint="One per line"><ListInput value={v.missing_details} onChange={(x) => save({ ...v, missing_details: x })} /></Field>
        <div><ConfirmButton label="Remove project" question="Remove this project?" onConfirm={async () => { await attempt(del(`/projects/${p.id}`)); reload(); }} /></div>
      </div>
    </details>
  );
}
function Upload({ label, accept, pasteLabel, onSend, busy }: { label: string; accept: string; pasteLabel: string; onSend: (f: FormData) => void; busy: boolean }) {
  const [t, setT] = useState("");
  const send = (k: string, v: string | File) => { const d = new FormData(); d.append(k, v); onSend(d); setT(""); };
  return (
    <div className="space-y-2">
      <input type="file" aria-label={label} accept={accept} disabled={busy} onChange={(e) => { const f = e.target.files?.[0]; if (f) send("file", f); e.target.value = ""; }} />
      <details><summary className="text-accent">{pasteLabel}</summary><div className="mt-2 space-y-2"><Textarea aria-label={pasteLabel} rows={5} value={t} onChange={(e) => setT(e.target.value)} /><Button size="sm" disabled={busy || !t.trim()} onClick={() => send("pasted", t)}>Use this text</Button></div></details>
      {busy && <p className="pulse text-dim">Reading…</p>}
    </div>
  );
}
export function Setup({ id }: { id: string }) {
  const { data, error, reload } = useData<Data>(`/interviews/${id}`);
  const ref = useReference((s) => s.data);
  const [busy, setBusy] = useState("");
  const [notice, setNotice] = useState("");
  const [version, setVersion] = useState(0);
  if (error) return <Page title="Interview"><Notice tone="bad">{error}</Notice></Page>;
  if (!data) return <p className="p-8 text-dim">Loading…</p>;
  const { session: s, candidate: c } = data;
  const work = async (name: string, p: Promise<{ notice?: string }>) => { setBusy(name); setNotice(""); const r = await attempt(p); setNotice(r?.notice ?? ""); await reload(); setVersion((v) => v + 1); setBusy(""); };
  const saveC = (x: Partial<Candidate>) => { const { name, total_experience, salesforce_experience, cloud_experience, industry_experience, certifications, technologies, responsibilities, notes } = { ...c, ...x };
    void attempt(patch(`/candidates/${c.id}`, { name, total_experience, salesforce_experience, cloud_experience, industry_experience, certifications, technologies, responsibilities, notes })).then(reload); };
  const saveS = (x: Record<string, unknown>) => void attempt(patch(`/interviews/${id}`, x)).then(reload);
  const text = (label: string, value: string, save: (v: string) => void, area = false) => <Field label={label}>{area ? <Textarea defaultValue={value} onBlur={(e) => e.target.value !== value && save(e.target.value)} /> : <Input defaultValue={value} onBlur={(e) => e.target.value !== value && save(e.target.value)} />}</Field>;
  const prep = s.preparation as Preparation;
  return (
    <Page title={c.name} sub={`${s.applied_role || s.role_name}, ${s.round}`} actions={<><Button disabled={!!busy} onClick={() => work("prep", post(`/interviews/${id}/prepare`).then(() => ({})))}>{busy === "prep" ? "Preparing…" : prep.agenda ? "Prepare again" : "Prepare the interview"}</Button><a href={`#/live/${id}`}><Button look="primary">Go to the interview</Button></a></>}>
      {notice && <Notice>{notice}</Notice>}
      {prep.agenda && <Card title="Plan">
        {prep.notice && <Notice tone="dim">{prep.notice}</Notice>}
        <div className="grid gap-5 md:grid-cols-2">
          <div><h3 className="font-medium">Focus</h3>{prep.focus_areas.map((x, i) => <p key={i}><b>{x.topic}.</b> <span className="text-dim">{x.reason}</span></p>)}</div>
          <div><h3 className="font-medium">Timing</h3>{prep.agenda.map((a, i) => <p key={i} className="flex justify-between"><span>{a.topic}</span><span className="text-dim tabular-nums">{a.minutes} min</span></p>)}</div>
          <div><h3 className="font-medium">Claims to check</h3><Bullets items={prep.claims_to_validate} /></div>
          <div><h3 className="font-medium">Opening questions</h3><Bullets items={prep.opening_questions.map((q) => q.question)} /></div>
        </div></Card>}
      <div key={version} className="grid items-start gap-4 lg:grid-cols-2">
        <Card title="Candidate">
          <p className="text-dim">Everything here is what the candidate states, until you verify it.</p>
          <div className="grid gap-3 sm:grid-cols-2">{text("Name", c.name, (v) => v.trim() && saveC({ name: v }))}{text("Total IT experience", c.total_experience, (v) => saveC({ total_experience: v }))}{text("Salesforce experience", c.salesforce_experience, (v) => saveC({ salesforce_experience: v }))}{text("Cloud experience", c.cloud_experience, (v) => saveC({ cloud_experience: v }))}{text("Industry", c.industry_experience, (v) => saveC({ industry_experience: v }))}</div>
          <Field label="Certifications" hint="One per line"><ListInput value={c.certifications} onChange={(v) => saveC({ certifications: v })} /></Field>
          <Field label="Technologies" hint="One per line"><ListInput value={c.technologies} onChange={(v) => saveC({ technologies: v })} /></Field>
        </Card>
        <div className="space-y-4">
          <Card title="Resume">{data.resumes[0] ? <details><summary>{data.resumes[0].filename}</summary><pre className="mt-2 max-h-72 overflow-y-auto whitespace-pre-wrap text-dim">{data.resumes[0].content}</pre></details> : <Empty>Projects and claims are taken from the resume.</Empty>}
            <Upload label="Resume file" accept=".pdf,.docx,.txt" pasteLabel="Paste the resume" busy={busy === "resume"} onSend={(f) => work("resume", post(`/candidates/${c.id}/resume`, f))} /></Card>
          <Card title="Job description">{data.job && <><p className="font-medium">{data.job.title}</p><Bullets items={data.job.requirements} /></>}
            <Upload label="Job description file" accept=".pdf,.docx,.txt" pasteLabel="Paste the job description" busy={busy === "job"} onSend={(f) => work("job", post(`/interviews/${id}/job`, f))} /></Card>
          <Card title="Interview">
            <div className="grid gap-3 sm:grid-cols-2">
              <Field label="Role profile"><Select value={s.role_key} onChange={(e) => saveS({ role_key: e.target.value })}>{ref?.roles.map((r) => <option key={r.key} value={r.key}>{r.name}</option>)}</Select></Field>
              {text("Expected seniority", s.expected_seniority, (v) => saveS({ expected_seniority: v }))}{text("Panel", s.interview_panel, (v) => saveS({ interview_panel: v }))}{text("Position", s.applied_role, (v) => saveS({ applied_role: v }))}{text("Date", s.interview_date, (v) => saveS({ interview_date: v }))}
              <Field label="Planned minutes"><Input type="number" defaultValue={s.planned_minutes} onBlur={(e) => saveS({ planned_minutes: Number(e.target.value) })} /></Field>
            </div>
            {text("Instructions for this interview", s.interviewer_instructions, (v) => saveS({ interviewer_instructions: v }), true)}
            <Check label="Keep this interview on this computer" hint="No text is sent to an external AI provider. Questions come from your banks or a local model." checked={s.local_only} onChange={(v) => saveS({ local_only: v })} />
          </Card>
        </div>
      </div>
      <Card title="Projects" actions={<Button size="sm" onClick={async () => { await attempt(post(`/candidates/${c.id}/projects`, {})); void reload(); }}>Add project</Button>}>
        {data.projects.length === 0 && <Empty>No projects yet.</Empty>}{data.projects.map((p) => <ProjectCard key={p.id} p={p} reload={reload} />)}</Card>
    </Page>
  );
}
