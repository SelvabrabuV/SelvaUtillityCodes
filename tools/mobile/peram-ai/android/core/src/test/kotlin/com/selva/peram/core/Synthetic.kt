package com.selva.peram.core

import java.time.LocalDate

/** SYNTHETIC fixtures. None of these amounts were researched; they only exercise the rules. */
object Synthetic {
    val today: LocalDate = LocalDate.of(2026, 12, 31)
    val rules = RuleBook.bundled
    val engine = PricingEngine(rules, PricingConfig(allowSynthetic = true))
    val thanjavur = Place(city = "Thanjavur", district = "Thanjavur", state = "Tamil Nadu", pin = "613001")

    fun rs(rupees: Long) = rupees * 100

    fun fact(key: String, value: String?, from: Provenance = Provenance.BUYER_CONFIRMED) = Attribute(key, value, "ev-$key-$from", from)

    val seatFacts = mapOf("item" to "seat_cover", "coverage" to "full_set", "seat_rows" to "5", "fit" to "vehicle_specific", "vehicle" to "Vitara Brezza 2021", "material" to "pu_leather")

    fun seatRequest(facts: Map<String, String> = seatFacts) = DealRequest(
        familyId = "car_accessories", name = "Seat covers", unit = "set", services = setOf(Fees.FITTING), place = thanjavur,
        attributes = facts.map { (k, v) -> fact(k, v, if (k == "material") Provenance.LABEL_TEXT else Provenance.BUYER_CONFIRMED) },
    )

    fun seat(id: String, rupees: Long, type: SourceType = SourceType.PAID, seller: String = "Shop $id") = Observation(
        id = id, sourceId = "synthetic", type = type, origin = Origin.SYNTHETIC, title = "SYNTHETIC seat cover $id", seller = seller,
        evidenceRef = "bill-$id", observedDate = today.minusDays(3).toString(), retrievedAtMillis = 0, attributes = seatFacts, condition = Condition.NEW, unit = "set",
        itemPaise = rs(rupees), fees = mapOf(Fees.TAX to Fee.INCLUDED, Fees.DELIVERY to Fee.NONE, Fees.FITTING to Fee.INCLUDED),
        availability = Availability.AVAILABLE, place = thanjavur,
    )

    val threePaid = listOf(seat("a", 5800), seat("b", 6000), seat("c", 6200))
}
