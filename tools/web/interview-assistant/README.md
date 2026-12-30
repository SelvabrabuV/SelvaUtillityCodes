# Interview Assistant

An assistant for the person who runs a Salesforce interview. It follows the transcript while you talk, suggests the next question, keeps the candidate's claims and evidence, and prepares the assessment afterwards. It runs only on your computer.

| | |
| --- | --- |
| Id | `interview-assistant` |
| Platform | web (local, `http://127.0.0.1:4140`) |
| Tech | Python, FastAPI, SQLite, React, TypeScript, Vite, Tailwind |
| Status | building, see [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) |

## Run

You need Windows 10 or 11, Python 3.11 or newer, and Node.js 20.19 or newer.

1. Double-click `start.bat`. The first start installs everything and takes a few minutes. Your browser then opens Interview Assistant.
2. Open **Settings**, choose the AI provider, store your API key, and allow sending. Without this step Interview Assistant works offline with its question banks.
3. To stop, double-click `stop.bat`.

More detail: [docs/INSTALLATION.md](docs/INSTALLATION.md) and [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).

## An interview, step by step

1. **New interview**: name, role profile, round, date.
2. **Prepare**: add the resume and job description, correct the extracted projects, and create a plan.
3. **Live**: press Start and confirm that everyone agreed to the transcription. Open **Transcript sources** and connect Smeargle or another source. If the source does not know who is who, choose the candidate once.
4. Ask one of the three suggested questions, or use the controls (harder, easier, ownership, failure scenario and so on). `Alt+/` lists the shortcuts. **Compact** opens a small window that stays on top of your call.
5. **End**, then rate what you covered. Suggested ratings count only after you approve them.
6. Generate the assessment, choose the outcome yourself, and export.

To try it without a call, import a file from `samples/` in Transcript sources. All samples are invented.

## Behavior

- **Reads:** transcripts from Smeargle (its database, read only, or its local service), a growing file, a local web address or WebSocket, or an imported TXT, VTT, SRT, JSON or DOCX file.
- **Writes:** only to `%LOCALAPPDATA%\InterviewAssistant` (database, resumes, exports, backups, logs). Editing a prompt in Settings changes the file in `content/prompts/`.
- **Excel:** import your assessment matrix once under **Excel template**. Each export fills a new copy. The original is never changed, and old ratings in it are cleared from the copy.
- **Sends:** nothing, until you allow an AI provider in Settings. Then transcript, resume and notes go to that provider, with the candidate's name, e-mail addresses, phone numbers, links and ID numbers replaced.
- **Never:** records audio, chooses an outcome, or reports suspected cheating. A topic you did not cover is "Not assessed" and does not lower the result.

## Backup

```
powershell -ExecutionPolicy Bypass -File scripts\backup.ps1
powershell -ExecutionPolicy Bypass -File scripts\restore.ps1 -From <file.zip>
```

Stop Interview Assistant before you restore. API keys are not part of a backup.

## Limits

- Windows only, one user, one computer.
- The offline rules choose questions and collect claims, but they do not judge whether an answer is correct.
- Redaction does not recognise the names of other people or clients. Add them in Settings.
- Costs are estimates. Check the prices in `content/models.yaml` against your provider.
- Excel charts, drawings and form controls may not survive in a filled copy. Interview Assistant warns when a template has them.

## Development

`scripts\setup.ps1 -Dev`, then `scripts\check.ps1 -E2E`. See [AGENTS.md](AGENTS.md) and [docs/](docs/).
