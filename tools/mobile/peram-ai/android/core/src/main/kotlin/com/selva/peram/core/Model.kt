package com.selva.peram.core

import kotlinx.serialization.Serializable

/** Where a fact came from. A printed label proves only that the claim is printed, not that it is true. */
@Serializable
enum class Provenance { VISUAL, LABEL_TEXT, SELLER_STATEMENT, SELLER_WRITTEN, BUYER_MEASUREMENT, BUYER_CONFIRMED, MANUFACTURER_SPEC, UNKNOWN }

@Serializable
enum class Uncertainty { LOW, MEDIUM, HIGH }

@Serializable
data class Attribute(
    val key: String,
    /** Null means "asked, still unknown". */
    val value: String?,
    val evidenceId: String,
    val provenance: Provenance,
    val uncertainty: Uncertainty = Uncertainty.MEDIUM,
    /** Set when the buyer deliberately settled a conflict between earlier values. */
    val settlesConflict: Boolean = false,
)

@Serializable
enum class Condition { NEW, REFURBISHED, USED, UNKNOWN }

@Serializable
enum class FeeStatus { INCLUDED, AMOUNT, NOT_APPLICABLE, NOT_OFFERED, UNKNOWN }

@Serializable
data class Fee(val status: FeeStatus, val paise: Long? = null) {
    companion object {
        val INCLUDED = Fee(FeeStatus.INCLUDED)
        val UNKNOWN = Fee(FeeStatus.UNKNOWN)
        val NONE = Fee(FeeStatus.NOT_APPLICABLE)
        val NOT_OFFERED = Fee(FeeStatus.NOT_OFFERED)
        fun of(paise: Long) = Fee(FeeStatus.AMOUNT, paise)
    }
}

/** Keys used in fee maps. "fitting" also covers repair labour. */
object Fees {
    const val TAX = "tax"
    const val DELIVERY = "delivery"
    const val FITTING = "fitting"
    const val VISIT = "visit"
}

@Serializable
data class Place(
    val locality: String = "",
    val city: String = "",
    val district: String = "",
    val state: String = "",
    val pin: String = "",
) {
    val isKnown: Boolean get() = city.isNotBlank() || pin.isNotBlank()
}

/** Narrowest first. */
@Serializable
enum class GeoLevel { LOCAL, DISTRICT, STATE, INDIA }

@Serializable
enum class SourceType { PAID, SELLER_QUOTE, RETAIL_LISTING, MRP, WHOLESALE_LEAD }

@Serializable
enum class Origin { MANUAL, RECEIPT, HISTORY, PROVIDER, SYNTHETIC }

@Serializable
enum class Availability { AVAILABLE, UNAVAILABLE, UNKNOWN }

@Serializable
data class Observation(
    val id: String,
    /** Provider id such as "serpapi_google_shopping", or "manual". */
    val sourceId: String,
    val type: SourceType,
    val origin: Origin,
    val title: String,
    val url: String? = null,
    /** Local receipt/photo id, or a session id for history. */
    val evidenceRef: String? = null,
    val seller: String? = null,
    /** ISO yyyy-MM-dd. When the price was true, as opposed to when we fetched it. */
    val observedDate: String,
    val retrievedAtMillis: Long,
    val attributes: Map<String, String> = emptyMap(),
    val model: String? = null,
    val condition: Condition = Condition.UNKNOWN,
    val unit: String = "piece",
    val quantityMilli: Long = 1000,
    val itemPaise: Long? = null,
    val fees: Map<String, Fee> = emptyMap(),
    val warranty: String? = null,
    val availability: Availability = Availability.UNKNOWN,
    val place: Place = Place(),
    val online: Boolean = false,
    val deliverableToPin: Boolean? = null,
    val minQuantityMilli: Long? = null,
    val validUntil: String? = null,
    /** A price that needs a card, membership, exchange or coupon the buyer may not have. */
    val conditionalDiscount: Boolean = false,
    val activeNegotiation: Boolean = false,
    /** The buyer checked that this is the same item on the same terms. */
    val confirmed: Boolean = false,
    val matchReasons: List<String> = emptyList(),
)

@Serializable
data class DealRequest(
    val familyId: String,
    val name: String,
    val brand: String = "",
    val model: String = "",
    val attributes: List<Attribute> = emptyList(),
    val condition: Condition = Condition.NEW,
    val unit: String = "piece",
    val quantityMilli: Long = 1000,
    /** Services the buyer wants inside the total: "fitting", "delivery". */
    val services: Set<String> = emptySet(),
    val place: Place = Place(),
)

@Serializable
data class Strategy(val targetPercent: Int = 95, val openingPercent: Int = 90, val budgetPaise: Long? = null) {
    init {
        require(openingPercent in 50..100 && targetPercent in openingPercent..100) { "opening ≤ target ≤ 100%" }
        require(budgetPaise == null || budgetPaise > 0)
    }
}
