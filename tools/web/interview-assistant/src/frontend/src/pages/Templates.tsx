import { useState } from "react";
import { Button, Card, ConfirmButton, Empty, Input, Notice, Page, Select } from "../components/ui";
import { del, post, put } from "../lib/api";
import { attempt, useReference } from "../lib/store";
import { useData } from "../lib/useData";

interface Mapping { sheet: string; label_col: string; rating_col: string; comment_col: string; rows: { row: number; label: string; competency: string }[]; cells: { cell: string; value: string; prefix: string }[] }
interface Template { id: string; name: string; mapping: Mapping; warnings: string[] }

function Editor({ t, values, reload }: { t: Template; values: Record<string, string>; reload: () => void }) {
  const comps = useReference((s) => s.data?.competencies) ?? [];
  const [m, setM] = useState(t.mapping);
  const cell = (i: number, x: Partial<Mapping["cells"][0]>) => setM({ ...m, cells: m.cells.map((c, n) => (n === i ? { ...c, ...x } : c)) });
  return (
    <Card title={t.name} actions={<ConfirmButton label="Remove" question="Remove this template from Interview Assistant? Your own file is not touched." onConfirm={() => attempt(del(`/templates/${t.id}`)).then(reload)} />}>
      {t.warnings.map((w) => <Notice key={w}>{w}</Notice>)}
      <p className="text-dim">Sheet “{m.sheet}”. Ratings go to column {m.rating_col}, comments to column {m.comment_col}. Rows without a rating stay empty.</p>
      <div className="grid gap-6 lg:grid-cols-2">
        <div><h3 className="mb-2 font-medium">Rows</h3><div className="max-h-112 space-y-1 overflow-y-auto pr-2">{m.rows.map((r, i) => <div key={r.row} className="flex items-center gap-2"><span className="w-8 text-dim tabular-nums">{r.row}</span><span className="flex-1">{r.label}</span><Select aria-label={`Row ${r.row}, ${r.label}`} className="w-52 py-1" value={r.competency} onChange={(e) => setM({ ...m, rows: m.rows.map((x, n) => (n === i ? { ...x, competency: e.target.value } : x)) })}><option value="">Leave empty</option>{comps.map((c) => <option key={c.key} value={c.key}>{c.name}</option>)}</Select></div>)}</div></div>
        <div><h3 className="mb-2 font-medium">Single cells</h3><div className="space-y-1.5">{m.cells.map((c, i) => <div key={i} className="flex gap-1.5"><Input aria-label="Cell" className="w-18" value={c.cell} onChange={(e) => cell(i, { cell: e.target.value.toUpperCase() })} /><Input aria-label="Text before the value" placeholder="Text before the value" value={c.prefix} onChange={(e) => cell(i, { prefix: e.target.value })} /><Select aria-label="Value" value={c.value} onChange={(e) => cell(i, { value: e.target.value })}>{Object.entries(values).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</Select><Button size="sm" onClick={() => setM({ ...m, cells: m.cells.filter((_, n) => n !== i) })}>Remove</Button></div>)}
          <Button size="sm" onClick={() => setM({ ...m, cells: [...m.cells, { cell: "", value: "candidate_name", prefix: "" }] })}>Add a cell</Button></div></div>
      </div>
      <Button look="primary" onClick={() => attempt(put(`/templates/${t.id}`, { mapping: m }), "Mapping saved")}>Save the mapping</Button>
    </Card>
  );
}
export function Templates() {
  const { data, error, reload } = useData<{ templates: Template[]; values: Record<string, string> }>("/templates");
  const add = async (f: File) => { const d = new FormData(); d.append("file", f); await attempt(post("/templates", d), "Template imported"); void reload(); };
  return (
    <Page title="Excel template" sub="Import your assessment matrix once. Every export fills a new copy, and the original is never changed.">
      {error && <Notice tone="bad">{error}</Notice>}
      <Card><label className="block font-medium">Workbook (.xlsx or .xlsm)<input className="mt-1 block font-normal" type="file" accept=".xlsx,.xlsm" onChange={(e) => { const f = e.target.files?.[0]; if (f) void add(f); e.target.value = ""; }} /></label>{data?.templates.length === 0 && <Empty>No template yet. A blank or an already filled matrix both work; old ratings are cleared in each copy.</Empty>}</Card>
      {data?.templates.map((t) => <Editor key={t.id} t={t} values={data.values} reload={reload} />)}
    </Page>
  );
}
