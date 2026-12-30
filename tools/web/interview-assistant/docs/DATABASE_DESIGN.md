# Database design

SQLite in `%LOCALAPPDATA%\InterviewAssistant\interview-assistant.db`, WAL mode, foreign keys on. Alembic updates it at start. The models are in `src/backend/interview_assistant/models.py`.

| Area | Tables |
| --- | --- |
| Candidate | `candidates`, `resumes`, `candidate_projects`, `job_descriptions` |
| Interview | `interview_sessions`, `role_profiles`, `competency_definitions` |
| Transcript | `transcript_sources`, `transcript_events`, `transcript_revisions`, `transcript_fts` (FTS5) |
| Analysis | `questions`, `answers`, `candidate_claims`, `consistency_checks`, `evidence_notes`, `follow_up_plans` |
| AI log | `ai_analysis_results`, `prompt_versions`, `model_usage` |
| Result | `competency_scores`, `assessment_reports`, `excel_templates` |
| Memory | `interviewer_preferences`, `feedback_history`, `question_banks`, `kb_documents`, `kb_fts` (FTS5) |
| Settings | `application_settings` |

- Text ids are UUIDs. Times are UTC text in ISO 8601 with milliseconds, so they sort as text.
- `transcript_events` is unique on (`session_id`, `event_id`). `original_text` keeps the first version. `transcript_revisions` keeps every replaced one.
- `competency_scores.rating` is `NULL` when not assessed. `suggested_rating` is separate and is never used in a result.
- `prompt_versions` stores the text of each prompt used, by hash. Each analysis row points to it.
- Deleting an interview deletes everything below it. The candidate and resume files go too when no other interview uses them. Feedback votes and the lessons you wrote stay, without the comment and without a link to the interview.
- Triggers keep `transcript_fts` in step on insert, update and delete.
