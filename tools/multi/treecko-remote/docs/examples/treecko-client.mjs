// Example Treecko → Treecko Remote client. Node 18+, no dependencies.
//
//   TREECKO_URL=https://pc.tailnet.ts.net TREECKO_SECRET=... node treecko-client.mjs "Open Notepad and write Hello from Treecko"
//   TREECKO_URL=... TREECKO_SECRET=... node treecko-client.mjs --manual
//
// Submits a request, streams progress (SSE), prints the final sanitized status.
import { createHash, createHmac, randomBytes, randomUUID } from 'node:crypto';

const base = (process.env.TREECKO_URL ?? 'http://127.0.0.1:47800').replace(/\/+$/, '');
const secret = process.env.TREECKO_SECRET;
if (!secret) throw new Error('Set TREECKO_SECRET to the shared secret from the tray (Settings → New Treecko secret).');

/** Signs one request exactly as TreeckoRequestAuthenticator expects. */
function signedHeaders(method, pathAndQuery, body = '') {
  const timestamp = Math.floor(Date.now() / 1000).toString();
  const nonce = randomBytes(16).toString('hex');
  const bodyHash = createHash('sha256').update(body).digest('hex');
  const canonical = [method.toUpperCase(), pathAndQuery, timestamp, nonce, bodyHash].join('\n');
  const signature = createHmac('sha256', secret).update(canonical).digest('base64');
  return { 'X-Treecko-Timestamp': timestamp, 'X-Treecko-Nonce': nonce, 'X-Treecko-Signature': signature };
}

async function call(method, path, payload) {
  const body = payload === undefined ? '' : JSON.stringify(payload);
  const res = await fetch(base + path, {
    method,
    headers: { ...signedHeaders(method, path, body), ...(body ? { 'Content-Type': 'application/json' } : {}) },
    body: body || undefined,
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${path} → ${res.status} ${text}`);
  return text ? JSON.parse(text) : undefined;
}

const health = await (await fetch(base + '/api/health')).json();
const manual = process.argv.includes('--manual');
const request = {
  requestId: 'treecko-' + randomUUID(),
  desktopId: health.desktopId,
  mode: manual ? 'manual' : 'ai',
  instruction: manual ? 'Open Notepad and type a greeting' : (process.argv.slice(2).join(' ') || 'Open Notepad and write Hello from Treecko'),
  requireConfirmation: true,
  actions: manual
    ? [
        { type: 'launch_allowed_application', parameters: { app: 'notepad' } },
        { type: 'type_text', parameters: { text: 'Hello from Treecko' } },
      ]
    : undefined,
};

console.log(`Submitting ${request.requestId} to ${health.desktopName} (${request.mode})`);
const accepted = await call('POST', '/api/treecko/v1/requests', request);
console.log('Accepted:', accepted.state, '- approve it on the PC or phone if asked.');

// Follow progress with server-sent events.
const eventsPath = `/api/treecko/v1/requests/${encodeURIComponent(request.requestId)}/events`;
const res = await fetch(base + eventsPath, { headers: signedHeaders('GET', eventsPath) });
if (!res.ok) throw new Error('events → ' + res.status);
const decoder = new TextDecoder();
let buffer = '';
let last;
for await (const chunk of res.body) {
  buffer += decoder.decode(chunk, { stream: true });
  let i;
  while ((i = buffer.indexOf('\n\n')) >= 0) {
    const block = buffer.slice(0, i);
    buffer = buffer.slice(i + 2);
    const data = block.split('\n').find((l) => l.startsWith('data: '));
    if (!data) continue;
    last = JSON.parse(data.slice(6));
    const steps = last.steps.map((s) => `${s.index + 1}:${s.type}=${s.state}`).join(' ');
    console.log(`[${last.state}] ${steps}${last.confirmationReasons.length ? '  needs approval: ' + last.confirmationReasons.join('; ') : ''}`);
  }
}
console.log('Final:', JSON.stringify(last, null, 2));
