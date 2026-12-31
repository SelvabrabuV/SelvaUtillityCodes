package com.selva.peram.core

import kotlinx.serialization.Serializable
import java.math.BigDecimal
import java.math.RoundingMode
import java.security.MessageDigest
import java.time.LocalDate
import java.time.format.DateTimeParseException
import java.time.temporal.ChronoUnit

/** Unvalidated pilot choices, kept in one place so real purchase outcomes can calibrate them. */
data class PricingConfig(
    val minCohort: Int = 3,
    val maxMadPercent: Int = 15,
    val maxSpreadPercent: Int = 150,
    /** Only tests may turn this on. */
    val allowSynthetic: Boolean = false,
)

enum class Reason {
    SYNTHETIC, ACTIVE_NEGOTIATION, NO_PRICE, NO_SOURCE, MRP_ONLY, WHOLESALE_MINIMUM, WHOLESALE_LEAD, UNAVAILABLE,
    CONDITIONAL_DISCOUNT, EXPIRED_OFFER, STALE, BAD_DATE, UNCONFIRMED_MATCH, MODEL_MISMATCH, MODEL_UNKNOWN,
    ATTRIBUTE_MISMATCH, ATTRIBUTE_UNKNOWN, CONDITION_MISMATCH, CONDITION_UNKNOWN, QUANTITY_MISMATCH,
    UNKNOWN_FEE, SERVICE_SCOPE_MISMATCH, NOT_DELIVERABLE, DUPLICATE_SELLER,
}

data class Exclusion(val reason: Reason, val detail: String = "")

data class CostLine(val label: String, val paise: Long)

/** One observation after every eligibility rule has run. Included when [exclusions] is empty. */
data class Judged(
    val observation: Observation,
    val exclusions: List<Exclusion>,
    val allInPaise: Long?,
    val lines: List<CostLine>,
    val level: GeoLevel,
    val cautions: List<String>,
) {
    val included: Boolean get() = exclusions.isEmpty()
}

enum class ResultKind { FIRM, DISPUTED, PROVISIONAL_ALTERNATIVE, NO_VERIFIED_PRICE }

enum class Basis { PAID, ASKING }

enum class NextStep { NONE, SETTLE_CONFLICT, ANSWER_QUESTION, CHECK_DISPUTED, SECOND_QUOTE }

enum class Confidence { LOW, MEDIUM, HIGH }

data class ConfidencePart(val level: Confidence, val reasons: List<String>)

data class Alternative(val judged: Judged, val conditions: Map<String, String>)

data class Valuation(
    val engineVersion: String,
    val kind: ResultKind,
    val basis: Basis?,
    val scope: GeoLevel?,
    val referencePaise: Long?,
    /** Set when a cheaper item that can really be bought capped the median. */
    val cappedBy: String?,
    val cohort: List<Judged>,
    val judged: List<Judged>,
    val blocking: List<String>,
    val alternatives: List<Alternative>,
    val identity: ConfidencePart,
    val quality: ConfidencePart,
    val price: ConfidencePart,
    val nextStep: NextStep,
    val trace: List<String>,
    val fingerprint: String,
    /** The last day this result may be used, ISO date. */
    val validUntil: String?,
)

data class Plan(val ceilingPaise: Long, val targetPaise: Long, val openingPaise: Long, val budgetLimited: Boolean)

enum class Action { ASK_PRICE, COUNTER_OPENING, COUNTER_TARGET, FINAL_COUNTER, HOLD, WITHIN_LIMIT, CHECK_THEN_ACCEPT, ACCEPT, GET_EVIDENCE }

data class Advice(val action: Action, val sayPaise: Long?, val possibleReductionPaise: Long?, val unchecked: List<String>)

/** The only implementation of money and eligibility decisions. Pure: same input, same output, no clock, no network. */
class PricingEngine(private val rules: RuleBook, private val config: PricingConfig = PricingConfig()) {

    fun value(request: DealRequest, observations: List<Observation>, today: LocalDate): Valuation {
        val family = rules.family(request.familyId)
        val trace = mutableListOf("Engine $VERSION, rules ${rules.version}, category ${family.name}, date $today")
        val known = Facts.known(family, request.attributes)
        val hasModel = request.model.isNotBlank()

        val conflicts = mutableListOf<String>()
        val blocking = mutableListOf<String>()
        for (field in family.fields) {
            if (!RuleBook.applies(field, known)) continue
            when (Facts.state(field, request.attributes)) {
                is FieldState.Known -> {}
                is FieldState.Conflict -> { conflicts += field.key; blocking += field.key }
                is FieldState.Open ->
                    if (field.match == MatchMode.REQUIRED && !(hasModel && family.modelSettlesSpec)) blocking += field.key
            }
        }
        if (request.name.isBlank()) blocking += "name"
        trace += if (blocking.isEmpty()) "Every fact that decides the comparable group is settled"
        else "Not settled, so no firm price: ${blocking.joinToString()}"

        val judged = collapseSellers(observations.distinctBy { it.id }.sortedBy { it.id }
            .map { judge(it, request, family, known, blocking, today) })
        judged.forEach { j ->
            trace += if (j.included) "Used ${j.observation.id}: ${j.lines.joinToString(" + ") { "${it.label} ${Money.format(it.paise)}" }} = ${Money.format(j.allInPaise!!)}"
            else "Left out ${j.observation.id}: ${j.exclusions.joinToString { it.reason.name + if (it.detail.isEmpty()) "" else "(${it.detail})" }}"
        }
        val usable = judged.filter { it.included }

        var cohort = emptyList<Judged>()
        var basis: Basis? = null
        var scope: GeoLevel? = null
        if (blocking.isEmpty()) {
            search@ for (level in GeoLevel.entries) {
                for (b in Basis.entries) {
                    val group = usable.filter { it.level <= level && basisOf(it.observation) == b }
                    if (group.size >= config.minCohort) {
                        cohort = group; basis = b; scope = level
                        break@search
                    }
                }
            }
        }

        var kind = ResultKind.NO_VERIFIED_PRICE
        var reference: Long? = null
        var cappedBy: String? = null
        if (cohort.isNotEmpty()) {
            val totals = cohort.map { it.allInPaise!! }.sorted()
            val median = median(totals.map { BigDecimal(it) })
            val mad = median(totals.map { (BigDecimal(it) - median).abs() })
            val wide = mad.multiply(BigDecimal(100)) > median.multiply(BigDecimal(config.maxMadPercent))
            val spread = BigDecimal(totals.last()).multiply(BigDecimal(100)) > BigDecimal(totals.first()).multiply(BigDecimal(config.maxSpreadPercent))
            val medianPaise = median.setScale(0, RoundingMode.FLOOR).longValueExact()
            trace += "${cohort.size} ${basis!!.name.lowercase()} prices, scope ${scope!!.name}: median ${Money.format(medianPaise)}, " +
                "median deviation ${Money.format(mad.setScale(0, RoundingMode.FLOOR).longValueExact())}, lowest ${Money.format(totals.first())}, highest ${Money.format(totals.last())}"
            if (wide || spread) {
                kind = ResultKind.DISPUTED
                trace += "The prices disagree too much, so no firm result is given"
            } else {
                kind = ResultKind.FIRM
                reference = medianPaise
                val cheaper = usable.filter { buyableNow(it.observation) }.minByOrNull { it.allInPaise!! }
                if (cheaper != null && cheaper.allInPaise!! < medianPaise) {
                    reference = cheaper.allInPaise
                    cappedBy = cheaper.observation.id
                    trace += "Capped at ${Money.format(reference)}: ${cheaper.observation.id} can be bought now on the same terms"
                }
            }
        }

        val alternatives = if (kind == ResultKind.FIRM || kind == ResultKind.DISPUTED) emptyList()
        else alternatives(request, family, judged, blocking)
        if (kind == ResultKind.NO_VERIFIED_PRICE && alternatives.isNotEmpty()) kind = ResultKind.PROVISIONAL_ALTERNATIVE

        val nextStep = when {
            conflicts.isNotEmpty() -> NextStep.SETTLE_CONFLICT
            blocking.isNotEmpty() -> NextStep.ANSWER_QUESTION
            kind == ResultKind.DISPUTED -> NextStep.CHECK_DISPUTED
            kind != ResultKind.FIRM -> NextStep.SECOND_QUOTE
            else -> NextStep.NONE
        }
        val oldest = cohort.minOfOrNull { it.observation.observedDate }
        return Valuation(
            VERSION, kind, basis, scope, reference, cappedBy, cohort, judged, blocking, alternatives,
            identityConfidence(request, family, blocking), qualityConfidence(request, family, known),
            priceConfidence(kind, basis, scope, cohort), nextStep, trace,
            fingerprint(request, judged),
            oldest?.let { LocalDate.parse(it).plusDays(family.freshnessDays.toLong()).toString() },
        )
    }

    /** The budget and percentages shape the bargaining only. They never touch the benchmark. */
    fun plan(referencePaise: Long, strategy: Strategy): Plan {
        val ceiling = minOf(referencePaise, strategy.budgetPaise ?: referencePaise)
        val target = Money.roundOffer(Money.percentFloor(ceiling, strategy.targetPercent), ceiling)
        val opening = minOf(Money.roundOffer(Money.percentFloor(ceiling, strategy.openingPercent), ceiling), target)
        return Plan(ceiling, target, opening, ceiling < referencePaise)
    }

    /** [sellerPaise] is the seller's latest all-in price. [myOffers] are the amounts already said aloud. */
    fun advise(plan: Plan?, sellerPaise: Long?, myOffers: List<Long>, unchecked: List<String>): Advice {
        if (plan == null) return Advice(Action.GET_EVIDENCE, null, null, unchecked)
        if (sellerPaise == null) return Advice(Action.ASK_PRICE, plan.openingPaise, null, unchecked)
        val reduction = (sellerPaise - plan.targetPaise).takeIf { it > 0 }
        val best = myOffers.maxOrNull() ?: 0
        return when {
            sellerPaise <= plan.targetPaise ->
                Advice(if (unchecked.isEmpty()) Action.ACCEPT else Action.CHECK_THEN_ACCEPT, sellerPaise, null, unchecked)
            sellerPaise <= plan.ceilingPaise ->
                if (best < plan.targetPaise) Advice(Action.FINAL_COUNTER, plan.targetPaise, reduction, unchecked)
                else Advice(Action.WITHIN_LIMIT, plan.targetPaise, reduction, unchecked)
            best < plan.openingPaise -> Advice(Action.COUNTER_OPENING, plan.openingPaise, reduction, unchecked)
            best < plan.targetPaise -> Advice(Action.COUNTER_TARGET, plan.targetPaise, reduction, unchecked)
            else -> Advice(Action.HOLD, plan.targetPaise, reduction, unchecked)
        }
    }

    /** The seller's price plus every extra charge already disclosed. Extras not disclosed come back as unchecked. */
    fun sellerTotal(request: DealRequest, quotePaise: Long, terms: Map<String, Fee>): Pair<Long, List<String>> {
        val family = rules.family(request.familyId)
        var total = quotePaise
        val unchecked = mutableListOf<String>()
        for (key in family.askTerms) {
            if (key == Fees.FITTING && Fees.FITTING !in request.services) continue
            if (key == Fees.DELIVERY && Fees.DELIVERY !in request.services) continue
            val fee = terms[key] ?: Fee.UNKNOWN
            when (fee.status) {
                FeeStatus.AMOUNT -> total += fee.paise ?: 0
                FeeStatus.UNKNOWN, FeeStatus.NOT_OFFERED -> unchecked += key
                else -> {}
            }
        }
        return total to unchecked
    }

    private fun judge(o: Observation, r: DealRequest, family: Family, known: Map<String, String>, blocking: List<String>, today: LocalDate): Judged {
        val out = mutableListOf<Exclusion>()
        val cautions = mutableListOf<String>()
        fun drop(reason: Reason, detail: String = "") { out += Exclusion(reason, detail) }

        if (o.origin == Origin.SYNTHETIC && !config.allowSynthetic) drop(Reason.SYNTHETIC)
        if (o.activeNegotiation) drop(Reason.ACTIVE_NEGOTIATION)
        if (o.type == SourceType.MRP) drop(Reason.MRP_ONLY)
        if (o.type == SourceType.WHOLESALE_LEAD) drop(Reason.WHOLESALE_LEAD)
        if (o.minQuantityMilli != null && o.minQuantityMilli > r.quantityMilli) drop(Reason.WHOLESALE_MINIMUM)
        if (o.availability == Availability.UNAVAILABLE) drop(Reason.UNAVAILABLE)
        if (o.conditionalDiscount) drop(Reason.CONDITIONAL_DISCOUNT)
        if (o.origin == Origin.PROVIDER && o.url.isNullOrBlank()) drop(Reason.NO_SOURCE)
        if (o.online && o.deliverableToPin == false) drop(Reason.NOT_DELIVERABLE)
        if (o.online && o.deliverableToPin == null) cautions += "Delivery to your PIN code is not confirmed"

        val seen = date(o.observedDate)
        if (seen == null || seen.isAfter(today)) drop(Reason.BAD_DATE, o.observedDate)
        else if (ChronoUnit.DAYS.between(seen, today) > family.freshnessDays) drop(Reason.STALE, o.observedDate)
        if (o.validUntil != null) {
            val end = date(o.validUntil)
            if (end == null || end.isBefore(today)) drop(Reason.EXPIRED_OFFER, o.validUntil)
        }

        val sameModel = r.model.isNotBlank() && o.model != null && Facts.normalModel(o.model) == Facts.normalModel(r.model)
        if (r.model.isNotBlank() && !sameModel) {
            if (o.model != null) drop(Reason.MODEL_MISMATCH, o.model) else if (!o.confirmed) drop(Reason.MODEL_UNKNOWN)
        }
        if (o.origin == Origin.PROVIDER && !o.confirmed && !sameModel) drop(Reason.UNCONFIRMED_MATCH)

        for (field in family.fields) {
            if (!RuleBook.applies(field, known) || field.key in blocking) continue
            val mine = known[field.key]
            val theirs = o.attributes[field.key]
            when {
                mine != null && theirs != null -> if (Facts.normal(mine) != Facts.normal(theirs)) drop(Reason.ATTRIBUTE_MISMATCH, field.key)
                sameModel && family.modelSettlesSpec -> {}
                field.match == MatchMode.IF_KNOWN -> if (theirs == null && mine != null) cautions += "${field.label} is not stated"
                mine != null -> drop(Reason.ATTRIBUTE_UNKNOWN, field.key)
            }
        }
        if (o.condition == Condition.UNKNOWN) drop(Reason.CONDITION_UNKNOWN)
        else if (o.condition != r.condition) drop(Reason.CONDITION_MISMATCH, o.condition.name)
        if (!Units.sameAmount(o.quantityMilli, o.unit, r.quantityMilli, r.unit)) drop(Reason.QUANTITY_MISMATCH, "${Units.showQuantity(o.quantityMilli)} ${o.unit}")

        val lines = mutableListOf<CostLine>()
        if (o.itemPaise == null || o.itemPaise <= 0) drop(Reason.NO_PRICE) else lines += CostLine("price", o.itemPaise)
        fun add(key: String, fee: Fee) {
            when {
                fee.status == FeeStatus.AMOUNT && fee.paise != null && fee.paise >= 0 -> lines += CostLine(key, fee.paise)
                fee.status == FeeStatus.UNKNOWN || fee.status == FeeStatus.AMOUNT -> drop(Reason.UNKNOWN_FEE, key)
            }
        }
        for (key in family.mandatoryFees) add(key, o.fees[key] ?: Fee.UNKNOWN)
        val delivery = o.fees[Fees.DELIVERY]?.status
        if (Fees.DELIVERY in r.services && (delivery == FeeStatus.NOT_OFFERED || delivery == FeeStatus.NOT_APPLICABLE)) drop(Reason.SERVICE_SCOPE_MISMATCH, Fees.DELIVERY)
        if (family.fittingBundle) {
            val fitting = o.fees[Fees.FITTING] ?: Fee.UNKNOWN
            if (Fees.FITTING in r.services) {
                if (fitting.status == FeeStatus.NOT_OFFERED || fitting.status == FeeStatus.NOT_APPLICABLE) drop(Reason.SERVICE_SCOPE_MISMATCH, Fees.FITTING)
                else add(Fees.FITTING, fitting)
            } else if (fitting.status == FeeStatus.INCLUDED) drop(Reason.SERVICE_SCOPE_MISMATCH, "fitting is inside this price")
            else if (fitting.status == FeeStatus.UNKNOWN) drop(Reason.UNKNOWN_FEE, Fees.FITTING)
        }
        val total = if (out.any { it.reason == Reason.NO_PRICE || it.reason == Reason.UNKNOWN_FEE }) null else lines.sumOf { it.paise }
        if (o.type == SourceType.PAID && o.evidenceRef == null) cautions += "Paid price reported without a bill"
        return Judged(o, out, total, lines, level(o, r.place), cautions)
    }

    /** Keeps the newest price from each seller. Prices from unnamed sellers count as one seller at most. */
    private fun collapseSellers(all: List<Judged>): List<Judged> {
        val keep = all.filter { it.included }
            .groupBy { basisOf(it.observation) to sellerKey(it.observation) }
            .map { (_, same) -> same.sortedWith(compareByDescending<Judged> { it.observation.observedDate }.thenBy { it.allInPaise }.thenBy { it.observation.id }).first().observation.id }
            .toSet()
        return all.map {
            if (it.included && it.observation.id !in keep) it.copy(exclusions = listOf(Exclusion(Reason.DUPLICATE_SELLER, it.observation.seller ?: "seller not named"))) else it
        }
    }

    private fun sellerKey(o: Observation): String = Facts.normal(o.seller ?: "")

    private fun alternatives(r: DealRequest, family: Family, judged: List<Judged>, blocking: List<String>): List<Alternative> =
        judged.filter { j ->
            j.included && blocking.none { it == "name" || j.observation.attributes[it] == null }
        }.map { j -> Alternative(j, blocking.associateWith { j.observation.attributes.getValue(it) }) }
            .groupBy { it.conditions }
            .map { (_, same) -> same.minBy { it.judged.allInPaise!! } }
            .sortedBy { it.judged.allInPaise }

    private fun identityConfidence(r: DealRequest, family: Family, blocking: List<String>): ConfidencePart = when {
        blocking.isNotEmpty() -> ConfidencePart(Confidence.LOW, blocking.map { key -> "${family.fields.firstOrNull { it.key == key }?.label ?: key} is not settled" })
        r.model.isNotBlank() -> ConfidencePart(Confidence.HIGH, listOf("Compared by exact model ${r.model}"))
        family.id == RuleBook.GENERIC -> ConfidencePart(Confidence.LOW, listOf("No model number, compared by your own description"))
        else -> ConfidencePart(Confidence.MEDIUM, listOf("No model number, compared by matching specification"))
    }

    private fun qualityConfidence(r: DealRequest, family: Family, known: Map<String, String>): ConfidencePart {
        val reasons = mutableListOf<String>()
        var level = Confidence.HIGH
        for (f in family.fields) {
            if (!RuleBook.applies(f, known)) continue
            when (val s = Facts.state(f, r.attributes)) {
                is FieldState.Known -> if (!f.spokenOk) reasons += "${f.label}: ${words(s.from.provenance)}. This is a stated claim, not proof of authenticity"
                is FieldState.Conflict -> { level = Confidence.LOW; reasons += "${f.label}: the evidence disagrees" }
                is FieldState.Open -> {
                    if (f.match == MatchMode.REQUIRED) level = Confidence.LOW else if (level == Confidence.HIGH) level = Confidence.MEDIUM
                    reasons += if (s.claims.isEmpty()) "${f.label}: unknown" else "${f.label}: only claimed (${s.claims.last().value}), not documented"
                }
            }
        }
        return ConfidencePart(level, reasons)
    }

    private fun priceConfidence(kind: ResultKind, basis: Basis?, scope: GeoLevel?, cohort: List<Judged>): ConfidencePart {
        if (kind == ResultKind.DISPUTED) return ConfidencePart(Confidence.LOW, listOf("The prices found disagree too much"))
        if (kind != ResultKind.FIRM) return ConfidencePart(Confidence.LOW, listOf("Fewer than ${config.minCohort} matching prices"))
        val reasons = mutableListOf("${cohort.size} matching ${if (basis == Basis.PAID) "paid" else "asking"} prices from different sellers")
        var level = if (basis == Basis.PAID) Confidence.HIGH else Confidence.MEDIUM
        if (basis == Basis.ASKING) reasons += "These are asking prices. People may pay less"
        if (scope != GeoLevel.LOCAL) { reasons += "Includes prices from outside your city"; if (level == Confidence.HIGH) level = Confidence.MEDIUM }
        val cautions = cohort.flatMap { it.cautions }.groupingBy { it }.eachCount()
        cautions.forEach { (text, n) -> reasons += "$text ($n of ${cohort.size})" }
        if (cautions.isNotEmpty() && level == Confidence.HIGH) level = Confidence.MEDIUM
        return ConfidencePart(level, reasons)
    }

    private fun fingerprint(r: DealRequest, judged: List<Judged>): String {
        val text = buildString {
            append(VERSION).append('|').append(rules.version).append('|').append(r)
            judged.forEach { append('|').append(it.observation) }
        }
        return MessageDigest.getInstance("SHA-256").digest(text.toByteArray()).take(12).joinToString("") { "%02x".format(it) }
    }

    companion object {
        const val VERSION = "pricing-1.0.0"

        fun basisOf(o: Observation): Basis = if (o.type == SourceType.PAID) Basis.PAID else Basis.ASKING

        /** Cheap enough to cap the reference only if the buyer checked it and it can be bought today. */
        fun buyableNow(o: Observation): Boolean =
            o.type != SourceType.PAID && o.confirmed && o.availability == Availability.AVAILABLE && (!o.online || o.deliverableToPin == true)

        fun level(o: Observation, mine: Place): GeoLevel {
            fun same(a: String, b: String) = a.isNotBlank() && Facts.normal(a) == Facts.normal(b)
            return when {
                o.online -> GeoLevel.INDIA
                same(o.place.city, mine.city) -> GeoLevel.LOCAL
                same(o.place.district, mine.district) -> GeoLevel.DISTRICT
                same(o.place.state, mine.state) -> GeoLevel.STATE
                else -> GeoLevel.INDIA
            }
        }

        fun median(values: List<BigDecimal>): BigDecimal {
            val s = values.sorted()
            val mid = s.size / 2
            return if (s.size % 2 == 1) s[mid] else (s[mid - 1] + s[mid]).divide(BigDecimal(2))
        }

        fun words(p: Provenance): String = when (p) {
            Provenance.VISUAL -> "seen in a photo"
            Provenance.LABEL_TEXT -> "printed on the label"
            Provenance.SELLER_STATEMENT -> "said by the seller"
            Provenance.SELLER_WRITTEN -> "written by the seller"
            Provenance.BUYER_MEASUREMENT -> "measured by you"
            Provenance.BUYER_CONFIRMED -> "checked by you"
            Provenance.MANUFACTURER_SPEC -> "from the manufacturer"
            Provenance.UNKNOWN -> "unknown"
        }

        private fun date(text: String): LocalDate? = try {
            LocalDate.parse(text)
        } catch (_: DateTimeParseException) {
            null
        }
    }
}
