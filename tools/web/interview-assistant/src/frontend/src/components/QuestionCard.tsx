import { useState } from "react";
import { LEVELS, time } from "../lib/format";
import { attempt, useLive, useReference } from "../lib/store";
import { post } from "../lib/api";
import type { Question } from "../lib/types";
import { Badge, Bullets, Button, Input, Select } from "./ui";

const SLOT: Record<string, string> = { recommended: "Ask next", technical: "Technical", behavioral: "Behavioural", manual: "Your question" };
const VERDICTS = [["useful", "Useful"], ["too_generic", "Too generic"], ["too_easy", "Too easy"], ["too_difficult", "Too difficult"], ["technically_incorrect", "Technically incorrect"], ["already_asked", "Already asked"], ["irrelevant", "Irrelevant"]];

export function Feedback({ q }: { q: Question }) {
  const [verdict, setVerdict] = useState("");
  const [lesson, setLesson] = useState("");
  const send = async () => {
    if ((await attempt(post(`/questions/${q.id}/feedback/give`, { verdict, lesson }), "Feedback saved")) !== undefined) { setVerdict(""); setLesson(""); }
  };
  return (
    <div className="space-y-1.5">
      <Select aria-label="Feedback on this question" className="w-auto py-1 text-[0.86rem]" value={verdict} onChange={(e) => setVerdict(e.target.value)}>
        <option value="">Feedback…</option>
        {VERDICTS.map(([k, v]) => <option key={k} value={k}>{v}</option>)}
      </Select>
      {verdict && (
        <div className="flex gap-1.5">
          <Input aria-label="Lesson for later interviews" placeholder="Lesson for later interviews (optional, no candidate details)" value={lesson} maxLength={400} onChange={(e) => setLesson(e.target.value)} />
          <Button size="sm" look="primary" onClick={send}>Save</Button>
        </div>
      )}
    </div>
  );
}

export function QuestionCard({ q, lead, onLine }: { q: Question; lead?: boolean; onLine?: (pk: number) => void }) {
  const { question, control, busy } = useLive();
  const comps = useReference((s) => s.data?.competencies);
  return (
    <article data-kind={q.kind} className={lead ? "rounded-md border border-accent/60 bg-accent-soft/50 p-3" : "rounded-md border border-line p-3"}>
      <div className="mb-1 flex flex-wrap items-center gap-1.5 text-[0.82rem] text-dim">
        <span className="font-semibold text-accent">{SLOT[q.kind]}</span>
        <span>Level {q.level}, {LEVELS[q.level - 1]}</span><span>· Difficulty {q.difficulty}/5</span><span>· {q.minutes} min</span>
        {q.origin === "bank" && <Badge>Question bank</Badge>}
      </div>
      <p className={lead ? "text-[1.12rem] leading-snug font-semibold" : "leading-snug font-medium"}>{q.question}</p>
      <p className="mt-1 text-dim">{q.reason}</p>
      <div className="mt-2 flex flex-wrap items-center gap-1.5">
        <Button size="sm" look={lead ? "primary" : "plain"} onClick={() => question(q.id, "ask")}>Ask</Button>
        <Button size="sm" disabled={!!busy} onClick={() => control("another", q.kind)}>Another</Button>
        <Button size="sm" onClick={() => question(q.id, "save_l2")}>Save for L2</Button>
        <Feedback q={q} />
      </div>
      <details className="mt-2" open={lead}>
        <summary className="text-[0.9rem] text-accent">What to listen for</summary>
        <div className="mt-1.5 space-y-2 text-[0.94rem]">
          {q.expected_answer.length > 0 && <div><b>A good answer</b><Bullets items={q.expected_answer} /></div>}
          {q.common_incomplete.length > 0 && <div><b>Often incomplete</b><Bullets items={q.common_incomplete} className="text-dim" /></div>}
          {q.follow_up && <p><b>Then ask: </b>{q.follow_up}</p>}
          {q.evidence.map((e, i) => (
            <button key={i} className="block text-left text-dim underline decoration-line underline-offset-2 hover:text-ink" onClick={() => e.event_pk && onLine?.(e.event_pk)}>“{e.quote}” {time(e.timestamp)}</button>
          ))}
          <p className="text-dim">Assesses {comps?.find((c) => c.key === q.competency)?.name.toLowerCase() ?? q.competency}</p>
        </div>
      </details>
    </article>
  );
}
