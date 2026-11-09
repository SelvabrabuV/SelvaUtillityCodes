# Protocol

All JSON is camelCase. Execution and step states are UPPER_SNAKE_CASE strings. The C# types are in `desktop/src/TreeckoRemote.Core` and the TypeScript types in `mobile/src/contracts/protocol.ts`. Keep both in sync with this file.

## HTTP

| Method | Path | Auth | Body → Response |
| --- | --- | --- | --- |
| GET | `/api/health` | none | → `{name, version, desktopId, desktopName, remoteAccessEnabled, sessionActive}` |
| POST | `/api/pairing` | none, 10/min | `{deviceName, publicKey}` (base64 SPKI, ECDSA P-256) → `{requestId, code, expiresAt, desktopName}` |
| GET | `/api/pairing/{requestId}` | none | → `{status: pending\|approved\|rejected\|expired, deviceId?, desktopId, desktopName}` |
| POST | `/api/auth/challenge` | none, 30/min | `{deviceId}` → `{challengeId, nonce, expiresAt}` (60 s, single use) |
| POST | `/api/auth/token` | none, 30/min | `{deviceId, challengeId, signature}` → `{token, expiresAt}` (10 min) |
| GET | `/api/monitors` | Bearer | → `MonitorInfo[]` |
| GET | `/api/session` | Bearer | → this device and the active session |
| DELETE | `/api/devices/self` | Bearer | revokes the calling device |
| GET | `/api/diagnostics` | Bearer | → agent state, encoders, stream stats, recent audit |
| GET/PUT | `/api/ai/settings` | Bearer | `AiSettings` ↔ `{settings, keys: {provider: bool}, allowedApplications, defaultModels}` |
| PUT/DELETE | `/api/ai/keys/{provider}` | Bearer | `{apiKey}`. Write-only; no endpoint returns a key |
| POST | `/api/ai/commands` | Bearer | `{instruction, requireConfirmation?}` → 202 `ExecutionSnapshot`, 409 if AI is off or busy |
| GET | `/api/executions?limit=` | Bearer | → `ExecutionSnapshot[]` |
| GET | `/api/executions/{id}` | Bearer | → `ExecutionSnapshot` |
| POST | `/api/executions/{id}/confirm` | Bearer | `{approve: bool}` |
| POST | `/api/executions/{id}/cancel` | Bearer | |

The Treecko endpoints are in [treecko-integration.md](treecko-integration.md).

**Signature payload** (must match `AuthService.BuildPayload`): `treecko-remote-auth-v1|{deviceId}|{challengeId}|{nonce}`, ECDSA P-256 with SHA-256. The signature is IEEE P1363 (r‖s, what WebCrypto produces); DER is also accepted.

## WebSocket `/ws`

The first client message must be `{"type":"hello","token":"…"}` within 10 s. Close codes:

| Code | Meaning |
| --- | --- |
| 4400 | Bad request |
| 4401 | Token invalid or expired. Sign in again |
| 4403 | Remote access is off |
| 4409 | Another device is in control |

Client → agent:

| type | fields |
| --- | --- |
| `hello` | `token` |
| `ping` | `t` (echoed in `pong`) |
| `refresh` | `token` (new token for the same device) |
| `start-stream` | `transport: webrtc\|websocket`, `monitorId?`, `quality?: dataSaver\|balanced\|high\|auto`, `codecs?: ["h264","vp8"]` (relay decoders) |
| `stop-stream` | |
| `answer` | `sdp` |
| `ice` | `candidate`, `sdpMid`, `sdpMLineIndex` |
| `select-monitor` | `monitorId` |
| `set-quality` | `quality` |
| `request-keyframe` | |
| `stats` | `rttMs, lossFraction, receivedKbps, decodedFps, availableKbps` |
| `input` | `event: InputEvent` (relay path; normally input uses the data channel) |
| `list-monitors` | |

Agent → client: `welcome`, `pong`, `offer`, `ice`, `stream-state {state, transport, codec, reason}`, `stream-info {info}`, `server-stats {stats}`, `desktop-state {available, message}`, `execution {execution}`, `monitors`, `refreshed`, `session-ended {reason}`, `input-error`, `error {code, message}`.

**Binary relay frames**, agent → client: `[0]=1` version, `[1]` codec (1=H.264 Annex B, 2=VP8), `[2]` flags (bit 0 = key frame), `[3]` reserved, `[4..11]` int64 LE timestamp µs, then the payload.

## Input events

Sent as JSON on the WebRTC data channel `input` (ordered, reliable), or inside the `input` WebSocket message.

| t | fields | effect |
| --- | --- | --- |
| `mm` | `x, y` (0..1 of the monitor) | move pointer |
| `mr` | `dx, dy` (pixels, ±5000) | relative move (touchpad mode) |
| `md` / `mu` | `b: left\|right\|middle`, `x?, y?` | button down / up |
| `click` | `b, n: 1-3, x?, y?` | click(s); omit x/y to click at the cursor |
| `wheel` | `dx, dy` (notches, fractional ok, ±50; +dy scrolls up) | wheel |
| `text` | `s` (≤ 1000 chars; `\n` → Enter, `\t` → Tab) | Unicode typing |
| `key` | `k` (KeyMap name), `a: down\|up\|press` | one key |
| `combo` | `keys` (1–5, modifiers first) | shortcut; Ctrl+Alt+Del is refused |
| `release-all` | | release every held key and button |

Key names follow the browser's `KeyboardEvent.key` values: `Enter`, `Backspace`, `Tab`, `Escape`, `ArrowUp`, `Delete`, `Home`, `PageUp`, `F1`–`F24`, `Control`, `Alt`, `Shift`, `Meta`/`Win`, letters, digits, and US punctuation. See `KeyMap.cs`.

## AI actions

An `ActionCatalog` entry has `{id, type, parameters}`. Unknown types or parameters are rejected. The allowed types are `capture_screen`, `analyze_screen`, `list_monitors`, `select_monitor`, `list_windows`, `focus_window`, `window_state`, `launch_allowed_application`, `mouse_move`, `mouse_click`, `mouse_double_click`, `mouse_right_click`, `mouse_drag`, `scroll`, `type_text`, `press_key`, `press_key_combination`, `find_element`, `click_element`, `wait`, and `get_screen_resolution`. The full parameter schema is in `DesktopActions.cs` and is also embedded in the planner prompt.
