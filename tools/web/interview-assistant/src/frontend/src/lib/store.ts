import { create } from "zustand";
import { get as fetchJson, patch, post } from "./api";
import { mergeLines } from "./format";
import type { Engine, Line, LiveState, Reference } from "./types";

type Theme = "light" | "dark" | "system";
interface UI {
  theme: Theme; font: number; toasts: { id: number; text: string; bad: boolean }[];
  setTheme(t: Theme): void; setFont(n: number): void; toast(text: string, bad?: boolean): void; drop(id: number): void;
}
const saved = (k: string) => { try { return localStorage.getItem(k); } catch { return null; } };
const save = (k: string, v: string) => { try { localStorage.setItem(k, v); } catch { /* private window */ } };

export function applyLook(doc: Document): void {
  const { theme, font } = useUI.getState();
  const dark = theme === "dark" || (theme === "system" && matchMedia("(prefers-color-scheme: dark)").matches);
  doc.documentElement.dataset.theme = dark ? "dark" : "light";
  doc.documentElement.style.setProperty("--font-size", `${font}px`);
}
let toastId = 0;
export const useUI = create<UI>((set, get) => ({
  theme: (saved("interview-assistant.theme") as Theme) || "system", font: Number(saved("interview-assistant.font")) || 14, toasts: [],
  setTheme(theme) { save("interview-assistant.theme", theme); set({ theme }); applyLook(document); },
  setFont(n) { const font = Math.min(20, Math.max(11, n)); save("interview-assistant.font", String(font)); set({ font }); applyLook(document); },
  toast(text, bad = false) {
    const id = ++toastId;
    set({ toasts: [...get().toasts.slice(-3), { id, text, bad }] });
    setTimeout(() => get().drop(id), bad ? 9000 : 4000);
  },
  drop(id) { set({ toasts: get().toasts.filter((t) => t.id !== id) }); },
}));

/** Runs a request and shows its error. Resolves to undefined when it failed. */
export async function attempt<T>(work: Promise<T>, done?: string): Promise<T | undefined> {
  try {
    const r = await work;
    if (done) useUI.getState().toast(done);
    return r;
  } catch (e) {
    useUI.getState().toast(e instanceof Error ? e.message : String(e), true);
  }
}

export const useReference = create<{ data: Reference | null; load(): Promise<void> }>((set) => ({
  data: null,
  async load() { set({ data: await fetchJson<Reference>("/reference") }); },
}));

interface Live {
  id: string; state: LiveState | null; lines: Line[]; connected: boolean; error: string; clockBase: { elapsed: number; at: number }; busy: string;
  open(id: string): () => void; reload(): Promise<void>;
  control(action: string, slot?: string): Promise<void>; question(id: string, action: string): Promise<void>; session(data: Record<string, unknown>): Promise<void>; lifecycle(action: string): Promise<boolean>;
}
/** A page load can finish after a newer live update; the newer one must stay. */
function accept(next: LiveState): void {
  const old = useLive.getState().state;
  if (!old || next.at >= old.at) useLive.setState({ state: next, clockBase: { elapsed: next.session.elapsed, at: Date.now() } });
}
export const useLive = create<Live>((set, get) => ({
  id: "", state: null, lines: [], connected: false, error: "", clockBase: { elapsed: 0, at: 0 }, busy: "",
  open(id) {
    let ws: WebSocket | null = null;
    let closed = false;
    let wait = 500;
    let timer = 0;
    set({ id, state: null, lines: [], connected: false, error: "" });
    const connect = () => {
      ws = new WebSocket(`ws://${location.host}/ws/interviews/${id}`);
      ws.onopen = () => { wait = 500; set({ connected: true }); void get().reload(); }; // everything missed while away
      ws.onmessage = (m) => {
        if (closed) return;
        const { type, data } = JSON.parse(m.data);
        if (type === "state") accept(data);
        else if (type === "transcript") set({ lines: mergeLines(get().lines, data) });
        else if (type === "engine") set((s) => (s.state && data.at >= s.state.at ? { state: { ...s.state, at: data.at, engine: data as Engine } } : {}));
        else if (type === "resync") void get().reload();
      };
      ws.onclose = () => {
        if (closed) return;
        set({ connected: false });
        timer = window.setTimeout(connect, wait);
        wait = Math.min(wait * 2, 8000);
      };
    };
    connect();
    return () => { closed = true; clearTimeout(timer); ws?.close(); };
  },
  async reload() {
    const id = get().id;
    try {
      const r = await fetchJson<{ state: LiveState; transcript: Line[] }>(`/interviews/${id}/live`);
      if (get().id === id) {
        accept(r.state);
        set({ lines: mergeLines(get().lines, r.transcript), error: "" });
      }
    } catch (e) {
      if (get().id === id) set({ error: (e as Error).message });
    }
  },
  async control(action, slot = "recommended") {
    if (get().busy) return;
    set({ busy: action });
    await attempt(post(`/interviews/${get().id}/generate/${action}?slot=${slot}`));
    set({ busy: "" });
  },
  async question(qid, action) { await attempt(post(`/questions/${qid}/${action}`)); },
  async session(data) { await attempt(patch(`/interviews/${get().id}`, data)); },
  async lifecycle(action) { return (await attempt(post(`/interviews/${get().id}/lifecycle/${action}`))) !== undefined; },
}));
