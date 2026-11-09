import { useEffect, useState } from 'react';
import type { AgentApi } from '../api/client';
import type { AiSettings, AiView, Quality } from '../contracts/protocol';
import { deleteKeyPair } from '../security/deviceKeys';
import { removeDesktop, type DesktopEntry, type Prefs } from '../settings/prefs';

interface Props {
  api: AgentApi | null;
  prefs: Prefs;
  setPrefs: (p: Prefs) => void;
  desktops: DesktopEntry[];
  onDesktopsChanged: (l: DesktopEntry[]) => void;
  onBack: () => void;
}

export function SettingsPage({ api, prefs, setPrefs, desktops, onDesktopsChanged, onBack }: Props) {
  const set = <K extends keyof Prefs>(k: K, v: Prefs[K]) => setPrefs({ ...prefs, [k]: v });

  async function forget(d: DesktopEntry) {
    if (!confirm(`Forget ${d.desktopName}? This phone will need to pair again.`)) return;
    try {
      if (api && api.desktop.deviceId === d.deviceId) await api.forgetThisPhone();
    } catch {
      /* still remove locally */
    }
    await deleteKeyPair(d.keyId).catch(() => undefined);
    onDesktopsChanged(removeDesktop(d));
  }

  return (
    <div className="page">
      <header className="page-header">
        <button className="icon-btn" onClick={onBack} aria-label="Back">‹</button>
        <h1>Settings</h1>
        <span />
      </header>

      <section className="card">
        <h2>Streaming</h2>
        <label className="field">
          <span>Preferred quality</span>
          <select value={prefs.quality} onChange={(e) => set('quality', e.target.value as Quality)}>
            <option value="auto">Auto (adapts to the network)</option>
            <option value="dataSaver">Data saver – 480p</option>
            <option value="balanced">Balanced – 720p</option>
            <option value="high">High – 1080p</option>
          </select>
        </label>
        <Toggle label="Always use the WebSocket relay (no WebRTC)" value={prefs.forceRelay} onChange={(v) => set('forceRelay', v)} />
        <Toggle label="Show connection stats over the desktop" value={prefs.showStats} onChange={(v) => set('showStats', v)} />
      </section>

      <section className="card">
        <h2>Touch and gestures</h2>
        <label className="field">
          <span>Default mouse mode</span>
          <select value={prefs.mouseMode} onChange={(e) => set('mouseMode', e.target.value as Prefs['mouseMode'])}>
            <option value="direct">Direct touch – tap where you want to click</option>
            <option value="touchpad">Touchpad – move a cursor like a laptop trackpad</option>
          </select>
        </label>
        <label className="field">
          <span>Touchpad sensitivity: {prefs.touchpadSensitivity.toFixed(1)}</span>
          <input type="range" min={0.5} max={4} step={0.1} value={prefs.touchpadSensitivity} onChange={(e) => set('touchpadSensitivity', Number(e.target.value))} />
        </label>
        <label className="field">
          <span>Long press for right click: {prefs.longPressMs} ms</span>
          <input type="range" min={300} max={1000} step={50} value={prefs.longPressMs} onChange={(e) => set('longPressMs', Number(e.target.value))} />
        </label>
        <label className="field">
          <span>Two-finger drag while zoomed in</span>
          <select value={prefs.twoFingerWhenZoomed} onChange={(e) => set('twoFingerWhenZoomed', e.target.value as Prefs['twoFingerWhenZoomed'])}>
            <option value="pan">Move around the zoomed view</option>
            <option value="scroll">Scroll the desktop</option>
          </select>
        </label>
        <Toggle label="Reverse scroll direction" value={prefs.invertScroll} onChange={(v) => set('invertScroll', v)} />
        <Toggle label="Vibrate on right click and drag" value={prefs.haptics} onChange={(v) => set('haptics', v)} />
      </section>

      {api && <AiSettingsCard api={api} />}

      <section className="card">
        <h2>Paired PCs and security</h2>
        <p className="muted small">
          Each PC has its own key on this phone. The private key cannot be read by scripts. Sessions use 10-minute tokens that renew
          automatically while you are connected.
        </p>
        {desktops.length === 0 && <p className="muted">No paired PCs.</p>}
        {desktops.map((d) => (
          <div key={d.baseUrl + d.deviceId} className="row spread">
            <div>
              <div>{d.desktopName}</div>
              <div className="muted small">{d.baseUrl} · paired {new Date(d.pairedAt).toLocaleDateString()}</div>
            </div>
            <button className="btn danger small" onClick={() => void forget(d)}>Forget</button>
          </div>
        ))}
        <label className="field">
          <span>Name for this phone (used when pairing)</span>
          <input value={prefs.deviceName} maxLength={64} onChange={(e) => set('deviceName', e.target.value)} />
        </label>
      </section>
    </div>
  );
}

function Toggle({ label, value, onChange, disabled }: { label: string; value: boolean; onChange: (v: boolean) => void; disabled?: boolean }) {
  return (
    <label className={`toggle ${disabled ? 'disabled' : ''}`}>
      <span>{label}</span>
      <input type="checkbox" checked={value} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
    </label>
  );
}

const PROVIDERS: { id: AiSettings['provider']; label: string }[] = [
  { id: 'local', label: 'Offline rules (no AI service, nothing leaves the PC)' },
  { id: 'anthropic', label: 'Anthropic Claude' },
  { id: 'openai', label: 'OpenAI' },
  { id: 'gemini', label: 'Google Gemini' },
  { id: 'treecko', label: 'Treecko assistant endpoint' },
];

function AiSettingsCard({ api }: { api: AgentApi }) {
  const [view, setView] = useState<AiView | null>(null);
  const [draft, setDraft] = useState<AiSettings | null>(null);
  const [key, setKey] = useState('');
  const [msg, setMsg] = useState<string | null>(null);

  useEffect(() => {
    api.aiSettings().then((v) => (setView(v), setDraft(v.settings))).catch((e: Error) => setMsg(e.message));
  }, [api]);

  if (!draft || !view) return <section className="card"><h2>AI</h2><p className="muted">{msg ?? 'Loading…'}</p></section>;
  const d = draft;
  const set = <K extends keyof AiSettings>(k: K, v: AiSettings[K]) => setDraft({ ...d, [k]: v });
  const external = d.provider !== 'local';

  async function save() {
    try {
      const v = await api.saveAiSettings(d);
      setView(v);
      setDraft(v.settings);
      setMsg('Saved.');
    } catch (e) {
      setMsg((e as Error).message);
    }
  }

  async function saveKey() {
    try {
      await api.setApiKey(d.provider, key);
      setKey('');
      setView(await api.aiSettings());
      setMsg('Key stored encrypted on the PC.');
    } catch (e) {
      setMsg((e as Error).message);
    }
  }

  return (
    <section className="card">
      <h2>AI</h2>
      <p className="muted small">Optional. Manual remote control never needs AI. Keys are sent once to your PC and stored there encrypted; they are never kept on this phone.</p>
      <Toggle label="AI control (global switch)" value={d.enabled} onChange={(v) => set('enabled', v)} />
      <Toggle label="Multi-step planning" value={d.planningEnabled} onChange={(v) => set('planningEnabled', v)} disabled={!d.enabled} />
      <Toggle label="Run approved plans automatically (otherwise always ask)" value={d.autoExecute} onChange={(v) => set('autoExecute', v)} disabled={!d.enabled} />
      <Toggle label="Let AI propose another way after a failure" value={d.recoveryEnabled} onChange={(v) => set('recoveryEnabled', v)} disabled={!d.enabled} />
      <label className="field">
        <span>Confirmation</span>
        <select value={d.confirmationPolicy} onChange={(e) => set('confirmationPolicy', e.target.value as AiSettings['confirmationPolicy'])}>
          <option value="sensitiveOnly">Ask for sensitive actions (deleting, buying, sending, running code)</option>
          <option value="always">Ask before every plan</option>
        </select>
      </label>
      <label className="field">
        <span>Provider</span>
        <select value={d.provider} onChange={(e) => set('provider', e.target.value as AiSettings['provider'])}>
          {PROVIDERS.map((p) => <option key={p.id} value={p.id}>{p.label}</option>)}
        </select>
      </label>
      {external && d.provider !== 'treecko' && (
        <>
          <label className="field">
            <span>Model (empty = {view.defaultModels[d.provider]})</span>
            <input value={d.model ?? ''} onChange={(e) => set('model', e.target.value || null)} />
          </label>
          <label className="field">
            <span>API key {view.keys[d.provider] ? '(stored)' : '(not set)'}</span>
            <div className="row">
              <input type="password" value={key} onChange={(e) => setKey(e.target.value)} autoComplete="off" placeholder="Paste a new key" />
              <button className="btn" disabled={!key.trim()} onClick={() => void saveKey()}>Store</button>
              {view.keys[d.provider] && <button className="btn danger small" onClick={() => void api.clearApiKey(d.provider).then(async () => setView(await api.aiSettings()))}>Remove</button>}
            </div>
          </label>
        </>
      )}
      {d.provider === 'treecko' && (
        <label className="field">
          <span>Treecko planner URL</span>
          <input value={d.treeckoPlannerUrl ?? ''} onChange={(e) => set('treeckoPlannerUrl', e.target.value || null)} inputMode="url" />
        </label>
      )}
      <Toggle label="Allow screenshots for AI" value={d.screenshotsEnabled} onChange={(v) => set('screenshotsEnabled', v)} />
      <Toggle
        label={`I consent to sending screenshots to ${PROVIDERS.find((p) => p.id === d.provider)?.label ?? 'the provider'}`}
        value={d.sendScreenshotsToExternalProvider}
        onChange={(v) => set('sendScreenshotsToExternalProvider', v)}
        disabled={!external || !d.screenshotsEnabled}
      />
      <div className="grid2">
        <NumberField label="Max steps" value={d.maxSteps} min={1} max={50} onChange={(v) => set('maxSteps', v)} />
        <NumberField label="Max seconds" value={d.maxDurationSeconds} min={5} max={1800} onChange={(v) => set('maxDurationSeconds', v)} />
        <NumberField label="Model timeout (s)" value={d.requestTimeoutSeconds} min={5} max={300} onChange={(v) => set('requestTimeoutSeconds', v)} />
        <NumberField label="Step timeout (s)" value={d.stepTimeoutSeconds} min={2} max={120} onChange={(v) => set('stepTimeoutSeconds', v)} />
      </div>
      <p className="muted small">Apps the AI may open: {view.allowedApplications.map((a) => a.displayName).join(', ')}. Edit the list in the agent's settings on the PC.</p>
      <button className="btn primary" onClick={() => void save()}>Save AI settings</button>
      {msg && <p className="muted small">{msg}</p>}
    </section>
  );
}

function NumberField({ label, value, min, max, onChange }: { label: string; value: number; min: number; max: number; onChange: (v: number) => void }) {
  return (
    <label className="field">
      <span>{label}</span>
      <input type="number" inputMode="numeric" min={min} max={max} value={value} onChange={(e) => onChange(Math.min(max, Math.max(min, Number(e.target.value) || min)))} />
    </label>
  );
}
