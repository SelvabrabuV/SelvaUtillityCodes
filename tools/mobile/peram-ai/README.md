# Peram AI

Peram (பேரம், bargaining) helps you buy something in a shop when you do not know its quality or its price. Take a photo or type a name, answer one question at a time, and get three amounts: what to start at, what to aim for and when to walk away. It also gives you the line to say in Tamil, Tanglish or English.

It never invents a price. With too little evidence it says "I can't verify a fair price yet" and tells you which fact or quote to get next.

| | |
| --- | --- |
| Id | `peram-ai` |
| Platform | mobile (Android 8.0 or later) |
| Tech | Kotlin, Compose, CameraX, ML Kit, Room; Python, FastAPI, SQLite |
| Status | building |

## Two ways to use it

| | Phone alone | Phone with your computer |
| --- | --- | --- |
| Works without internet | Yes | No, but saved results and bargaining still work |
| Prices from | Other shops, bills, links and your own past purchases | The same, plus online listings |
| Photos | Reads English labels and barcodes on the phone | Also suggests what the item is |
| Needs | The APK | The gateway running, a SerpApi key, and an Anthropic API key for photos |

## Install the app

All commands are for Windows PowerShell, from `tools\mobile\peram-ai`.

```powershell
cd android
"sdk.dir=$($env:LOCALAPPDATA -replace '\\','/')/Android/Sdk" | Out-File local.properties -Encoding ascii
.\gradlew.bat :app:assembleDebug
```

The APK is `android\app\build\outputs\apk\debug\app-debug.apk`. To install it over USB, turn on Developer options and USB debugging on the phone, connect it, accept the prompt, then:

```powershell
adb devices
adb install -r app\build\outputs\apk\debug\app-debug.apk
```

Or copy the APK to the phone and open it there. Android asks you to allow installs from that app.

## Set up the computer (optional)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\setup.ps1
notepad backend\.env
```

In `backend\.env`:

- **Price search:** set `PERAM_SEARCH_PROVIDER=serpapi` and `SERPAPI_API_KEY`. The free plan has 250 searches a month; the app stops itself at 200.
- **Photo identification:** set `PERAM_VISION_PROVIDER=anthropic` and `ANTHROPIC_API_KEY`. This is paid API use. A Claude.ai subscription does not cover it. The default model, Claude Opus 5.6, keeps data for 30 days at Anthropic.

Then start the gateway and pair the phone:

```powershell
# Once, in PowerShell as administrator. Opens port 8750 on private networks only.
powershell -ExecutionPolicy Bypass -File scripts\allow-phone.ps1

powershell -ExecutionPolicy Bypass -File scripts\start.ps1 -Lan

# In a second window
powershell -ExecutionPolicy Bypass -File scripts\pair.ps1 -Name "my phone"
```

In the app, open Settings, tap Scan pairing code and point it at the screen. Treat the code like a password.

**Away from home.** The address in the pairing code works only on the same Wi-Fi. For use in a shop, put the computer and phone on [Tailscale](https://tailscale.com/kb/1312/serve), then:

```powershell
tailscale serve --bg https+insecure://localhost:8750
powershell -ExecutionPolicy Bypass -File scripts\pair.ps1 -Name "my phone" -Url https://YOUR-PC.YOUR-TAILNET.ts.net
```

Run `start.ps1` without `-Lan` in this case. Do not forward the port on your router.

**Emulator.** Run `start.ps1`, then `pair.ps1 -Emulator`, and paste the line into Settings.

**Remove a phone.** In `backend`: `.\.venv\Scripts\python.exe -m peram devices`, then `... -m peram revoke 1`.

## How a price is decided

One pricing module, [Pricing.kt](android/core/src/main/kotlin/com/selva/peram/core/Pricing.kt), runs on the phone. No AI takes part in it.

1. The facts that decide the comparison must be settled. A spoken claim or a photo cannot settle material, grade or rating. A label or a written bill can, and only as a stated claim.
2. Each price must match on model or specification, condition, quantity and services, and must be at most 30 days old. An unknown delivery, tax or fitting charge leaves a price out. MRP, wholesale, expired and conditional prices are left out too. The app shows every reason.
3. At least three different sellers are needed. Paid prices and asking prices are never mixed. Nearby prices are used first.
4. If prices disagree (median deviation above 15%, or highest above 1.5 times lowest), no amount is given.
5. The median is the walk-away price. A cheaper item that you checked and can buy today lowers it. Your budget lowers it further.
6. Aim for 95% and start at 90%. **These percentages, and the limits above, are untested starting choices**, not measured discounts. Change the first two in Settings and the rest in `PricingConfig`.

The seller's own quote never changes the fair price.

An online listing counts only if its title has your exact model number, or after you open it and confirm it is the same item. Listings are assumed to include GST, because Indian consumer listings must show the full price; the app says so beside each one.

Questions, Tamil wording and comparison rules for each category are in [category_rules.json](android/core/src/main/resources/category_rules.json).

## Privacy

- History, photos and location stay on the phone. Backups are off.
- Location is approximate, read once when you tap the button. Android's geocoder, usually a Google service, turns it into a place name. It is never sent to the gateway.
- Photos lose their camera and location metadata when they are saved. A photo leaves the phone only if you switch that on for that photo, after cropping or hiding parts of it.
- Search sends product words only. The gateway refuses a request that contains a quote, budget or location.
- The gateway does not save photos. It keeps search results for 12 hours and a count of calls. Deleting an item in the app also deletes its results there.
- Google's ML Kit runs on the phone but [reports usage and performance figures to Google](https://developers.google.com/ml-kit/terms). It does not send the pictures.

## Test

```powershell
powershell -ExecutionPolicy Bypass -File scripts\check.ps1            # no phone needed
powershell -ExecutionPolicy Bypass -File scripts\check.ps1 -Device    # deletes the app's data on the connected device
```

All prices in the tests are synthetic. Production code rejects synthetic records. To try the real price search once, using one search from your plan:

```powershell
cd backend
$env:PERAM_LIVE_TEST = '1'
.\.venv\Scripts\python.exe -m pytest -m live
```

## Limits

- On-device reading covers English (Latin) text. ML Kit does not read Tamil script, so type Tamil labels or use photo identification.
- Google Shopping coverage of small shops and unbranded goods in India is thin. For those, two or three quotes from nearby shops work better.
- SerpApi collects Google results; it is not an official Google product. See [docs/DISCOVERY.md](docs/DISCOVERY.md) for why it was chosen and its legal position.
- Buttons and explanations are in English. Questions and seller lines are also in Tamil. A Tamil speaker should review the wording.
- Prices are not grouped by distance, only by city, district, state and India.
- The debug APK is signed with this computer's debug key. An APK built elsewhere cannot update it.

Progress and open work: [PROGRESS.md](PROGRESS.md).
