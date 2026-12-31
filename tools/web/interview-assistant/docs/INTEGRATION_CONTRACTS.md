# Integration contracts

## Transcript event

```json
{"event_id": "abc-1", "speaker": "candidate", "speaker_label": "Speaker 2", "timestamp": "2026-12-01T10:00:00.000Z",
 "text": "We used Change Data Capture.", "is_final": true, "sequence": 12, "deleted": false}
```

- `event_id` is stable for a line. Send the same id again to correct it. With `deleted: true` the line is marked as removed, not erased.
- `speaker` is `interviewer`, `interviewer2`, `candidate` or `unknown`. With `unknown`, send `speaker_label`; the interviewer maps it once.
- A `timestamp` without a zone is taken as local time.
- Common names from other tools also work: `id`, `segment_id`, `content`, `utterance`, `speaker_name`, `created_at`, `offset_sec`, `start`, `seq`.

## Sending events to Interview Assistant

- `POST /api/interviews/{id}/transcript/events` with a list of up to 2,000 events.
- `ws://127.0.0.1:4140/ws/ingest/{id}` with one event or a list per message. The reply `{"ok": true, "received": 1, "changed": 1}` comes after the data is saved. Repeat anything that was not acknowledged. Consent must be confirmed in the interview first.

## Letting Interview Assistant fetch events

| Source | Contract |
| --- | --- |
| Local address | `GET` returns a list of events, or `{"events": [...]}`. Polled every second |
| Local WebSocket | Interview Assistant connects and reads events. It reconnects after a break |
| Growing file | TXT, VTT, SRT or JSON. Lines are identified by position |
| Smeargle database | Tables `sessions` and `transcript_segments`, opened with `mode=ro` |
| Smeargle service | `GET /api/transcripts` and `GET /api/transcripts/{id}` on port 4130 |

Only addresses on this computer are accepted.

## AI providers

OpenAI and Claude use their official SDKs. Gemini and "custom" use the OpenAI SDK with another address. A custom server must support `response_format` with a JSON schema.

## Treecko

Not connected. Treecko has no general completion API, and its guide does not allow other apps to call internal ones. If it gets an OpenAI-compatible address, enter it as the custom provider.
