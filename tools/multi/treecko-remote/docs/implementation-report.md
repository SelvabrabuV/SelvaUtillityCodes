# Implementation report

State as of 2026-11-10, branch `feature/treecko-remote`.

## What was built

| Stage | Built |
| --- | --- |
| A – MVP | Windows agent (ASP.NET Core + WinForms tray). Pairing approved on the PC. ECDSA device keys with challenge-response sign-in. Short-lived tokens. Single-controller sessions with heartbeats. Desktop Duplication capture (GDI fallback) with the cursor. SendInput mouse/keyboard (Unicode text, shortcuts, held-key release). React PWA with pairing, viewer, keyboard bar, and touch control. Tailscale Serve script and guide |
| B – Version 2 | WebRTC streaming (SIPSorcery: agent offers H.264 + VP8 and an input data channel). Hardware H.264 through Media Foundation, with software H.264 and libvpx VP8 fallbacks. Quality tiers 480p/720p/1080p/Auto with adaptive bitrate from client stats. Frame dropping and key frames on demand (RTCP PLI and client request). Full gesture set (tap, double tap, long press, drag, two-finger scroll, pinch, pan, touchpad mode). Multi-monitor selection with negative origins and mixed DPI. Reconnection with backoff, half-open detection, network-change handling, and controlled WebRTC re-negotiation. WebSocket + WebCodecs relay fallback. Stats overlay and diagnostics |
| C – Version 5 | Execution engine with all nine states, ordered steps, step and overall timeouts, bounded idempotent-only retries, recovery replanning, cancellation, and SQLite history. A restart never replays. Strict action schema with 21 action types. Safety policy (allowlists, restricted windows, confirmation rules). Prompt-injection detection with fenced untrusted screen data. Screenshot consent. Providers: offline rules, Claude (official Anthropic C# SDK, `claude-opus-5-5`), OpenAI, Gemini, Treecko. UI Automation for element find/invoke and typing verification. AI panel with approve/reject/stop and a history page. Treecko adapter: HMAC-signed REST, idempotent submit, status, cancel, SSE progress, sanitized results, plus an example client |

## What was tested, and how

All the results below come from runs on the development PC: Windows 11, AMD Radeon integrated GPU plus NVIDIA GTX 1650 Ti, two monitors, one at origin (-1920, -103). Run `desktop/scripts/test.ps1 -E2E` to repeat them.

| Area | Result |
| --- | --- |
| .NET suite | **175 / 175 pass**: unit, server integration, WebRTC loopback, and Windows hardware tests |
| Mobile suite | **45 / 45 pass** (Vitest), plus `tsc` typecheck clean and a production build |
| Real capture | Desktop Duplication captured the real desktop, and GDI too. Capturers released and re-created 5 times |
| Real encoders | AMD hardware H.264 MFT and the Microsoft software H.264 MFT: IDR with SPS/PPS, forced key frames. VP8 via libvpx |
| Pipeline speed | Capture → 720p NV12 → hardware encode: about 26 ms per frame (Debug), about 8 ms encode in the agent |
| Real WebRTC | Agent peer ↔ independent SIPSorcery peer over loopback UDP: ICE, DTLS-SRTP, data-channel input, and ≥ 10 reassembled frames each for **H.264 and VP8** |
| Real browser e2e | The published agent logic plus headless **Chrome** at Android phone size: pairing, live 1280×720 H.264 WebRTC video of this desktop with **Chrome's mDNS-hidden candidates** (connected as `prflx → host`), a 480p picture verified to have real content, the landscape layout, the WebSocket relay decoding 1280×720 with WebCodecs, the AI and keyboard panels |
| Release package | `publish.ps1` builds a self-contained Release build; `--probe` lists both monitors and finds the AMD hardware H.264 encoder |
| Treecko example | The example client signed and submitted against a live agent and streamed progress to `AWAITING_CONFIRMATION`. A wrong secret was rejected |
| Android APK | `build-apk.ps1` built a signed release APK (`com.treeckoremote.app` 0.1.0, minSdk 29, targetSdk 36), and `apksigner verify` passed. On an Android 11 emulator, it installed, the setup screen rendered, and it loaded the agent page through `adb reverse`. That emulator image has WebView 83, which cannot run the ES2022 bundle, so the app now shows the "update WebView" screen there (verified). Pairing and video inside the APK's WebView were **not** run, because no emulator image with a current WebView was installed |
| Same-Wi-Fi mode | Tests on real Kestrel HTTPS (Windows TLS, ECDSA certificate): a pinned client gets the API and a `wss://` WebSocket, a wrong pin is refused, and switching the mode off refuses HTTPS while the local port keeps working. The certificate is reused across restarts and replaced if damaged. Address and security-code rules have unit tests. The published agent answered HTTPS on this PC's Wi-Fi address (192.168.29.102:47801). In the APK on an Android 11 emulator (WebView check turned off for the test), several paths worked. Typing the address showed the security code, which matched the PC. After **Codes match**, the page reported a secure context, a WebCrypto ECDSA key, `/api/health`, and an open `wss://` WebSocket. Reopening skipped the question. A QR link with the right fingerprint connected directly, and a wrong fingerprint was refused with the "certificate changed" warning. The PC window was rendered and checked, including the Public-network warning, which showed because this PC's Wi-Fi is marked Public. **Not run:** a real phone on Wi-Fi, the camera QR scan, and pairing plus video inside the APK |
| PC address change (Android) | On the Android 11 emulator with the test agent, the app opened the PC through its in-app tunnel under the fixed name `pc-9f849ccfd61e.treecko.home.arpa`. The page reported a secure context, a WebCrypto key, `/api/health`, and an open `wss://` WebSocket. The app was then told the PC was at an address where nothing answers. It found the PC at its real address by certificate in **5 s**, kept the same origin (the page's stored counter went from 1 to 2, so stored pairing data survives), and saved the new address. **Not run:** an actual 2.4 ↔ 5 GHz switch with the phone and PC, and the agent's network-change message on real hardware. The held-start behavior has an integration test |
| Start/stop scripts | `start.bat rebuild` built the APK, published, and started the agent; `/TreeckoRemote.apk` was served as `application/vnd.android.package-archive`. `stop.bat` stopped the agent cleanly ("Stop requested by another process" in the log, no forced kill), both right after start and 6 s later, in 0.5–1.2 s. A second `stop.bat` reports "not running" |

Bugs found by these runs and fixed:

- The Treecko signature was checked after model binding had consumed the body.
- A session-ended notification was lost in a race.
- The WebSocket close handshake was not completed.
- Execution states were serialized in the wrong case.
- A green picture at 852-pixel width on the AMD hardware encoder. Widths are now aligned to 16.
- The quality was downgraded on an idle link because the app-limited bandwidth estimate was trusted.
- The toolbar overlapped the keyboard.
- **Blurry video stuck at 480p (found in a real session with a Galaxy S24 on Wi-Fi).**
  - **Cause:** the first stats report showed 18 % loss from start-up, and that single sample dropped the stream to 480p at 250 kbps. It took a minute to climb back, and even the top tier was only 1.5–6 Mbps.
  - **Fix:** it now backs off only after two congested samples in a row, and climbs every 4 s in 1.5× steps. Bitrates are about 2–3× higher (480p 0.4–2 Mbps at 24 fps, 720p 1–5 Mbps at 30 fps, 1080p 2.5–12 Mbps at 30 fps).
  - **Smoothness:** the phone now keeps a 60 ms jitter buffer instead of zero, so Wi-Fi timing wobble no longer turns into stutter.
- **No recovery after the PC switched between the router's 2.4 GHz and 5 GHz networks (same session).**
  - **Cause:** the agent made a new WebRTC offer while the Wi-Fi had no address, so it failed. The phone gave up on WebRTC after two failures, and the relay never tried to get back.
  - **Agent fix:** it now watches for network changes, holds stream starts until it has an address again, and then tells the phone to re-establish the video.
  - **Phone fix:** it retries WebRTC three times with delays, reconnects a failed relay instead of stopping, and tries WebRTC again from the relay after 20 s, 60 s and 3 min, and on any network change.
- **`stop.bat` had to force-kill the agent after that switch.** Shutdown now gives the server 3 s to close connections, and a 10 s watchdog ends the process if anything else hangs.
- No picture when the PC's display had gone to sleep: Desktop Duplication delivers no frames then. The streamer now keeps the display on (and the PC awake) while it streams. Found when the capture test failed on this PC after it sat idle, and passed once the display was awake.

## What still needs testing on real devices

These were **not** run. There was no Android phone, no Tailscale install, and no AI provider key in this environment.

1. **Android over mobile data (Stage A acceptance).** Follow [setup-tailscale.md](setup-tailscale.md). With the phone on 4G/5G (Wi-Fi off), pair, connect, open Start → type "notepad" → Enter, type text, and use Alt+Tab, scroll, drag a window edge, maximize and minimize, and browse File Explorer.
2. **Smoothness and gestures on a phone (Stage B acceptance).**
   - Check fps and RTT in the stats overlay on Auto and on each tier.
   - Pinch zoom and pan while zoomed, then tap a small control and check accuracy.
   - Switch monitors.
   - Turn Wi-Fi off and on during a session; it should reconnect in a few seconds with no stuck keys.
   - Lock the PC (Win+L from the phone); a "desktop unavailable" banner should appear, and the stream should resume after unlocking at the PC.
3. **Tailscale ICE path.** Confirm that the stats show `WebRTC … → host` (direct over the tailnet) and not the relay. If it falls back to the relay, try `WebRtcInterfaces = tailscale` and check the firewall prompt was allowed on Private networks.
4. **AI on the real desktop (Stage C acceptance).**
   - Settings → AI → enable it, provider "Offline rules", and leave auto-run off.
   - ✦ → "Open Notepad and write Hello from Treecko" → Approve. Notepad should open with the text. The step should show "verified" when UI Automation can read Notepad's text.
   - Then try Claude, OpenAI, or Gemini with your key, plus "Take a screenshot and explain what is visible" with screenshot consent on.
5. **NVIDIA encoder.** This laptop picked the AMD encoder first. A desktop PC with only an NVIDIA or Intel GPU should be checked with `--probe` and a session.
6. **Real input injection.** Automated tests use a recording injector so they never click your desktop. The real `SendInput` path is exercised only by the manual checks above.
7. **Same Wi-Fi on a phone.** Follow [setup-same-wifi.md](setup-same-wifi.md): scan the QR code with the app, pair, and repeat checks 1–2 with the phone on the home Wi-Fi.
8. **Android APK on a phone.** Install `TreeckoRemote.apk`, enter the `https://…ts.net` address, pair, and repeat checks 1–2 inside the app (keyboard insets, rotation without reload, back button).
9. **Treecko end to end.** Point your Treecko instance at the adapter using [treecko-integration.md](treecko-integration.md).

## Known limitations

- **Windows security boundaries:** no lock screen, UAC, Ctrl+Alt+Del, or elevated windows (UIPI). The agent runs non-elevated by design.
- **Capture API:** Desktop Duplication with GDI fallback is used. Windows Graphics Capture is not. Duplication suits per-monitor streaming, has no capture border, and gives the pointer shape. WGC would add capture of single windows, which this app does not need.
- **One monitor at a time.** Rotated monitors are handled in code but not tested on hardware.
- **No in-place ICE restart:** recovery re-negotiates with a new offer on the same authenticated session.
- **Cursor:** it is composited into the video, so it moves with video latency. There is no separate low-latency cursor layer.
- **Punctuation shortcuts:** shortcuts that use punctuation assume the US layout. Text typing is Unicode and works with any layout.
- **AI providers:** the OpenAI and Gemini default model names are placeholders; set your model in Settings. The provider HTTP adapters were tested only with fakes.
- **Verification:** UI Automation lists at most 60 elements with a 3 s timeout, so complex apps may show only part of their UI to the planner. Raw clicks cannot be verified and are reported as unverified.
- **History privacy:** AI history (including the text typed by AI steps) is kept in the local SQLite database. It is not sent anywhere.
- **Packaging:** the executable is unsigned and there is no MSI. The self-contained folder is about 230 MB.
- **Android app:** it is a WebView shell that loads the UI from the PC, so it needs the PC to be reachable (no offline screens beyond setup and errors). It is sideloaded, not on the Play Store, and needs Android System WebView 94 or newer.
- **Multiple PCs:** each PC is used through its own address and PWA install. Calling another PC from one page needs that agent's `AllowedOrigins`.
- **Debug-only test hook:** Debug builds have `--dev-auto-approve-pairing` for automated tests. Release builds do not.
