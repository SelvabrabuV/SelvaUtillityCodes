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

- **The PC's address can change** when the router restarts. If the app cannot connect, open the connect window again and scan the new QR code. To keep the address fixed, reserve it in your router's DHCP settings.
- **The certificate survives restarts.** The app only asks again if the agent's data folder (`%LOCALAPPDATA%\TreeckoRemote`) is deleted. In that case, scan the QR code again.
- **Guest and public Wi-Fi** often block devices from talking to each other ("client isolation"). Same-Wi-Fi mode does not work there.
- **Turning it off:** clear **Allow phones on this Wi-Fi network to connect** in the connect window. The HTTPS port then refuses every request.
