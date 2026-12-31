package com.selva.peram.core

import com.selva.peram.core.Synthetic.engine
import com.selva.peram.core.Synthetic.fact
import com.selva.peram.core.Synthetic.rs
import com.selva.peram.core.Synthetic.rules
import com.selva.peram.core.Synthetic.seat
import com.selva.peram.core.Synthetic.seatFacts
import com.selva.peram.core.Synthetic.seatRequest
import com.selva.peram.core.Synthetic.threePaid
import com.selva.peram.core.Synthetic.today
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PricingTest {
    private fun value(obs: List<Observation>, request: DealRequest = seatRequest()) = engine.value(request, obs, today)
    private fun reasonFor(o: Observation, request: DealRequest = seatRequest()) =
        value(listOf(o), request).judged.single().exclusions.map { it.reason }

    @Test fun `three paid totals give reference target and opening`() {
        val v = value(threePaid)
        assertEquals(ResultKind.FIRM, v.kind)
        assertEquals(Basis.PAID, v.basis)
        assertEquals(GeoLevel.LOCAL, v.scope)
        assertEquals(rs(6000), v.referencePaise)
        val plan = engine.plan(v.referencePaise!!, Strategy())
        assertEquals(Plan(rs(6000), rs(5700), rs(5400), false), plan)

        val high = engine.advise(plan, rs(8500), emptyList(), emptyList())
        assertEquals(Action.COUNTER_OPENING, high.action)
        assertEquals(rs(5400), high.sayPaise)
        assertEquals(rs(2800), high.possibleReductionPaise)

        val low = engine.advise(plan, rs(5500), emptyList(), emptyList())
        assertEquals(Action.ACCEPT, low.action)
        assertEquals(rs(5500), low.sayPaise)
        assertNull(low.possibleReductionPaise)
    }

    @Test fun `the seller's quote never moves the benchmark`() {
        val base = value(threePaid)
        for (quote in listOf(4000L, 12000L)) {
            val own = seat("own", quote, SourceType.SELLER_QUOTE).copy(activeNegotiation = true)
            val v = value(threePaid + own)
            assertEquals(base.referencePaise, v.referencePaise)
            assertEquals(listOf(Reason.ACTIVE_NEGOTIATION), v.judged.first { it.observation.id == "own" }.exclusions.map { it.reason })
        }
    }

    @Test fun `budget changes only the plan`() {
        val v = value(threePaid)
        val plan = engine.plan(v.referencePaise!!, Strategy(budgetPaise = rs(5500)))
        assertEquals(rs(6000), v.referencePaise)
        assertTrue(plan.budgetLimited)
        assertEquals(Plan(rs(5500), rs(5220), rs(4950), true), plan)
    }

    @Test fun `an undocumented premium claim gives no valuation`() {
        val claimed = seatRequest(seatFacts - "material").let { it.copy(attributes = it.attributes + fact("material", "genuine_leather", Provenance.SELLER_STATEMENT)) }
        val v = value(threePaid, claimed)
        assertNull(v.referencePaise)
        assertEquals(listOf("material"), v.blocking)
        assertEquals(ResultKind.PROVISIONAL_ALTERNATIVE, v.kind)
        assertEquals(mapOf("material" to "pu_leather"), v.alternatives.single().conditions)
        assertEquals(rs(5800), v.alternatives.single().judged.allInPaise)
        assertEquals(NextStep.ANSWER_QUESTION, v.nextStep)
        assertTrue(v.quality.reasons.any { "only claimed" in it })
    }

    @Test fun `a photo alone does not settle material`() {
        val seen = seatRequest(seatFacts - "material").let { it.copy(attributes = it.attributes + fact("material", "genuine_leather", Provenance.VISUAL)) }
        assertEquals(listOf("material"), value(threePaid, seen).blocking)
    }

    @Test fun `supply plus documented fitting is the fitted total`() {
        val o = seat("s", 4900).let { it.copy(fees = it.fees + (Fees.FITTING to Fee.of(rs(900)))) }
        assertEquals(rs(5800), value(listOf(o)).judged.single().allInPaise)
        val unknown = o.copy(fees = o.fees + (Fees.FITTING to Fee.UNKNOWN))
        assertEquals(listOf(Reason.UNKNOWN_FEE), reasonFor(unknown))
        assertNull(value(listOf(unknown)).judged.single().allInPaise)
        assertEquals(listOf(Reason.UNKNOWN_FEE), reasonFor(o.copy(fees = o.fees - Fees.TAX)))
        assertEquals(listOf(Reason.SERVICE_SCOPE_MISMATCH), reasonFor(o.copy(fees = o.fees + (Fees.FITTING to Fee.NOT_OFFERED))))
    }

    @Test fun `false comparisons are rejected with a reason`() {
        val ok = seat("x", 6000, SourceType.RETAIL_LISTING)
        assertEquals(emptyList<Reason>(), reasonFor(ok))
        assertEquals(listOf(Reason.ATTRIBUTE_MISMATCH), reasonFor(ok.copy(attributes = seatFacts + ("coverage" to "front_pair"))))
        assertEquals(listOf(Reason.ATTRIBUTE_UNKNOWN), reasonFor(ok.copy(attributes = seatFacts - "coverage")))
        assertEquals(listOf(Reason.WHOLESALE_LEAD, Reason.WHOLESALE_MINIMUM), reasonFor(ok.copy(type = SourceType.WHOLESALE_LEAD, minQuantityMilli = 20_000)))
        assertEquals(listOf(Reason.EXPIRED_OFFER), reasonFor(ok.copy(validUntil = "2026-12-30")))
        assertEquals(emptyList<Reason>(), reasonFor(ok.copy(validUntil = "2026-12-31")))
        assertEquals(listOf(Reason.STALE), reasonFor(ok.copy(observedDate = "2026-11-30")))
        assertEquals(emptyList<Reason>(), reasonFor(ok.copy(observedDate = "2026-12-01")))
        assertEquals(listOf(Reason.BAD_DATE), reasonFor(ok.copy(observedDate = "2027-01-01")))
        assertEquals(listOf(Reason.BAD_DATE), reasonFor(ok.copy(observedDate = "yesterday")))
        assertEquals(listOf(Reason.MRP_ONLY), reasonFor(ok.copy(type = SourceType.MRP)))
        assertEquals(listOf(Reason.UNAVAILABLE), reasonFor(ok.copy(availability = Availability.UNAVAILABLE)))
        assertEquals(listOf(Reason.CONDITIONAL_DISCOUNT), reasonFor(ok.copy(conditionalDiscount = true)))
        assertEquals(listOf(Reason.CONDITION_MISMATCH), reasonFor(ok.copy(condition = Condition.USED)))
        assertEquals(listOf(Reason.QUANTITY_MISMATCH), reasonFor(ok.copy(quantityMilli = 2000)))
        assertEquals(listOf(Reason.NOT_DELIVERABLE), reasonFor(ok.copy(online = true, deliverableToPin = false)))
        assertEquals(listOf(Reason.NO_PRICE), reasonFor(ok.copy(itemPaise = null)))
    }

    @Test fun `repeated listings from one seller count once`() {
        val v = value(threePaid.take(2) + seat("dup", 6100, seller = "SHOP  a"))
        assertEquals(1, v.judged.count { j -> j.exclusions.any { it.reason == Reason.DUPLICATE_SELLER } })
        assertNull(v.referencePaise)
        assertEquals(NextStep.SECOND_QUOTE, v.nextStep)
    }

    @Test fun `unnamed sellers are not independent`() {
        assertNull(value(threePaid.map { it.copy(seller = null) }).referencePaise)
    }

    @Test fun `one offer is an alternative and no offer says so`() {
        val one = value(listOf(seat("a", 5800, SourceType.SELLER_QUOTE)))
        assertEquals(ResultKind.PROVISIONAL_ALTERNATIVE, one.kind)
        assertNull(one.referencePaise)
        val none = value(emptyList())
        assertEquals(ResultKind.NO_VERIFIED_PRICE, none.kind)
        assertEquals(Action.GET_EVIDENCE, engine.advise(null, rs(8500), emptyList(), emptyList()).action)
    }

    @Test fun `conflicting prices are withheld and kept visible`() {
        val v = value(listOf(seat("a", 4000), seat("b", 6000), seat("c", 9000)))
        assertEquals(ResultKind.DISPUTED, v.kind)
        assertNull(v.referencePaise)
        assertEquals(3, v.cohort.size)
        assertEquals(NextStep.CHECK_DISPUTED, v.nextStep)
    }

    @Test fun `dispersion limits are inclusive`() {
        // Highest is exactly 1.5 times the lowest, and the median deviation is exactly 15%.
        assertEquals(ResultKind.FIRM, value(listOf(seat("a", 4000), seat("b", 5000), seat("c", 6000), seat("d", 5000))).kind)
        assertEquals(ResultKind.DISPUTED, value(listOf(seat("a", 4000), seat("b", 5000), seat("c", 6001), seat("d", 5000))).kind)
        assertEquals(ResultKind.FIRM, value(listOf(seat("a", 8500), seat("b", 10000), seat("c", 11500))).kind)
        assertEquals(ResultKind.DISPUTED, value(listOf(seat("a", 8499), seat("b", 10000), seat("c", 11501))).kind)
    }

    @Test fun `conflicting label readings block until settled`() {
        val r = seatRequest().let { it.copy(attributes = it.attributes + fact("material", "genuine_leather", Provenance.SELLER_WRITTEN)) }
        val v = value(threePaid, r)
        assertEquals(NextStep.SETTLE_CONFLICT, v.nextStep)
        assertNull(v.referencePaise)
        val settled = r.copy(attributes = r.attributes + fact("material", "pu_leather", Provenance.LABEL_TEXT).copy(settlesConflict = true))
        assertEquals(rs(6000), value(threePaid, settled).referencePaise)
    }

    @Test fun `a cheaper confirmed purchase caps the reference`() {
        val cheap = seat("z", 5500, SourceType.RETAIL_LISTING).copy(confirmed = true, online = true, deliverableToPin = true)
        val v = value(threePaid + cheap)
        assertEquals(rs(5500), v.referencePaise)
        assertEquals("z", v.cappedBy)
        assertEquals(rs(6000), value(threePaid + cheap.copy(deliverableToPin = null)).referencePaise)
        assertEquals(rs(6000), value(threePaid + cheap.copy(confirmed = false)).referencePaise)
    }

    @Test fun `paid and asking prices never mix`() {
        val v = value(threePaid.take(2) + seat("q", 6100, SourceType.SELLER_QUOTE))
        assertNull(v.referencePaise)
        val asking = value(threePaid.take(2) + listOf("q", "r", "s").map { seat(it, 6400, SourceType.SELLER_QUOTE) })
        assertEquals(Basis.ASKING, asking.basis)
        assertEquals(rs(6400), asking.referencePaise)
    }

    @Test fun `scope widens only when the nearer group is too small`() {
        val chennai = Place(city = "Chennai", district = "Chennai", state = "Tamil Nadu")
        val v = value(threePaid.take(2) + listOf("d", "e").map { seat(it, 6200).copy(place = chennai) })
        assertEquals(GeoLevel.STATE, v.scope)
        val local = value(threePaid + seat("d", 6300).copy(place = chennai))
        assertEquals(GeoLevel.LOCAL, local.scope)
        assertEquals(rs(6000), local.referencePaise)
        val online = value(listOf("a", "b", "c").map { seat(it, 6000, SourceType.RETAIL_LISTING).copy(online = true) })
        assertEquals(GeoLevel.INDIA, online.scope)
    }

    @Test fun `synthetic records cannot enter production results`() {
        val production = PricingEngine(rules)
        val v = production.value(seatRequest(), threePaid, today)
        assertNull(v.referencePaise)
        assertTrue(v.judged.all { j -> j.exclusions.any { it.reason == Reason.SYNTHETIC } })
    }

    @Test fun `provider listings need an exact model or the buyer's check`() {
        val listing = seat("p", 6000, SourceType.RETAIL_LISTING).copy(origin = Origin.PROVIDER, url = "https://example.test/p")
        assertEquals(listOf(Reason.UNCONFIRMED_MATCH), reasonFor(listing))
        assertEquals(emptyList<Reason>(), reasonFor(listing.copy(confirmed = true)))
        assertEquals(listOf(Reason.NO_SOURCE), reasonFor(listing.copy(confirmed = true, url = null)))
    }

    @Test fun `exact model comparison respects the suffix`() {
        val r = DealRequest("electrical", "Mixer", "Acme", "HL7756/00")
        val o = seat("m", 3000, SourceType.RETAIL_LISTING).copy(unit = "piece", attributes = emptyMap(), model = "hl7756-00")
        assertEquals(emptyList<Reason>(), reasonFor(o, r))
        assertEquals(listOf(Reason.MODEL_MISMATCH), reasonFor(o.copy(model = "HL7756/01"), r))
        assertEquals(emptyList<String>(), value(listOf(o), r).blocking)
    }

    @Test fun `offers progress to target and then hold`() {
        val plan = engine.plan(rs(6000), Strategy())
        fun next(seller: Long, vararg mine: Long) = engine.advise(plan, rs(seller), mine.map(::rs), emptyList())
        assertEquals(Action.COUNTER_TARGET, next(7500, 5400).action)
        assertEquals(Action.HOLD, next(7000, 5400, 5700).action)
        assertEquals(rs(5700), next(20000, 5400, 5700).sayPaise)
        assertEquals(Action.FINAL_COUNTER, next(5900).action)
        assertEquals(Action.FINAL_COUNTER, next(6000, 5400).action)
        assertEquals(Action.WITHIN_LIMIT, next(5900, 5400, 5700).action)
        assertEquals(Action.ACCEPT, next(5700).action)
        assertEquals(Action.CHECK_THEN_ACCEPT, engine.advise(plan, rs(5500), emptyList(), listOf("fitting")).action)
    }

    @Test fun `plans hold their order at every size`() {
        for (ceiling in listOf(1L, 99, 100, 101, 150, 1000, 1999, 99_900, 100_000, 100_100, 1_000_000, 1_000_100, 10_000_000, 10_010_000, 987_654_321)) {
            val p = engine.plan(ceiling, Strategy())
            assertTrue("$ceiling $p", p.openingPaise in 1..p.targetPaise && p.targetPaise <= p.ceilingPaise)
        }
    }

    @Test fun `seller total adds disclosed extras and names the unknown ones`() {
        val r = seatRequest()
        assertEquals(rs(8500) to listOf("fitting", "tax"), engine.sellerTotal(r, rs(8500), emptyMap()))
        val terms = mapOf(Fees.FITTING to Fee.of(rs(500)), Fees.TAX to Fee.INCLUDED)
        assertEquals(rs(9000) to emptyList<String>(), engine.sellerTotal(r, rs(8500), terms))
    }

    @Test fun `fingerprint follows evidence and product but not order`() {
        val a = value(threePaid)
        assertEquals(a.fingerprint, value(threePaid.reversed()).fingerprint)
        assertNotEquals(a.fingerprint, value(threePaid.take(2)).fingerprint)
        assertNotEquals(a.fingerprint, value(threePaid, seatRequest().copy(quantityMilli = 2000)).fingerprint)
        assertEquals("2027-01-27", a.validUntil)
        assertFalse(a.trace.isEmpty())
    }
}
