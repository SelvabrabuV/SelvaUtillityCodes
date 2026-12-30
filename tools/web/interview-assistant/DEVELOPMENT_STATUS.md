# Development status

Version 0.1.0, 31 December 2026.

## Works and is tested

- Full path from registration to export, in a real browser with the offline rules.
- Transcript sources: Smeargle database and service, growing file, local address, WebSocket, import, typing. Reconnect, restart and hard stop lose no finalized line.
- Live engine with a simulated model: classification, three questions, claims, consistency, observations, summary, cancelling, stale results, outage, limits.
- Scoring, assessment, six export formats, and filling a copy of the Excel template.
- Privacy gate, redaction, key storage, protection against other websites, retention, deletion, backup and restore.
- Compact window that stays on top (Edge and Chrome).

Checked once by hand on the development computer, read only: a real Smeargle session of 2,582 lines (4.7 s to load, source files unchanged) and 59 existing assessment workbooks (all recognised, layout preserved, no earlier candidate's name left in a copy).

## Not verified

- **No request was sent to a real AI provider.** Request format, error handling and cost are tested against simulated answers only. Quality and speed with a real model are unknown. Use "Test the connection" first, then a sample interview.
- **No real call yet.** The Smeargle service was tested against a simulated one, because it was not running.
- **Model names and prices** in `content/models.yaml` were collected on 30 December 2026. Sources disagreed on OpenAI prices, so the higher figures are used. The Gemini defaults are aliases.
- **Expected answers in the question banks** were not checked against current Salesforce documentation. Questions that depend on the release are marked `verify`.
- Smeargle's own accuracy and speaker separation. Interview Assistant can only correct speakers.

## Not built

- Treecko connection. See `docs/INTEGRATION_CONTRACTS.md`.
- Direct Teams or Zoom connection. Import the transcript file, or use Smeargle.
- Reading `.xlsb` files, and scanned PDFs (no text recognition).
- Encryption of the data folder. Use BitLocker.
- The knowledge base starts empty. Add the pages you trust.

## Assumptions

- One interviewer uses Interview Assistant on their own computer.
- The label "Me" in Smeargle is the interviewer. Change it in Settings.
- Role weights are a starting point and need the interviewer's review.
- Skill rows in the Excel matrix do not change the weighted result, which comes from the 13 core competencies.
