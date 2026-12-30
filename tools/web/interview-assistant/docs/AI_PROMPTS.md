# Prompts, question banks and models

## Prompts

Each file in `content/prompts/` is joined to `_shared.md`, which holds the rules on evidence, fairness and accuracy. Files are read on every request, so an edit works at once. The text of every version used is stored.

| Prompt | Used for | Model |
| --- | --- | --- |
| `live_questions` | classification of the answer and three questions | fast |
| `live_evidence` | claims, consistency, evidence, observations | fast |
| `question_control` | one question for a control button | fast |
| `summary` | running summary | fast |
| `resume`, `job_description` | extraction | fast |
| `preparation`, `competency`, `report`, `explain` | plan, suggested ratings, assessment, checking a statement | deep |

The output schemas are in `src/backend/interview_assistant/ai/schemas.py`. A prompt cannot switch off the checks in `guardrails.py`.

## Question banks

One YAML document per bank in `content/question_banks/`. A bank edited in the app is stored in the database and wins over the file.

| Field | Meaning |
| --- | --- |
| `level` | 1 basics, 2 implementation, 3 design choices, 4 failure and recovery, 5 trade-offs and scale, 6 production reality |
| `diff` | difficulty 1 to 5 |
| `comp` | key from `competencies.yaml` |
| `kind` | `technical` or `behavioral` |
| `min` | minutes |
| `q`, `strong`, `weak`, `then` | question, points of a good answer, usual incomplete answers, follow-up |
| `when` | offer it only after the candidate said one of these phrases |
| `verify` | check the answer against current documentation |

The expected answers were written for this project and not checked against current Salesforce documentation. Treat them as an interviewer's notes.

## Models

`content/models.yaml` lists providers, default models and prices. Settings can override the model names. Claude Opus 5.6, the default deep model for Claude, requires 30-day data retention at Anthropic; choose another model if your organisation uses zero data retention.

## Learning

Feedback changes which questions are offered and adds the lessons you typed to later requests. No model is trained. Comments and answers from one interview are not used in another.
