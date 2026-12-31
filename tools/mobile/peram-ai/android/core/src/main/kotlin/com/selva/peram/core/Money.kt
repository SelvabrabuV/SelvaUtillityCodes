package com.selva.peram.core

import java.math.BigDecimal
import java.math.RoundingMode

/** All money is integer paise. Decimals appear only while converting, and rounding only at offer steps. */
object Money {
    private const val MAX_PAISE = 100_000_000_000L // ₹100 crore; anything above is a typing mistake

    /** "₹8,500", "Rs. 8500/-", "8500.50", "௮௫௦௦" → paise. Null when it is not a clear positive amount. */
    fun parse(text: String): Long? {
        val cleaned = text.map { c -> if (c in '௦'..'௯') '0' + (c - '௦') else c }.joinToString("")
            .replace(Regex("(?i)₹|rs\\.?|inr|/-|[,\\s]"), "")
        if (!Regex("\\d+(\\.\\d{1,2})?").matches(cleaned)) return null
        val paise = BigDecimal(cleaned).movePointRight(2)
        if (paise > BigDecimal(MAX_PAISE) || paise.signum() <= 0) return null
        return paise.longValueExact()
    }

    /** Indian digit grouping: 1234567 rupees → ₹12,34,567. Paise are shown only when they are not zero. */
    fun format(paise: Long): String {
        val abs = kotlin.math.abs(paise)
        val digits = (abs / 100).toString()
        val head = digits.dropLast(3)
        val grouped = if (head.isEmpty()) digits
        else head.reversed().chunked(2).joinToString(",").reversed() + "," + digits.takeLast(3)
        val fraction = abs % 100
        return (if (paise < 0) "-₹" else "₹") + grouped + if (fraction == 0L) "" else "." + fraction.toString().padStart(2, '0')
    }

    fun percentFloor(paise: Long, percent: Int): Long =
        BigDecimal(paise).multiply(BigDecimal(percent)).divide(BigDecimal(100), 0, RoundingMode.FLOOR).longValueExact()

    /** Bargaining steps people actually say aloud. Monotonic, so rounding never reorders two amounts. */
    fun offerStep(paise: Long): Long = when {
        paise < 1_000_00L -> 1_00L
        paise < 10_000_00L -> 10_00L
        paise < 1_00_000_00L -> 100_00L
        else -> 500_00L
    }

    /** Rounds down to an offer step. A result of zero falls back to [ceiling], so an offer is never zero. */
    fun roundOffer(paise: Long, ceiling: Long): Long {
        val rounded = paise - paise % offerStep(paise)
        return if (rounded <= 0) ceiling else rounded
    }
}

/** Quantity in thousandths, so 1.5 kg is 1500 with unit "kg". */
object Units {
    private data class Def(val dimension: String, val factor: BigDecimal)

    private val defs = mapOf(
        "piece" to Def("count", BigDecimal.ONE),
        "pair" to Def("pair", BigDecimal.ONE),
        "set" to Def("set", BigDecimal.ONE),
        "job" to Def("job", BigDecimal.ONE),
        "g" to Def("mass", BigDecimal.ONE),
        "kg" to Def("mass", BigDecimal(1000)),
        "ml" to Def("volume", BigDecimal.ONE),
        "l" to Def("volume", BigDecimal(1000)),
        "cm" to Def("length", BigDecimal.ONE),
        "m" to Def("length", BigDecimal(100)),
        "ft" to Def("length", BigDecimal("30.48")),
    )
    val all: List<String> = defs.keys.toList()

    fun sameAmount(aMilli: Long, aUnit: String, bMilli: Long, bUnit: String): Boolean {
        val a = defs[aUnit] ?: return false
        val b = defs[bUnit] ?: return false
        return a.dimension == b.dimension &&
            BigDecimal(aMilli).multiply(a.factor).compareTo(BigDecimal(bMilli).multiply(b.factor)) == 0
    }

    fun parseQuantity(text: String): Long? {
        val t = text.trim()
        if (!Regex("\\d{1,6}(\\.\\d{1,3})?").matches(t)) return null
        return BigDecimal(t).movePointRight(3).longValueExact().takeIf { it > 0 }
    }

    fun showQuantity(milli: Long): String = BigDecimal(milli).movePointLeft(3).stripTrailingZeros().toPlainString()
}
