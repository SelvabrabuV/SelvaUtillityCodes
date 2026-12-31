export type Action =
  | "ask" | "another" | "harder" | "easier" | "challenge" | "ownership" | "behavioral" | "earlier_claim" | "failure" | "next_level" | "save_l2" | "resolve" | "skip_topic"
  | "search" | "note" | "bookmark" | "compact" | "pause" | "left" | "right" | "help" | "analyse";

/** All use Alt, so typing in a field never triggers one. */
export const SHORTCUTS: { key: string; action: Action; label: string }[] = [
  { key: "a", action: "ask", label: "Ask the recommended question" }, { key: "n", action: "another", label: "Another question" }, { key: "h", action: "harder", label: "Harder" },
  { key: "e", action: "easier", label: "Easier" }, { key: "c", action: "challenge", label: "Challenge the architecture" }, { key: "o", action: "ownership", label: "Check ownership" },
  { key: "b", action: "behavioral", label: "Behavioural question" }, { key: "r", action: "earlier_claim", label: "Return to an earlier claim" }, { key: "x", action: "failure", label: "Failure scenario" },
  { key: "u", action: "next_level", label: "Go one level deeper" }, { key: "2", action: "save_l2", label: "Save for L2" }, { key: "d", action: "resolve", label: "Mark the current question resolved" },
  { key: "k", action: "skip_topic", label: "Skip this topic" }, { key: "g", action: "analyse", label: "Analyse now" }, { key: "s", action: "search", label: "Search the transcript" }, { key: "t", action: "note", label: "Write a note" },
  { key: "m", action: "bookmark", label: "Bookmark the latest answer" }, { key: "w", action: "compact", label: "Compact window" }, { key: "p", action: "pause", label: "Pause or continue" },
  { key: "[", action: "left", label: "Show or hide the left panel" }, { key: "]", action: "right", label: "Show or hide the right panel" }, { key: "/", action: "help", label: "List of shortcuts" },
];
const CODES: Record<string, string> = { BracketLeft: "[", BracketRight: "]", Slash: "/", Digit2: "2" };

export function actionFor(e: Pick<KeyboardEvent, "altKey" | "ctrlKey" | "metaKey" | "code">): Action | null {
  if (!e.altKey || e.ctrlKey || e.metaKey) return null; // Ctrl+Alt is AltGr on some keyboards
  const key = CODES[e.code] ?? (e.code.startsWith("Key") ? e.code.slice(3).toLowerCase() : "");
  return SHORTCUTS.find((s) => s.key === key)?.action ?? null;
}
