import type { AiSettings, AiView, ExecutionSnapshot, MonitorInfo } from '../contracts/protocol';
import { challengePayload, createKeyPair, sign } from '../security/deviceKeys';
import type { DesktopEntry } from '../settings/prefs';

export class ApiError extends Error {
  constructor(public readonly status: number, message: string) {
    super(message);
  }
}

async function call<T>(baseUrl: string, path: string, init: RequestInit = {}, token?: string): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (init.body) headers['Content-Type'] = 'application/json';
  if (token) headers.Authorization = `Bearer ${token}`;
  let res: Response;
  try {
    res = await fetch(baseUrl + path, { ...init, headers: { ...headers, ...(init.headers as Record<string, string>) }, cache: 'no-store' });
  } catch {
    throw new ApiError(0, 'Cannot reach the PC. Check that the agent is running and Tailscale is connected.');
  }
  if (res.status === 204 || res.status === 202 && res.headers.get('content-length') === '0') return undefined as T;
  const text = await res.text();
  let body: unknown = undefined;
  try {
    body = text ? JSON.parse(text) : undefined;
  } catch {
    /* non-JSON error page */
  }
  if (!res.ok) {
    const msg = (body as { error?: string } | undefined)?.error ?? `${res.status} ${res.statusText}`;
    throw new ApiError(res.status, msg);
  }
  return body as T;
}

export interface Health {
  name: string;
  version: string;
  desktopId: string;
  desktopName: string;
  remoteAccessEnabled: boolean;
  sessionActive: boolean;
}

export const getHealth = (baseUrl: string) => call<Health>(baseUrl, '/api/health');

export interface PairingStart {
  requestId: string;
  code: string;
  expiresAt: string;
  desktopName: string;
}

export interface PairingStatus {
  status: 'pending' | 'approved' | 'rejected' | 'expired';
  deviceId?: string;
  desktopId: string;
  desktopName: string;
}

/** Starts pairing: creates this phone's key pair for the PC and sends the public key. */
export async function startPairing(baseUrl: string, deviceName: string, keyId: string): Promise<PairingStart> {
  const publicKey = await createKeyPair(keyId);
  return call<PairingStart>(baseUrl, '/api/pairing', { method: 'POST', body: JSON.stringify({ deviceName, publicKey }) });
}

export const getPairing = (baseUrl: string, requestId: string) =>
  call<PairingStatus>(baseUrl, `/api/pairing/${encodeURIComponent(requestId)}`);

export interface Token {
  token: string;
  expiresAt: string;
}

/** Challenge-response sign-in with the device key. Works unattended once paired. */
export async function signIn(d: DesktopEntry): Promise<Token> {
  const ch = await call<{ challengeId: string; nonce: string }>(d.baseUrl, '/api/auth/challenge', {
    method: 'POST',
    body: JSON.stringify({ deviceId: d.deviceId }),
  });
  const signature = await sign(d.keyId, challengePayload(d.deviceId, ch.challengeId, ch.nonce));
  return call<Token>(d.baseUrl, '/api/auth/token', {
    method: 'POST',
    body: JSON.stringify({ deviceId: d.deviceId, challengeId: ch.challengeId, signature }),
  });
}

/** Caches the token and refreshes it a couple of minutes before it expires. */
export class TokenSource {
  private current: Token | null = null;
  private inflight: Promise<Token> | null = null;

  constructor(private readonly desktop: DesktopEntry) {}

  async get(): Promise<string> {
    if (this.current && new Date(this.current.expiresAt).getTime() - Date.now() > 120_000) return this.current.token;
    return (await this.renew()).token;
  }

  async renew(): Promise<Token> {
    if (!this.inflight) {
      this.inflight = signIn(this.desktop)
        .then((t) => (this.current = t))
        .finally(() => (this.inflight = null));
    }
    return this.inflight;
  }

  expiresAt(): number {
    return this.current ? new Date(this.current.expiresAt).getTime() : 0;
  }

  clear(): void {
    this.current = null;
  }
}

/** Authenticated API calls for one PC. */
export class AgentApi {
  constructor(public readonly desktop: DesktopEntry, public readonly tokens: TokenSource) {}

  private async authed<T>(path: string, init: RequestInit = {}): Promise<T> {
    try {
      return await call<T>(this.desktop.baseUrl, path, init, await this.tokens.get());
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) {
        this.tokens.clear();
        return call<T>(this.desktop.baseUrl, path, init, await this.tokens.get());
      }
      throw e;
    }
  }

  monitors = () => this.authed<MonitorInfo[]>('/api/monitors');
  diagnostics = () => this.authed<Record<string, unknown>>('/api/diagnostics');
  aiSettings = () => this.authed<AiView>('/api/ai/settings');
  saveAiSettings = (s: AiSettings) => this.authed<AiView>('/api/ai/settings', { method: 'PUT', body: JSON.stringify(s) });
  setApiKey = (provider: string, apiKey: string) =>
    this.authed<void>(`/api/ai/keys/${provider}`, { method: 'PUT', body: JSON.stringify({ apiKey }) });
  clearApiKey = (provider: string) => this.authed<void>(`/api/ai/keys/${provider}`, { method: 'DELETE' });
  command = (instruction: string, requireConfirmation = false) =>
    this.authed<ExecutionSnapshot>('/api/ai/commands', { method: 'POST', body: JSON.stringify({ instruction, requireConfirmation }) });
  executions = (limit = 30) => this.authed<ExecutionSnapshot[]>(`/api/executions?limit=${limit}`);
  confirm = (id: string, approve: boolean) =>
    this.authed<void>(`/api/executions/${id}/confirm`, { method: 'POST', body: JSON.stringify({ approve }) });
  cancel = (id: string) => this.authed<void>(`/api/executions/${id}/cancel`, { method: 'POST' });
  forgetThisPhone = () => this.authed<void>('/api/devices/self', { method: 'DELETE' });
}
