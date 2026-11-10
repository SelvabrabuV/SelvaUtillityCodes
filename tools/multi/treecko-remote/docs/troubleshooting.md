# Troubleshooting

Start with the diagnostics: tray → **Diagnostics…** on the PC, or ⋯ → **Diagnostics** on the phone. Logs are in `%LOCALAPPDATA%\TreeckoRemote\logs\agent-YYYYMMDD.log`, and security events in `audit.jsonl` in the same folder.

| Symptom | Likely cause and fix |
| --- | --- |
| Phone: "Cannot reach the PC" (Tailscale) | Tailscale is off on the phone or PC; the agent is not running; Serve is not configured. Run `tailscale serve status` and check that `https://<pc>.ts.net/api/health` opens in the phone browser |
| Phone: "not in a secure context" | You opened `http://100.x…` or a LAN IP. Use the `https://…ts.net` address (or localhost when developing) |
| `setup-tailscale-serve.ps1` fails | Turn on **HTTPS Certificates** and **MagicDNS** in the Tailscale admin console |
| Pairing button greyed out | The agent is unreachable, remote access is off (tray checkbox), or the device name is empty |
| No pairing dialog on the PC | The agent was started with `--headless`. Start it with the tray. The dialog may also be behind a full-screen app; check the taskbar |
| "Another device is in control" | Disconnect the other phone (tray → Disconnect session), or set `AllowTakeover` |
| Stuck on "Starting video…", then "Switching to the secure WebSocket relay" | WebRTC UDP could not connect. Check: Windows Firewall allows `TreeckoRemote.Agent` on Private networks; Tailscale ACLs allow UDP to the PC (`tag:desktop:*`); VPN/"Private DNS" apps on the phone are not blocking Tailscale. Set `Streaming.WebRtcInterfaces = tailscale`. The relay still works meanwhile |
| "The relay is turned off on the PC" | `Streaming.AllowWebSocketRelay = false` and WebRTC failed. Turn the relay on or configure TURN ([setup-tailscale.md](setup-tailscale.md)) |
| Black screen with "PC is locked or showing a secure screen" | Lock screen, UAC prompt, or Ctrl+Alt+Del screen. Windows blocks capture and input there. Unlock at the PC; the stream resumes by itself |
| Video green, garbled, or frozen after a resolution change | Restart video (⋯ → Restart video). Report the encoder shown in the stats; set `Streaming.PreferHardwareEncoder = false` to use the software encoder |
| Low fps when nothing moves | Normal. With a static screen the agent sends about one frame per second |
| Laggy over mobile data | Use **Auto** or **Data saver**. Stats show RTT and loss. Relay mode (TCP) suffers more from loss than WebRTC |
| Clicks land in the wrong place | The display layout changed during the session. Reselect the monitor. If it persists, send `--probe` output and the screenshot |
| Typing does nothing in one app | That app runs as administrator. Windows UIPI blocks input from a non-elevated process. Run the app non-elevated |
| Modifier key stuck | ⋯ → **Release stuck keys**. The agent also releases on every disconnect |
| Keyboard types wrong symbols | Shortcuts that use punctuation assume the US layout (OEM keys). Normal typing uses Unicode and is layout-independent |
| AI: "AI control is turned off" | Settings → AI → enable it. Manual control never needs AI |
| AI: "No API key is stored for …" | Settings → AI → paste the key → Store |
| AI action blocked by safety policy | Expected for apps off the allowlist or restricted windows. Edit `AllowedApplications` in tray Settings to add apps |
| AI plan waits for approval | `AutoExecute` is off, the policy flagged a step, or screen text looked like prompt injection. Approve on the phone or in the tray dialog |
| Port 47800 in use | Change `Port` in tray Settings (restart), then rerun `setup-tailscale-serve.ps1 -Port <n>` |
| Same Wi-Fi: the app cannot connect | 1) The phone is on the same Wi-Fi, not mobile data or a guest network. 2) The connect window shows no Public-network warning; if it does, click **make it Private**. 3) Click **Allow Treecko Remote through Windows Firewall**. 4) The address still matches the window; it changes when the router gives the PC a new one |
| Video stops after the PC switches Wi-Fi name (2.4 ↔ 5 GHz) | It should come back within a few seconds. If not, Windows probably marked the new Wi-Fi name **Public**: open the connect window on the PC and click **make it Private** for that name |
| Video blurry | Check the quality in the stats overlay. **Auto** starts at 720p and climbs to 1080p within seconds on a clean link; it drops only when loss persists. Choose **High** to stay at 1080p |
| Same Wi-Fi: "security certificate has changed" | The agent's data folder was reset, or a different PC now has that address. Scan the QR code on the PC again. If nothing changed on the PC, do not continue |
| Same Wi-Fi: window says it could not start | Port 47801 is used by another program. Change **Same Wi-Fi → Port** in tray Settings and restart the agent |
| Android app: "Update Android System WebView" | Update **Android System WebView** and **Chrome** in the Play Store. The app needs version 94 or newer |
| Android app: "Cannot connect" | Same checks as "Cannot reach the PC". Use **Change PC** to fix a mistyped address |
| APK will not install over an older one | It was signed with a different key (another PC or a deleted `%LOCALAPPDATA%\TreeckoRemote\android-signing`). Uninstall the old app, install, and pair again |
| `stop.bat` says it ended the process | The agent did not respond within about 20 s. Check the log; held keys may need **Release stuck keys** on the next session |
| Firewall prompt for `TreeckoRemote.Tests` | Comes from the WebRTC loopback tests. Cancel is fine |
