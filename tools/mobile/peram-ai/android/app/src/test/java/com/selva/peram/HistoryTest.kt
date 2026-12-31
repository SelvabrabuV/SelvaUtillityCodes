package com.selva.peram

import com.selva.peram.core.*
import com.selva.peram.data.*
import com.selva.peram.ui.Words
import kotlinx.serialization.json.Json
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate

/** Every price in this file is SYNTHETIC. */
class HistoryTest {
    private val rules = RuleBook.bundled
    private val terms = mapOf(Fees.TAX to Fee.INCLUDED, Fees.FITTING to Fee.INCLUDED, Fees.DELIVERY to Fee.NONE)

    private fun bought(id: String, rupees: Long, shop: String, notes: String = "") = Session(
        id = id, createdAt = 1, updatedAt = 2, status = Status.BOUGHT, spoken = listOf(Spoken(Who.SELLER, 850000, 1)),
        request = DealRequest("car_accessories", "Seat covers", unit = "set", services = setOf(Fees.FITTING), place = Place(city = "Thanjavur"),
            attributes = mapOf("item" to "seat_cover", "coverage" to "full_set", "seat_rows" to "5", "fit" to "universal").map { (k, v) -> Attribute(k, v, "e", Provenance.BUYER_CONFIRMED) } +
                Attribute("material", "pvc", "e", Provenance.LABEL_TEXT)),
        purchase = Purchase(rupees * 100, shop, "2026-12-20", terms, "receipt-$id", notes),
    )

    @Test fun `past purchases are paid evidence for the next one`() {
        val past = listOf(bought("a", 5800, "A"), bought("b", 6000, "B"), bought("c", 6200, "C")).map { it.asPaidEvidence(rules)!! }
        val v = PricingEngine(rules).value(bought("new", 1, "x").request, past, LocalDate.of(2026, 12, 31))
        assertEquals(600000L, v.referencePaise)
        assertEquals(Basis.PAID, v.basis)
        assertNull(bought("a", 5800, "A").copy(status = Status.WALKED_AWAY).asPaidEvidence(rules))
    }

    @Test fun `sessions survive saving and loading`() {
        val s = bought("a", 5800, "A").copy(skipped = setOf("warranty"), candidates = listOf(Candidate("சீட் கவர்")), suggestion = Suggestion("material", "pvc", "p"))
        assertEquals(s, Json.decodeFromString(Session.serializer(), Json.encodeToString(Session.serializer(), s)))
    }

    @Test fun `export quotes text and disarms formulas`() {
        val csv = Export.csv(listOf(bought("a", 5800, "=HYPERLINK(\"x\")", "good, \"nice\"")), rules)
        assertTrue(csv.contains("\"5800.00\",\"8500.00\",\"'=HYPERLINK(\"\"x\"\")\""))
        assertTrue(csv.contains("\"good, \"\"nice\"\"\""))
    }

    @Test fun `every decision has plain words`() {
        for (r in Reason.entries) assertFalse(Words.reason(Exclusion(r, "tax")).contains("_"))
        for (a in Action.entries) assertTrue(Words.action(Advice(a, 540000, null, listOf(Fees.FITTING))).isNotBlank())
    }
}
