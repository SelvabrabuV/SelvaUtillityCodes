import type { Line, Speaker } from "./types";

export const SPEAKERS: Record<Speaker, string> = { interviewer: "Interviewer", interviewer2: "Interviewer 2", candidate: "Candidate", unknown: "Unknown" };
export const CLASSES: Record<string, { label: string; tone: Tone }> = {
  correct_detailed: { label: "Correct and detailed", tone: "good" }, correct_incomplete: { label: "Correct but incomplete", tone: "good" },
  questionable: { label: "Technically questionable", tone: "warn" }, incorrect: { label: "Incorrect", tone: "bad" }, generic: { label: "Generic", tone: "warn" },
  off_question: { label: "Did not answer the question", tone: "warn" }, needs_context: { label: "Needs more context", tone: "dim" }, insufficient_evidence: { label: "Not enough evidence", tone: "dim" },
};
export const PATTERNS: Record<string, string> = {
  repeated_generic_answers: "Several answers stayed general", constraint_not_addressed: "A stated constraint was not addressed", returns_to_same_explanation: "Returned to the same explanation",
  cannot_explain_own_decision: "A stated decision was not explained", terms_without_detail: "Terms used without implementation detail", unexplained_design_change: "The design changed without explanation",
  ownership_question_not_answered: "Questions about the personal part stayed open",
};
export const LEVELS = ["Basics", "Implementation", "Design choices", "Failure and recovery", "Trade-offs and scale", "Production reality"];
export const VERIFY: Record<string, string> = { unverified: "Unverified", supported: "Supported", partly_supported: "Partly supported", not_supported: "Not supported", needs_clarification: "Needs clarification" };
export type Tone = "good" | "warn" | "bad" | "dim" | "accent";

export function clock(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  const [h, m, r] = [Math.floor(s / 3600), Math.floor((s % 3600) / 60), s % 60];
  return `${h ? `${h}:${String(m).padStart(2, "0")}` : m}:${String(r).padStart(2, "0")}`;
}
export function time(ts: string): string {
  const d = new Date(ts);
  return Number.isNaN(d.getTime()) ? "" : d.toLocaleTimeString([], { hour12: false });
}

/** Insert or replace lines and keep the order: time, then sequence, then arrival. */
export function mergeLines(current: Line[], incoming: Line[]): Line[] {
  const byId = new Map(current.map((l) => [l.id, l]));
  for (const l of incoming) {
    const old = byId.get(l.id);
    if (!old || l.revision >= old.revision) byId.set(l.id, l);
  }
  return [...byId.values()].sort((a, b) => (a.timestamp < b.timestamp ? -1 : a.timestamp > b.timestamp ? 1 : a.sequence - b.sequence || a.ingest_no - b.ingest_no));
}
