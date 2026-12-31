import { useState } from "react";
import { Badge, Button, Card, Check, ConfirmButton, Field, Input, ListInput, Notice, Page, Select, Textarea } from "../components/ui";
import { del, post, put } from "../lib/api";
import { attempt } from "../lib/store";
import { useData } from "../lib/useData";

interface Cfg {
  ai: { provider: string; fast_model: string; deep_model: string; custom_base_url: string; timeout_seconds: number; deep_timeout_seconds: number; max_attempts: number; session_token_limit: number; session_cost_limit_usd: number };
  analysis: { auto: boolean; debounce_seconds: number; max_wait_seconds: number; min_answer_chars: number; summary_every_chars: number; recent_context_chars: number; evidence_tracking: boolean };
  privacy: { local_only: boolean; external_ai_acknowledged: boolean; redact_pii: boolean; redact_terms: string[]; retention_days: number; keep_raw_audio: boolean };
  transcription: { smeargle_db_path: string; smeargle_url: string; poll_seconds: number; interviewer_labels: string[] };
}
interface Data { settings: Cfg; providers: Record<string, { label: string; fast: string; deep: string; pricing_url?: string }>; keys: Record<string, string>; active: { usable: boolean; reason: string; external: boolean; label: string; fast_model: string; deep_model: string }; data_dir: string; version: string }
interface Prefs { labels: Record<string, string>; values: Record<string, string>; lessons: { id: string; verdict: string; lesson: string }[] }

export function Settings() {
  const { data, error, setData } = useData<Data>("/settings");
  const prefs = useData<Prefs>("/preferences");
  const prompts = useData<{ name: string; content: string; versions: number }[]>("/prompts");
  const [key, setKey] = useState("");
  const [test, setTest] = useState<{ ok: boolean; detail: string } | null>(null);
  const [busy, setBusy] = useState(false);
  if (error) return <Page title="Settings"><Notice tone="bad">{error}</Notice></Page>;
  if (!data) return <p className="p-8 text-dim">Loading…</p>;
  const { settings: c, active } = data;
  const save = async <G extends keyof Cfg>(g: G, x: Partial<Cfg[G]>) => { const r = await attempt(put<Data>("/settings", { ...c, [g]: { ...c[g], ...x } })); if (r) setData(r); setTest(null); };
  const num = <G extends keyof Cfg>(g: G, k: keyof Cfg[G] & string, label: string, hint?: string, step = 1) => <Field label={label} hint={hint}><Input key={String(c[g][k])} type="number" step={step} defaultValue={c[g][k] as number} onBlur={(e) => Number(e.target.value) !== c[g][k] && save(g, { [k]: Number(e.target.value) } as Partial<Cfg[G]>)} /></Field>;
  const txt = <G extends keyof Cfg>(g: G, k: keyof Cfg[G] & string, label: string, hint?: string, placeholder?: string) => <Field label={label} hint={hint}><Input key={`${k}${c.ai.provider}`} defaultValue={c[g][k] as string} placeholder={placeholder} onBlur={(e) => e.target.value !== c[g][k] && save(g, { [k]: e.target.value } as Partial<Cfg[G]>)} /></Field>;
  const p = data.providers[c.ai.provider];
  const needsKey = c.ai.provider !== "rules";
  const refresh = async (x: Promise<unknown>, done: string) => { if ((await attempt(x, done)) !== undefined) { const r = await fetch("/api/settings").then((y) => y.json()); setData(r); setKey(""); setTest(null); } };
  return (
    <Page title="Settings">
      <Card title="AI provider" actions={<Badge tone={active.usable ? "good" : "dim"}>{active.usable ? "Ready" : "Offline rules in use"}</Badge>}>
        {!active.usable && c.ai.provider !== "rules" && <Notice tone="dim">{active.reason} Until then, questions come from your banks.</Notice>}
        <div className="grid gap-3 sm:grid-cols-3">
          <Field label="Provider"><Select value={c.ai.provider} onChange={(e) => save("ai", { provider: e.target.value, fast_model: "", deep_model: "" })}>{Object.entries(data.providers).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}</Select></Field>
          {needsKey && <>{txt("ai", "fast_model", "Model during the interview", undefined, p.fast)}{txt("ai", "deep_model", "Model for reports", undefined, p.deep)}</>}
          {c.ai.provider === "custom" && txt("ai", "custom_base_url", "Address", "Ollama, LM Studio or another OpenAI-compatible service")}
        </div>
        {needsKey && <div className="flex flex-wrap items-end gap-2">
          <Field label="API key" hint={data.keys[c.ai.provider] ? `Stored in ${data.keys[c.ai.provider] === "environment" ? "an environment variable" : "Windows Credential Manager"}. It is never shown again.` : "Goes to Windows Credential Manager, not into Interview Assistant's files."}><Input type="password" autoComplete="off" className="w-80" value={key} placeholder={data.keys[c.ai.provider] ? "Replace the stored key" : ""} onChange={(e) => setKey(e.target.value)} /></Field>
          <div className="flex gap-2 pb-6"><Button disabled={key.trim().length < 8} onClick={() => refresh(put(`/keys/${c.ai.provider}`, { key: key.trim() }), "Key stored")}>Store key</Button>{data.keys[c.ai.provider] && <ConfirmButton label="Remove key" question="Remove the key?" onConfirm={() => refresh(del(`/keys/${c.ai.provider}`), "Key removed")} />}
            <Button disabled={busy} onClick={async () => { setBusy(true); setTest((await attempt(post<{ ok: boolean; detail: string }>("/settings/test-ai"))) ?? null); setBusy(false); }}>{busy ? "Testing…" : "Test the connection"}</Button></div></div>}
        {test && <Notice tone={test.ok ? "good" : "bad"}>{test.detail}</Notice>}
        {active.external && <div className="rounded border border-warn/50 bg-warn-soft p-3"><Check label={`Allow Interview Assistant to send interview text to ${active.label}`} hint="Transcript, resume and notes are sent to this provider for analysis. Tell candidates about it where your company or the law requires that." checked={c.privacy.external_ai_acknowledged} onChange={(v) => save("privacy", { external_ai_acknowledged: v })} /></div>}
        <details><summary className="text-accent">Limits and timing</summary><div className="mt-3 grid gap-3 sm:grid-cols-3">
          {num("ai", "session_cost_limit_usd", "Cost limit per interview (USD)", "0 means no limit. Based on estimated prices.", 0.5)}{num("ai", "session_token_limit", "Token limit per interview", "0 means no limit", 10000)}{num("ai", "max_attempts", "Attempts per request")}{num("ai", "timeout_seconds", "Timeout, live (seconds)")}{num("ai", "deep_timeout_seconds", "Timeout, reports (seconds)")}
          {num("analysis", "debounce_seconds", "Pause before an answer counts as finished (seconds)", undefined, 0.5)}{num("analysis", "max_wait_seconds", "Analyse a long answer after (seconds)")}{num("analysis", "min_answer_chars", "Ignore answers shorter than (characters)")}{num("analysis", "recent_context_chars", "Recent conversation sent (characters)")}</div>
          {p.pricing_url && <p className="mt-2 text-dim">Costs are estimates from content/models.yaml. Current prices: <a className="underline" href={p.pricing_url} target="_blank" rel="noreferrer">{p.label}</a></p>}</details>
        <Check label="Analyse answers automatically" checked={c.analysis.auto} onChange={(v) => save("analysis", { auto: v })} />
        <Check label="Track claims and consistency" hint="Uses a second request per answer." checked={c.analysis.evidence_tracking} onChange={(v) => save("analysis", { evidence_tracking: v })} />
      </Card>
      <Card title="Privacy">
        <Check label="Local-only mode" hint="Nothing leaves this computer. Overrides every other setting." checked={c.privacy.local_only} onChange={(v) => save("privacy", { local_only: v })} />
        <Check label="Replace personal details before sending" hint="Candidate name, e-mail addresses, phone numbers, links and ID numbers. Names of other people are not recognised; list them below." checked={c.privacy.redact_pii} onChange={(v) => save("privacy", { redact_pii: v })} />
        <Field label="Also replace these words" hint="One per line, for example client names"><ListInput rows={2} value={c.privacy.redact_terms} onChange={(v) => save("privacy", { redact_terms: v })} /></Field>
        {num("privacy", "retention_days", "Delete finished interviews after (days)", "0 keeps them until you delete them")}
        <p className="text-dim">Data folder: {data.data_dir}</p>
        <Button onClick={async () => { const r = await attempt(post<{ path: string }>("/backup")); if (r) setTest({ ok: true, detail: `Backup saved to ${r.path}` }); }}>Create a backup</Button>
        {test?.detail.startsWith("Backup") && <Notice tone="good">{test.detail}</Notice>}
      </Card>
      <Card title="Transcription"><div className="grid gap-3 sm:grid-cols-2">{txt("transcription", "smeargle_db_path", "Smeargle database", "Opened read only")}{txt("transcription", "smeargle_url", "Smeargle address")}{num("transcription", "poll_seconds", "Look for new lines every (seconds)", undefined, 0.1)}
        <Field label="Speaker names that are always you" hint="One per line"><ListInput rows={2} value={c.transcription.interviewer_labels} onChange={(v) => save("transcription", { interviewer_labels: v })} /></Field></div></Card>
      <Card title="Your preferences"><p className="text-dim">Added to every AI request. This guides the suggestions; no model is trained.</p>
        {prefs.data && Object.entries(prefs.data.labels).map(([k, l]) => <Field key={k} label={l}><Textarea className="min-h-0" rows={2} defaultValue={prefs.data!.values[k]} onBlur={(e) => e.target.value !== prefs.data!.values[k] && attempt(put("/preferences", { [k]: e.target.value }), "Saved").then(prefs.reload)} /></Field>)}
        {prefs.data && prefs.data.lessons.length > 0 && <div><h3 className="font-medium">Lessons from your feedback</h3>{prefs.data.lessons.map((l) => <p key={l.id} className="flex items-center justify-between gap-2"><span>{l.lesson}</span><Button size="sm" onClick={() => attempt(del(`/preferences/lessons/${l.id}`)).then(prefs.reload)}>Forget</Button></p>)}</div>}</Card>
      <Card title="Prompts"><p className="text-dim">Every version used in an interview is kept with its results.</p>{prompts.data?.map((x) => <details key={x.name}><summary>{x.name}</summary><Textarea aria-label={`Prompt ${x.name}`} rows={12} className="mt-2 font-mono text-[0.88rem]" defaultValue={x.content} onBlur={(e) => e.target.value !== x.content && attempt(put(`/prompts/${x.name}`, { content: e.target.value }), "Prompt saved").then(prompts.reload)} /></details>)}</Card>
    </Page>
  );
}
