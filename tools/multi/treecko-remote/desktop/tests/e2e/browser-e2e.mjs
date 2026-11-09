// End-to-end check with a real browser against a real agent on this PC.
//
// What it does:
//   1. Starts the agent (Debug build, headless, temporary data folder, --dev-auto-approve-pairing).
//   2. Starts headless Chrome or Edge with a phone-sized touch viewport.
//   3. Opens the PWA, pairs, connects, and waits for live WebRTC video of this desktop.
//   4. Switches to the WebSocket relay and waits for decoded relay frames.
//   5. Saves phone-UI screenshots to the output folder and prints a JSON report.
//
// It never sends clicks or keys to the desktop, so it is safe to run while you work.
// Requirements: Windows with a signed-in desktop, Node 22+, Chrome or Edge, a built mobile app
// (npm run build in ../mobile) and a Debug build of the agent.
//
// Usage: node tests/e2e/browser-e2e.mjs [outputDir]
import { spawn } from 'node:child_process';
import { mkdtempSync, mkdirSync, writeFileSync, existsSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const desktop = resolve(here, '..', '..');
const webRoot = resolve(desktop, '..', 'mobile', 'dist');
const agentExe = join(desktop, 'src', 'TreeckoRemote.Agent', 'bin', 'Debug', 'net10.0-windows', 'win-x64', 'TreeckoRemote.Agent.exe');
const outDir = resolve(process.argv[2] ?? join(tmpdir(), 'treecko-e2e'));
const port = 47811;
const cdpPort = 9333;
const base = `http://127.0.0.1:${port}`;
mkdirSync(outDir, { recursive: true });

const browsers = [
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
];
const browserExe = browsers.find(existsSync);
if (!browserExe) throw new Error('Chrome or Edge not found.');
if (!existsSync(agentExe)) throw new Error('Build the agent first: dotnet build TreeckoRemote.slnx');
if (!existsSync(join(webRoot, 'index.html'))) throw new Error('Build the mobile app first: npm run build');

const report = { browser: browserExe, steps: [] };
const step = (name, data = {}) => { report.steps.push({ name, ...data }); console.log('✓', name, JSON.stringify(data)); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const dataDir = mkdtempSync(join(tmpdir(), 'treecko-agent-'));
const profileDir = mkdtempSync(join(tmpdir(), 'treecko-browser-'));
const agent = spawn(agentExe, ['--headless', '--port', String(port), '--data-dir', dataDir, '--web-root', webRoot, '--dev-auto-approve-pairing'], { stdio: 'pipe' });
agent.stdout.on('data', (d) => process.stdout.write('[agent] ' + d));
agent.stderr.on('data', (d) => process.stdout.write('[agent!] ' + d));
const browser = spawn(browserExe, [
  '--headless=new', `--remote-debugging-port=${cdpPort}`, `--user-data-dir=${profileDir}`, '--no-first-run',
  '--autoplay-policy=no-user-gesture-required', 'about:blank',
], { stdio: 'ignore' });

async function waitFor(fn, what, timeoutMs = 30000, every = 250) {
  const end = Date.now() + timeoutMs;
  let last;
  while (Date.now() < end) {
    try { last = await fn(); if (last) return last; } catch (e) { last = e.message; }
    await sleep(every);
  }
  throw new Error(`Timed out waiting for ${what}. Last: ${JSON.stringify(last)}`);
}

// --- minimal Chrome DevTools Protocol client (Node's built-in WebSocket) ---
let ws; let seq = 0; const pending = new Map();
async function cdpConnect() {
  const targets = await waitFor(async () => (await fetch(`http://127.0.0.1:${cdpPort}/json`)).json(), 'browser debugger');
  const page = targets.find((t) => t.type === 'page');
  ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
  ws.onmessage = (ev) => { const m = JSON.parse(ev.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } };
}
function cdp(method, params = {}) {
  const id = ++seq;
  ws.send(JSON.stringify({ id, method, params }));
  return new Promise((r, j) => pending.set(id, (m) => (m.error ? j(new Error(method + ': ' + m.error.message)) : r(m.result))));
}
async function evaluate(expr) {
  const r = await cdp('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true });
  if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? 'eval failed');
  return r.result.value;
}
async function screenshot(name) {
  const r = await cdp('Page.captureScreenshot', { format: 'png' });
  const file = join(outDir, name);
  writeFileSync(file, Buffer.from(r.data, 'base64'));
  return file;
}
const clickButton = (text) => evaluate(`(() => { const b = [...document.querySelectorAll('button')].find(b => b.textContent.includes(${JSON.stringify(text)}) && !b.disabled); if (!b) return false; b.click(); return true; })()`);

let exitCode = 0;
try {
  await waitFor(async () => (await fetch(base + '/api/health')).ok, 'agent health');
  step('agent started', await (await fetch(base + '/api/health')).json());

  await cdpConnect();
  await cdp('Page.enable');
  await cdp('Runtime.enable');
  await cdp('Emulation.setDeviceMetricsOverride', { width: 412, height: 915, deviceScaleFactor: 2.625, mobile: true });
  await cdp('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 });
  await cdp('Page.navigate', { url: base + '/' });
  await waitFor(() => evaluate(`document.body.innerText.includes('Pair this phone')`), 'connect page');
  await evaluate(`localStorage.clear()`);
  await screenshot('1-connect.png');
  step('connect page rendered');

  await waitFor(() => clickButton('Pair this phone'), 'pair button enabled');
  const live = await waitFor(() => evaluate(`(() => { const v = document.querySelector('video'); const s = document.querySelector('.status-text')?.textContent ?? '';
      return v && v.videoWidth > 0 && s.includes('Connected') ? { w: v.videoWidth, h: v.videoHeight, status: s } : false; })()`), 'live WebRTC video', 45000);
  step('paired and receiving WebRTC video', live);

  await sleep(4000); // let stats accumulate
  await clickButton('⋯');
  await clickButton('Show connection stats');
  await sleep(2500);
  const stats = await evaluate(`document.querySelector('.stats-overlay')?.innerText ?? ''`);
  await screenshot('2-viewer-webrtc.png');
  step('webrtc stats', { overlay: stats });

  // Data-saver tier (non-1280 widths) must still show a real picture, not a flat colour.
  await clickButton('HD');
  await clickButton('Data saver');
  await waitFor(() => evaluate(`document.querySelector('video')?.videoHeight === 480`), '480p stream', 20000);
  await sleep(2500);
  const picture = await evaluate(`(() => { const v = document.querySelector('video'); const c = document.createElement('canvas');
      c.width = v.videoWidth; c.height = v.videoHeight; const g = c.getContext('2d'); g.drawImage(v, 0, 0);
      const d = g.getImageData(0, 0, c.width, c.height).data; const seen = new Set();
      for (let i = 0; i < d.length; i += 4 * 997) seen.add((d[i] >> 4) * 256 + (d[i + 1] >> 4) * 16 + (d[i + 2] >> 4));
      return { w: c.width, h: c.height, distinctColours: seen.size }; })()`);
  await screenshot('2b-viewer-480p.png');
  if (picture.distinctColours < 8) throw new Error('480p picture looks blank: ' + JSON.stringify(picture));
  step('data-saver picture has real content', picture);
  await clickButton('HD');
  await clickButton('Auto');

  // Landscape: the layout must follow orientation.
  await cdp('Emulation.setDeviceMetricsOverride', { width: 915, height: 412, deviceScaleFactor: 2.625, mobile: true, screenOrientation: { type: 'landscapePrimary', angle: 90 } });
  await sleep(800);
  await screenshot('3-viewer-landscape.png');
  step('landscape layout');
  await cdp('Emulation.setDeviceMetricsOverride', { width: 412, height: 915, deviceScaleFactor: 2.625, mobile: true });

  // Relay: force the WebSocket path and check that WebCodecs paints frames.
  await evaluate(`(() => { const p = JSON.parse(localStorage.getItem('treecko.prefs.v1') || '{}'); p.forceRelay = true; localStorage.setItem('treecko.prefs.v1', JSON.stringify(p)); })()`);
  await cdp('Page.reload');
  await waitFor(() => clickButton('Connect to'), 'connect button');
  const relay = await waitFor(() => evaluate(`(() => { const c = document.querySelector('canvas'); const s = document.querySelector('.status-text')?.textContent ?? '';
      return c && c.width > 300 && s.includes('relay') ? { w: c.width, h: c.height, status: s } : false; })()`), 'relay frames', 30000);
  step('websocket relay decoding frames', relay);
  const relayStats = await waitFor(() => evaluate(`(() => { const t = document.querySelector('.status-metrics')?.textContent ?? '';
      return /\\d+p/.test(t) ? t : false; })()`), 'relay stats', 10000);
  step('relay stats reported', { statusbar: relayStats });
  await screenshot('4-viewer-relay.png');

  // Open the AI sheet and the keyboard to capture their layout (no commands are sent).
  await clickButton('✦');
  await sleep(500);
  await screenshot('5-ai-panel.png');
  await clickButton('✦');
  await clickButton('⌨');
  await sleep(500);
  await screenshot('6-keyboard.png');
  step('ui panels rendered');

  const diag = await (await fetch(base + '/api/health')).json();
  step('agent still healthy', diag);
} catch (e) {
  exitCode = 1;
  report.error = String(e.stack ?? e);
  console.error('✗', e);
  try { await screenshot('failure.png'); } catch { /* ignore */ }
} finally {
  writeFileSync(join(outDir, 'report.json'), JSON.stringify(report, null, 2));
  try { ws?.close(); } catch { /* ignore */ }
  browser.kill();
  agent.kill();
  await sleep(1000);
  if (exitCode !== 0) {
    try {
      const { readdirSync, readFileSync } = await import('node:fs');
      const logs = join(dataDir, 'logs');
      for (const f of readdirSync(logs).filter((f) => f.startsWith('agent-'))) {
        console.log(`--- ${f}`);
        console.log(readFileSync(join(logs, f), 'utf8').split(/\r?\n/).slice(-40).join('\n'));
      }
    } catch { /* no log */ }
  }
  for (const d of [dataDir, profileDir]) { try { rmSync(d, { recursive: true, force: true }); } catch { /* ignore */ } }
  console.log('Report and screenshots:', outDir);
  process.exit(exitCode);
}
