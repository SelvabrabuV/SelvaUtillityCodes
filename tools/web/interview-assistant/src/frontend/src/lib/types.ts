export type Speaker = "interviewer" | "interviewer2" | "candidate" | "unknown";

export interface Line {
  id: number; session_id: string; event_id: string; speaker: Speaker; speaker_label: string; timestamp: string; text: string; original_text: string;
  is_final: boolean; sequence: number; ingest_no: number; revision: number; retracted: boolean; bookmarked: boolean; text_corrected: boolean;
}
export interface Ref { event_pk: number | null; quote: string; timestamp: string }
export type Kind = "recommended" | "technical" | "behavioral";
export interface Question {
  id: string; kind: Kind | "manual"; status: string; origin: string; bank_ref: string; question: string; reason: string; expected_answer: string[]; common_incomplete: string[];
  follow_up: string; difficulty: number; level: number; competency: string; topic: string; evidence: Ref[]; minutes: number; asked_at: string | null;
}
export interface Answer {
  id: string; topic: string; subtopic: string; competency: string; classification: string; classification_reason: string; correct_points: string[]; missing_points: string[];
  technical_concerns: string[]; considerations: string[]; alternatives: string[]; evidence: Ref[]; requires_documentation_check: boolean;
  interviewer_classification: string; interviewer_comment: string; created_at: string;
}
export interface Claim {
  id: string; ref: string; project: string; topic: string; statement: string; quote: string; timestamp: string; event_pk: number | null; ownership: string;
  verification_status: string; resolution_status: string; clarification: string;
}
export interface Check {
  id: string; topic: string; earlier: Ref; later: Ref; explanation: string; clarification_question: string; candidate_clarification: string; status: string;
}
export interface Note {
  id: string; kind: string; origin: string; event_pk: number | null; timestamp: string; quote: string; text: string; competency: string; status: string;
  data: { evidence?: Ref[]; alternative_explanations?: string[]; clarification_question?: string; validation_exercise?: string };
}
export interface FollowUp { id: string; kind: "pending" | "l2"; item: string; reason: string; status: string }
export interface Source { id: string; kind: string; active: boolean; status: string; last_error: string; last_event_at: string | null }
export interface Coverage { key: string; name: string; weight: number; confidence: string; rating: number | null }
export interface Session {
  id: string; candidate_id: string; candidate_name: string; role_key: string; role_name: string; round: string; applied_role: string; expected_seniority: string; interview_date: string;
  interview_panel: string; planned_minutes: number; status: "draft" | "ready" | "live" | "paused" | "review" | "finalized"; elapsed: number; running_since: string | null; probing_level: number;
  difficulty: number; current_topic: string; current_subtopic: string; topic_override: string; skipped_topics: string[]; current_question_id: string | null; rolling_summary: string;
  knowledge_gaps: string[]; preparation: Preparation | Record<string, never>; interviewer_instructions: string; interviewer_notes: string; consent_confirmed_at: string | null; local_only: boolean;
  decision: string; decision_label: string; decision_notes: string;
}
export interface Preparation {
  focus_areas: { topic: string; reason: string; competency: string }[]; claims_to_validate: string[]; agenda: { minutes: number; topic: string }[]; opening_questions: Question[]; notice: string;
}
export interface Candidate {
  id: string; name: string; total_experience: string; salesforce_experience: string; cloud_experience: string; industry_experience: string; certifications: string[]; technologies: string[];
  responsibilities: string[]; notes: string;
}
export interface Engine { running: boolean; mode: "ai" | "rules" | ""; notice: string; warnings: string[] }
export interface LiveState {
  at: number;
  session: Session; candidate: Candidate; coverage: Coverage[]; questions: Question[]; answers: Answer[]; claims: Claim[]; checks: Check[]; evidence: Note[]; follow_ups: FollowUp[];
  sources: Source[]; engine: Engine;
  usage: { tokens: number; cost_usd: number; calls: number; unpriced_calls: number; last_latency_ms: number | null; median_latency_ms: number | null };
}
export interface Reference {
  roles: { key: string; name: string; description: string; expectations: string[]; weights: Record<string, number>; question_banks: string[]; customized: boolean }[];
  competencies: { key: string; name: string; description: string; category: string }[]; topics: { key: string; name: string; competency: string }[]; outcomes: Record<string, string>;
}
export interface ScoreRow {
  key: string; name: string; description: string; category: string; weight: number; state: string; rating: number | null; approved: boolean; comments: string; suggested_rating: number | null;
  suggestion_reason: string; positives: string[]; missing: string[]; additional_validation: string[]; evidence: Ref[]; confidence: string;
}
export interface Matrix { rows: ScoreRow[]; weighted: number | null; coverage_percent: number; assessed: number; core_total: number; role: string; notice?: string }
