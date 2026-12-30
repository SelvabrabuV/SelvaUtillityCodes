# Troubleshooting

| Problem | What to do |
| --- | --- |
| `start.bat` says that the port is used | Copy `config.example.env` to `.env` and set another `INTERVIEW_ASSISTANT_PORT` |
| Interview Assistant does not start | Read `%LOCALAPPDATA%\InterviewAssistant\logs\errors.log` and `interview-assistant.log`. Run `scripts\setup.ps1` again |
| "The frontend is not built" | Run `scripts\setup.ps1` |
| "Offline rules" although a key is stored | The live page shows the reason: sending is not allowed, local-only mode is on (in Settings or for this interview), or a limit is reached |
| No analysis after an answer | The speaker must be Candidate. Open Transcript sources, "Who is who" |
| Smeargle: no lines | Check the database path in Settings. Choose the session by hand if the newest one is not your call |
| "Reconnecting" on a source | Interview Assistant keeps trying. Lines written meanwhile are fetched when the source is back |
| Suggestions are slow | Diagnostics shows answer times. Use a faster model, or switch off "Track claims and consistency" |
| The compact window does not open | Allow pop-ups for `127.0.0.1:4140`. The window stays on top in Edge and Chrome only |
| Excel: a rating is missing | Open Excel template and check which row belongs to which skill |
| Excel: another candidate's text in a copy | Interview Assistant lists cells that keep their text. Add them to the mapping, or clear them in your template and import it again |
| A PDF resume has no text | It is a scan. Paste the text instead |
