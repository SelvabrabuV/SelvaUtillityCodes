# Security

Treecko Remote gives someone full control of your desktop, so every layer assumes the others can fail.

## Network

- Plain HTTP listens on `127.0.0.1` only. Phones reach the agent in one of two ways:
  - **Same Wi-Fi:** HTTPS on port 47801 with the agent's own certificate.
  - **Tailscale Serve:** HTTPS with a valid `*.ts.net` certificate, reachable only by devices in your tailnet. Do not use Tailscale **Funnel**, which publishes to the internet.
- **Same Wi-Fi certificate:** the agent creates a self-signed ECDSA P-256 certificate once and keeps it in the DPAPI secret store, so it survives restarts.
- **Same Wi-Fi requests:** the HTTPS port serves only local-network source addresses (private IPv4, link-local, CGNAT, IPv6 ULA and link-local), and only while **Same Wi-Fi** is on. Requests that fail either check are aborted. The tray switch takes effect immediately.
- **Same Wi-Fi pinning:** the Android app pins the certificate's SHA-256 fingerprint. It gets the fingerprint in one of two ways:
  - **QR code:** from the code shown on the PC's own screen.
  - **Typed address:** the person compares a 64-bit security code (the first 16 hex digits) shown on the phone with the one on the PC.

  After that, any other certificate is refused, with a warning. Nobody who can only see the network can pair, because pairing still needs approval at the PC.
- **Same Wi-Fi and Windows Firewall:** on networks marked **Public**, Windows Firewall blocks the port. The tray offers to mark the network Private and add a program rule for Private and Domain networks; both need administrator approval.
- Tailscale Serve forwards from 127.0.0.1, so **loopback is never trusted**. No endpoint grants extra rights to local requests. Pairing approval happens only in the Windows tray UI.
- Tailscale access is not authorization. A tailnet device still has to be paired and still has to sign each login. Use Tailscale ACLs to limit which tailnet devices can reach the PC at all; see [setup-tailscale.md](setup-tailscale.md).
- The WebRTC media is DTLS-SRTP. The DTLS fingerprints travel in the SDP over the authenticated WebSocket, so the media is bound to the authenticated session.
- WebSocket upgrades must come from the agent's own origin (or `AllowedOrigins`). Security headers: a strict CSP, `X-Frame-Options: DENY`, `nosniff`, `no-referrer`, and `no-store` on the API.

## Device identity and sessions

| Control | How |
| --- | --- |
| Pairing approved locally | The phone sends its public key. The PC shows a dialog with the device name and a 6-digit code, and the phone shows the same code. Requests expire after 3 minutes; at most 5 can be pending and 10 created per minute |
| Cryptographic device identity | ECDSA P-256 key generated in WebCrypto as **non-extractable** and stored in IndexedDB. The agent stores only the public key |
| Short-lived credentials | Random 256-bit bearer token, valid for 10 minutes, kept only as a SHA-256 hash in memory |
| Replay protection | Challenges are random, expire after 60 s, and are deleted on first use, whether or not the login succeeds. Treecko requests use timestamped, single-use nonces |
| Session expiry | Tokens must be renewed by signing a new challenge. A session whose token lapses (30 s grace) ends |
| Revocation | Tray → Paired devices → Revoke. The phone can also revoke itself ("Forget"). Revocation drops tokens and ends the live session |
| One controller | A second device is refused (4409) unless takeover is enabled. A reconnecting device replaces its own old session |
| Remote access switch | A tray checkbox ends all sessions and refuses new ones and new pairings |
| Visible indicator | Red tray icon, a balloon, and a topmost "Remote control active" banner with a Disconnect button |
| Unattended reconnect | A paired phone can sign in again with no one at the PC, as long as Windows is signed in and unlocked |
| Input safety | Inputs are validated and rate-limited (400/s, burst 800). Held keys and buttons are released on disconnect, network loss, page hide, monitor switch, and the secure desktop |
| Clean shutdown | Exiting ends sessions, releases input, stops capture, and disposes the encoder |

The agent runs `asInvoker`. It never elevates, cannot drive elevated windows (UIPI), and cannot interact with the lock screen, UAC, or Ctrl+Alt+Del. These are Windows security boundaries and are not worked around.

## Secrets

- AI provider API keys, the Treecko shared secret, and TURN credentials are stored in `secrets.dat`, encrypted with **DPAPI** for the current Windows user.
- Keys are write-only through the API. They never reach the phone's storage, the frontend bundle, logs, or audit records.
- `settings.json` holds no secrets.

## Audit

`%LOCALAPPDATA%\TreeckoRemote\logs\audit.jsonl` records these events:

- pairing requested, approved, and rejected
- login success and failure
- session start and end (with reason)
- revocations and settings changes
- AI execution lifecycle and policy denials
- prompt-injection flags
- Treecko requests and failed signatures

It never records passwords, tokens, typed text, or screenshots.

## AI safety

See [ai.md](ai.md#safety-policy). In short:

- **Strict schema:** only actions from a fixed list, each with a strict parameter schema. There are no shell, script, file, registry, or clipboard-read actions.
- **Launch allowlist:** apps can only be launched from the allowlist.
- **Restricted windows denied:** UAC, credential prompts, registry, Settings, and Task Manager.
- **Confirmation:** required for delete, buy, send, run, clipboard, terminal input, and closing apps.
- **Prompt-injection defence:** screen text is fenced as untrusted, and an injection detector forces confirmation.
- **Screenshot consent:** screenshots go to an external model only with explicit consent.
- **Restarts:** never replay an execution after a restart.
