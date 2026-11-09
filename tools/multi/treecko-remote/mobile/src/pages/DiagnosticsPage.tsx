import { useEffect, useState } from 'react';
import type { AgentApi } from '../api/client';
import type { ConnSnapshot, RemoteConnection } from '../streaming/connection';

export function DiagnosticsPage({ api, conn, onBack }: { api: AgentApi; conn: RemoteConnection | null; onBack: () => void }) {
  const [agent, setAgent] = useState<Record<string, unknown> | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [snap, setSnap] = useState<ConnSnapshot | null>(conn?.snapshot ?? null);

  const load = () => api.diagnostics().then(setAgent).catch((e: Error) => setError(e.message));
  useEffect(() => {
    void load();
    const unsub = conn?.subscribe(setSnap);
    return () => unsub?.();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, conn]);

  const env = {
    secureContext: window.isSecureContext,
    webrtc: 'RTCPeerConnection' in window,
    webCodecs: typeof VideoDecoder !== 'undefined',
    online: navigator.onLine,
    connection: (navigator as Navigator & { connection?: { effectiveType?: string; downlink?: number; rtt?: number } }).connection,
    userAgent: navigator.userAgent,
  };

  return (
    <div className="page">
      <header className="page-header">
        <button className="icon-btn" onClick={onBack} aria-label="Back">‹</button>
        <h1>Diagnostics</h1>
        <button className="icon-btn" onClick={() => void load()} aria-label="Refresh">↻</button>
      </header>
      <section className="card">
        <h2>This connection</h2>
        {snap ? (
          <pre className="output">{JSON.stringify({
            state: snap.state, message: snap.message, transport: snap.transport, monitorId: snap.monitorId,
            stream: snap.streamInfo, client: snap.stats, agent: snap.serverStats, wsRttMs: Math.round(snap.wsRttMs),
          }, null, 2)}</pre>
        ) : <p className="muted">Not connected.</p>}
      </section>
      <section className="card">
        <h2>This phone</h2>
        <pre className="output">{JSON.stringify(env, null, 2)}</pre>
      </section>
      <section className="card">
        <h2>The PC</h2>
        {error && <p className="error-text">{error}</p>}
        {agent && <pre className="output">{JSON.stringify(agent, null, 2)}</pre>}
      </section>
    </div>
  );
}
