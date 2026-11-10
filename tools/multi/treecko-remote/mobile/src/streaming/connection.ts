import type { AgentApi } from '../api/client';
import type {
  ExecutionSnapshot, InputEvent, MonitorInfo, Quality, ServerMessage, ServerStats, StreamInfo, Welcome,
} from '../contracts/protocol';
import { backoffDelay, onClose } from './backoff';
import { RelayDecoder } from './relayDecoder';
import { emptyStats, WebRtcStatsReader, type ClientStats } from './stats';

export type ConnState =
  | 'idle' | 'signing-in' | 'connecting' | 'negotiating' | 'connected' | 'reconnecting' | 'disconnected' | 'error';

export interface ConnSnapshot {
  state: ConnState;
  message?: string;
  transport: 'webrtc' | 'websocket' | 'none';
  welcome?: Welcome;
  monitors: MonitorInfo[];
  monitorId?: string;
  streamInfo?: StreamInfo;
  serverStats?: ServerStats;
  stats: ClientStats;
  desktopAvailable: boolean;
  desktopMessage?: string;
  reconnectAttempt: number;
  wsRttMs: number;
}

export interface ConnectionOptions {
  quality: Quality;
  forceRelay: boolean;
}

const PING_MS = 3000;
const DEAD_MS = 10000;
const ICE_TIMEOUT_MS = 12000;
const STATS_MS = 2000;
/** Delays before each WebRTC retry; after the last one the stream falls back to the relay. */
const WEBRTC_RETRY_MS = [1500, 3000, 5000];
/** While on the relay, try to get back to WebRTC after these delays (then every 5 minutes). */
const UPGRADE_MS = [20_000, 60_000, 180_000];
/** Small jitter buffer: absorbs Wi-Fi timing wobble without noticeable lag. */
const JITTER_BUFFER_MS = 60;

/**
 * Owns the connection to one PC: signed WebSocket session, WebRTC media and input channel,
 * WebSocket relay fallback, heartbeats, token refresh, and reconnection with backoff.
 *
 * Reconnects reuse the same device identity; the agent replaces the old session for the same
 * device, so a reconnect never creates a second active session. Whenever the link drops,
 * the agent releases all held keys and buttons on its side.
 */
export class RemoteConnection {
  private ws: WebSocket | null = null;
  private pc: RTCPeerConnection | null = null;
  private dc: RTCDataChannel | null = null;
  private relay: RelayDecoder | null = null;
  private video: HTMLVideoElement | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private timers: ReturnType<typeof setInterval>[] = [];
  private iceTimer: ReturnType<typeof setTimeout> | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private lastMessageAt = 0;
  private stopped = true;
  private webrtcFailures = 0;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private upgradeTimer: ReturnType<typeof setTimeout> | null = null;
  private upgradeAttempt = 0;
  private upgrading = false;
  private statsReader = new WebRtcStatsReader();
  private relayCodecs: string[] = [];
  private lastRelayFrames = 0;
  private lastStatsAt = 0;
  private listeners = new Set<(s: ConnSnapshot) => void>();
  private execListeners = new Set<(e: ExecutionSnapshot) => void>();
  private snap: ConnSnapshot = {
    state: 'idle', transport: 'none', monitors: [], stats: emptyStats, desktopAvailable: true, reconnectAttempt: 0, wsRttMs: 0,
  };

  constructor(private readonly api: AgentApi, private options: ConnectionOptions) {}

  get snapshot(): ConnSnapshot {
    return this.snap;
  }

  subscribe(fn: (s: ConnSnapshot) => void): () => void {
    this.listeners.add(fn);
    fn(this.snap);
    return () => this.listeners.delete(fn);
  }

  onExecution(fn: (e: ExecutionSnapshot) => void): () => void {
    this.execListeners.add(fn);
    return () => this.execListeners.delete(fn);
  }

  attach(video: HTMLVideoElement, canvas: HTMLCanvasElement): void {
    this.video = video;
    this.canvas = canvas;
  }

  async start(): Promise<void> {
    if (!this.stopped) return;
    this.stopped = false;
    this.relayCodecs = await RelayDecoder.supportedCodecs();
    window.addEventListener('online', this.onNetworkChange);
    (navigator as Navigator & { connection?: EventTarget }).connection?.addEventListener?.('change', this.onNetworkChange);
    document.addEventListener('visibilitychange', this.onVisibility);
    void this.openSocket();
  }

  stop(): void {
    this.stopped = true;
    this.sendInput({ t: 'release-all' });
    window.removeEventListener('online', this.onNetworkChange);
    (navigator as Navigator & { connection?: EventTarget }).connection?.removeEventListener?.('change', this.onNetworkChange);
    document.removeEventListener('visibilitychange', this.onVisibility);
    if (this.reconnectTimer) clearTimeout(this.reconnectTimer);
    this.teardownMedia();
    this.clearTimers();
    try {
      this.ws?.close(1000, 'bye');
    } catch {
      /* ignore */
    }
    this.ws = null;
    this.update({ state: 'disconnected', transport: 'none', message: undefined });
  }

  /** Sends one input event on the fastest open channel. Dropped while disconnected. */
  sendInput(e: InputEvent): void {
    if (this.dc?.readyState === 'open') {
      this.dc.send(JSON.stringify(e));
      return;
    }
    if (this.ws?.readyState === WebSocket.OPEN && this.snap.state === 'connected') this.send({ type: 'input', event: e });
  }

  selectMonitor(id: string): void {
    this.send({ type: 'select-monitor', monitorId: id });
    this.update({ monitorId: id });
  }

  setQuality(q: Quality): void {
    this.options = { ...this.options, quality: q };
    this.send({ type: 'set-quality', quality: q });
  }

  setForceRelay(forceRelay: boolean): void {
    this.options = { ...this.options, forceRelay };
    this.restartStream();
  }

  requestKeyFrame(): void {
    this.send({ type: 'request-keyframe' });
  }

  /** Controlled re-establishment of the media path (new offer), keeping the session. */
  restartStream(): void {
    if (this.ws?.readyState !== WebSocket.OPEN) return;
    this.teardownMedia();
    this.startStream();
  }

  // ------------------------------------------------------------------ socket

  private async openSocket(): Promise<void> {
    if (this.stopped) return;
    this.update({ state: this.snap.reconnectAttempt > 0 ? 'reconnecting' : 'signing-in' });
    let token: string;
    try {
      token = await this.api.tokens.get();
    } catch (e) {
      this.scheduleReconnect((e as Error).message);
      return;
    }
    if (this.stopped) return;
    this.update({ state: this.snap.reconnectAttempt > 0 ? 'reconnecting' : 'connecting' });
    const url = new URL('/ws', this.api.desktop.baseUrl);
    url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
    const ws = new WebSocket(url);
    ws.binaryType = 'arraybuffer';
    this.ws = ws;
    ws.onopen = () => {
      this.lastMessageAt = Date.now();
      ws.send(JSON.stringify({ type: 'hello', token, client: 'treecko-remote-pwa/0.1' }));
    };
    ws.onmessage = (ev) => {
      this.lastMessageAt = Date.now();
      if (typeof ev.data === 'string') this.handle(JSON.parse(ev.data) as ServerMessage);
      else this.relay?.push(ev.data as ArrayBuffer);
    };
    ws.onclose = (ev) => {
      if (this.ws !== ws) return;
      this.ws = null;
      this.teardownMedia();
      this.clearTimers();
      if (this.stopped) return;
      const decision = onClose(ev.code, ev.reason);
      if (!decision.retry) {
        this.stopped = true;
        this.update({ state: 'error', message: decision.reason, transport: 'none' });
        return;
      }
      if (decision.reauth) this.api.tokens.clear();
      this.scheduleReconnect(ev.reason || 'Connection lost.', decision.slow);
    };
    ws.onerror = () => {
      /* onclose follows and handles it */
    };
  }

  private scheduleReconnect(message: string, slow = false): void {
    if (this.stopped) return;
    const attempt = this.snap.reconnectAttempt;
    const delay = backoffDelay(attempt, slow ? 5000 : 1000, slow ? 30000 : 15000);
    this.update({ state: 'reconnecting', message: `${message} Retrying in ${Math.round(delay / 1000)} s…`, reconnectAttempt: attempt + 1, transport: 'none' });
    if (this.reconnectTimer) clearTimeout(this.reconnectTimer);
    this.reconnectTimer = setTimeout(() => void this.openSocket(), delay);
  }

  private send(msg: object): void {
    if (this.ws?.readyState === WebSocket.OPEN) this.ws.send(JSON.stringify(msg));
  }

  private handle(m: ServerMessage): void {
    switch (m.type) {
      case 'welcome':
        this.update({
          state: 'negotiating', welcome: m, monitors: m.monitors, monitorId: m.monitorId, reconnectAttempt: 0, message: undefined,
        });
        this.startTimers();
        this.startStream();
        break;
      case 'pong':
        this.update({ wsRttMs: Math.max(0, performance.now() - m.t) });
        break;
      case 'offer':
        void this.acceptOffer(m.sdp);
        break;
      case 'ice':
        if (this.pc && m.candidate) {
          this.pc.addIceCandidate({ candidate: m.candidate, sdpMid: m.sdpMid ?? '0', sdpMLineIndex: m.sdpMLineIndex ?? 0 }).catch(() => undefined);
        }
        break;
      case 'stream-state':
        if (m.transport === 'websocket' && m.state === 'connected') {
          this.update({ state: 'connected', transport: 'websocket', message: 'Video relayed over the secure WebSocket.' });
          this.scheduleUpgrade();
        }
        if (m.state === 'waiting-network') this.update({ state: 'negotiating', message: 'The PC is reconnecting to the network…' });
        if (m.state === 'failed') this.handleMediaFailure(m.reason ?? 'The video stream failed.');
        break;
      case 'network-changed':
        // The PC's network changed (for example a Wi-Fi band switch) and it has an address again.
        this.recoverMedia();
        break;
      case 'stream-info':
        this.update({ streamInfo: m.info, monitorId: m.info.monitorId });
        break;
      case 'server-stats':
        this.update({ serverStats: m.stats });
        break;
      case 'desktop-state':
        this.update({ desktopAvailable: m.available, desktopMessage: m.available ? undefined : m.message });
        break;
      case 'execution':
        this.execListeners.forEach((fn) => fn(m.execution));
        break;
      case 'monitors':
        this.update({ monitors: m.monitors, monitorId: m.monitorId });
        break;
      case 'session-ended':
        this.update({ message: m.reason });
        break;
      case 'error':
        this.update({ message: m.message });
        break;
      case 'refreshed':
      case 'input-error':
        break;
    }
  }

  // ------------------------------------------------------------------ media

  private startStream(): void {
    const transport = this.options.forceRelay || !('RTCPeerConnection' in window) ? 'websocket' : 'webrtc';
    if (transport === 'websocket') this.setupRelay();
    this.update({ state: 'negotiating', transport: 'none' });
    this.send({ type: 'start-stream', transport, monitorId: this.snap.monitorId, quality: this.options.quality, codecs: this.relayCodecs });
  }

  private setupRelay(): void {
    if (!this.canvas) return;
    if (!RelayDecoder.supported()) {
      this.update({ state: 'error', message: 'This browser cannot decode the relay stream (WebCodecs missing). Update Chrome.' });
      return;
    }
    this.relay?.close();
    this.relay = new RelayDecoder(this.canvas, () => this.requestKeyFrame());
    this.lastRelayFrames = 0;
  }

  private async acceptOffer(sdp: string): Promise<void> {
    const welcome = this.snap.welcome;
    const pc = new RTCPeerConnection({ iceServers: welcome?.iceServers ?? [], bundlePolicy: 'max-bundle' });
    this.pc = pc;
    pc.ontrack = (ev) => {
      // Ask the browser for minimum buffering: responsiveness over smoothness.
      const r = ev.receiver as RTCRtpReceiver & { jitterBufferTarget?: number; playoutDelayHint?: number };
      try {
        r.jitterBufferTarget = JITTER_BUFFER_MS;
        r.playoutDelayHint = JITTER_BUFFER_MS / 1000;
      } catch {
        /* not supported */
      }
      if (this.video) {
        this.video.srcObject = ev.streams[0] ?? new MediaStream([ev.track]);
        void this.video.play().catch(() => undefined);
      }
    };
    pc.ondatachannel = (ev) => {
      this.dc = ev.channel;
    };
    pc.onicecandidate = (ev) => {
      if (ev.candidate) this.send({ type: 'ice', candidate: ev.candidate.candidate, sdpMid: ev.candidate.sdpMid, sdpMLineIndex: ev.candidate.sdpMLineIndex });
    };
    pc.onconnectionstatechange = () => {
      if (this.pc !== pc) return;
      switch (pc.connectionState) {
        case 'connected':
          if (this.iceTimer) clearTimeout(this.iceTimer);
          this.webrtcFailures = 0;
          this.upgrading = false;
          this.upgradeAttempt = 0;
          if (this.upgradeTimer) clearTimeout(this.upgradeTimer);
          this.upgradeTimer = null;
          this.update({ state: 'connected', transport: 'webrtc', message: undefined });
          break;
        case 'failed':
          this.handleMediaFailure('WebRTC media path failed.');
          break;
        case 'disconnected':
          // Often recovers by itself (Wi-Fi ↔ mobile data switch); restart if it does not.
          setTimeout(() => {
            if (this.pc === pc && pc.connectionState === 'disconnected') this.handleMediaFailure('WebRTC connection interrupted.');
          }, 4000);
          break;
      }
    };
    try {
      await pc.setRemoteDescription({ type: 'offer', sdp });
      const answer = await pc.createAnswer();
      await pc.setLocalDescription(answer);
      this.send({ type: 'answer', sdp: answer.sdp });
    } catch (e) {
      this.handleMediaFailure('Could not negotiate WebRTC: ' + (e as Error).message);
      return;
    }
    if (this.iceTimer) clearTimeout(this.iceTimer);
    this.iceTimer = setTimeout(() => {
      if (this.pc === pc && pc.connectionState !== 'connected') {
        this.handleMediaFailure('WebRTC could not connect within 12 seconds (ICE). The phone and PC may not have a direct UDP path.');
      }
    }, ICE_TIMEOUT_MS);
  }

  /**
   * Retry WebRTC a few times with short delays (a Wi-Fi switch takes several seconds), then fall
   * back to the authenticated WebSocket relay if the agent allows it. A failed attempt to get back
   * from the relay returns to the relay straight away.
   */
  private handleMediaFailure(reason: string): void {
    if (this.stopped || this.ws?.readyState !== WebSocket.OPEN) return;
    const wasRelay = this.snap.transport === 'websocket' && !this.upgrading;
    this.teardownMedia();
    if (this.options.forceRelay || wasRelay) {
      // The relay itself failed: start over after a pause instead of giving up.
      this.update({ state: 'negotiating', transport: 'none', message: reason + ' Reconnecting…' });
      this.retryLater(3000);
      return;
    }
    if (this.upgrading) {
      this.upgrading = false;
      this.fallBackToRelay(reason);
      return;
    }
    this.webrtcFailures++;
    if (this.webrtcFailures <= WEBRTC_RETRY_MS.length) {
      const delay = WEBRTC_RETRY_MS[this.webrtcFailures - 1];
      this.update({ state: 'negotiating', transport: 'none', message: `${reason} Retrying in ${Math.round(delay / 1000)} s…` });
      this.retryLater(delay);
      return;
    }
    this.fallBackToRelay(reason);
  }

  private fallBackToRelay(reason: string): void {
    if (this.snap.welcome?.relayAllowed && RelayDecoder.supported()) {
      this.update({ state: 'negotiating', message: reason + ' Switching to the secure WebSocket relay.' });
      this.setupRelay();
      this.send({ type: 'start-stream', transport: 'websocket', monitorId: this.snap.monitorId, quality: this.options.quality, codecs: this.relayCodecs });
      return;
    }
    this.update({ state: 'error', message: reason + ' The relay is turned off on the PC; see the Tailscale/TURN setup guide.' });
  }

  private retryLater(ms: number): void {
    if (this.retryTimer) clearTimeout(this.retryTimer);
    this.retryTimer = setTimeout(() => {
      this.retryTimer = null;
      if (!this.stopped && this.ws?.readyState === WebSocket.OPEN && !this.pc && !this.relay) this.startStream();
    }, ms);
  }

  /** On the relay: try WebRTC again later; the relay is the slower, TCP-based path. */
  private scheduleUpgrade(): void {
    if (this.options.forceRelay || !('RTCPeerConnection' in window)) return;
    if (this.upgradeTimer) clearTimeout(this.upgradeTimer);
    const delay = UPGRADE_MS[this.upgradeAttempt] ?? 300_000;
    this.upgradeAttempt++;
    this.upgradeTimer = setTimeout(() => {
      this.upgradeTimer = null;
      if (this.snap.transport === 'websocket' && this.ws?.readyState === WebSocket.OPEN) this.tryWebRtcAgain();
    }, delay);
  }

  private tryWebRtcAgain(): void {
    this.upgrading = true;
    this.webrtcFailures = 0;
    this.teardownMedia();
    this.update({ state: 'negotiating', transport: 'none', message: 'Trying the direct connection again…' });
    this.send({ type: 'start-stream', transport: 'webrtc', monitorId: this.snap.monitorId, quality: this.options.quality, codecs: this.relayCodecs });
  }

  /** Either side's network changed: re-establish the media path unless WebRTC is still healthy. */
  private recoverMedia(): void {
    if (this.stopped || this.ws?.readyState !== WebSocket.OPEN) return;
    if (this.pc && this.pc.connectionState === 'connected') return;
    if (this.snap.transport === 'websocket') {
      if (!this.options.forceRelay) this.tryWebRtcAgain();
      return;
    }
    this.webrtcFailures = 0;
    this.restartStream();
  }

  private teardownMedia(): void {
    if (this.iceTimer) clearTimeout(this.iceTimer);
    this.iceTimer = null;
    if (this.retryTimer) clearTimeout(this.retryTimer);
    this.retryTimer = null;
    try {
      this.dc?.close();
    } catch {
      /* ignore */
    }
    this.dc = null;
    this.pc?.close();
    this.pc = null;
    this.relay?.close();
    this.relay = null;
    if (this.video) this.video.srcObject = null;
  }

  // ------------------------------------------------------------------ timers

  private startTimers(): void {
    this.clearTimers();
    this.timers.push(setInterval(() => {
      this.send({ type: 'ping', t: performance.now() });
      if (Date.now() - this.lastMessageAt > DEAD_MS) {
        // Half-open socket (common after switching networks): drop it and reconnect.
        try {
          this.ws?.close(4000, 'heartbeat timeout');
        } catch {
          /* ignore */
        }
      }
    }, PING_MS));
    this.timers.push(setInterval(() => void this.collectStats(), STATS_MS));
    this.timers.push(setInterval(() => void this.refreshToken(), 30_000));
  }

  private clearTimers(): void {
    this.timers.forEach(clearInterval);
    this.timers = [];
    if (this.upgradeTimer) clearTimeout(this.upgradeTimer);
    this.upgradeTimer = null;
    this.upgradeAttempt = 0;
    this.upgrading = false;
  }

  private async refreshToken(): Promise<void> {
    if (this.api.tokens.expiresAt() - Date.now() > 150_000) return;
    try {
      const t = await this.api.tokens.renew();
      this.send({ type: 'refresh', token: t.token });
    } catch {
      /* next attempt in 30 s; the agent allows a grace period */
    }
  }

  private async collectStats(): Promise<void> {
    let stats: ClientStats;
    if (this.pc && this.snap.transport === 'webrtc') {
      stats = await this.statsReader.read(this.pc, this.snap.wsRttMs);
    } else if (this.relay) {
      const now = performance.now();
      const dt = this.lastStatsAt ? (now - this.lastStatsAt) / 1000 : STATS_MS / 1000;
      const fps = (this.relay.framesDecoded - this.lastRelayFrames) / dt;
      this.lastRelayFrames = this.relay.framesDecoded;
      stats = {
        ...emptyStats, transport: 'websocket', fps, width: this.relay.width, height: this.relay.height, rttMs: this.snap.wsRttMs,
        framesDropped: this.relay.framesDropped, codec: this.snap.streamInfo?.codec ?? '', candidateType: 'relay (WebSocket)',
        receivedKbps: this.snap.serverStats?.sentKbps ?? 0,
      };
    } else return;
    this.lastStatsAt = performance.now();
    this.update({ stats });
    this.send({
      type: 'stats', rttMs: stats.rttMs, lossFraction: stats.lossFraction, receivedKbps: stats.receivedKbps,
      decodedFps: stats.fps, availableKbps: stats.availableKbps,
    });
  }

  private onNetworkChange = (): void => {
    // Wi-Fi ↔ mobile data: the old socket may be half-open and ICE paths are stale.
    if (this.stopped) return;
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) {
      if (this.reconnectTimer) clearTimeout(this.reconnectTimer);
      void this.openSocket();
    } else {
      setTimeout(() => this.recoverMedia(), 1500);
    }
  };

  private onVisibility = (): void => {
    if (document.visibilityState === 'hidden') this.sendInput({ t: 'release-all' });
    else if (!this.stopped && (!this.ws || this.ws.readyState !== WebSocket.OPEN)) this.onNetworkChange();
    else this.requestKeyFrame();
  };

  private update(p: Partial<ConnSnapshot>): void {
    this.snap = { ...this.snap, ...p };
    this.listeners.forEach((fn) => fn(this.snap));
  }
}
