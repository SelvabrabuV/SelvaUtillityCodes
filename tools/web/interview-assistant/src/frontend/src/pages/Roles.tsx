import { useState } from "react";
import { Button, Card, Check, Field, Input, ListInput, Notice, Page, Select, Textarea } from "../components/ui";
import { post, put } from "../lib/api";
import { attempt, useReference } from "../lib/store";
import type { Reference } from "../lib/types";
import { useData } from "../lib/useData";

type Role = Reference["roles"][number];
function Editor({ role, onSaved }: { role: Role; onSaved: () => void }) {
  const ref = useReference((s) => s.data)!;
  const { data: banks } = useData<{ key: string; name: string }[]>("/banks");
  const [v, setV] = useState(role);
  const save = async () => { const { name, description, expectations, weights, question_banks } = v; await attempt(put(`/roles/${v.key}`, { name, description, expectations, weights, question_banks }), "Role saved"); onSaved(); };
  return (
    <Card title={role.name} actions={role.customized && <Button size="sm" onClick={() => attempt(post(`/roles/${role.key}/reset`), "Original restored").then(onSaved)}>Restore the original</Button>}>
      <Field label="Name"><Input value={v.name} onChange={(e) => setV({ ...v, name: e.target.value })} /></Field>
      <Field label="Description"><Textarea rows={2} value={v.description} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
      <Field label="Expectations" hint="One per line"><ListInput rows={5} value={v.expectations} onChange={(x) => setV((p) => ({ ...p, expectations: x }))} /></Field>
      <h3 className="font-medium">Weights</h3>
      <div className="grid gap-x-6 gap-y-1.5 sm:grid-cols-2">{ref.competencies.filter((c) => c.category === "core").map((c) => <label key={c.key} className="flex items-center justify-between gap-2" title={c.description}><span>{c.name}</span><Input type="number" min={0} max={100} step={1} className="w-20" value={v.weights[c.key] ?? 0} onChange={(e) => setV({ ...v, weights: { ...v.weights, [c.key]: Number(e.target.value) } })} /></label>)}</div>
      <h3 className="font-medium">Question banks for this role</h3>
      <div className="grid gap-1 sm:grid-cols-2">{banks?.map((b) => <Check key={b.key} label={b.name} checked={v.question_banks.includes(b.key)} onChange={(on) => setV({ ...v, question_banks: on ? [...v.question_banks, b.key] : v.question_banks.filter((x) => x !== b.key) })} />)}</div>
      <Button look="primary" onClick={save}>Save role</Button>
    </Card>
  );
}
export function Roles() {
  const { data, load } = useReference();
  const [key, setKey] = useState("");
  const [n, setN] = useState(0);
  if (!data) return <Page title="Roles"><Notice tone="dim">Loading…</Notice></Page>;
  const role = data.roles.find((r) => r.key === key) ?? data.roles[0];
  return (
    <Page title="Roles" sub="Expectations and weights for each kind of position. A weight of 0 keeps a competency out of the weighted result.">
      <Select aria-label="Role" className="w-80" value={role.key} onChange={(e) => setKey(e.target.value)}>{data.roles.map((r) => <option key={r.key} value={r.key}>{r.name}</option>)}</Select>
      <Editor key={role.key + n} role={role} onSaved={() => load().then(() => setN(n + 1))} />
    </Page>
  );
}
