# Discovery and design decisions

Checked on 31 December 2026.

## Treecko

Source inspected read-only at `D:\projects\My Personal Agents\Task agent\Personal-Agent`. Nothing in it was changed.

| Needed | What Treecko has | Decision |
| --- | --- | --- |
| Product search | News search that asks a subscription chat model to browse. It returns text, not structured prices | Not reusable |
| Vision | No image input in its model layer | Not reusable |
| Model access | `aiCall` in `modules/workflows/ai.ts`, internal only. No endpoint for another app to submit a prompt and schema | Not reusable without changing Treecko |
| App integration | App Link v1. Treecko polls an app every few minutes | Too slow for a seller who is waiting |
| Phone access | Paired-device gateway on port 4136, for Treecko's own app | The pairing idea is reused, not the service |

Its AI providers mostly run on personal subscriptions, which do not give API credentials to other programs. Peram therefore has its own gateway with replaceable adapters (`SearchProvider`, `VisionProvider`). A Treecko adapter can be added there if Treecko gains a suitable endpoint.

Reused from the other Android apps on this PC: Kotlin, AGP and Compose versions, the Gradle wrapper, and manual dependency wiring.

## Why the pricing runs on the phone

The specification allows pricing on either side but wants one implementation. A shop often has poor signal, and the gateway is on a home computer. On the phone, the manual route works with no computer, no account and no internet. The gateway only finds listings and reads photos.

## Search provider

| Option | Finding |
| --- | --- |
| Google Custom Search JSON API | [Closed to new customers, ends 1 January 2027](https://developers.google.com/custom-search/v1/overview) |
| **SerpApi Google Shopping** | Chosen. [Structured price, seller, link and delivery text](https://serpapi.com/google-shopping-api). [India is supported](https://serpapi.com/google-shopping-countries). [Free plan: 250 searches a month, 50 an hour; paid from $25](https://serpapi.com/pricing) |

Things to know before using it:

- The [terms](https://serpapi.com/legal) forbid reselling the service. Personal use through your own key fits; offering it to others needs a fresh look.
- SerpApi's legal cover for collecting search results starts at the Production plan. Free, Starter and Developer plans do not have it.
- Google sued SerpApi in December 2025 and [dropped the case on 17 December 2026 without prejudice](https://serpapi.com/blog/google-v-serpapi-google-drops-its-lawsuit/), so it could be filed again.
- Results are a snapshot of listings. Availability and delivery to a PIN code are not stated, so the app treats them as unknown.
- Location is not sent. Results are labelled as India-wide.

## Vision provider

Claude through the official SDK, with [structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs). The gateway then drops any brand or model that does not appear in the text read from the photo, and any feature that mentions price, purity or authenticity.

If the model declines a photo for safety reasons, the request falls back to another Claude model automatically (`fallbacks="default"`).

## On-device reading

[ML Kit text recognition v2](https://developers.google.com/ml-kit/vision/text-recognition/v2/languages) covers Latin, Chinese, Devanagari, Japanese and Korean scripts, not Tamil. Only the Latin model is included.
