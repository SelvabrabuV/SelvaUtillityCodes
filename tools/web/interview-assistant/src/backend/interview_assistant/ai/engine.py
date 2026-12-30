"""Real-time analysis of one interview.

Runs when a candidate answer looks complete: a pause (debounce), the interviewer speaking
again, or a maximum wait during a long answer. Two model calls run side by side: one for
the assessment and next questions (what the interviewer waits for), one for the evidence
register. A newer run replaces an older one, and an outdated answer is not shown."""
from __future__ import annotations

import asyncio
import logging
import time
from collections import Counter

from sqlalchemy import select

from ..db import tx
from ..models import (
    AIAnalysisResult, Answer, CandidateClaim, ConsistencyCheck, EvidenceNote, FollowUpPlan, InterviewSession, Question,
    QuestionBank, RoleProfile, TranscriptEvent, uid,
)
from ..services import hub, preferences, sessions, settings
from . import context, gateway, rules
from .gateway import AIUnavailable
from .guardrails import is_accusation, norm, quote_matches, scrub_list, scrub_text
from .schemas import LiveEvidence, LiveQuestions, QuestionOut, SummaryOut

log = logging.getLogger("interview_assistant.engine")
KINDS = ("recommended", "technical", "behavioral")
RESTART_WINDOW = 4.0  # a run younger than this is replaced; an older one may finish first


def publish_state(session_id: str) -> None:
    with tx() as s:
        if s.get(InterviewSession, session_id) is None:
            return
        state = sessions.live_state(s, session_id)
    state["engine"] = engines[session_id].status() if session_id in engines else idle_status(session_id)
    hub.publish(session_id, "state", state)


def idle_status(session_id: str) -> dict:
    with tx() as s:
        ok, reason = gateway.availability(s.get(InterviewSession, session_id))
    return {"running": False, "mode": "ai" if ok else "rules", "notice": reason, "warnings": []}


# ---------- evidence checks ----------

def verified(refs, lines: dict[int, TranscriptEvent]) -> list[dict]:
    """Keep only quotes that exist in the transcript. A wrong line number is repaired."""
    out = []
    for r in refs:
        e = lines.get(r.line)
        if e is None or not quote_matches(r.quote, e.text):
            e = next((x for x in lines.values() if quote_matches(r.quote, x.text)), None) if len(norm(r.quote)) >= 12 else None
        if e is not None:
            out.append({"line": e.ingest_no, "event_pk": e.id, "quote": r.quote, "timestamp": e.timestamp})
    return out


def similar(a: str, b: str) -> bool:
    x, y = set(norm(a).split()), set(norm(b).split())
    return bool(x and y) and len(x & y) / len(x | y) >= 0.7


# ---------- questions ----------

def _pick_context(s, session_id: str, latest: str) -> rules.PickContext:
    sess = s.get(InterviewSession, session_id)
    role = s.get(RoleProfile, sess.role_key)
    qs = s.scalars(select(Question).where(Question.session_id == session_id)).all()
    bad, good = preferences.bank_votes(s)
    said = " ".join(s.scalars(select(TranscriptEvent.text).where(
        TranscriptEvent.session_id == session_id, TranscriptEvent.speaker == "candidate", TranscriptEvent.is_final.is_(True))))
    return rules.PickContext(
        banks=[{**b.data, "key": b.key, "favorite": b.favorite} for b in s.scalars(select(QuestionBank).where(QuestionBank.enabled.is_(True)))],
        role_banks=role.question_banks or [], topic=sess.topic_override or sess.current_topic, level=sess.probing_level,
        difficulty=sess.difficulty, said=said, latest=latest,
        used_refs={q.bank_ref for q in qs if q.bank_ref and q.status != "superseded"}
        | {q.bank_ref for q in qs[-6:] if q.bank_ref},
        rejected=bad, liked=good, covered=Counter(a.competency for a in s.scalars(select(Answer).where(Answer.session_id == session_id))),
        skipped_topics=sess.skipped_topics or [], minutes_left=sessions.minutes_left(sess),
    )


def _bank_questions(s, session_id: str, latest: str, kinds=KINDS) -> list[dict]:
    ctx, out, seen = _pick_context(s, session_id, latest), [], set()
    for kind in kinds:
        p = rules.pick(ctx, kind="behavioral" if kind == "behavioral" else "technical", exclude=seen)
        if p:
            seen.add(p.ref)
            trigger = next((w for w in p.branch.get("when") or [] if rules.has(w, latest)), None)
            why = f"The candidate mentioned {trigger}." if trigger else f"From the {p.bank} question bank, level {p.branch.get('level', 1)}."
            out.append(p.to_question(kind, why))
    return out


def _add_questions(s, session_id: str, items: list[dict], analysis_id: str | None, replace: tuple[str, ...]) -> list[Question]:
    for q in s.scalars(select(Question).where(Question.session_id == session_id, Question.status == "suggested", Question.kind.in_(replace))):
        q.status = "superseded"
    rows = [Question(id=uid(), session_id=session_id, analysis_id=analysis_id, status="suggested", **i) for i in items]
    s.add_all(rows)
    return rows


def _from_model(kind: str, q: QuestionOut, lines) -> dict | None:
    if not q.question.strip() or is_accusation(q.question):
        return None
    comps = {t["competency"] for t in rules.topics()} | {"solution", "scalability", "recovery", "ownership", "communication"}
    return {
        "kind": kind, "origin": "ai", "bank_ref": q.bank_ref if "/" in q.bank_ref else "", "question": q.question.strip(),
        "reason": scrub_text(q.reason)[0], "expected_answer": scrub_list(q.expected_answer), "common_incomplete": scrub_list(q.common_incomplete),
        "follow_up": "" if is_accusation(q.follow_up) else q.follow_up, "difficulty": q.difficulty, "level": q.level,
        "competency": q.competency if q.competency in comps else rules.topic_competency(q.topic), "topic": q.topic[:80],
        "evidence": verified(q.evidence, lines), "minutes": max(0.5, min(q.minutes, 20)),
    }


def _bank_excerpt(s, session_id: str, latest: str) -> str:
    """A few fitting bank questions the model may adapt."""
    ctx, out, seen = _pick_context(s, session_id, latest), [], set()
    for kind in ("technical", "technical", "technical", "technical", "behavioral"):
        p = rules.pick(ctx, kind=kind, exclude=seen)
        if p:
            seen.add(p.ref)
            out.append(f"{p.ref} (level {p.branch['level']}): {p.branch['q']}")
    return "\n".join(out)


class SessionEngine:
    def __init__(self, session_id: str):
        self.id = session_id
        self.gen = 0
        self.timer: asyncio.Task | None = None
        self.task: asyncio.Task | None = None
        self.summary_task: asyncio.Task | None = None
        self.started = 0.0
        self.first_pending: float | None = None
        self.rerun = False
        self.notice = ""
        self.mode = ""
        self.warnings: list[str] = []

    def status(self) -> dict:
        base = idle_status(self.id)
        return {
            "running": bool(self.task and not self.task.done()), "mode": self.mode or base["mode"],
            "notice": self.notice or base["notice"], "warnings": self.warnings,
        }

    # ----- triggers -----
    def on_events(self, events: list[TranscriptEvent]) -> None:
        cfg = settings.get().analysis
        if not cfg.auto:
            return
        finals = [e for e in events if e.is_final and not e.retracted]
        now = time.monotonic()
        if any(e.speaker == "candidate" for e in finals):
            self.first_pending = self.first_pending or now
            left = cfg.max_wait_seconds - (now - self.first_pending)
            self._arm(max(0.05, min(cfg.debounce_seconds, left)))
        elif self.first_pending and any(e.speaker in ("interviewer", "interviewer2") for e in finals):
            self._arm(min(0.4, cfg.debounce_seconds))  # the answer is over

    def _arm(self, delay: float) -> None:
        if self.timer:
            self.timer.cancel()

        async def wait():
            await asyncio.sleep(delay)
            self.timer = None
            self.start("auto")

        self.timer = asyncio.create_task(wait())

    def start(self, trigger: str, deep: bool = False) -> None:
        if self.timer:  # this run covers what the timer was waiting for
            self.timer.cancel()
            self.timer = None
        if self.task and not self.task.done():
            if trigger == "auto" and time.monotonic() - self.started > RESTART_WINDOW:
                self.rerun = True  # let the nearly finished run complete, then go again
                return
            self.task.cancel()
        self.first_pending = None
        self.gen += 1
        self.started = time.monotonic()
        self.task = asyncio.create_task(self._run(self.gen, trigger, deep))

    async def stop(self) -> None:
        tasks = [t for t in (self.timer, self.task, self.summary_task) if t and not t.done()]
        for t in tasks:
            t.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)

    # ----- one run -----
    async def _run(self, gen: int, trigger: str, deep: bool) -> None:
        cfg = settings.get().analysis
        try:
            with tx() as s:
                sess = s.get(InterviewSession, self.id)
                if sess is None:
                    return
                after = 0 if deep else sess.analyzed_upto
                snap = context.build(s, self.id, after=after, recent_chars=cfg.recent_context_chars, deep=deep)
            if trigger == "auto" and len(snap.latest_answer) < cfg.min_answer_chars:
                return
            hub.publish(self.id, "engine", self.status() | {"running": True, "at": time.monotonic()})
            jobs = [self._questions(gen, snap, trigger, deep)]
            if cfg.evidence_tracking or deep:
                jobs.append(self._evidence(gen, snap, trigger, deep))
            for r in await asyncio.gather(*jobs, return_exceptions=True):
                if isinstance(r, Exception):
                    log.error("analysis failed", exc_info=r)
                    self.notice = "The analysis hit an internal error. See the log in Diagnostics."
            self._maybe_summarise(cfg)
        finally:
            if gen == self.gen:
                self.task = None
                publish_state(self.id)
                if self.rerun:
                    self.rerun = False
                    self._arm(0.05)

    def _stale(self, gen: int, s, snap: context.Snapshot) -> bool:
        cur = s.get(InterviewSession, self.id)
        return gen != self.gen or cur is None or cur.current_question_id != snap.session.current_question_id or (
            cur.topic_override != snap.session.topic_override) or cur.skipped_topics != snap.session.skipped_topics

    async def _questions(self, gen: int, snap: context.Snapshot, trigger: str, deep: bool) -> None:
        analysis_id, result = None, None
        try:
            with tx() as s:
                bank = _bank_excerpt(s, self.id, snap.latest_answer)
            user = "\n\n".join([snap.stable, context.block("question_bank", bank), snap.volatile])
            ans = await gateway.run("live_questions", LiveQuestions, user, session=snap.session, candidate_name=snap.candidate.name,
                                    deep=deep, trigger=trigger, upto=snap.upto)
            analysis_id, result = ans.analysis_id, ans.data
            self.mode, self.notice = "ai", ""
        except AIUnavailable as e:
            self.mode, self.notice = "rules", e.reason
        with tx() as s:
            if self._stale(gen, s, snap):
                if analysis_id and (row := s.get(AIAnalysisResult, analysis_id)):
                    row.status = "stale"
                return
            if result:
                self._apply_questions(s, snap, result, analysis_id)
            else:
                self._apply_rules(s, snap)
        publish_state(self.id)

    def _apply_questions(self, s, snap, r: LiveQuestions, analysis_id: str) -> None:
        sess = s.get(InterviewSession, self.id)
        warnings = []
        keys = {t["key"] for t in rules.topics()}
        topic = sess.topic_override or (r.current_topic if r.current_topic in keys else rules.detect_topic(snap.latest_answer, sess.current_topic))
        sess.current_topic = topic
        sess.current_subtopic = r.subtopic[:200]
        evidence = verified(r.evidence_references, snap.lines)
        if r.evidence_references and not evidence:
            warnings.append("The model's quotes did not match the transcript and were dropped.")
        cls, reason = r.answer_classification, scrub_text(r.classification_reason)[0]
        if not evidence and cls in ("incorrect", "questionable"):
            cls = "insufficient_evidence"
            reason = "The model gave no matching quote for its concern, so the answer is not classified."
        self._save_answer(s, snap, analysis_id, {
            "topic": topic, "subtopic": r.subtopic, "competency": r.competency if "skill-" not in r.competency else rules.topic_competency(topic),
            "classification": cls, "classification_reason": reason, "correct_points": scrub_list(r.correct_points),
            "missing_points": scrub_list(r.missing_points), "technical_concerns": scrub_list(r.technical_concerns),
            "considerations": scrub_list(r.architecture_considerations), "alternatives": scrub_list(r.alternative_approaches),
            "evidence": evidence, "requires_documentation_check": r.requires_documentation_check,
        })
        blocked = [q.question for q in s.scalars(select(Question).where(
            Question.session_id == self.id, Question.status.in_(("asked", "resolved", "skipped", "rejected", "saved_l2"))))]
        items = []
        for kind, q in zip(KINDS, (r.recommended_question, r.technical_probe, r.behavioral_probe)):
            item = _from_model(kind, q, snap.lines)
            if item and any(similar(item["question"], b) for b in blocked + [i["question"] for i in items]):
                item = None
            item = item or next(iter(_bank_questions(s, self.id, snap.latest_answer, (kind,))), None)
            if item:
                items.append(item)
        _add_questions(s, self.id, items, analysis_id, KINDS)
        self.warnings = warnings

    def _apply_rules(self, s, snap) -> None:
        sess = s.get(InterviewSession, self.id)
        if not sess.topic_override:
            sess.current_topic = rules.detect_topic(snap.latest_answer, sess.current_topic)
            sess.current_subtopic = ""
        s.flush()
        self._save_answer(s, snap, None, {
            "topic": sess.topic_override or sess.current_topic, "competency": rules.topic_competency(sess.topic_override or sess.current_topic),
            "classification": "insufficient_evidence",
            "classification_reason": "Offline rules do not judge technical correctness. Compare the answer with the expected points.",
        })
        _add_questions(s, self.id, _bank_questions(s, self.id, snap.latest_answer), None, KINDS)
        self.warnings = []

    def _save_answer(self, s, snap, analysis_id, fields: dict) -> None:
        if not snap.latest_answer:
            return
        words = [e for e in snap.lines.values() if e.speaker == "candidate" and e.text in snap.latest_answer]
        first, last = min(e.ingest_no for e in words), max(e.ingest_no for e in words)
        row = s.scalar(select(Answer).where(Answer.session_id == self.id, Answer.to_ingest >= first).order_by(Answer.created_at.desc()).limit(1))
        if row is None:
            row = Answer(id=uid(), session_id=self.id, from_ingest=first, question_id=snap.session.current_question_id)
            s.add(row)
        elif row.from_ingest < first:  # a later answer under the same analysis window
            row = Answer(id=uid(), session_id=self.id, from_ingest=first, question_id=snap.session.current_question_id)
            s.add(row)
        row.to_ingest, row.analysis_id = last, analysis_id
        for k, v in fields.items():
            setattr(row, k, v)

    # ----- evidence register -----
    async def _evidence(self, gen: int, snap: context.Snapshot, trigger: str, deep: bool) -> None:
        if not any(e.speaker == "candidate" for e in snap.new_events):
            return
        try:
            ans = await gateway.run("live_evidence", LiveEvidence, f"{snap.stable}\n\n{snap.volatile}", session=snap.session,
                                    candidate_name=snap.candidate.name, deep=deep, trigger=trigger, upto=snap.upto)
        except AIUnavailable:
            with tx() as s:
                if s.get(InterviewSession, self.id) is None:
                    return
                self._apply_rule_evidence(s, snap)
                if not gateway.availability(snap.session)[0]:  # offline on purpose: do not redo later
                    s.get(InterviewSession, self.id).analyzed_upto = snap.upto
            return
        with tx() as s:
            sess = s.get(InterviewSession, self.id)
            if sess is None:
                return
            self._apply_evidence(s, sess, snap, ans.data)
            # Never move past lines that were relabelled while the call ran.
            if sess.analyzed_upto == snap.session.analyzed_upto:
                sess.analyzed_upto = max(sess.analyzed_upto, snap.upto)

    def _claims(self, s) -> list[CandidateClaim]:
        return list(s.scalars(select(CandidateClaim).where(CandidateClaim.session_id == self.id).order_by(CandidateClaim.created_at)))

    def _new_claim(self, s, existing, *, statement, quote, event: TranscriptEvent, ownership, project="", topic="", related=()) -> CandidateClaim | None:
        q = norm(quote)
        for c in existing:
            cq = norm(c.quote)
            if (c.event_pk == event.id and (q in cq or cq in q)) or similar(c.statement, statement):
                return None
        sess = s.get(InterviewSession, self.id)
        sess.claim_counter += 1
        row = CandidateClaim(id=uid(), session_id=self.id, ref=f"C{sess.claim_counter:03d}", statement=statement, quote=quote, event_pk=event.id,
                             timestamp=event.timestamp, ownership=ownership, project=project, topic=topic, related=list(related),
                             verification_status="unverified", resolution_status="open", clarification="", origin="transcript")
        s.add(row)
        s.flush()
        existing.append(row)
        return row

    def _claim_at(self, existing, event_pk: int) -> str | None:
        return next((c.id for c in existing if c.event_pk == event_pk), None)

    def _new_check(self, s, existing, topic, earlier: dict, later: dict, explanation, question) -> None:
        for c in s.scalars(select(ConsistencyCheck).where(ConsistencyCheck.session_id == self.id)):
            if {c.earlier.get("event_pk"), c.later.get("event_pk")} == {earlier["event_pk"], later["event_pk"]}:
                return
        a, b = self._claim_at(existing, earlier["event_pk"]), self._claim_at(existing, later["event_pk"])
        s.add(ConsistencyCheck(id=uid(), session_id=self.id, claim_a_id=a, claim_b_id=b, topic=topic, earlier=earlier, later=later,
                               explanation=explanation, clarification_question=question))
        for c in existing:
            if c.id in (a, b) and c.verification_status == "unverified":
                c.verification_status = "needs_clarification"

    def _apply_evidence(self, s, sess, snap, r: LiveEvidence) -> None:
        existing, by_pk = self._claims(s), {e.id: e for e in snap.lines.values()}
        refs = {c.ref for c in existing}

        def candidate_only(items):
            return [v for v in items if by_pk[v["event_pk"]].speaker == "candidate"]

        for c in r.claims:
            v = candidate_only(verified([c], snap.lines))
            if v and not is_accusation(c.statement):
                self._new_claim(s, existing, statement=c.statement, quote=c.quote, event=by_pk[v[0]["event_pk"]], ownership=c.ownership,
                                project=c.project, topic=c.topic, related=[x for x in c.related_refs if x in refs])
        for k in r.consistency_checks:
            a, b = candidate_only(verified([k.earlier], snap.lines)), candidate_only(verified([k.later], snap.lines))
            if a and b and a[0]["event_pk"] != b[0]["event_pk"] and not is_accusation(k.clarification_question):
                self._new_check(s, existing, k.topic, a[0], b[0], scrub_text(k.explanation)[0], k.clarification_question)
        notes = list(s.scalars(select(EvidenceNote).where(EvidenceNote.session_id == self.id)))
        for e in r.evidence:
            v = verified([e], snap.lines)
            if v and not is_accusation(e.text) and not any(n.event_pk == v[0]["event_pk"] and n.kind == e.kind and similar(n.text, e.text) for n in notes):
                n = EvidenceNote(id=uid(), session_id=self.id, kind=e.kind, origin="ai", event_pk=v[0]["event_pk"], timestamp=v[0]["timestamp"],
                                 quote=e.quote, text=e.text, competency=e.competency)
                s.add(n)
                notes.append(n)
        for o in r.observations:
            v = candidate_only(verified(o.evidence, snap.lines))
            alt = scrub_list(o.alternative_explanations)
            # A pattern needs two separate quotes and an innocent explanation.
            if len({x["event_pk"] for x in v}) < 2 or not alt or is_accusation(o.clarification_question):
                continue
            if any(n.kind == "observation" and n.data.get("pattern") == o.pattern and n.status == "open" for n in notes):
                continue
            n = EvidenceNote(id=uid(), session_id=self.id, kind="observation", origin="ai", event_pk=v[0]["event_pk"], timestamp=v[0]["timestamp"],
                             quote=v[0]["quote"], text=o.pattern, data={
                                 "pattern": o.pattern, "evidence": v, "alternative_explanations": alt,
                                 "clarification_question": o.clarification_question, "validation_exercise": scrub_text(o.validation_exercise)[0]})
            s.add(n)
            notes.append(n)
        sess.knowledge_gaps = scrub_list(r.knowledge_gaps)[:15]
        known = [p.item for p in s.scalars(select(FollowUpPlan).where(FollowUpPlan.session_id == self.id))]
        for p in r.pending_validation:
            if p.item and not is_accusation(p.item) and not any(similar(p.item, k) for k in known):
                s.add(FollowUpPlan(id=uid(), session_id=self.id, kind="pending", item=p.item, competency=p.competency))
                known.append(p.item)

    def _apply_rule_evidence(self, s, snap) -> None:
        existing, by_no = self._claims(s), snap.lines
        lines = [(e.ingest_no, e.text) for e in snap.new_events if e.speaker == "candidate"]
        for f in rules.find_claims(lines):
            event = by_no[f.line]
            earlier = [(c.id, c.statement) for c in existing if c.event_pk != event.id]
            hit = rules.find_conflict(f, earlier)
            if not self._new_claim(s, existing, statement=f.text, quote=f.text, event=event, ownership=f.ownership, topic=f.topic) or not hit:
                continue
            old = next(c for c in existing if c.id == hit[0])
            if old.event_pk is None:
                continue
            self._new_check(
                s, existing, f.topic, {"quote": old.quote, "event_pk": old.event_pk, "timestamp": old.timestamp},
                {"quote": f.text, "event_pk": event.id, "timestamp": event.timestamp},
                f"The two statements about {hit[1]} differ. They may describe different projects, phases or requirements.",
                f"Earlier you mentioned {hit[1]} one way, and just now differently. Were those two different projects or phases, or did the design change?",
            )

    # ----- running summary -----
    def _maybe_summarise(self, cfg) -> None:
        if self.summary_task and not self.summary_task.done():
            return
        with tx() as s:
            sess = s.get(InterviewSession, self.id)
            if sess is None or not gateway.availability(sess)[0]:
                return
            rows = s.scalars(select(TranscriptEvent).where(
                TranscriptEvent.session_id == self.id, TranscriptEvent.is_final.is_(True), TranscriptEvent.ingest_no > sess.summary_upto,
            ).order_by(TranscriptEvent.ingest_no)).all()
            if sum(len(r.text) for r in rows) < cfg.summary_every_chars:
                return
            name = sessions.session_dict(s, sess)["candidate_name"]
            s.expunge_all()
        user = context.block("previous_summary", sess.rolling_summary) + "\n\n" + context.block("new_lines", "\n".join(context.line(r) for r in rows))

        async def work():
            try:
                ans = await gateway.run("summary", SummaryOut, user, session=sess, candidate_name=name, trigger="summary", upto=rows[-1].ingest_no)
            except AIUnavailable:
                return
            with tx() as s:
                cur = s.get(InterviewSession, self.id)
                if cur:
                    cur.rolling_summary, cur.summary_upto = scrub_text(ans.data.summary)[0], rows[-1].ingest_no

        self.summary_task = asyncio.create_task(work())


engines: dict[str, SessionEngine] = {}


def engine_for(session_id: str) -> SessionEngine:
    if session_id not in engines:
        engines[session_id] = SessionEngine(session_id)
    return engines[session_id]


async def drop(session_id: str) -> None:
    e = engines.pop(session_id, None)
    if e:
        await e.stop()


# ---------- interviewer controls ----------

REQUESTS = {
    "another": "A different question on the same topic, from another angle.",
    "harder": "A harder question on the same topic.",
    "easier": "An easier question on the same topic.",
    "challenge": "Respectfully challenge the architecture the candidate described: ask them to defend a trade-off or compare it with a real alternative.",
    "ownership": "Establish what the candidate personally built or decided in the project they described.",
    "behavioral": "A behavioural question about a real situation from the candidate's projects.",
    "earlier_claim": "Return to an earlier claim that is still unverified and ask for a detail that proves it.",
    "failure": "Introduce one realistic failure into the design the candidate described and ask what happens.",
    "next_level": "Go one step up the probing ladder on the same design.",
}


async def generate(session_id: str, action: str, slot: str = "recommended") -> Question:
    """Write one new question for a control button."""
    kind = "behavioral" if action in ("ownership", "behavioral") else slot if slot in KINDS else "recommended"
    with tx() as s:
        sess = s.get(InterviewSession, session_id)
        if action == "harder":
            sess.difficulty = min(5, sess.difficulty + 1)
        elif action == "easier":
            sess.difficulty = max(1, sess.difficulty - 1)
        elif action == "next_level":
            sess.probing_level = min(6, sess.probing_level + 1)
        level = {"failure": 4, "challenge": 5}.get(action, sess.probing_level)
        shown = s.scalar(select(Question).where(Question.session_id == session_id, Question.status == "suggested", Question.kind == kind))
        shown_text, shown_ref = (shown.question, shown.bank_ref) if shown else ("", "")
        s.flush()
        snap = context.build(s, session_id, after=sess.analyzed_upto, recent_chars=settings.get().analysis.recent_context_chars)
    item, analysis_id = None, None
    try:
        request = f"<request>\n{REQUESTS[action]}\nProbing level {level}. Difficulty {snap.session.difficulty}. Question now shown: {shown_text or 'none'}\n</request>"
        ans = await gateway.run("question_control", QuestionOut, "\n\n".join([snap.stable, snap.volatile, request]), session=snap.session,
                                candidate_name=snap.candidate.name, trigger=action, upto=snap.upto, use_cache=False)
        item, analysis_id = _from_model(kind, ans.data, snap.lines), ans.analysis_id
    except AIUnavailable as e:
        eng = engine_for(session_id)
        eng.mode, eng.notice = "rules", e.reason
    with tx() as s:
        if item is None and action == "earlier_claim":
            item = _claim_question(s, session_id, kind)
        if item is None:
            ctx = _pick_context(s, session_id, snap.latest_answer)
            ctx.level = level
            ever = {r for (r,) in s.execute(select(Question.bank_ref).where(Question.session_id == session_id)) if r}
            want = {"kind": "behavioral" if kind == "behavioral" else "technical",
                    "competency": {"failure": "recovery", "challenge": "solution", "ownership": "ownership"}.get(action)}
            # Prefer a question that was never on screen; reuse an unasked one only when none is left.
            p = rules.pick(ctx, exclude=ever, **want) or rules.pick(ctx, exclude={shown_ref}, **want)
            if p is None:
                raise sessions.Conflict("The question banks have no unused question for this. Add one in Question banks, or connect an AI provider.")
            item = p.to_question(kind, REQUESTS[action])
        row = _add_questions(s, session_id, [item], analysis_id, (kind,))[0]
    publish_state(session_id)
    return row


def _claim_question(s, session_id: str, kind: str) -> dict | None:
    used = {e.get("event_pk") for q in s.scalars(select(Question).where(Question.session_id == session_id)) for e in q.evidence}
    for c in s.scalars(select(CandidateClaim).where(
        CandidateClaim.session_id == session_id, CandidateClaim.verification_status.in_(("unverified", "needs_clarification")),
        CandidateClaim.event_pk.is_not(None),
    ).order_by(CandidateClaim.created_at)):
        if c.event_pk in used:
            continue
        return {
            "kind": kind, "origin": "bank", "bank_ref": "", "difficulty": 3, "level": 2, "competency": "ownership", "topic": c.topic, "minutes": 4,
            "question": f"Earlier you said: \"{c.quote[:220]}\" Can you walk me through how that worked in detail, and which part was yours?",
            "reason": "This claim has not been verified yet.", "expected_answer": ["Concrete components, data and sequence", "Own contribution separated from the team's"],
            "common_incomplete": ["Repeats the claim in other words"], "follow_up": "What went wrong with it, and how did you fix it?",
            "evidence": [{"event_pk": c.event_pk, "quote": c.quote, "timestamp": c.timestamp}],
        }
    return None
