import { useEffect, useState } from 'react';
import type { AgentApi } from '../api/client';
import { TERMINAL_STATES, type ExecutionSnapshot } from '../contracts/protocol';
import type { RemoteConnection } from '../streaming/connection';

interface Props {
  api: AgentApi;
  conn: RemoteConnection;
  aiEnabled: boolean;
  onClose: () => void;
}

const STATE_LABEL: Record<string, string> = {
  CREATED: 'Created', PLANNING: 'Planning…', AWAITING_CONFIRMATION: 'Needs your approval', RUNNING: 'Running…',
  VERIFYING: 'Checking result…', RETRYING: 'Retrying…', COMPLETED: 'Done', FAILED: 'Failed', CANCELLED: 'Cancelled',
};

const STEP_ICON: Record<string, string> = {
  PENDING: '○', RUNNING: '◐', VERIFYING: '◑', RETRYING: '↻', SUCCEEDED: '✓', FAILED: '✕', SKIPPED: '–', CANCELLED: '⊘',
};

/**
 * Collapsible AI command sheet. Shows live execution progress pushed over the session
 * WebSocket, with approve / reject for plans that need confirmation and a cancel button.
 */
export function AiPanel({ api, conn, aiEnabled, onClose }: Props) {
  const [text, setText] = useState('');
  const [runs, setRuns] = useState<ExecutionSnapshot[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    api.executions(5).then(setRuns).catch(() => undefined);
    return conn.onExecution((e) =>
      setRuns((list) => [e, ...list.filter((x) => x.id !== e.id)].sort((a, b) => b.createdAt.localeCompare(a.createdAt)).slice(0, 10)),
    );
  }, [api, conn]);

  async function submit() {
    const instruction = text.trim();
    if (!instruction) return;
    setBusy(true);
    setError(null);
    try {
      const snap = await api.command(instruction);
      setRuns((list) => [snap, ...list.filter((x) => x.id !== snap.id)]);
      setText('');
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }

  async function act(fn: () => Promise<void>) {
    try {
      await fn();
    } catch (e) {
      setError((e as Error).message);
    }
  }

  return (
    <div className="sheet ai-panel" role="dialog" aria-label="AI assistant">
      <div className="sheet-header">
        <strong>AI assistant</strong>
        <button className="icon-btn" onClick={onClose} aria-label="Close">✕</button>
      </div>
      {!aiEnabled && (
        <p className="muted">AI control is off on the PC. Turn it on in Settings → AI. Manual remote control does not need it.</p>
      )}
      <div className="ai-runs">
        {runs.map((r) => (
          <div key={r.id} className={`run run-${r.state.toLowerCase()}`}>
            <div className="run-head">
              <span className="run-instruction">{r.instruction}</span>
              <span className="badge">{STATE_LABEL[r.state] ?? r.state}</span>
            </div>
            {r.reply && <div className="run-reply">{r.reply}</div>}
            {r.steps.length > 0 && (
              <ol className="steps">
                {r.steps.map((s) => (
                  <li key={s.index} title={s.verificationNote ?? ''}>
                    <span className="step-icon">{STEP_ICON[s.state] ?? '?'}</span> {s.actionType.replace(/_/g, ' ')}{' '}
                    <span className="muted">{s.summary}</span>
                    {s.verified === false && s.state === 'SUCCEEDED' && <span className="muted"> (not verifiable)</span>}
                    {s.error && <div className="error-text">{s.error}</div>}
                  </li>
                ))}
              </ol>
            )}
            {r.state === 'AWAITING_CONFIRMATION' && (
              <div className="confirm">
                {r.confirmationReasons.map((why, i) => (
                  <div key={i} className="warn-text">⚠ {why}</div>
                ))}
                <div className="row">
                  <button className="btn primary" onClick={() => act(() => api.confirm(r.id, true))}>Approve</button>
                  <button className="btn" onClick={() => act(() => api.confirm(r.id, false))}>Reject</button>
                </div>
              </div>
            )}
            {r.error && r.state !== 'AWAITING_CONFIRMATION' && <div className="error-text">{r.error}</div>}
            {!TERMINAL_STATES.includes(r.state) && r.state !== 'AWAITING_CONFIRMATION' && (
              <button className="btn danger small" onClick={() => act(() => api.cancel(r.id))}>Stop</button>
            )}
          </div>
        ))}
      </div>
      {error && <div className="error-text">{error}</div>}
      <form
        className="ai-input"
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <input
          value={text}
          onChange={(e) => setText(e.target.value)}
          placeholder="e.g. Open Notepad and write Hello from Treecko"
          maxLength={2000}
          disabled={!aiEnabled || busy}
          enterKeyHint="send"
        />
        <button className="btn primary" disabled={!aiEnabled || busy || !text.trim()}>Send</button>
      </form>
    </div>
  );
}
