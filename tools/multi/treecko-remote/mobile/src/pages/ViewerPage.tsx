import { useEffect, useMemo, useState } from 'react';
import { AiPanel } from '../ai/AiPanel';
import type { AgentApi } from '../api/client';
import { KeyboardBar } from '../components/KeyboardBar';
import { RemoteSurface } from '../components/RemoteSurface';
import type { InputEvent, Quality } from '../contracts/protocol';
import type { MouseMode } from '../controls/gestures';
import { RemoteConnection, type ConnSnapshot } from '../streaming/connection';
import type { Prefs } from '../settings/prefs';

interface Props {
  api: AgentApi;
  prefs: Prefs;
  setPrefs: (p: Prefs) => void;
  onExit: () => void;
  onOpen: (page: 'settings' | 'history' | 'diagnostics') => void;
  registerConnection: (c: RemoteConnection | null) => void;
}

const STATE_TEXT: Record<string, string> = {
  idle: 'Idle', 'signing-in': 'Signing in…', connecting: 'Connecting…', negotiating: 'Starting video…',
  connected: 'Connected', reconnecting: 'Reconnecting…', disconnected: 'Disconnected', error: 'Error',
};

const QUALITIES: { q: Quality; label: string; hint: string }[] = [
  { q: 'auto', label: 'Auto', hint: 'Adapts to the network' },
  { q: 'dataSaver', label: 'Data saver', hint: '480p, 12 fps' },
  { q: 'balanced', label: 'Balanced', hint: '720p, 24 fps' },
  { q: 'high', label: 'High', hint: '1080p, 30 fps' },
];

export function ViewerPage({ api, prefs, setPrefs, onExit, onOpen, registerConnection }: Props) {
  const conn = useMemo(() => new RemoteConnection(api, { quality: prefs.quality, forceRelay: prefs.forceRelay }), [api]);
  const [snap, setSnap] = useState<ConnSnapshot>(conn.snapshot);
  const [keyboard, setKeyboard] = useState(false);
  const [ai, setAi] = useState(false);
  const [menu, setMenu] = useState<null | 'monitor' | 'quality' | 'more'>(null);
  const [toolbarOpen, setToolbarOpen] = useState(true);
  const [zoom, setZoom] = useState(1);
  const [resetZoom, setResetZoom] = useState(0);
  const mouseMode: MouseMode = prefs.mouseMode;

  useEffect(() => {
    registerConnection(conn);
    const unsub = conn.subscribe(setSnap);
    void conn.start();
    return () => {
      unsub();
      conn.stop();
      registerConnection(null);
    };
  }, [conn]);

  const send = (e: InputEvent) => conn.sendInput(e);
  const monitor = snap.monitors.find((m) => m.id === snap.monitorId) ?? snap.monitors[0];
  const contentSize = snap.streamInfo
    ? { width: snap.streamInfo.width, height: snap.streamInfo.height }
    : monitor ? { width: monitor.width, height: monitor.height } : { width: 16, height: 9 };

  const setQuality = (q: Quality) => {
    setPrefs({ ...prefs, quality: q });
    conn.setQuality(q);
    setMenu(null);
  };

  const toggleFullscreen = async () => {
    try {
      if (document.fullscreenElement) await document.exitFullscreen();
      else await document.documentElement.requestFullscreen({ navigationUI: 'hide' });
    } catch {
      /* not allowed in this context */
    }
  };

  const connected = snap.state === 'connected';
  const s = snap.stats;
  return (
    <div className="viewer">
      <div className={`statusbar state-${snap.state}`}>
        <button className="icon-btn" onClick={onExit} aria-label="Back">‹</button>
        <span className="dot" />
        <span className="status-text">
          {snap.welcome?.desktopName ?? api.desktop.desktopName} · {STATE_TEXT[snap.state]}
          {connected && snap.transport === 'websocket' ? ' (relay)' : ''}
        </span>
        {connected && (
          <span className="status-metrics">
            {Math.round(s.fps)} fps · {s.height ? `${s.height}p` : '–'} · {Math.round(s.rttMs)} ms
          </span>
        )}
      </div>

      {/* Everything that floats over the picture lives in the stage area, so it moves up when the keyboard opens. */}
      <div className="stage-area">
      {snap.message && snap.state !== 'connected' && <div className="banner">{snap.message}</div>}
      {!snap.desktopAvailable && <div className="banner warn">{snap.desktopMessage}</div>}

      <RemoteSurface
        send={send}
        contentSize={contentSize}
        transport={snap.transport}
        prefs={prefs}
        mouseMode={mouseMode}
        onReady={(v, c) => conn.attach(v, c)}
        onZoom={setZoom}
        resetZoomSignal={resetZoom}
      />

      {prefs.showStats && connected && (
        <div className="stats-overlay">
          <div>{snap.transport === 'webrtc' ? `WebRTC ${s.candidateType}` : 'WebSocket relay'}</div>
          <div>{s.width}×{s.height} {s.codec} · {s.fps.toFixed(0)} fps</div>
          <div>{Math.round(s.receivedKbps)} kbps · loss {(s.lossFraction * 100).toFixed(1)}% · rtt {Math.round(s.rttMs)} ms</div>
          {snap.serverStats && (
            <div>
              enc {snap.serverStats.encodeMs} ms · {snap.serverStats.info?.encoder} · {snap.serverStats.info?.captureMethod}
            </div>
          )}
        </div>
      )}

      {toolbarOpen ? (
        <div className="toolbar" role="toolbar">
          <button className={`tool ${keyboard ? 'on' : ''}`} onClick={() => setKeyboard(!keyboard)} aria-label="Keyboard">⌨</button>
          <button
            className="tool"
            onClick={() => setPrefs({ ...prefs, mouseMode: mouseMode === 'direct' ? 'touchpad' : 'direct' })}
            aria-label="Mouse mode"
            title={mouseMode === 'direct' ? 'Direct touch' : 'Touchpad'}
          >
            {mouseMode === 'direct' ? '☝' : '▭'}
          </button>
          <button className="tool" onClick={() => send({ t: 'click', b: 'right', n: 1 })} aria-label="Right click">R</button>
          <button className="tool" onClick={() => setMenu(menu === 'monitor' ? null : 'monitor')} aria-label="Monitor">🖵</button>
          <button className="tool" onClick={() => setMenu(menu === 'quality' ? null : 'quality')} aria-label="Quality">HD</button>
          {zoom > 1.05 && <button className="tool" onClick={() => setResetZoom((n) => n + 1)} aria-label="Fit to screen">⤢</button>}
          <button className={`tool ${ai ? 'on' : ''}`} onClick={() => setAi(!ai)} aria-label="AI assistant">✦</button>
          <button className="tool" onClick={() => setMenu(menu === 'more' ? null : 'more')} aria-label="More">⋯</button>
          <button className="tool small" onClick={() => setToolbarOpen(false)} aria-label="Hide toolbar">›</button>
        </div>
      ) : (
        <button className="toolbar-handle" onClick={() => setToolbarOpen(true)} aria-label="Show toolbar">‹</button>
      )}

      {menu === 'monitor' && (
        <div className="sheet menu">
          <strong>Display</strong>
          {snap.monitors.map((m) => (
            <button key={m.id} className={`menu-item ${m.id === snap.monitorId ? 'on' : ''}`} onClick={() => { conn.selectMonitor(m.id); setMenu(null); }}>
              {m.name}
            </button>
          ))}
        </div>
      )}
      {menu === 'quality' && (
        <div className="sheet menu">
          <strong>Video quality</strong>
          {QUALITIES.map((q) => (
            <button key={q.q} className={`menu-item ${prefs.quality === q.q ? 'on' : ''}`} onClick={() => setQuality(q.q)}>
              {q.label} <span className="muted">{q.hint}</span>
            </button>
          ))}
          {snap.streamInfo && (
            <div className="muted small">Now: {snap.streamInfo.width}×{snap.streamInfo.height} @ {snap.streamInfo.fps} fps, {snap.streamInfo.kbps} kbps, {snap.streamInfo.codec}</div>
          )}
        </div>
      )}
      {menu === 'more' && (
        <div className="sheet menu">
          <button className="menu-item" onClick={() => { void toggleFullscreen(); setMenu(null); }}>Full screen</button>
          <button className="menu-item" onClick={() => { setPrefs({ ...prefs, showStats: !prefs.showStats }); setMenu(null); }}>
            {prefs.showStats ? 'Hide' : 'Show'} connection stats
          </button>
          <button className="menu-item" onClick={() => { conn.restartStream(); setMenu(null); }}>Restart video</button>
          <button className="menu-item" onClick={() => { send({ t: 'release-all' }); setMenu(null); }}>Release stuck keys</button>
          <button className="menu-item" onClick={() => onOpen('diagnostics')}>Diagnostics</button>
          <button className="menu-item" onClick={() => onOpen('history')}>AI history</button>
          <button className="menu-item" onClick={() => onOpen('settings')}>Settings</button>
          <button className="menu-item danger" onClick={onExit}>Disconnect</button>
        </div>
      )}

      {ai && <AiPanel api={api} conn={conn} aiEnabled={!!snap.welcome?.ai.enabled} onClose={() => setAi(false)} />}
      </div>
      <KeyboardBar send={send} open={keyboard} onClose={() => setKeyboard(false)} />
    </div>
  );
}
