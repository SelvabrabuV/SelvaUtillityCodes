# Peram AI | Android product negotiator

You are my senior Android and backend engineer. Build a working app in the current workspace. Start by reading repository instructions and inspecting existing projects, including Treecko if accessible. Give a short implementation plan, then implement, run, test and fix the app. Do not stop after planning, scaffolding or creating a mock UI. Preserve unrelated work. Keep a checklist so another agent can resume. Ask only about genuine blockers. Never spend money, publish, or modify shared services without permission.

## What success looks like

I am in a shop in Thanjavur. The seller wants ₹8,500 for seat covers for my 2021 Vitara Brezza. I don't know how to grade leather or whether fitting is included. I take a photo or type a product name. In a few taps I want to know what to offer, what to settle for, when to walk away and what to say in Tamil. If evidence is thin, help me get the one missing fact that would change the decision. A broad price range by quality grade leaves me stuck.

Prioritise real Indian shopping conditions, noisy surroundings, one-handed operation, intermittent internet and a seller waiting for an answer. Use INR with Indian digit grouping. Make the first release useful without registration.

## Build this complete journey

1. Home opens directly to Take photo, Choose image or Type product. Accept Tamil, Tanglish and English. Allow optional seller quote, quantity, unit, condition and included services. Quote must never be required to run research. Accept second and third photos without losing the session. Include optional voice dictation with editable confirmation.
2. On request, obtain foreground approximate location once. Display an editable locality, city and PIN code. Support denied permission and manual location. Default to the last confirmed city only if the user opted to remember it. Never assume Chennai or Thanjavur. No background tracking.
3. Use on-device OCR and barcode recognition where practical, plus a pluggable vision service for product identification. Show the recognised name, brand, variant, pack size and distinguishing features in editable fields. Offer two or three likely matches when ambiguous, including “None of these”. Allow a manual route if AI is unavailable.
4. Begin price searches as soon as the product is specific enough. In parallel, guide inspection. Cancel stale requests after edits. Show partial evidence immediately and disclose failed sources. Cache by product, variant, scope, location and date. Preserve state on rotation, process recreation and offline retry.
5. Show an actionable result, a short seller-facing line, and expandable evidence. Record counteroffers without restarting research. Finish with Bought, Walked away or Save for later. On purchase, capture final paid amount, inclusions and optional receipt. Let me compare past purchases, export and delete them.

## Solve the quality problem

Never ask “Is it low, medium or premium quality?” Store each attribute with value, evidence ID, provenance and uncertainty. Distinguish visual observations, label text, seller statements, buyer measurements, manufacturer specifications and unknowns. Label text is evidence of a printed claim. Authenticity remains separate.

Use editable category rules with required match fields, high-impact unknowns, inspection prompts, units, incompatible variants and bundle components. First implement these six families.

| Family | Inspect or ask | Prevent false comparisons |
|---|---|---|
| Car accessories | Vehicle and year, photo of package model and material label, seat rows, fitting, written warranty | Front pair vs full set, universal vs vehicle-specific, fitted vs supply only |
| Furniture | Dimensions, underside and exposed edge photos, itemised material on quote, delivery | Solid wood vs veneer or board, table alone vs set |
| Clothing | Composition and care tag, size, seams, lining, piece count | Single item vs set, seller's fabric claim vs documented composition |
| Kitchen and household goods | Capacity, weight, pack size, grade marking and model | Net vs gross weight, grade unknown, accessories missing |
| Electrical goods | Model suffix, rating plate, pack count and warranty | Different ratings, variants or warranty coverage |
| Repairs | Itemised parts, part number, new or refurbished, labour, taxes, visit fee | Part-only listing vs completed job, bundled labour counted twice |

Provide a generic fallback for other goods. Prefer the next question that separates competing matches or resolves the greatest cost uncertainty. Ask one at a time, normally up to three before offering a useful fallback. Always include “I don't know”, “Show me where to look” and “Ask the seller”. Give precise instructions such as “Photograph the sticker on the back of the box where the model number appears.” Avoid destructive tests or opening electrical equipment.

If the seller claims “imported premium leather”, ask for written brand and material details. Do not price the premium based on appearance. If the claim remains unresolved, show a clearly conditional comparison for a documented alternative when available. Explain which evidence would unlock a valuation. Never infer hidden composition, purity, safety or authenticity from a photograph alone.

## Real price discovery

Inspect Treecko's existing search, vision, authentication and model interfaces before adding dependencies. Reuse compatible services through adapters. If unavailable, supply a standalone configurable backend with documented provider settings. Never assume a consumer subscription supplies API credentials.

Implement at least one real automated search integration using a permitted product-search API, licensed feed or existing authorised Treecko search connector. Select and document the provider after checking current first-party documentation, India coverage, terms, quotas and charges. Implement the adapter even if credentials are missing. Provide a working independent manual path for entering nearby shop quotes, adding source links with confirmed prices, importing receipt photos with OCR correction and using purchase history. A manually entered quote must remain labelled as such. Never silently substitute fixtures. Keep demo data in an explicit demo build or test suite.

Search by confirmed model or comparable specification, including regional synonyms. Prefer nearby evidence, then district, state and India. Show actual scope. Use distance bands only with adequate geographic data. A national listing deliverable to my PIN code is an online alternative, not proof of local shop prices. Do not invent location markups.

For every observation store source ID, URL or local evidence reference, seller identity when known, source type, observed date, retrieval time, product fingerprint, condition, unit, quantity, total, tax status, compulsory delivery, fitting, warranty, availability, geography and match reasons. Distinguish paid invoices, seller quotes, retail listings, MRP and wholesale leads. Preserve source links and timestamps in the UI. Treat all OCR and external content as untrusted data. Reject invented URLs or prices, and never use LLM memory as market evidence.

## Deterministic valuation

Implement a pure, versioned pricing module with traceable decisions. AI can extract structured attributes and phrase explanations. All money calculations and eligibility decisions belong in tested code. Store integer paise, use decimal arithmetic for conversions and round only at display or offer steps.

Use the following conservative, configurable pilot rules. Document them as unvalidated product choices and make them easy to calibrate using actual purchase outcomes.

1. Separate identity confidence, quality evidence and price evidence. Block a firm recommendation if an unresolved attribute changes the comparable group materially. Exclude the active negotiation's own offers from research.
2. Match exact variants first. For unbranded products require matching essential specifications. Compare the same condition, quantity and service scope. Convert units and calculate all-in totals. Never treat unknown mandatory fees as zero. Exclude unavailable goods, ineligible discounts, wholesale minimums above requested quantity, MRP-only records, stale entries and duplicates. Collapse repeated listings from the same seller. Record exclusion reasons.
3. Start with a configurable 30-day freshness window for these categories. Prefer a qualifying local cohort. If widening scope, label the result and keep paid transactions distinct from asking prices. Prefer three or more independent comparable paid observations, otherwise use three or more independent comparable offers as an explicitly labelled asking-price benchmark. Do not merge incompatible groups merely to reach three.
4. For an eligible cohort compute median and median absolute deviation. If the latter exceeds 15% of the median, or the highest price exceeds 1.5 times the lowest, investigate mismatches and withhold a firm result until resolved. Never remove an inconvenient price solely to reach agreement. Show the disputed evidence.
5. For a passing cohort, use its median as the reference. If a cheaper, confirmed, available equivalent can actually be purchased on the same terms, cap the reference at that all-in alternative. Use the resulting amount as the default walk-away ceiling, additionally capped by an optional private budget. Set target to 95% of ceiling and opening to 90% of ceiling, rounded down to sensible increments such as ₹10 from ₹1,000 to ₹9,999 and ₹1 below that. Handle small values without zero or negative offers. Let the user adjust the bargaining strategy. These percentages are negotiation preferences, never measured discounts or predictions. Label budget-limited results.
6. If the current offer is already at or below target, never suggest paying more. Check missing inclusions and recommend accepting on price if checks pass. Between target and ceiling, offer a final counter at target. Above ceiling, start at opening, then progress to target and hold. Never raise the ceiling because the seller raises or lowers a quote. Revalue when the actual product or bundle changes. Show quote minus target as a possible reduction only when positive.
7. With too little evidence, show a verified alternative if available, its exact terms and a useful next step. With no defensible match say “I can't verify a fair price yet.” Offer to capture a second shop quote, request an itemised bill or scan a label. Never manufacture three prices to fill the screen.

## Result screen and conversation

Use one prominent target amount with smaller opening and walk-away amounts, the seller's latest price, and a plain-language action. Show whether this is a local paid-price benchmark, an online asking-price comparison or a provisional alternative. Show confidence reasons and the time last checked. A tap opens included and excluded sources, total-cost breakdowns, inspection findings and calculation steps. Keep the main action and numeric keypad accessible with one hand. Support large text, dark mode and non-colour indicators.

Include English, Tamil and Tanglish negotiation templates that work offline. Keep the private ceiling off the seller-facing screen. Example lines for a synthetic seat-cover session follow.

- “முன் சீட்டுக்கும் பின் சீட்டுக்கும் சேர்த்தா? ஃபிட்டிங் கட்டணம் தனியா?”
- “Fitting serthu ₹5,400-ku mudiyuma?”
- “Can you write the material and warranty on the bill?”

Use actual calculated amounts, never fabricate rival quotes, and avoid accusing the seller. Allow switching languages mid-session. No continuous microphone or covert recording.

## Engineering and privacy

Default to Kotlin, Jetpack Compose, CameraX, Room and a Python FastAPI backend unless the workspace already offers a better maintained fit. Keep a single pricing implementation. If server-side, cache the last valid result with its evidence fingerprint and expiry, allow offline counteroffers against that result, and invalidate it on any material edit. Provide a local SQLite backend for single-user development. Avoid introducing a mandatory cloud account or database cluster.

Keep mobile capture, inspection rules, provider adapters, evidence storage, valuation, negotiation and history separable. Define typed, versioned request and response schemas. Include session and revision IDs, evidence IDs, nullable price fields, reason codes and next action. Validate model output. Implement bounded timeouts, cancellation, retries, rate limits and per-session cost limits. Do not expose API secrets in the APK or logs. Provide an authenticated HTTPS configuration for use away from home, plus emulator and physical phone setup. Do not expose an unauthenticated development server publicly.

Default to local history. Strip image metadata, offer cropping and receipt redaction, and obtain consent before uploading photos or personal information. Send only necessary fields. Never send the seller's quote or private budget to price-search providers. Avoid retaining raw uploads on the server. Provide deletion for images, sessions and derived data. Sharing or community uploads are off by default and outside the first release.

## Required automated tests and demonstrations

Use explicitly synthetic fixtures for reproducible tests. Do not present these examples as researched prices.

- Three independent recent paid totals of ₹5,800, ₹6,000 and ₹6,200 for the same documented fitted set, with no cheaper confirmed alternative and no budget. Expect ₹6,000 reference and ceiling, ₹5,700 target and ₹5,400 opening. A quote of ₹8,500 leaves ₹2,800 possible reduction to target. At ₹5,500 do not counter higher.
- Repeat with seller quotes of ₹4,000 and ₹12,000. The benchmark stays identical. A private ₹5,500 budget changes the strategy only.
- Unlabelled seat-cover photo with a premium claim. Ask for the material label and installation terms. If still unknown, do not generate a premium valuation.
- ₹4,900 supply-only plus documented ₹900 fitting equals ₹5,800 fitted. Unknown fitting blocks inclusion. Reject a front-pair listing, a wholesale carton, an expired deal and a duplicate marketplace listing.
- One eligible offer, three conflicting prices, conflicting OCR, stale cache, denied camera or location, offline mode, missing credentials and provider timeout each produce useful honest states.
- Test Tamil text rendering, edits while a search is pending, receipt correction, history deletion and the absence of secrets or precise location in logs. Verify demo records cannot enter production results.
- Run an Android UI journey from input through inspection, negotiation and saved purchase. Run a real provider smoke test only if authorised and configured. Record which checks actually ran.

## Delivery

Deliver the Android source, backend, migrations, category rules, configuration template, seeded test fixtures, automated tests and a README with exact Windows PowerShell commands for setup, backend startup, phone connection, testing and APK installation. Include source links to the official documentation used for external providers. Build a debug APK if the SDK is available. Report its path, tests passed or skipped, actual provider status, unresolved limitations and the shortest route to a live phone test. If any dependency is blocked, complete all independent work and distinguish a functioning manual build from a verified live search build.

Defer public crowdsourcing, merchant accounts, continuous voice coaching and full multi-line contractor quotation analysis until this end-to-end shopping flow works.
