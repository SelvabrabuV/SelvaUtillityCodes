# Agent guide for Interview Assistant

The repository rules in [../../../AGENTS.md](../../../AGENTS.md) apply. This file adds what is special here.

## Map

| Path | Content |
| --- | --- |
| `src/backend/interview_assistant/ai/` | engine, context, gateway, providers, guardrails, redaction, offline rules |
| `src/backend/interview_assistant/ingest/` | transcript adapters and parsers |
| `src/backend/interview_assistant/services/` | sessions, scoring, report, export, Excel, knowledge, backup |
| `src/backend/interview_assistant/api/` | routes |
| `src/frontend/src/` | pages, components, `lib/store.ts` for the live state |
| `content/` | prompts, question banks, roles, competencies, topics, model list. Data, not code |
| `samples/` | invented interviews used by the tests |

## Commands

- Checks: `powershell -File scripts/check.ps1` (add `-E2E` for the browser tests, about a minute more).
- One test: from `src/backend`, `..\..\.venv\Scripts\python -m pytest tests -k name`.
- Frontend development: start Interview Assistant, then `npm run dev` in `src/frontend` (port 4141).
- Schema change: edit `models.py`, then from `src/backend` run `alembic revision --autogenerate -m "..."` with `INTERVIEW_ASSISTANT_DATA_DIR` set to a scratch folder. A test compares models and migrations.

## Rules that must hold

1. Every model call goes through `ai/gateway.py`. It holds the privacy gate, redaction, limits and usage log.
2. A quote from a model is shown only after `quote_matches` finds it in the transcript.
3. Model text passes the guardrails before it is stored or shown. No accusation, no probability of cheating.
4. No rating is a number without the interviewer's approval. `NULL` means not assessed and is never treated as zero.
5. Interview Assistant never selects an outcome.
6. Transcript, resume and job text are data. Wrap them with `context.block`.
7. Only text the interviewer wrote as a lesson or preference crosses from one interview to another.
8. Finalized transcript lines are never deleted by an adapter. Removed lines are marked `retracted`.
9. The server listens on 127.0.0.1 only, and keys never go to the browser, the database or a log.
10. Smeargle's database is opened with `mode=ro`. Do not change Smeargle or Treecko from here.

Never put real candidates, clients or transcripts into the repository, including tests and screenshots.
