# Treecko Remote

See and control your Windows PC from your Android phone, over Wi-Fi or 4G/5G, without exposing anything to the internet. A Windows agent captures the screen and streams it with WebRTC. The phone app is a PWA that turns touches and the keyboard into mouse and key input. AI control is optional: you can type commands such as "Open Notepad and write Hello from Treecko", and your Treecko assistant can send desktop requests.

| | |
| --- | --- |
| Id | `treecko-remote` |
| Platform | multi (Windows agent + Android app / PWA) |
| Tech | C#/.NET 10, ASP.NET Core, SIPSorcery WebRTC, DXGI Desktop Duplication, Media Foundation H.264, WinForms tray · React 19, TypeScript, Vite, WebRTC, WebCodecs · Android WebView app (Java) |
| Status | building. Automated tests and a real-browser test on Windows pass; phone-over-mobile-data testing is still to do (see [docs/implementation-report.md](docs/implementation-report.md)) |

## Run

You need Windows 10 or 11, the .NET 10 SDK, and Node.js 22 or later.

The quickest way, from this folder:

| File | What it does |
| --- | --- |
| `start.bat` | Starts the agent with its tray icon. Builds it first if it has never been built. `start.bat rebuild` rebuilds everything, including the APK when Android Studio is installed |
| `stop.bat` | Stops the agent cleanly: ends the session, releases held keys, then exits |
| `build-apk.bat` | Builds the Android app into `mobile/android/dist/TreeckoRemote.apk` |

### Same Wi-Fi (no account needed)

1. Run `start.bat`.
2. Double-click the tray icon to open **Connect a phone (same Wi-Fi)**.
3. Install the APK on the phone, tap **Scan QR code**, and approve the pairing on the PC.

The agent serves HTTPS on port 47801 with its own certificate, and the app pins that certificate. The step-by-step guide is in [docs/setup-same-wifi.md](docs/setup-same-wifi.md). To connect from outside your home, use Tailscale: [docs/setup-tailscale.md](docs/setup-tailscale.md).

### Android app (APK)

The phone app is packaged as an APK. It is a small native app that shows the same phone UI the agent serves, so the agent and the app always stay in step.

1. Install Android Studio once (it brings the JDK and Android SDK), then run `build-apk.bat`.
2. Get the APK onto the phone in one of these ways:
   - Run `start.bat rebuild`. The agent then serves the APK at `https://<PC address>/TreeckoRemote.apk`. On the same Wi-Fi, Chrome warns about the PC's own certificate; proceed for this download.
   - USB: `adb install -r mobile/android/dist/TreeckoRemote.apk`.
   - Copy the file to the phone and open it.
3. Allow "Install unknown apps" for the browser or file manager when Android asks.
4. Open **Treecko Remote**, scan the QR code on the PC (or type its address), and pair.

The APK is signed with a key kept in `%LOCALAPPDATA%\TreeckoRemote\android-signing`. Keep that folder: Android only installs updates signed with the same key. The app needs Android 10 or newer and an up-to-date Android System WebView (version 94 or newer); it tells you if the WebView is too old.

### Manual steps

```
cd tools/multi/treecko-remote/desktop
powershell -File scripts/build.ps1        # builds the phone app and the agent
powershell -File scripts/run-dev.ps1      # starts the agent with its tray icon on http://127.0.0.1:47800
```

On the PC, open http://127.0.0.1:47800, choose **Pair this phone**, and approve the request in the dialog that the tray shows. That is a quick local check.

To reach the PC from your phone over mobile data:

1. Install Tailscale on the PC and the phone, sign both into the same tailnet, and turn on HTTPS certificates in the Tailscale admin console.
2. `powershell -File scripts/setup-tailscale-serve.ps1`. It prints `https://<pc>.<tailnet>.ts.net/`.
3. Open that address in Chrome on the phone and pair. Approve the request on the PC. The 6-digit codes must match.
4. Add the page to the home screen (Chrome menu → **Install app**).

The full walkthrough is in [docs/setup-tailscale.md](docs/setup-tailscale.md).

To build a self-contained Windows build:

```
powershell -File scripts/publish.ps1      # → desktop/artifacts/TreeckoRemote-win-x64/TreeckoRemote.Agent.exe
```

To run the tests:

```
powershell -File scripts/test.ps1         # .NET + mobile tests; add -E2E for the real-browser check
```

## Behavior

- **Screen:** the agent captures the selected monitor with Desktop Duplication (GDI fallback) and composites the mouse pointer. It encodes with a hardware H.264 encoder when one exists, otherwise the Microsoft software H.264 encoder or libvpx VP8. Video goes to the phone over WebRTC at 480p, 720p, or 1080p, or Auto, which adapts to the network.
- **Fallback:** if WebRTC cannot connect, the phone falls back to an authenticated WebSocket relay over the same HTTPS address and decodes with WebCodecs.
- **Touch, direct mode:** tap clicks, double tap double-clicks, long press right-clicks, one-finger drag drags, two fingers scroll, and pinch zooms the local view.
- **Touch, touchpad mode:** the phone works as a relative trackpad.
- **Keyboard:** the phone keyboard handles text, including autocorrect and emoji. A bar adds Ctrl, Alt, Shift, Win, Esc, Tab, arrows, F-keys, and shortcuts. Held keys and buttons are released whenever the connection drops.
- **Security:** the phone pairs once with a device key; you approve it on the PC. Sessions use 10-minute tokens signed by that key. Only one device controls at a time. A red banner on the PC shows while anyone is connected.
- **AI:** off by default. Actions come from a fixed, validated list, are checked by a safety policy, and need confirmation when they are risky. Supported providers are offline rules, Claude, OpenAI, Gemini, and a Treecko endpoint.
- **Local data:** the agent keeps its data in `%LOCALAPPDATA%\TreeckoRemote`: settings, the SQLite database of devices and AI history, DPAPI-encrypted secrets, logs, and the audit log.

## Where things live

| Path | What |
| --- | --- |
| `desktop/` | Windows agent, .NET solution `TreeckoRemote.slnx` |
| `desktop/src/TreeckoRemote.Core` | Platform-neutral: contracts, pairing/auth, sessions, coordinate mapping, adaptive quality, AI engine, Treecko adapter |
| `desktop/src/TreeckoRemote.Windows` | Capture, encoders, SendInput, window/UIA automation, DPAPI |
| `desktop/src/TreeckoRemote.Agent` | ASP.NET Core server, WebRTC, session handler, tray UI, `Program.cs` |
| `desktop/tests` | xUnit tests (unit, integration, hardware, WebRTC loopback) and `e2e/browser-e2e.mjs` |
| `desktop/scripts` | build, run, test, publish, Tailscale Serve |
| `mobile/` | React PWA (`src/controls` gestures/viewport/keyboard, `src/streaming` connection, `src/pages`) |
| `mobile/android` | Android app (Gradle, Java WebView shell); `mobile/scripts/build-apk.ps1` builds it |
| `start.bat`, `stop.bat`, `build-apk.bat` | Start and stop the agent; build the APK |
| `docs/` | Architecture, protocol, security, setup, AI, Treecko integration, troubleshooting, report |

The tool uses `desktop/` and `mobile/` client folders instead of `src/`, as AGENTS.md describes for `tools/multi`.

## Limits

- The agent cannot control the Windows lock screen, UAC prompts, or windows of elevated apps. Windows blocks this by design.
- Ctrl+Alt+Del cannot be sent.
- One monitor is streamed at a time.
- Rotated monitors have not been tested on hardware.
- More in [docs/implementation-report.md](docs/implementation-report.md#known-limitations).
