# Setup: phone on mobile data → PC at home

This works when the PC and the phone are on different networks, including a home router with no public IP (CGNAT). Nothing is exposed to the internet.

## 1. Tailscale on Windows

1. Install it from https://tailscale.com/download/windows and sign in.
2. In the admin console (https://login.tailscale.com/admin), on the **DNS** page, turn on **MagicDNS** and **HTTPS Certificates**.

## 2. Tailscale on Android

1. Install **Tailscale** from Google Play and sign in with the **same account** (or another user of the same tailnet).
2. Keep the VPN switched on. Allow it to stay connected: Android Settings → Network → VPN → Tailscale → **Always-on VPN**.

## 3. Access controls (recommended)

Limit which devices can reach the PC. In the admin console, under **Access controls**, use a policy like this:

```json
{
  "tagOwners": { "tag:desktop": ["autogroup:admin"] },
  "acls": [
    { "action": "accept", "src": ["you@example.com"], "dst": ["tag:desktop:443"] },
    { "action": "accept", "src": ["you@example.com"], "dst": ["tag:desktop:*"] }
  ]
}
```

Then tag the PC `tag:desktop`. The second rule allows the WebRTC UDP media to reach the PC directly. The agent still requires pairing and signed logins, so the ACLs are an extra layer, not a replacement.

## 4. Start the agent

Use `powershell -File desktop/scripts/run-dev.ps1`, or run the published `TreeckoRemote.Agent.exe`.

When Windows Firewall asks, allow **Private networks**. Windows treats the Tailscale adapter as private, and WebRTC needs inbound UDP on it.

To start the agent at sign-in: tray → **Settings** → **StartWithWindows** = true.

## 5. Tailscale Serve

```
powershell -File desktop/scripts/setup-tailscale-serve.ps1
```

This runs `tailscale serve --bg --https=443 http://127.0.0.1:47800` and prints `https://<pc-name>.<tailnet>.ts.net/`. Serve terminates TLS, proxies HTTP and WebSockets to the agent, and keeps running in the background across reboots. To stop it: `setup-tailscale-serve.ps1 -Off`.

## 6. Open it on the phone

With Tailscale connected on the phone, open the printed `https://…ts.net/` address in Chrome.

## 7. Pair

Enter a name for the phone and tap **Pair this phone**. On the PC, a dialog shows the same 6-digit code. Click **Approve** only if the codes match. The phone connects automatically.

## 8. Install as an app

In Chrome, open the menu → **Install app** (or **Add to Home screen**). The app opens full screen, works in portrait and landscape, and remembers the pairing. Each PC has its own address and is installed as its own app.

## 9. Session

Switch the phone to mobile data and open the app. It signs in with its device key; no one needs to be at the PC.

## 10. Verify

| Check | How |
| --- | --- |
| Screen | Live desktop; the status bar shows fps, resolution, and RTT |
| Keyboard | ⌨ → type in Notepad, try Ctrl+A and Backspace |
| Mouse | Tap = click, long press = right click, two fingers = scroll, pinch = zoom |
| Path | ⋯ → Show connection stats. `WebRTC host → host` or `prflx → host` means a direct tailnet path; `WebSocket relay` means the fallback is in use |
| AI | Settings → AI → turn on, provider "Offline rules", then ✦ → "Open Notepad and write Hello from Treecko" |

## How the media travels (WebRTC and Tailscale)

Tailscale Serve proxies HTTPS and WebSockets only. **It does not carry WebRTC media.** The video goes separately:

- **Direct (normal).** The agent advertises ICE host candidates, including its Tailscale address `100.x.y.z`. Chrome on Android hides its own address behind an mDNS name, so it sends connectivity checks to the PC's `100.x` address through the Tailscale VPN. The agent learns the phone's real tailnet address as a *peer-reflexive* candidate, and ICE completes. Tailscale itself handles NAT traversal, using DERP relays when no direct path exists. The browser-to-agent part of this was tested locally with mDNS on (`prflx → host`).
  - To advertise only the Tailscale address, set `Streaming.WebRtcInterfaces = tailscale` in Settings.
- **Fallback: authenticated WebSocket relay.** If ICE does not connect within 12 s (after one retry), the phone asks for the relay. Video then flows as H.264 or VP8 frames over the same `wss://…ts.net/ws` connection, and the phone decodes them with WebCodecs. This is TCP and less smooth, but it works wherever the web page works. Turn it off with `Streaming.AllowWebSocketRelay = false`; the phone then shows an error instead.
- **Optional TURN server.** If you prefer a real TURN relay, run coturn somewhere reachable inside your tailnet (for example on the PC, listening on its `100.x` address over TCP). Add it under `Streaming.IceServers`, for example `turn:100.x.y.z:3478?transport=tcp` with a username. Put the credential in the secret store, and set the server entry's `CredentialSecretName` to that secret's name. Both sides then get the server in the ICE configuration.
