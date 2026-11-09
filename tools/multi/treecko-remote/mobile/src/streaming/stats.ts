/** Connection statistics shown on the phone and reported to the agent for adaptive quality. */
export interface ClientStats {
  transport: 'webrtc' | 'websocket' | 'none';
  fps: number;
  width: number;
  height: number;
  receivedKbps: number;
  rttMs: number;
  lossFraction: number;
  jitterMs: number;
  availableKbps: number;
  candidateType: string;
  framesDropped: number;
  codec: string;
}

export const emptyStats: ClientStats = {
  transport: 'none', fps: 0, width: 0, height: 0, receivedKbps: 0, rttMs: 0, lossFraction: 0,
  jitterMs: 0, availableKbps: 0, candidateType: '', framesDropped: 0, codec: '',
};

interface Prev {
  bytes: number;
  received: number;
  lost: number;
  frames: number;
  t: number;
}

/** Reads RTCPeerConnection.getStats() and turns cumulative counters into rates. */
export class WebRtcStatsReader {
  private prev: Prev | null = null;

  async read(pc: RTCPeerConnection, wsRttMs: number): Promise<ClientStats> {
    const report = await pc.getStats();
    let inbound: Record<string, number | string> | null = null;
    let pair: Record<string, number | string | boolean> | null = null;
    const byId = new Map<string, Record<string, unknown>>();
    report.forEach((s: Record<string, unknown>) => {
      byId.set(s.id as string, s);
      if (s.type === 'inbound-rtp' && s.kind === 'video') inbound = s as Record<string, number | string>;
      if (s.type === 'candidate-pair' && (s.nominated || s.selected) && s.state === 'succeeded') pair = s as Record<string, number | string | boolean>;
    });
    const now = performance.now();
    const st: ClientStats = { ...emptyStats, transport: 'webrtc' };
    const ib = inbound as Record<string, number | string> | null;
    if (ib) {
      const bytes = Number(ib.bytesReceived ?? 0);
      const received = Number(ib.packetsReceived ?? 0);
      const lost = Number(ib.packetsLost ?? 0);
      const frames = Number(ib.framesDecoded ?? 0);
      st.width = Number(ib.frameWidth ?? 0);
      st.height = Number(ib.frameHeight ?? 0);
      st.jitterMs = Number(ib.jitter ?? 0) * 1000;
      st.framesDropped = Number(ib.framesDropped ?? 0);
      const codec = byId.get(String(ib.codecId ?? ''));
      st.codec = String(codec?.mimeType ?? '').replace('video/', '');
      if (this.prev) {
        const dt = (now - this.prev.t) / 1000;
        if (dt > 0) {
          st.receivedKbps = ((bytes - this.prev.bytes) * 8) / 1000 / dt;
          st.fps = (frames - this.prev.frames) / dt;
          const dRecv = received - this.prev.received;
          const dLost = Math.max(0, lost - this.prev.lost);
          st.lossFraction = dRecv + dLost > 0 ? dLost / (dRecv + dLost) : 0;
        }
      }
      this.prev = { bytes, received, lost, frames, t: now };
    }
    const p = pair as Record<string, number | string | boolean> | null;
    if (p) {
      st.rttMs = Number(p.currentRoundTripTime ?? 0) * 1000 || wsRttMs;
      st.availableKbps = Number(p.availableIncomingBitrate ?? 0) / 1000;
      const local = byId.get(String(p.localCandidateId ?? ''));
      const remote = byId.get(String(p.remoteCandidateId ?? ''));
      st.candidateType = `${local?.candidateType ?? '?'} → ${remote?.candidateType ?? '?'}`;
    } else {
      st.rttMs = wsRttMs;
    }
    return st;
  }
}
