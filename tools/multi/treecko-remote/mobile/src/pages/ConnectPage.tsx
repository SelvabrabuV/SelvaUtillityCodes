import { useEffect, useRef, useState } from 'react';
import { getHealth, getPairing, startPairing, type Health } from '../api/client';
import { isSecureContextAvailable } from '../security/deviceKeys';
import { currentOrigin, upsertDesktop, type DesktopEntry, type Prefs } from '../settings/prefs';

interface Props {
  desktops: DesktopEntry[];
  prefs: Prefs;
  setPrefs: (p: Prefs) => void;
  onDesktopsChanged: (list: DesktopEntry[]) => void;
  onConnect: (d: DesktopEntry) => void;
  onSettings: () => void;
}

type PairState =
  | { step: 'idle' }
  | { step: 'waiting'; code: string; requestId: string; baseUrl: string; keyId: string; expiresAt: number }
  | { step: 'error'; message: string };

/** Desktop selection and pairing. */
export function ConnectPage({ desktops, prefs, setPrefs, onDesktopsChanged, onConnect, onSettings }: Props) {
  const [baseUrl, setBaseUrl] = useState(currentOrigin());
  const [health, setHealth] = useState<Health | null>(null);
  const [healthError, setHealthError] = useState<string | null>(null);
  const [pair, setPair] = useState<PairState>({ step: 'idle' });
  const poll = useRef<ReturnType<typeof setInterval> | null>(null);
  const secure = isSecureContextAvailable();

  useEffect(() => {
    let cancelled = false;
    getHealth(baseUrl)
      .then((h) => !cancelled && (setHealth(h), setHealthError(null)))
      .catch((e: Error) => !cancelled && (setHealth(null), setHealthError(e.message)));
    return () => {
      cancelled = true;
    };
  }, [baseUrl]);

  useEffect(() => () => {
    if (poll.current) clearInterval(poll.current);
  }, []);

  const paired = desktops.filter((d) => d.baseUrl === baseUrl && (!health || d.desktopId === health.desktopId));

  async function beginPairing() {
    if (!health) return;
    const keyId = `${baseUrl}#${crypto.randomUUID()}`;
    try {
      const start = await startPairing(baseUrl, prefs.deviceName, keyId);
      setPair({ step: 'waiting', code: start.code, requestId: start.requestId, baseUrl, keyId, expiresAt: Date.parse(start.expiresAt) });
      if (poll.current) clearInterval(poll.current);
      poll.current = setInterval(async () => {
        try {
          const st = await getPairing(baseUrl, start.requestId);
          if (st.status === 'approved' && st.deviceId) {
            clearInterval(poll.current!);
            const entry: DesktopEntry = {
              baseUrl, desktopId: st.desktopId, desktopName: st.desktopName, deviceId: st.deviceId, keyId, pairedAt: new Date().toISOString(),
            };
            onDesktopsChanged(upsertDesktop(entry));
            setPair({ step: 'idle' });
            onConnect(entry);
          } else if (st.status === 'rejected' || st.status === 'expired') {
            clearInterval(poll.current!);
            setPair({ step: 'error', message: st.status === 'rejected' ? 'Pairing was rejected on the PC.' : 'The pairing request expired. Try again.' });
          }
        } catch (e) {
          clearInterval(poll.current!);
          setPair({ step: 'error', message: (e as Error).message });
        }
      }, 1500);
    } catch (e) {
      setPair({ step: 'error', message: (e as Error).message });
    }
  }

  return (
    <div className="page">
      <header className="page-header">
        <h1>Treecko Remote</h1>
        <button className="icon-btn" onClick={onSettings} aria-label="Settings">⚙</button>
      </header>

      {!secure && (
        <div className="banner warn">
          This page is not in a secure context, so device keys cannot be created. Open it through your Tailscale HTTPS address
          (https://&lt;pc-name&gt;.&lt;tailnet&gt;.ts.net) or on localhost.
        </div>
      )}

      <section className="card">
        <h2>{health ? health.desktopName : 'This PC'}</h2>
        {health ? (
          <p className="muted">
            Agent {health.version} · {health.remoteAccessEnabled ? 'remote access on' : 'remote access OFF'}
            {health.sessionActive ? ' · a session is active' : ''}
          </p>
        ) : (
          <p className="error-text">{healthError ?? 'Checking…'}</p>
        )}

        {paired.length > 0 ? (
          paired.map((d) => (
            <button key={d.deviceId} className="btn primary big" disabled={!health} onClick={() => onConnect(d)}>
              Connect to {d.desktopName}
            </button>
          ))
        ) : pair.step === 'waiting' ? (
          <div className="pairing">
            <p>Check the PC. Approve the request there if it shows this code:</p>
            <div className="pair-code">{pair.code.slice(0, 3)} {pair.code.slice(3)}</div>
            <p className="muted small">Waiting for approval…</p>
            <button className="btn" onClick={() => { if (poll.current) clearInterval(poll.current); setPair({ step: 'idle' }); }}>Cancel</button>
          </div>
        ) : (
          <>
            <label className="field">
              <span>Name for this phone</span>
              <input value={prefs.deviceName} maxLength={64} onChange={(e) => setPrefs({ ...prefs, deviceName: e.target.value })} />
            </label>
            <button className="btn primary big" disabled={!health || !secure || !prefs.deviceName.trim() || !health.remoteAccessEnabled} onClick={beginPairing}>
              Pair this phone
            </button>
            {pair.step === 'error' && <p className="error-text">{pair.message}</p>}
          </>
        )}
      </section>

      {desktops.filter((d) => d.baseUrl !== baseUrl).length > 0 && (
        <section className="card">
          <h2>Other PCs</h2>
          {desktops.filter((d) => d.baseUrl !== baseUrl).map((d) => (
            <button key={d.baseUrl + d.deviceId} className="btn" onClick={() => setBaseUrl(d.baseUrl)}>
              {d.desktopName} <span className="muted small">{d.baseUrl}</span>
            </button>
          ))}
        </section>
      )}

      <details className="card">
        <summary>Use a different PC address</summary>
        <p className="muted small">
          Normally you open each PC's own address. Another agent's address only works here if that agent lists this page's origin under
          AllowedOrigins.
        </p>
        <input defaultValue={baseUrl} onBlur={(e) => setBaseUrl(e.target.value.replace(/\/+$/, ''))} inputMode="url" />
      </details>
    </div>
  );
}
