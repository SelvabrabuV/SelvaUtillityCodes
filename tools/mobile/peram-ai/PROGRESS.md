# Peram AI progress

For whoever resumes this work. Requirements: [docs/PRODUCT_REQUIREMENTS.md](docs/PRODUCT_REQUIREMENTS.md). Decisions: [docs/DISCOVERY.md](docs/DISCOVERY.md).

## Done

- [x] Inspect repo rules, Treecko and the toolchain
- [x] Core module: money, evidence, rules, pricing, inspection, negotiation
- [x] Gateway: pairing, HTTPS, search adapter, photo adapter, cache, limits, deletion
- [x] Android app: capture, identify, inspect, result, bargain, finish, purchases, settings
- [x] Tests and debug APK
- [x] README and PowerShell scripts

## Not done

- [ ] One real price search. Needs a SerpApi key
- [ ] One real photo identification. Needs an Anthropic API key
- [ ] A run on a physical phone: camera, QR pairing, voice, location, mobile data
- [ ] `allow-phone.ps1` and the Tailscale route. Neither has been run
- [ ] A Tamil speaker's review of the wording in `category_rules.json`
- [ ] Real purchases, to see whether 95% and 90% are useful starting points

## Checks run on 31 December 2026

| Check | Result |
| --- | --- |
| Pricing and rules (`:core:test`) | 34 passed |
| App unit tests (`:app:testDebugUnitTest`) | 11 passed |
| Lint | 0 errors, 5 warnings |
| Gateway (`pytest`) | 46 passed, 1 skipped (the live search) |
| Journeys on an Android 11 emulator | 7 passed. One of them used the real gateway over pinned HTTPS without a search key |
| By hand on the emulator | Camera denied, location denied, app killed and reopened, dark mode with 1.5 times text |
| Logs and APK | No token, city or coordinates in the device log during the journeys. No provider address or key name in the APK |

`JourneyTest` erases the app's data on the device it runs on. `realGatewayWithoutKeySaysSo` is skipped unless it is given a pairing code, as its comment explains.
