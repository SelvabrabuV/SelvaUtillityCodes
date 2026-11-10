# Setup: phone and PC on the same Wi-Fi

This needs no account or extra app. The phone talks straight to the PC over your home Wi-Fi. To connect from 4G/5G or another network, see [setup-tailscale.md](setup-tailscale.md).

## 1. Start the agent on the PC

Run `start.bat` in the `tools/multi/treecko-remote` folder. The first run builds everything and takes a few minutes. A green icon appears next to the clock.

If Windows Firewall asks about **TreeckoRemote.Agent**, allow it on **Private networks**.

## 2. Open the connect window

Double-click the Treecko Remote icon, or right-click it and choose **Connect a phone (same Wi-Fi)…**. The window shows:

- a QR code
- the PC address, for example `https://192.168.29.102:47801`
- the security code, for example `2F96-2D4D-0DDF-43F8`

If it says Windows treats your Wi-Fi as a **Public** network, click **This is my home Wi-Fi: make it Private** and approve the admin prompt. On a Public network, Windows Firewall blocks the phone.

## 3. Install the app on the phone

Get `TreeckoRemote.apk` onto the phone in one of these ways:

- **From the PC:** with the phone on the same Wi-Fi, open `https://<PC address>/TreeckoRemote.apk` in Chrome. Chrome warns that the connection is not private, because the PC uses its own certificate. Tap **Advanced → Proceed** for this download only.
- **USB:** `adb install -r mobile/android/dist/TreeckoRemote.apk`.
- **Copy:** copy the file to the phone and open it.

Allow "Install unknown apps" when Android asks.

## 4. Connect

Open **Treecko Remote** on the phone, then either:

- tap **Scan QR code** and scan the code on the PC, or
- type the address and check that the security code on the phone matches the one on the PC, then tap **Codes match**.

## 5. Pair

On the phone, choose **Pair this phone**. Approve the request on the PC; the 6-digit codes must match. You only do this once.

## Notes

- **Two Wi-Fi names on one router (2.4 GHz and 5 GHz) work as one network.** The phone and the PC can each be on either name and switch at any time.
  - **How the app follows the PC:** it knows the PC by its certificate, not its IP address. If the address changes, the app checks the local network for that certificate (a few seconds) and continues. Pairing is kept because the app always opens the PC under the same internal name.
  - **How video recovers:** when the PC's own Wi-Fi switches, the agent waits until it has an address again, then tells the phone to re-establish the video.
  - **Windows Firewall:** Windows treats each Wi-Fi name as a separate network and may mark the new one **Public**. If the phone cannot connect after the PC switches, open the connect window and click **make it Private** for that name too. You only do this once per name.
- **Different routers or subnets** (for example a separate guest network) are not the same network; the app cannot find the PC there.
- **The certificate survives restarts.** The app only asks again if the agent's data folder (`%LOCALAPPDATA%\TreeckoRemote`) is deleted. In that case, scan the QR code again.
- **Guest and public Wi-Fi** often block devices from talking to each other ("client isolation"). Same-Wi-Fi mode does not work there.
- **Turning it off:** clear **Allow phones on this Wi-Fi network to connect** in the connect window. The HTTPS port then refuses every request.
