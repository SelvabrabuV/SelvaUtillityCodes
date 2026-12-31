package com.selva.peram.ui

import com.selva.peram.core.*
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

/** Plain wording for everything the engine can decide. */
object Words {
    fun action(a: Advice): String = when (a.action) {
        Action.ASK_PRICE -> "Ask the seller's price first. If they ask you, say ${amount(a)}."
        Action.COUNTER_OPENING -> "Start at ${amount(a)}."
        Action.COUNTER_TARGET -> "Go up to ${amount(a)}, not higher."
        Action.FINAL_COUNTER -> "Offer ${amount(a)} once more as your last price."
        Action.HOLD -> "Stay at ${amount(a)}. If they do not come down, walk away."
        Action.WITHIN_LIMIT -> "This is within your limit. Take it if you are happy with the item."
        Action.CHECK_THEN_ACCEPT -> "The price is good. Before you agree, check: ${a.unchecked.joinToString { term(it) }}."
        Action.ACCEPT -> "The price is good. Accept ${amount(a)}. Do not offer more."
        Action.GET_EVIDENCE -> "Do not agree to a price yet. Get one more fact or quote."
    }

    /** An ISO date as people write it, or the text itself when it is not one. */
    fun day(iso: String): String = runCatching { LocalDate.parse(iso).format(DateTimeFormatter.ofPattern("d MMM yyyy", Locale.ENGLISH)) }.getOrDefault(iso)

    private fun amount(a: Advice) = a.sayPaise?.let(Money::format) ?: ""

    fun term(key: String) = when (key) {
        Fees.FITTING -> "fitting or labour"
        Fees.DELIVERY -> "delivery"
        Fees.TAX -> "GST"
        Fees.VISIT -> "visit fee"
        "price" -> "price"
        else -> key.replace('_', ' ')
    }

    fun benchmark(v: Valuation): String {
        val where = when (v.scope) {
            GeoLevel.LOCAL -> "in your city"
            GeoLevel.DISTRICT -> "in your district"
            GeoLevel.STATE -> "in your state"
            else -> "across India"
        }
        return when {
            v.basis == Basis.PAID -> "Prices people paid $where"
            v.cohort.all { it.observation.online } -> "Online asking prices, not local shop prices"
            else -> "Asking prices $where"
        }
    }

    fun next(step: NextStep): String = when (step) {
        NextStep.NONE -> ""
        NextStep.SETTLE_CONFLICT -> "Two pieces of evidence disagree. Settle that first."
        NextStep.ANSWER_QUESTION -> "One missing fact changes which prices are comparable."
        NextStep.CHECK_DISPUTED -> "These prices are too far apart. Check that each one is for the same item and the same service."
        NextStep.SECOND_QUOTE -> "Ask another shop for a price, scan the label, or ask this seller for an itemised bill."
    }

    fun reason(e: Exclusion): String = when (e.reason) {
        Reason.SYNTHETIC -> "Test data"
        Reason.ACTIVE_NEGOTIATION -> "This seller's own offer"
        Reason.NO_PRICE -> "No price"
        Reason.NO_SOURCE -> "No link to check"
        Reason.MRP_ONLY -> "MRP is the legal maximum, not a market price"
        Reason.WHOLESALE_MINIMUM -> "You would have to buy more"
        Reason.WHOLESALE_LEAD -> "Wholesale price"
        Reason.UNAVAILABLE -> "Not available"
        Reason.CONDITIONAL_DISCOUNT -> "Needs an offer, exchange or instalment plan"
        Reason.EXPIRED_OFFER -> "Offer ended"
        Reason.STALE -> "Too old (${e.detail})"
        Reason.BAD_DATE -> "Date is not valid"
        Reason.UNCONFIRMED_MATCH -> "Check that it is the same item"
        Reason.MODEL_MISMATCH -> "Different model (${e.detail})"
        Reason.MODEL_UNKNOWN -> "Model number not stated"
        Reason.ATTRIBUTE_MISMATCH -> "Different: ${e.detail.replace('_', ' ')}"
        Reason.ATTRIBUTE_UNKNOWN -> "Not stated: ${e.detail.replace('_', ' ')}"
        Reason.CONDITION_MISMATCH -> "Condition differs (${e.detail.lowercase()})"
        Reason.CONDITION_UNKNOWN -> "New or used is not stated"
        Reason.QUANTITY_MISMATCH -> if (e.detail.startsWith("0 ")) "Quantity not checked as the same" else "Different quantity (${e.detail})"
        Reason.UNKNOWN_FEE -> "Unknown charge: ${term(e.detail)}"
        Reason.SERVICE_SCOPE_MISMATCH -> "Different service: ${term(e.detail)}"
        Reason.NOT_DELIVERABLE -> "Does not deliver to you"
        Reason.DUPLICATE_SELLER -> "Same seller counted once"
    }

    fun source(o: Observation): String = when {
        o.origin == Origin.HISTORY -> "Your purchase"
        o.type == SourceType.PAID -> "Paid price, entered by you"
        o.type == SourceType.SELLER_QUOTE -> "Shop quote, entered by you"
        o.type == SourceType.MRP -> "Printed MRP"
        o.type == SourceType.WHOLESALE_LEAD -> "Wholesale price, entered by you"
        o.origin == Origin.PROVIDER -> if (o.confirmed) "Online listing, checked by you" else "Online listing"
        else -> "Online price, entered by you"
    }

    fun value(field: Field?, value: String, lang: Lang = Lang.ENGLISH): String =
        field?.options?.firstOrNull { it.value == value }?.label?.get(if (lang == Lang.TAMIL) Lang.TAMIL else Lang.ENGLISH) ?: value

    fun confidence(c: Confidence) = when (c) { Confidence.HIGH -> "strong"; Confidence.MEDIUM -> "medium"; Confidence.LOW -> "weak" }
}
