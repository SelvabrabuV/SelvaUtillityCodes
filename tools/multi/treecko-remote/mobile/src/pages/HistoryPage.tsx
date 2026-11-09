import { useEffect, useState } from 'react';
import type { AgentApi } from '../api/client';
import type { ExecutionSnapshot } from '../contracts/protocol';

export function HistoryPage({ api, onBack }: { api: AgentApi; onBack: () => void }) {
  const [runs, setRuns] = useState<ExecutionSnapshot[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);

  useEffect(() => {
    api.executions(50).then(setRuns).catch((e: Error) => setError(e.message));
  }, [api]);

  return (
    <div className="page">
      <header className="page-header">
        <button className="icon-btn" onClick={onBack} aria-label="Back">‹</button>
        <h1>AI history</h1>
        <span />
      </header>
      {error && <p className="error-text">{error}</p>}
      {runs?.length === 0 && <p className="muted">No AI runs yet.</p>}
      {runs?.map((r) => (
        <section key={r.id} className="card" onClick={() => setOpen(open === r.id ? null : r.id)}>
          <div className="row spread">
            <strong>{r.instruction}</strong>
            <span className={`badge state-${r.state.toLowerCase()}`}>{r.state.replace('_', ' ')}</span>
          </div>
          <div className="muted small">
            {new Date(r.createdAt).toLocaleString()} · {r.source} · {r.provider ?? '–'} · {r.steps.length} steps
          </div>
          {r.error && <div className="error-text">{r.error}</div>}
          {open === r.id && (
            <ol className="steps">
              {r.steps.map((s) => (
                <li key={s.index}>
                  <strong>{s.actionType}</strong> <span className="muted">{s.summary}</span> – {s.state}
                  {s.attempts > 1 ? ` (${s.attempts} attempts)` : ''}
                  {s.durationMs != null ? ` · ${s.durationMs} ms` : ''}
                  {s.verificationNote && <div className="muted small">{s.verificationNote}</div>}
                  {s.error && <div className="error-text">{s.error}</div>}
                  {s.output && <pre className="output">{s.output}</pre>}
                </li>
              ))}
            </ol>
          )}
        </section>
      ))}
    </div>
  );
}
