# Treecko integration

The adapter lets your Treecko assistant ask the PC to do things. Treecko gets no extra power: every request goes through the same validation, safety policy, confirmation, and verification as a phone request. The adapter does not depend on Treecko's code. It is a small signed HTTP API that Treecko (or anything else) can call.

## Enable

1. Tray → **Settings** → Treecko → `Enabled = true`.
2. In the same window, click **New Treecko secret…**. The secret is copied to the clipboard once and stored with DPAPI. Put it in Treecko's configuration.
3. Treecko calls the agent through the same Tailscale address: `https://<pc>.<tailnet>.ts.net/api/treecko/v1/…`.

`AllowUnconfirmed` is false by default. While it is false, every Treecko request waits for approval in a tray dialog on the PC or in the phone's AI panel, even when `requireConfirmation` is false.

## Contract

```ts
interface TreeckoDesktopRequest {
  requestId: string;            // 1-64 chars [A-Za-z0-9._:-], idempotency key
  desktopId: string;            // GET /api/health → desktopId
  instruction: string;          // required for mode "ai"
  mode: "manual" | "ai";        // manual = run `actions` as given (no LLM); ai = plan with the configured provider
  requireConfirmation: boolean;
  actions?: { id?: string; type: string; parameters: Record<string, unknown> }[]; // manual mode, ≤ 20
}

interface TreeckoRequestStatus {
  requestId: string;
  executionId: string;
  state: "CREATED" | "PLANNING" | "AWAITING_CONFIRMATION" | "RUNNING" | "VERIFYING" | "RETRYING" | "COMPLETED" | "FAILED" | "CANCELLED";
  reply?: string;
  error?: string;
  errorKind?: string;
  confirmationReasons: string[];
  steps: { index: number; type: string; state: string; summary: string; error?: string; verified?: boolean }[];
  createdAt: string;
  updatedAt: string;
}
```

Results are sanitized: typed text is replaced by "text entered (redacted)", window lists and screen descriptions by their lengths, and no screenshots are included.

| Method | Path | Response |
| --- | --- | --- |
| POST | `/api/treecko/v1/requests` | 202 `TreeckoRequestStatus`; 400 invalid; 404 wrong desktopId; 409 another execution is running |
| GET | `/api/treecko/v1/requests/{requestId}` | 200 status; 404 |
| POST | `/api/treecko/v1/requests/{requestId}/cancel` | 202; 409 if not running |
| GET | `/api/treecko/v1/requests/{requestId}/events` | `text/event-stream`: `event: status` per change, `: keep-alive` every 15 s, ends after a final state |

All endpoints return 404 while the adapter is disabled.

## Signing (every request)

```
X-Treecko-Timestamp: <unix seconds>            ±5 minutes
X-Treecko-Nonce:     <16-64 random chars>      single use
X-Treecko-Signature: base64(HMAC-SHA256(secret, canonical))

canonical = METHOD + "\n" + PATH_AND_QUERY + "\n" + TIMESTAMP + "\n" + NONCE + "\n" + hex(sha256(body))
```

A failed signature returns 401 and is audited. A reused nonce or an out-of-window timestamp also returns 401.

## Example

[examples/treecko-client.mjs](examples/treecko-client.mjs) is a dependency-free Node 18+ client that submits a request, follows the SSE progress, and prints the result:

```
set TREECKO_URL=https://pc.tailnet.ts.net
set TREECKO_SECRET=<secret from the tray>
node docs/examples/treecko-client.mjs "Open Notepad and write Hello from Treecko"
node docs/examples/treecko-client.mjs --manual
```

To use Treecko as the AI **planner** instead (the agent asks Treecko for plans), set the AI provider to `treecko` and `TreeckoPlannerUrl` to your endpoint. See [ai.md](ai.md#providers).
