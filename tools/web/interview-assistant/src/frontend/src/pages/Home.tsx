import { useState } from "react";
import { Badge, Button, Card, ConfirmButton, Empty, Input, Notice, Page, Select } from "../components/ui";
import { del } from "../lib/api";
import { attempt } from "../lib/store";
import type { Session } from "../lib/types";
import { useData } from "../lib/useData";

export const STATUS: Record<string, string> = { draft: "Draft", ready: "Prepared", live: "Live", paused: "Paused", review: "In review", finalized: "Finalized" };
type Row = Session & { weighted: number | null; coverage_percent: number };
interface History { interviews: number; outcomes: Record<string, number>; competencies: { key: string; name: string; assessed: number; of: number }[]; feedback: { verdict: string; n: number }[] }

export function Home() {
  const [q, setQ] = useState("");
  const [status, setStatus] = useState("");
  const { data, error, reload } = useData<Row[]>(`/interviews?q=${encodeURIComponent(q)}&status=${status}`);
  const { data: h } = useData<History>("/history");
  const target = (s: Row) => (["draft", "ready"].includes(s.status) ? "setup" : ["live", "paused"].includes(s.status) ? "live" : "review");
  return (
    <Page title="Interviews" actions={<a href="#/new"><Button look="primary">New interview</Button></a>}>
      {error && <Notice tone="bad">{error}</Notice>}
      <div className="flex flex-wrap gap-2"><Input className="w-72" aria-label="Search interviews" placeholder="Candidate or role" value={q} onChange={(e) => setQ(e.target.value)} />
        <Select aria-label="Status" className="w-auto" value={status} onChange={(e) => setStatus(e.target.value)}><option value="">All statuses</option>{Object.entries(STATUS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</Select></div>
      <div className="overflow-x-auto rounded-md border border-line bg-panel">
        <table className="w-full text-left">
          <thead className="border-b border-line text-dim"><tr>{["Candidate", "Role", "Round", "Date", "Status", "Result", "Outcome", ""].map((x) => <th key={x} className="px-3 py-2 font-medium">{x}</th>)}</tr></thead>
          <tbody className="divide-y divide-line">{data?.map((s) => (
            <tr key={s.id} className="hover:bg-raised">
              <td className="px-3 py-2"><a className="font-medium text-accent underline-offset-2 hover:underline" href={`#/${target(s)}/${s.id}`}>{s.candidate_name}</a></td>
              <td className="px-3 py-2">{s.applied_role || s.role_name}</td><td className="px-3 py-2">{s.round}</td><td className="px-3 py-2">{s.interview_date}</td>
              <td className="px-3 py-2"><Badge tone={s.status === "live" ? "bad" : s.status === "finalized" ? "good" : "dim"}>{STATUS[s.status]}</Badge></td>
              <td className="px-3 py-2">{s.weighted === null ? <span className="text-dim">Not assessed</span> : <>{s.weighted}/5 <span className="text-dim">at {s.coverage_percent}% coverage</span></>}</td>
              <td className="px-3 py-2">{s.decision_label}</td>
              <td className="px-3 py-2 text-right"><ConfirmButton label="Delete" question="Delete the interview with its transcript and files?" onConfirm={async () => { await attempt(del(`/interviews/${s.id}`), "Interview deleted"); void reload(); }} /></td>
            </tr>))}</tbody>
        </table>
        {data?.length === 0 && <div className="p-6"><Empty>{q || status ? "No interview matches." : "No interviews yet. Create the first one, or import a finished transcript into a new interview to try Interview Assistant."}</Empty></div>}
      </div>
      {h && h.interviews > 0 && <Card title={`Looking back at ${h.interviews} finished interview${h.interviews === 1 ? "" : "s"}`}>
        <div className="grid gap-6 md:grid-cols-2">
          <div><h3 className="mb-1 font-medium">Outcomes you selected</h3>{Object.entries(h.outcomes).map(([k, n]) => <p key={k} className="flex justify-between"><span>{k}</span><span className="tabular-nums">{n}</span></p>)}</div>
          <div><h3 className="mb-1 font-medium">How often you rated each competency</h3>{h.competencies.map((c) => <p key={c.key} className="flex justify-between"><span>{c.name}</span><span className="text-dim tabular-nums">{c.assessed} of {c.of}</span></p>)}</div>
        </div>
      </Card>}
    </Page>
  );
}
