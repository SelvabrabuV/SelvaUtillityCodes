# Architecture

```
 Android phone (Chrome PWA)                         Windows PC (TreeckoRemote.Agent.exe, one process)
 ┌──────────────────────────┐   HTTPS + WSS          ┌─────────────────────────────────────────────────────┐
 │ ConnectPage / pairing    │ ── Tailscale Serve ──▶ │ Kestrel 127.0.0.1:47800                              │
 │ RemoteConnection         │   (tailnet only)       │  /api/pairing, /api/auth/*   (public, rate-limited)  │
 │  - signaling, heartbeat  │                        │  /api/*                      (bearer session token)  │
 │  - token refresh         │                        │  /api/treecko/v1/*           (HMAC, off by default)  │
 │  - reconnect + backoff   │                        │  /ws  RemoteSessionHandler   (hello → session)       │
 │ RemoteSurface            │                        │  /    PWA files (wwwroot)                            │
 │  - GestureRecognizer     │   WebRTC (UDP, DTLS)   │                                                      │
 │  - viewport mapping      │ ◀═══ H.264/VP8 video ═ │ VideoStreamer: capture → scale/NV12 → encode         │
 │ KeyboardBar              │ ═══ "input" channel ══▶│ InputController → SendInputInjector                   │
 │ AiPanel / History        │                        │ ExecutionEngine → WindowsDesktopAutomation           │
 └──────────────────────────┘                        │ SessionManager, AuthService, PairingService          │
                                                     │ Tray (NotifyIcon, pairing/confirm dialogs, banner)   │
                                                     └─────────────────────────────────────────────────────┘
```

## Components (spec letters in brackets)

| Component | Code | Notes |
| --- | --- | --- |
| Windows agent [A] | `desktop/src/TreeckoRemote.Agent`, `TreeckoRemote.Windows` | Capture, encoding, input, sessions, AI execution, tray |
| Mobile web app [B] | `mobile/` | React PWA, no UI library |
| Connection manager [C] | `Core/Security`, `Core/Sessions`, `Agent/Server`, `mobile/src/streaming/connection.ts` | Pairing, auth, signaling, reconnection |
| AI execution engine [D] | `Core/Ai` | Planner → validation → policy → confirmation → execute → verify |
| Treecko adapter [E] | `Core/Treecko`, `/api/treecko/v1` | HMAC-authenticated, same engine and policy |

`TreeckoRemote.Core` has no Windows dependencies, so all security, mapping, AI, and adapter logic is unit tested without a desktop. `TreeckoRemote.Windows` holds the Win32/DXGI/Media Foundation code. The agent wires them together in `AgentHost`.

## Video path

1. **Capture.** `DesktopDuplicationCapturer` (DXGI) opens the output that matches the monitor's device name, on the GPU that owns it. On a hybrid GPU laptop that can be the integrated GPU. It copies each new frame to a staging texture, composites the pointer shape, and rotates the image for rotated outputs. `DXGI_ERROR_ACCESS_LOST` (mode change, desktop switch) recreates the capturer. Access denied (secure desktop) reports "desktop unavailable" and releases input. `GdiCapturer` is the fallback.
2. **Convert.** `FrameConverter` scales with bilinear filtering and converts BGRA to NV12 (H.264) or I420 (VP8) in one parallel pass. Sizes come from `StreamTiers.Fit`: aspect preserved, width a multiple of 16, height even.
3. **Encode.** `MediaFoundationH264Encoder` tries hardware MFTs (async model) and then the Microsoft software MFT. Both run in low-latency CBR Baseline mode with no B-frames and an IDR every ~4 s, plus key frames on demand. `ParameterSetCache` puts SPS/PPS in front of every IDR. `Vp8Encoder` (libvpx) is used when the browser does not take H.264.
4. **Send.** `WebRtcPeer.SendVideo` sends RTP through SIPSorcery. With the relay, `WsOutbox` sends 12-byte-header binary frames. When the link is behind, it drops frames until the next key frame instead of queueing them.

Latency rules: only the newest image is encoded, and Desktop Duplication coalesces any frames that were not picked up. The sink never queues more than two frames. Input never goes through the video thread. With a static screen, about one frame per second keeps the decoder and stats alive.

**Adaptive quality.** The phone reports RTT, loss, received rate, decoded fps, and available bandwidth every 2 s. `AdaptiveBitrateController` cuts the bitrate by 25–50% on loss above 5%, RTT above 500 ms, or a saturated link, and drops a tier in Auto mode. It raises the bitrate by about 15% after 8 s of good samples. Bandwidth estimates are ignored while the stream is app-limited (a static screen).

## Input path

Touch → `GestureRecognizer` → `RemoteSurface` → viewport mapping (letterbox, zoom, pan) → normalized 0..1 coordinates within the streamed monitor → data channel (or WebSocket) → `InputController`: validate, rate-limit at 400/s with an 800 burst, track held keys and buttons → `CoordinateMapper` → `SendInputInjector`: `MOUSEEVENTF_VIRTUALDESK` absolute 0..65535 over the virtual desktop, `KEYEVENTF_UNICODE` for text.

The agent runs Per-Monitor-V2 DPI aware (manifest plus a runtime call), so monitor bounds, capture, and SendInput all use physical pixels. Monitors with negative origins and mixed DPI need no special cases.

## Connection lifecycle

1. The phone gets a token: `POST /api/auth/challenge`, signs the challenge with its device key, then `POST /api/auth/token`.
2. It opens `/ws` and sends `hello` with the token. The agent answers `welcome` with the monitors, codecs, and ICE servers.
3. The phone sends `start-stream`. The agent creates the offer (video track plus "input" data channel). The phone answers, and candidates trickle both ways.
4. If ICE does not connect within 12 s, the phone retries once with a new offer. If that fails, it switches to the WebSocket relay, when the agent allows the relay.
5. The phone pings every 3 s. The agent ends the session after 20 s of silence. The phone drops a half-open socket after 10 s.
6. Tokens last 10 minutes. The phone renews from 2.5 minutes before expiry and sends `refresh`. The agent ends a session whose token expired more than 30 s ago.
7. Reconnects use exponential backoff with jitter. A reconnect from the same device replaces its old session, so there are never two active sessions. A network change triggers an immediate reconnect or stream restart.

ICE restart in place is not used. Recovery is a controlled re-negotiation (a new offer on the same authenticated session), which SIPSorcery supports reliably.
