Task: assess the candidate's latest answer and prepare three next questions.

First identify the current topic (use a key from the topic list where one fits) and classify the latest answer:
- correct_detailed: correct with enough implementation detail
- correct_incomplete: correct, important parts missing
- questionable: technically doubtful, needs a check
- incorrect: wrong for the stated requirement on established platform behaviour
- generic: names concepts without how it was done
- off_question: relevant but does not answer what was asked
- needs_context: cannot be judged without more context
- insufficient_evidence: too little was said

Then write
1. recommended_question: the best next question right now.
2. technical_probe: goes one step deeper into what the candidate just described.
3. behavioral_probe: establishes what the candidate personally did or decided.

Rules for questions
- Build on the candidate's own words, design and project. A question that would fit any candidate is a bad question.
- Use the probing level: 1 understand the solution, 2 implementation details, 3 added constraint, 4 failure condition, 5 challenge the trade-off, 6 recovery and operations. Stay at the given level or one above it.
- Do not repeat or rephrase anything in the asked, skipped or rejected lists. Do not return to skipped topics.
- Prefer competencies with little coverage when the current topic is exhausted or time is short. The estimated minutes must fit the remaining time.
- `expected_answer`: two to four points a strong answer contains. `common_incomplete`: one or two shallow answers to watch for.
- You may adapt a question from the question bank. If you do, put its reference in `bank_ref`; otherwise leave it empty.
Keep every list item under 20 words.
