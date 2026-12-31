import { useState } from "react";
import { Badge, Button, Card, ConfirmButton, Empty, Field, Input, Notice, Page, Select, Textarea } from "../components/ui";
import { del, post } from "../lib/api";
import { attempt } from "../lib/store";
import { useData } from "../lib/useData";

interface Doc { id: string; title: string; kind: string; source_url: string; release: string; retrieved_at?: string; last_verified_at: string | null; chars: number }
interface Explain { notice?: string; verdict?: string; explanation?: string; when_it_would_be_right?: string; uncertainty?: string; verified?: boolean; sources?: { document_id: string; quote: string }[]; matches?: { doc_id: string; body: string; title: string }[]; documents: Doc[] }
const VERDICT: Record<string, string> = { correct: "Correct", partly_correct: "Partly correct", incorrect: "Incorrect", depends: "Depends on the context", cannot_tell: "Cannot tell" };

export function Knowledge() {
  const { data, error, reload } = useData<{ documents: Doc[]; kinds: Record<string, string> }>("/knowledge");
  const [f, setF] = useState({ title: "", kind: "official", source_url: "", release: "", content: "" });
  const [file, setFile] = useState<File | null>(null);
  const [statement, setStatement] = useState("");
  const [answer, setAnswer] = useState<Explain | null>(null);
  const [busy, setBusy] = useState(false);
  const add = async () => {
    const d = new FormData();
    Object.entries(f).forEach(([k, v]) => d.append(k, v));
    if (file) d.append("file", file);
    if ((await attempt(post("/knowledge", d), "Document added")) !== undefined) { setF({ ...f, title: "", source_url: "", content: "" }); setFile(null); void reload(); }
  };
  const ask = async () => { setBusy(true); setAnswer((await attempt(post<Explain>("/explain", { statement }))) ?? null); setBusy(false); };
  const title = (id: string) => answer?.documents.find((d) => d.id === id);
  return (
    <Page title="Knowledge" sub="Documents you trust, stored on this computer. Interview Assistant cites only passages that exist here.">
      {error && <Notice tone="bad">{error}</Notice>}
      <Card title="Check a statement">
        <Textarea aria-label="Statement" rows={2} placeholder="For example: Platform events are kept until every subscriber has read them." value={statement} onChange={(e) => setStatement(e.target.value)} />
        <Button look="primary" disabled={busy || statement.trim().length < 5} onClick={ask}>{busy ? "Checking…" : "Check"}</Button>
        {answer?.notice && <Notice>{answer.notice}</Notice>}
        {answer?.verdict && <div className="space-y-2"><p className="flex gap-2"><Badge tone="accent">{VERDICT[answer.verdict]}</Badge><Badge tone={answer.verified ? "good" : "warn"}>{answer.verified ? "Backed by a stored official document" : "AI analysis, not verified"}</Badge></p><p className="whitespace-pre-wrap">{answer.explanation}</p>
          {answer.when_it_would_be_right && <p><b>When it would be right: </b>{answer.when_it_would_be_right}</p>}{answer.uncertainty && <p className="text-dim">{answer.uncertainty}</p>}
          {answer.sources?.map((s, i) => { const d = title(s.document_id); return <blockquote key={i} className="border-l-2 border-accent pl-3">“{s.quote}”<footer className="text-dim">{d?.title}{d?.release && `, ${d.release}`}{d?.source_url && <> · <a className="underline" href={d.source_url} target="_blank" rel="noreferrer">source</a></>}</footer></blockquote>; })}</div>}
        {answer?.matches?.map((m, i) => <blockquote key={i} className="border-l-2 border-line pl-3 whitespace-pre-wrap">{m.body.slice(0, 600)}<footer className="text-dim">{m.title}</footer></blockquote>)}
      </Card>
      <Card title="Documents">
        {data?.documents.length === 0 && <Empty>No documents yet. Save a Salesforce help page as text or PDF and add it below.</Empty>}
        <ul className="divide-y divide-line">{data?.documents.map((d) => <li key={d.id} className="flex flex-wrap items-center gap-2 py-2"><span className="min-w-52 flex-1"><b>{d.title}</b> <Badge tone={d.kind === "official" ? "good" : "dim"}>{data.kinds[d.kind]}</Badge><span className="block text-dim">{d.release} {d.last_verified_at && `Last checked ${new Date(d.last_verified_at).toLocaleDateString()}`} {d.source_url}</span></span>
          <Button size="sm" onClick={() => attempt(post(`/knowledge/${d.id}/verified`, { release: "" }), "Marked as checked today").then(reload)}>Checked today</Button><ConfirmButton label="Delete" question="Delete this document?" onConfirm={() => attempt(del(`/knowledge/${d.id}`)).then(reload)} /></li>)}</ul>
      </Card>
      <Card title="Add a document"><div className="grid gap-3 sm:grid-cols-2">
        <Field label="Title"><Input value={f.title} onChange={(e) => setF({ ...f, title: e.target.value })} /></Field>
        <Field label="Type"><Select value={f.kind} onChange={(e) => setF({ ...f, kind: e.target.value })}>{Object.entries(data?.kinds ?? {}).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</Select></Field>
        <Field label="Source address" hint="Required for platform documentation"><Input value={f.source_url} onChange={(e) => setF({ ...f, source_url: e.target.value })} /></Field>
        <Field label="Release"><Input placeholder="Winter '27" value={f.release} onChange={(e) => setF({ ...f, release: e.target.value })} /></Field>
        <Field label="Text" className="sm:col-span-2"><Textarea rows={5} value={f.content} onChange={(e) => setF({ ...f, content: e.target.value })} /></Field>
        <Field label="Or a file"><input type="file" accept=".pdf,.docx,.txt" onChange={(e) => setFile(e.target.files?.[0] ?? null)} /></Field></div>
        <Button look="primary" disabled={!f.title.trim() || (!f.content.trim() && !file)} onClick={add}>Add document</Button></Card>
    </Page>
  );
}
