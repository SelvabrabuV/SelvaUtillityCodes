# Development, testing, and packaging

## Prerequisites

- Windows 10 or 11 signed in to a desktop session (capture and input need one).
- .NET SDK 10. A per-user install in `%LOCALAPPDATA%\Microsoft\dotnet` also works; the scripts add it to `PATH`.
- Node.js 22 or later.
- Chrome or Edge, for the browser end-to-end test.

## Local development loop

```
cd tools/multi/treecko-remote

# Terminal 1: the agent (tray UI, API on 127.0.0.1:47800, serves mobile/dist)
powershell -File desktop/scripts/run-dev.ps1

# Terminal 2: hot-reload phone UI on http://localhost:5173 (proxies /api and /ws to the agent)
cd mobile
npm install
npm run dev
```

`localhost` counts as a secure context, so WebCrypto, WebCodecs, and the service worker work without HTTPS. In Chrome DevTools, enable device emulation with touch to try the gestures. Pairing shows the approval dialog from the tray.

Other options:

- `run-dev.ps1 -Headless` runs without the tray. Pairing needs the tray, so pair once first.
- `TreeckoRemote.Agent.exe --probe` prints the monitors and encoder support.
- Debug builds only: `--dev-auto-approve-pairing` approves pairing automatically, for automated tests. It is compiled out of Release builds; never use it on a reachable PC.

## Tests

```
powershell -File desktop/scripts/test.ps1          # all .NET tests + mobile typecheck + mobile tests
powershell -File desktop/scripts/test.ps1 -E2E     # plus the real-browser end-to-end check
```

| Suite | Where | What it covers |
| --- | --- | --- |
| Core unit | `desktop/tests/.../Core` | Coordinate mapping (negative origins, DPI, round trip), input validation and rate limiting, held-input release, Ctrl+Alt+Del block, pairing, ECDSA challenge-response, replay, expiry, revocation, DPAPI secrets, sessions (single controller, replacement, heartbeat timeout, token expiry, remote access switch), stream sizing, adaptive bitrate, SPS/PPS insertion, YUV conversion, action schema, safety policy, prompt-injection detector, local planner, execution engine (success, invalid, policy, timeout, cancel, retry, recovery, provider failure, AI off, confirmation, planning switch, screenshot consent, max steps, locked desktop, restart without replay), Treecko HMAC and service |
| Agent integration | `desktop/tests/.../Agent` | Real ASP.NET Core server in memory: health and security headers, full pairing → sign-in → API, 401s, WebSocket session and input, bad token 4401, busy 4409, same-device replacement, input released on disconnect, revocation ends the session, WebRTC offer contents, relay switch, AI command with live progress over the WebSocket, write-only API keys, Treecko submit/status/SSE/replay/cancel |
| WebRTC loopback | `Agent/WebRtcLoopbackTests` | Agent peer ↔ independent SIPSorcery peer over UDP: offer/answer, ICE, DTLS, data channel input, H.264 and VP8 frames reassembled |
| Windows hardware | `Windows/WindowsHardwareTests` | Real monitor enumeration, Desktop Duplication and GDI capture, capturer release and re-create, hardware and software H.264 (IDR + SPS/PPS, forced key frames), VP8, a 720p capture → encode pipeline. These are skipped when there is no interactive desktop |
| Mobile unit | `mobile/src/**/*.test.ts` (Vitest) | Viewport letterbox/zoom/pan/rotation, gestures (tap, double tap, long press, drag, two-finger scroll, pinch, pan, touchpad mode, cancellation), keyboard diffing (autocorrect, emoji), sticky modifiers, hardware keys, backoff and close codes |
| Browser e2e | `desktop/tests/e2e/browser-e2e.mjs` | Real agent + headless Chrome at phone size: pairing, live WebRTC video with mDNS ICE, 480p picture content, landscape layout, WebSocket relay with WebCodecs, UI panels. It sends no input to the desktop |

The first run of the WebRTC tests may trigger a Windows Firewall prompt for `TreeckoRemote.Tests`. The tests only use loopback, so you can choose Cancel.

## Production build and packaging

```
powershell -File desktop/scripts/publish.ps1
```

This produces `desktop/artifacts/TreeckoRemote-win-x64/`: a self-contained .NET 10 build (no runtime install needed), the native libvpx DLL, and the phone app in `wwwroot/`. The folder is about 230 MB. Copy the folder anywhere and run `TreeckoRemote.Agent.exe`.

To start it at sign-in, use tray → Settings → `StartWithWindows`. This writes `HKCU\...\Run`.

The executable is not code-signed. SmartScreen may warn on first run; sign it with your certificate if you distribute it.

There is no MSI installer. If you want one, wrap the publish folder with WiX or MSIX packaging; nothing in the app requires an installer.

## Android PWA installation

1. Phone: Tailscale on, open `https://<pc>.<tailnet>.ts.net/` in Chrome.
2. Pair, then Chrome menu → **Install app**.
3. The installed app runs standalone. The manifest uses `orientation: any`, a dark theme, and maskable icons.
4. Updating the agent updates the app. The service worker fetches pages network-first and caches hashed assets.

## Project layout and conventions

- Core logic goes in `TreeckoRemote.Core` (no Windows APIs) with unit tests. Win32/DXGI/Media Foundation code goes in `TreeckoRemote.Windows`, and the composition, server, and UI in `TreeckoRemote.Agent`.
- Wire changes must update `Core` contracts, `mobile/src/contracts/protocol.ts`, and `docs/protocol.md` together.
- Never log secrets, tokens, typed text, or screenshots.
