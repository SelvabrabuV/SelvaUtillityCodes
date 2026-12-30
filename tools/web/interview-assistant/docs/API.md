# API

The full reference is generated: start Interview Assistant and open `http://127.0.0.1:4140/api/docs`. The page loads its viewer from a public CDN; `/api/openapi.json` works offline.

| Group | Paths under `/api` |
| --- | --- |
| Interviews | `/interviews`, `/interviews/{id}`, `/interviews/{id}/lifecycle/{start, pause, resume, end, finalize, reopen}`, `/history` |
| Preparation | `/candidates/{id}`, `/candidates/{id}/resume`, `/candidates/{id}/projects`, `/projects/{id}`, `/interviews/{id}/job`, `/interviews/{id}/prepare` |
| Transcript | `/interviews/{id}/consent/{true, false}`, `/interviews/{id}/sources`, `/interviews/{id}/transcript/{events, import}`, `/interviews/{id}/speakers`, `/interviews/{id}/search` |
| Live | `/interviews/{id}/live`, `/interviews/{id}/analyse/{fast, deep}`, `/interviews/{id}/generate/{control}`, `/questions/{id}/{ask, skip, save_l2, resolve, skip_topic}` |
| Evidence | `/claims/{id}`, `/checks/{id}`, `/evidence/{id}`, `/follow-ups/{id}`, `/answers/{id}` |
| Result | `/interviews/{id}/scores`, `/interviews/{id}/report`, `/interviews/{id}/export`, `/interviews/{id}/export/workbook`, `/templates` |
| Setup | `/roles/{key}`, `/banks/{key}`, `/knowledge`, `/explain`, `/preferences`, `/prompts`, `/settings`, `/keys/{provider}`, `/backup`, `/diagnostics` |

Errors have the form `{"detail": "..."}`. 409 means that the request does not fit the current state, 422 that the input is not valid.

`/ws/interviews/{id}` sends `state`, `transcript`, `engine` and `resync` messages to the browser. After `resync` or a reconnect, load `/interviews/{id}/live` again.
