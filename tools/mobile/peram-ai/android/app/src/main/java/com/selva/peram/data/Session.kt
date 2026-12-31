package com.selva.peram.data

import com.selva.peram.core.Attribute
import com.selva.peram.core.Availability
import com.selva.peram.core.Condition
import com.selva.peram.core.DealRequest
import com.selva.peram.core.Facts
import com.selva.peram.core.Fee
import com.selva.peram.core.Fees
import com.selva.peram.core.Observation
import com.selva.peram.core.Origin
import com.selva.peram.core.RuleBook
import com.selva.peram.core.SourceType
import kotlinx.serialization.Serializable

@Serializable
enum class Status { ACTIVE, SAVED, BOUGHT, WALKED_AWAY }

@Serializable
enum class Who { SELLER, ME }

@Serializable
data class Spoken(val who: Who, val paise: Long, val atMillis: Long)

@Serializable
enum class PhotoUse { PRODUCT, LABEL, RECEIPT }

@Serializable
data class Photo(val id: String, val use: PhotoUse, val key: String? = null, val text: String = "")

@Serializable
data class Candidate(
    val name: String,
    val brand: String = "",
    val model: String = "",
    val variant: String = "",
    val packSize: String = "",
    val family: String = RuleBook.GENERIC,
    val features: List<String> = emptyList(),
    val confidence: String = "low",
)

/** A value read from a label photo, waiting for the buyer to accept it. */
@Serializable
data class Suggestion(val key: String, val value: String, val photoId: String)

@Serializable
data class SourceNote(val source: String, val status: String, val message: String, val offers: Int = 0)

@Serializable
data class Purchase(val paise: Long, val shop: String, val date: String, val terms: Map<String, Fee>, val receiptPhotoId: String? = null, val notes: String = "")

/** One shopping conversation. Saved after every change, so rotation, a call or a dead battery loses nothing. */
@Serializable
data class Session(
    val id: String,
    /** Goes up on every edit that can change the comparison. Late search answers for an older number are dropped. */
    val revision: Int = 0,
    val status: Status = Status.ACTIVE,
    val createdAt: Long,
    val updatedAt: Long,
    val request: DealRequest,
    val familyChosen: Boolean = false,
    val variant: String = "",
    val packSize: String = "",
    val barcode: String? = null,
    val confirmed: Boolean = false,
    val terms: Map<String, Fee> = emptyMap(),
    val skipped: Set<String> = emptySet(),
    val answered: Int = 0,
    val spoken: List<Spoken> = emptyList(),
    val budgetPaise: Long? = null,
    val photos: List<Photo> = emptyList(),
    val candidates: List<Candidate> = emptyList(),
    val suggestion: Suggestion? = null,
    val searchedQueries: List<String> = emptyList(),
    val searches: Int = 0,
    val sources: List<SourceNote> = emptyList(),
    val purchase: Purchase? = null,
) {
    val sellerQuote: Long? get() = spoken.lastOrNull { it.who == Who.SELLER }?.paise
    val myOffers: List<Long> get() = spoken.filter { it.who == Who.ME }.map { it.paise }
    val title: String get() = listOf(request.brand, request.model, request.name).filter { it.isNotBlank() }.joinToString(" ").ifBlank { "Unnamed item" }
}

/** Turns a finished purchase into paid evidence for later sessions on a similar item. */
fun Session.asPaidEvidence(rules: RuleBook): Observation? {
    val p = purchase ?: return null
    if (status != Status.BOUGHT) return null
    val family = rules.family(request.familyId)
    val fees = p.terms.toMutableMap()
    fees.putIfAbsent(Fees.DELIVERY, Fee.NONE)
    return Observation(
        id = "history-$id", sourceId = "history", type = SourceType.PAID, origin = Origin.HISTORY, title = title,
        evidenceRef = p.receiptPhotoId, seller = p.shop.ifBlank { null }, observedDate = p.date, retrievedAtMillis = updatedAt,
        attributes = Facts.known(family, request.attributes), model = request.model.ifBlank { null },
        condition = request.condition.takeIf { it != Condition.UNKNOWN } ?: Condition.UNKNOWN,
        unit = request.unit, quantityMilli = request.quantityMilli, itemPaise = p.paise, fees = fees,
        availability = Availability.UNKNOWN, place = request.place, confirmed = true, matchReasons = listOf("Your own purchase"),
    )
}

fun DealRequest.with(attribute: Attribute): DealRequest = copy(attributes = attributes + attribute)
