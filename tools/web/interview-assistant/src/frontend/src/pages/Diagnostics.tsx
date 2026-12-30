import { Button, Card, Empty, Notice, Page } from "../components/ui";
import { useData } from "../lib/useData";

interface D {
  version: string; database: { path: string; bytes: number; check: string; journal: string }; latency: { task: string; mode: string; n: number; avg_ms: number; max_ms: number }[]; analysis_status: Record<string, number>;
  errors: { id: string; task: string; error: string; created_at: string }[]; usage: { provider: string; model: string; calls: number; input: number; cached: number; output: number; cost_usd: number | null }[]; sources: { id: string; kind: string; status: string; last_error: string }[]; log: string[];
}
const Table = ({ head, rows }: { head: string[]; rows: (string | number)[][] }) => <div className="overflow-x-auto"><table className="w-full text-left"><thead className="text-dim"><tr>{head.map((h) => <th key={h} className="py-1 pr-4 font-medium">{h}</th>)}</tr></thead><tbody>{rows.map((r, i) => <tr key={i} className="border-t border-line">{r.map((c, n) => <td key={n} className="py-1 pr-4 tabular-nums">{c}</td>)}</tr>)}</tbody></table></div>;

export function Diagnostics() {
  const { data: d, error, reload } = useData<D>("/diagnostics");
  return (
    <Page title="Diagnostics" actions={<Button onClick={reload}>Refresh</Button>}>
      {error && <Notice tone="bad">{error}</Notice>}
      {d && <>
        <Card title="Storage"><p>{d.database.check === "ok" ? "The database is healthy." : `Database check: ${d.database.check}`} {(d.database.bytes / 1e6).toFixed(1)} MB, {d.database.journal.toUpperCase()} mode. Interview Assistant {d.version}.</p><p className="text-dim">{d.database.path}</p></Card>
        <Card title="AI answer times">{d.latency.length ? <Table head={["Task", "Mode", "Calls", "Average", "Slowest"]} rows={d.latency.map((l) => [l.task, l.mode, l.n, `${(l.avg_ms / 1000).toFixed(1)} s`, `${(l.max_ms / 1000).toFixed(1)} s`])} /> : <Empty>No AI calls yet.</Empty>}<p className="text-dim">{Object.entries(d.analysis_status).map(([k, n]) => `${n} ${k}`).join(", ")}</p></Card>
        {d.usage.length > 0 && <Card title="Usage"><Table head={["Model", "Calls", "Input", "From cache", "Output", "Estimated cost"]} rows={d.usage.map((u) => [u.model, u.calls, u.input, u.cached, u.output, u.cost_usd === null ? "no price" : `$${u.cost_usd.toFixed(3)}`])} /></Card>}
        {d.errors.length > 0 && <Card title="Recent errors">{d.errors.map((e) => <p key={e.id}><span className="text-dim">{new Date(e.created_at).toLocaleString()} {e.task}</span> {e.error}</p>)}</Card>}
        <Card title="Log"><pre className="max-h-96 overflow-auto text-[0.86rem] whitespace-pre-wrap">{d.log.slice().reverse().join("\n") || "Empty"}</pre></Card>
      </>}
    </Page>
  );
}
