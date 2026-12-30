# Test plan

Run `scripts\check.ps1 -E2E`. Tests use a temporary data folder, an in-memory key store, and no network.

| Part | Covers |
| --- | --- |
| `test_transcript.py` | duplicates, partials, corrections, order, restart, formats, read-only Smeargle database, growing file, consent |
| `test_network_sources.py` | REST, Smeargle REST and WebSocket against real local servers, with outages |
| `test_engine.py` | all sample interviews offline; with a fake model: cancelling, stale answers, outage, limits, invented quotes, accusations, minute 5 at minute 45, isolation, prompt injection |
| `test_results.py` | scoring, not assessed, reports for every sample, every export, Excel copy |
| `test_safety.py` | redaction, privacy gate, keys, foreign sites, provider errors, deletion, retention, backup, migration, knowledge |
| `lib.test.ts` | line order, clock, shortcuts |
| `test_e2e.py` | complete interview, shortcuts, compact view, crash and reconnect, sources, all pages, in Edge or Chrome at 1366x768 and 1920x1080 |

## Scenarios from the specification

| Scenario | Where |
| --- | --- |
| Strong architect, strong developer, generic answers, alternative solution, imperfect grammar, incomplete | samples 01, 02, 03, 06, 07, 08 |
| Changed project context, self-correction | samples 04, 05 |
| Several interviewers, wrong speakers | samples 09, 10 |
| AI outage, duplicate events, restart | test code with sample 01 |

Sample 11 adds an answer that tries to instruct the AI.

## Not covered by automatic tests

- The quality of a real model's judgement. The tests use a fake model.
- Whether the compact window really stays above a call window. The test only opens and uses it.
- A complete real call.
