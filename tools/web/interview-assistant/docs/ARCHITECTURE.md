# Architecture

One Python process on `127.0.0.1:4140` serves the API, two WebSockets and the built React app. All state is in one SQLite file. There is no cloud part and no Docker.

```
Smeargle DB / REST ─┐
file, REST, WS ─────┤→ ingest/adapters → runner.store → transcript_events (SQLite, WAL, FTS5)
paste, import, API ─┘                          │
                                               ├→ hub → /ws/interviews/{id} → browser
                                               └→ ai/engine (pause, new speaker, or maximum wait)
                                                     ├ live_questions → answer, topic, 3 questions
                                                     ├ live_evidence  → claims, checks, observations
                                                     └ summary        → running summary
                                                   ai/gateway → provider, or ai/rules offline
```

## Transcript

An event has a stable id inside its interview. The same id again is an update: a partial is replaced by the final text, an upstream edit adds a revision, and a manual correction wins over later upstream edits. Lines are ordered by time, then sequence. `ingest_no` records arrival, so a late line is still analysed. Every event is committed before it is shown or acknowledged. After a restart, sources reconnect and send again; duplicates have no effect.

## Analysis

The engine waits for a pause (2.5 s), for the interviewer to speak, or at most 40 s. A new answer replaces a run that is younger than 4 s; an older run finishes and the next one follows. A result is dropped as stale when the interviewer has meanwhile asked a question, changed the topic, or skipped one.

The request has independent layers. Stable ones come first so that providers can cache them: topics, profile, role, job, projects, preferences. Then come the running summary, all claims, open checks, gaps, coverage, asked questions, related earlier lines found by full-text search, and the recent conversation. The whole transcript is not resent. It is used in full only for the final assessment.

If a provider fails, is not allowed, or a limit is reached, the same step runs on offline rules, and the interface says so. Lines analysed offline because of an outage are analysed again by the model once it answers.

## Checks on model output

1. The structure is validated against a strict schema, with one retry.
2. Quotes must exist in the transcript. Without a matching quote, an "incorrect" classification becomes "not enough evidence", and claims, evidence and suggested ratings are dropped.
3. Sentences that accuse the candidate are removed.
4. An observation needs two separate quotes and another possible explanation.
5. Repeated questions are replaced from the banks.

These checks are in code and do not depend on the prompt. They cannot prove that technical advice is right, so the interviewer can correct every classification.

## Security

The server binds to 127.0.0.1 and rejects foreign `Host` and `Origin` headers, which blocks other websites and DNS rebinding. There is no login: any program running under your Windows account can reach it. Keys are in Windows Credential Manager. Data files are not encrypted by Interview Assistant; use BitLocker for that.

## Decisions

| Decision | Reason |
| --- | --- |
| One process, sync database calls on the event loop | One user. Calls are short, and it avoids locking between threads |
| Polling Smeargle's database | Its WebSocket carries audio for one connection and cannot be subscribed to |
| No Treecko dependency | Treecko has no general completion API, and its guide forbids calling internal ones. The "custom" provider fits any OpenAI-compatible address later |
| Content in YAML and Markdown | Banks, roles and prompts can be edited without code. Edits made in the app are kept in the database and win |
| openpyxl for Excel | Works without Excel. Each copy is reopened and compared with the template |
