import { useState } from "react";
import { Badge, Button, Card, Check, ConfirmButton, Dialog, Field, Input, ListInput, Notice, Page, Select, Textarea } from "../components/ui";
import { patch, post, put } from "../lib/api";
import { LEVELS } from "../lib/format";
import { attempt, useReference } from "../lib/store";
import { useData } from "../lib/useData";

interface Branch { id: string; level: number; diff: number; comp: string; kind: string; min: number; q: string; strong: string[]; weak: string[]; then: string; when: string[]; verify: boolean }
interface Bank { key: string; name: string; enabled: boolean; favorite: boolean; customized: boolean; data: { topics?: string[]; initial?: string; not_sufficient?: string[]; branches: Partial<Branch>[] } }
const full = (b: Partial<Branch>): Branch => ({ id: "", level: 1, diff: 3, comp: "platform", kind: "technical", min: 4, q: "", strong: [], weak: [], then: "", when: [], verify: false, ...b });

function Editor({ b, isNew, onDone }: { b: Branch; isNew: boolean; onDone: (b: Branch | null) => void }) {
  const comps = (useReference((s) => s.data?.competencies) ?? []).filter((c) => c.category === "core");
  const [v, setV] = useState(b);
  const set = <K extends keyof Branch>(k: K, x: Branch[K]) => setV({ ...v, [k]: x });
  return (
    <Dialog open title={isNew ? "New question" : "Edit question"} onClose={() => onDone(null)}>
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label="Question" className="sm:col-span-2"><Textarea value={v.q} onChange={(e) => set("q", e.target.value)} /></Field>
        <Field label="Level"><Select value={v.level} onChange={(e) => set("level", Number(e.target.value))}>{LEVELS.map((l, i) => <option key={l} value={i + 1}>{i + 1}. {l}</option>)}</Select></Field>
        <Field label="Difficulty"><Select value={v.diff} onChange={(e) => set("diff", Number(e.target.value))}>{[1, 2, 3, 4, 5].map((n) => <option key={n}>{n}</option>)}</Select></Field>
        <Field label="Competency"><Select value={v.comp} onChange={(e) => set("comp", e.target.value)}>{comps.map((c) => <option key={c.key} value={c.key}>{c.name}</option>)}</Select></Field>
        <Field label="Kind"><Select value={v.kind} onChange={(e) => set("kind", e.target.value)}><option value="technical">Technical</option><option value="behavioral">Behavioural</option></Select></Field>
        <Field label="A good answer covers" hint="One point per line"><ListInput value={v.strong} onChange={(x) => setV((p) => ({ ...p, strong: x }))} /></Field>
        <Field label="Often incomplete" hint="One per line"><ListInput value={v.weak} onChange={(x) => setV((p) => ({ ...p, weak: x }))} /></Field>
        <Field label="Follow-up"><Input value={v.then} onChange={(e) => set("then", e.target.value)} /></Field>
        <Field label="Minutes"><Input type="number" min={1} max={60} value={v.min} onChange={(e) => set("min", Number(e.target.value))} /></Field>
        <Field label="Only after the candidate mentions" hint="One phrase per line. Empty means always." className="sm:col-span-2"><ListInput rows={2} value={v.when} onChange={(x) => setV((p) => ({ ...p, when: x }))} /></Field>
        <Check label="Check the answer against current documentation" checked={v.verify} onChange={(x) => set("verify", x)} />
        <div className="sm:col-span-2"><Button look="primary" disabled={!v.q.trim()} onClick={() => onDone({ ...v, id: v.id || `own-${Date.now().toString(36)}` })}>Save question</Button></div>
      </div>
    </Dialog>
  );
}
export function Banks() {
  const { data, error, reload } = useData<Bank[]>("/banks");
  const [key, setKey] = useState("");
  const [edit, setEdit] = useState<{ b: Branch; i: number } | null>(null);
  const [name, setName] = useState("");
  const bank = data?.find((b) => b.key === key) ?? data?.[0];
  const topics = useReference((s) => s.data?.topics) ?? [];
  const store = async (b: Bank, branches: Partial<Branch>[], tops = b.data.topics ?? []) => {
    await attempt(put(`/banks/${b.key}`, { name: b.name, topics: tops, initial: b.data.initial ?? "", not_sufficient: b.data.not_sufficient ?? [], branches: branches.map(full) }), "Saved");
    await reload();
  };
  const create = async () => {
    const k = `own-${name.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "")}`;
    if ((await attempt(put(`/banks/${k}`, { name, branches: [] }))) !== undefined) { setName(""); await reload(); setKey(k); }
  };
  return (
    <Page title="Question banks" sub="Scenarios with branching follow-ups. They work without AI, and the AI adapts them to the candidate's answers.">
      {error && <Notice tone="bad">{error}</Notice>}
      <div className="grid items-start gap-4 lg:grid-cols-[19rem_1fr]">
        <div className="space-y-2">
          <ul className="divide-y divide-line rounded-md border border-line bg-panel">{data?.map((b) => <li key={b.key}><button className={`w-full px-3 py-2 text-left hover:bg-raised ${b.key === bank?.key ? "bg-accent-soft font-semibold" : ""}`} onClick={() => setKey(b.key)}>{b.name}<span className="block text-[0.86rem] font-normal text-dim">{b.data.branches.length} questions{b.enabled ? "" : ", off"}{b.favorite ? ", preferred" : ""}</span></button></li>)}</ul>
          <div className="flex gap-1.5"><Input aria-label="Name of a new bank" placeholder="New bank" value={name} onChange={(e) => setName(e.target.value)} /><Button disabled={!name.trim()} onClick={create}>Add</Button></div>
        </div>
        {bank && <Card key={bank.key} title={bank.name} actions={<Button size="sm" onClick={() => setEdit({ b: full({}), i: -1 })}>Add question</Button>}>
          <div className="flex flex-wrap items-center gap-5"><Check label="In use" checked={bank.enabled} onChange={(v) => attempt(patch(`/banks/${bank.key}`, { enabled: v })).then(reload)} /><Check label="Preferred" checked={bank.favorite} onChange={(v) => attempt(patch(`/banks/${bank.key}`, { favorite: v })).then(reload)} />
            {bank.customized && !bank.key.startsWith("own-") && <Button size="sm" onClick={() => attempt(post(`/banks/${bank.key}/reset`), "Original questions restored").then(reload)}>Restore the original</Button>}</div>
          {bank.data.initial && <p><b>Scenario: </b>{bank.data.initial}</p>}
          <details><summary className="text-accent">Topics: {(bank.data.topics ?? []).map((t) => topics.find((x) => x.key === t)?.name ?? t).join(", ") || "none"}</summary><div className="mt-2 grid gap-1 sm:grid-cols-3">{topics.map((t) => <Check key={t.key} label={t.name} checked={(bank.data.topics ?? []).includes(t.key)} onChange={(on) => store(bank, bank.data.branches, on ? [...(bank.data.topics ?? []), t.key] : (bank.data.topics ?? []).filter((x) => x !== t.key))} />)}</div></details>
          <ul className="divide-y divide-line">{bank.data.branches.map(full).map((b, i) => ({ b, i })).sort((x, y) => x.b.level - y.b.level).map(({ b, i }) => <li key={b.id} className="flex flex-wrap items-start gap-2 py-2"><div className="min-w-60 flex-1"><p>{b.q}</p><p className="mt-0.5 flex flex-wrap gap-1.5"><Badge>Level {b.level}</Badge><Badge>Difficulty {b.diff}</Badge>{b.when.length > 0 && <Badge tone="accent">after “{b.when[0]}”</Badge>}</p></div>
            <Button size="sm" onClick={() => setEdit({ b, i })}>Edit</Button><ConfirmButton label="Delete" question="Delete this question?" onConfirm={() => store(bank, bank.data.branches.filter((_, n) => n !== i))} /></li>)}</ul>
        </Card>}
      </div>
      {edit && bank && <Editor b={edit.b} isNew={edit.i < 0} onDone={(b) => { setEdit(null); if (b) void store(bank, edit.i < 0 ? [...bank.data.branches, b] : bank.data.branches.map((x, n) => (n === edit.i ? b : x))); }} />}
    </Page>
  );
}
