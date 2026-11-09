import { useMemo, useState } from 'react';
import { AgentApi, TokenSource } from './api/client';
import { ConnectPage } from './pages/ConnectPage';
import { DiagnosticsPage } from './pages/DiagnosticsPage';
import { HistoryPage } from './pages/HistoryPage';
import { SettingsPage } from './pages/SettingsPage';
import { ViewerPage } from './pages/ViewerPage';
import { loadDesktops, loadPrefs, savePrefs, type DesktopEntry, type Prefs } from './settings/prefs';
import type { RemoteConnection } from './streaming/connection';

type Page = 'home' | 'viewer' | 'settings' | 'history' | 'diagnostics';

export function App() {
  const [prefs, setPrefsState] = useState<Prefs>(loadPrefs);
  const [desktops, setDesktops] = useState<DesktopEntry[]>(loadDesktops);
  const [active, setActive] = useState<DesktopEntry | null>(null);
  const [page, setPage] = useState<Page>('home');
  const [returnTo, setReturnTo] = useState<Page>('home');
  const [conn, setConn] = useState<RemoteConnection | null>(null);

  const setPrefs = (p: Prefs) => {
    setPrefsState(p);
    savePrefs(p);
  };

  const api = useMemo(() => (active ? new AgentApi(active, new TokenSource(active)) : null), [active]);
  const settingsApi = useMemo(() => {
    if (api) return api;
    const d = desktops.find((x) => x.baseUrl === location.origin) ?? desktops[0];
    return d ? new AgentApi(d, new TokenSource(d)) : null;
  }, [api, desktops]);

  const open = (p: Page) => {
    setReturnTo(page === 'viewer' || page === 'home' ? page : returnTo);
    setPage(p);
  };

  // The viewer stays mounted under overlay pages so the session survives a quick look at settings.
  return (
    <>
      {page === 'home' && (
        <ConnectPage
          desktops={desktops}
          prefs={prefs}
          setPrefs={setPrefs}
          onDesktopsChanged={setDesktops}
          onConnect={(d) => {
            setActive(d);
            setPage('viewer');
          }}
          onSettings={() => open('settings')}
        />
      )}
      {api && page !== 'home' && (
        <div style={{ display: page === 'viewer' ? 'contents' : 'none' }}>
          <ViewerPage
            api={api}
            prefs={prefs}
            setPrefs={setPrefs}
            onExit={() => {
              setActive(null);
              setPage('home');
            }}
            onOpen={(p) => open(p)}
            registerConnection={setConn}
          />
        </div>
      )}
      {page === 'settings' && (
        <SettingsPage
          api={settingsApi}
          prefs={prefs}
          setPrefs={setPrefs}
          desktops={desktops}
          onDesktopsChanged={(l) => {
            setDesktops(l);
            if (active && !l.some((d) => d.deviceId === active.deviceId)) {
              setActive(null);
              setPage('home');
            }
          }}
          onBack={() => setPage(api ? returnTo : 'home')}
        />
      )}
      {page === 'history' && api && <HistoryPage api={api} onBack={() => setPage('viewer')} />}
      {page === 'diagnostics' && api && <DiagnosticsPage api={api} conn={conn} onBack={() => setPage('viewer')} />}
    </>
  );
}
