/**
 * Wire contract between the phone and the Windows agent. Mirrors the C# types in
 * desktop/src/TreeckoRemote.Core (InputEvent, MonitorInfo, ExecutionSnapshot) and the
 * message table in docs/protocol.md. Keep the three in sync.
 */

export interface MonitorInfo {
  id: string;
  name: string;
  left: number;
  top: number;
  width: number;
  height: number;
  scale: number;
  isPrimary: boolean;
}

/** One input event. Coordinates are 0..1 within the selected monitor. */
export type InputEvent =
  | { t: 'mm'; x: number; y: number }
  | { t: 'mr'; dx: number; dy: number }
  | { t: 'md'; b: MouseButton; x?: number; y?: number }
  | { t: 'mu'; b: MouseButton; x?: number; y?: number }
  | { t: 'click'; b: MouseButton; n: 1 | 2 | 3; x?: number; y?: number }
  | { t: 'wheel'; dx: number; dy: number }
  | { t: 'text'; s: string }
  | { t: 'key'; k: string; a: 'down' | 'up' | 'press' }
  | { t: 'combo'; keys: string[] }
  | { t: 'release-all' };

export type MouseButton = 'left' | 'right' | 'middle';

export type Quality = 'dataSaver' | 'balanced' | 'high' | 'auto';

export interface StreamInfo {
  monitorId: string;
  width: number;
  height: number;
  fps: number;
  kbps: number;
  codec: string;
  encoder: string;
  captureMethod: string;
  tier: string;
  quality: string;
}

export interface Welcome {
  type: 'welcome';
  sessionId: string;
  deviceId: string;
  desktopId: string;
  desktopName: string;
  tokenExpiresAt: string;
  monitors: MonitorInfo[];
  monitorId: string;
  codecs: { h264: boolean; vp8: boolean; h264Encoder?: string };
  relayAllowed: boolean;
  defaultQuality: string;
  ai: { enabled: boolean; provider: string };
  iceServers: { urls: string; username?: string; credential?: string }[];
}

export interface ServerStats {
  transport: string;
  webrtcState?: string;
  info?: StreamInfo;
  captureFps: number;
  encodedFps: number;
  encodeMs: number;
  sentKbps: number;
  keyFrames: number;
  relayDropped: number;
  state: string;
  inputAccepted: number;
  inputRejected: number;
  quality?: string;
}

export type ExecutionState =
  | 'CREATED' | 'PLANNING' | 'AWAITING_CONFIRMATION' | 'RUNNING' | 'VERIFYING' | 'RETRYING' | 'COMPLETED' | 'FAILED' | 'CANCELLED';

export type StepState = 'PENDING' | 'RUNNING' | 'VERIFYING' | 'RETRYING' | 'SUCCEEDED' | 'FAILED' | 'SKIPPED' | 'CANCELLED';

export interface StepSnapshot {
  index: number;
  actionId: string;
  actionType: string;
  summary: string;
  state: StepState;
  attempts: number;
  error?: string;
  verified?: boolean;
  verificationNote?: string;
  output?: string;
  durationMs?: number;
}

export interface ExecutionSnapshot {
  id: string;
  source: string;
  instruction: string;
  state: ExecutionState;
  provider?: string;
  reply?: string;
  error?: string;
  errorKind?: string;
  confirmationReasons: string[];
  steps: StepSnapshot[];
  createdAt: string;
  updatedAt: string;
}

export const TERMINAL_STATES: ExecutionState[] = ['COMPLETED', 'FAILED', 'CANCELLED'];

export interface AiSettings {
  enabled: boolean;
  planningEnabled: boolean;
  autoExecute: boolean;
  recoveryEnabled: boolean;
  provider: 'local' | 'openai' | 'anthropic' | 'gemini' | 'treecko';
  model?: string | null;
  treeckoPlannerUrl?: string | null;
  maxSteps: number;
  maxDurationSeconds: number;
  requestTimeoutSeconds: number;
  stepTimeoutSeconds: number;
  maxRetriesPerStep: number;
  maxPlanningRounds: number;
  screenshotsEnabled: boolean;
  sendScreenshotsToExternalProvider: boolean;
  confirmationPolicy: 'always' | 'sensitiveOnly';
}

export interface AiView {
  settings: AiSettings;
  keys: Record<string, boolean>;
  allowedApplications: { id: string; displayName: string }[];
  defaultModels: Record<string, string>;
}

/** Messages the agent sends on the WebSocket. */
export type ServerMessage =
  | Welcome
  | { type: 'pong'; t: number; serverTime: number }
  | { type: 'offer'; sdp: string }
  | { type: 'ice'; candidate: string; sdpMid?: string; sdpMLineIndex?: number }
  | { type: 'stream-state'; state: string; transport?: string; codec?: string; reason?: string }
  | { type: 'network-changed' }
  | { type: 'stream-info'; info: StreamInfo }
  | { type: 'server-stats'; stats: ServerStats }
  | { type: 'desktop-state'; available: boolean; message: string }
  | { type: 'execution'; execution: ExecutionSnapshot }
  | { type: 'monitors'; monitors: MonitorInfo[]; monitorId: string }
  | { type: 'refreshed'; tokenExpiresAt: string }
  | { type: 'session-ended'; reason: string }
  | { type: 'input-error'; status: string; message?: string }
  | { type: 'error'; code: number; message: string };

/** Binary relay frame header (see RemoteSessionHandler.Pack). */
export const RELAY_HEADER_BYTES = 12;
export const RELAY_CODEC_H264 = 1;
export const RELAY_CODEC_VP8 = 2;
