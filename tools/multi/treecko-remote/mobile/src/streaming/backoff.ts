/** Exponential backoff with full jitter, capped. attempt starts at 0. */
export function backoffDelay(attempt: number, baseMs = 1000, maxMs = 15000, random: () => number = Math.random): number {
  const ceiling = Math.min(maxMs, baseMs * 2 ** Math.max(0, attempt));
  // Never below half the ceiling so reconnects do not hammer the agent, never above the cap.
  return Math.round(ceiling / 2 + random() * (ceiling / 2));
}

/** Close codes the agent uses; see RemoteSessionHandler. */
export const CloseCodes = {
  BadRequest: 4400,
  Unauthorized: 4401,
  Forbidden: 4403,
  Busy: 4409,
} as const;

export type ReconnectDecision = { retry: false; reason: string } | { retry: true; reauth: boolean; slow: boolean };

/** Decides what to do after the WebSocket closes. */
export function onClose(code: number, reason: string): ReconnectDecision {
  switch (code) {
    case CloseCodes.Unauthorized:
      return { retry: true, reauth: true, slow: false };
    case CloseCodes.Forbidden:
      return { retry: false, reason: reason || 'Remote access is turned off on the PC.' };
    case CloseCodes.Busy:
      return { retry: true, reauth: false, slow: true };
    case CloseCodes.BadRequest:
      return { retry: false, reason: reason || 'Protocol error.' };
    default:
      return { retry: true, reauth: false, slow: false };
  }
}
