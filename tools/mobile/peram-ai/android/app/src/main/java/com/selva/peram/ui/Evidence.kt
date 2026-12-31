package com.selva.peram.ui

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.selva.peram.PeramViewModel
import com.selva.peram.UiState
import com.selva.peram.core.*
import com.selva.peram.data.PhotoUse
import java.time.LocalDate
import java.util.UUID

@Composable
fun EvidenceScreen(vm: PeramViewModel, state: UiState) {
    val s = state.session ?: return
    val v = state.valuation ?: return
    var steps by rememberSaveable { mutableStateOf(false) }
    val family = vm.rules.family(s.request.familyId)
    Page("Prices and reasons", vm::back) {
        val cohort = v.cohort.map { it.observation.id }.toSet()
        val used = v.judged.filter { it.observation.id in cohort }
        val usable = v.judged.filter { it.included && it.observation.id !in cohort }
        val left = v.judged.filter { !it.included }
        if (used.isNotEmpty()) Title("Used (${used.size})")
        used.forEach { PriceCard(vm, it) }
        if (usable.isNotEmpty()) Title("Matches, not enough on its own (${usable.size})")
        usable.forEach { PriceCard(vm, it) }
        if (left.isNotEmpty()) Title("Left out (${left.size})")
        left.sortedBy { if (it.exclusions.singleOrNull()?.reason == Reason.UNCONFIRMED_MATCH) 0 else it.exclusions.size }.forEach { PriceCard(vm, it) }
        if (v.judged.isEmpty()) Small("No prices yet.")

        Title("What is known about the item")
        Block {
            for (part in listOf("Same item" to v.identity, "Quality evidence" to v.quality, "Price evidence" to v.price)) {
                Text("${part.first}: ${Words.confidence(part.second.level)}", fontWeight = FontWeight.Bold)
                part.second.reasons.forEach { Text("• $it") }
            }
            val known = Facts.known(family, s.request.attributes)
            family.fields.filter { it.key in known }.forEach { f ->
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("${f.label}: ${Words.value(f, known.getValue(f.key))}", Modifier.weight(1f)); TextButton({ vm.clearFact(f.key) }) { Text("Change") }
                }
            }
        }
        TextButton({ steps = !steps }, Modifier.testTag("steps")) { Text(if (steps) "Hide the calculation" else "Show the calculation") }
        if (steps) Block {
            v.trace.forEach { Text(it, style = MaterialTheme.typography.bodySmall) }
            state.plan?.let { Text("Walk away ${Money.format(it.ceilingPaise)}, aim ${Money.format(it.targetPaise)}, start ${Money.format(it.openingPaise)}. These percentages are bargaining preferences, not measured discounts.", style = MaterialTheme.typography.bodySmall) }
            Text("Evidence code ${v.fingerprint}", style = MaterialTheme.typography.bodySmall)
        }
    }
}

@Composable
private fun PriceCard(vm: PeramViewModel, j: Judged) {
    val o = j.observation
    val context = LocalContext.current
    Block(modifier = Modifier.testTag("price:${o.id}")) {
        Text((j.allInPaise ?: o.itemPaise)?.let(Money::format) ?: "No price", style = MaterialTheme.typography.titleLarge)
        Text(o.title)
        Small(listOfNotNull(Words.source(o), o.seller, o.place.city.takeIf { it.isNotBlank() }, "seen ${Words.day(o.observedDate)}").joinToString(" · "))
        if (j.included && j.lines.size > 1) Text(j.lines.joinToString(" + ") { "${Words.term(it.label)} ${Money.format(it.paise)}" })
        j.exclusions.forEach { Text("✕ ${Words.reason(it)}") }
        (o.matchReasons + j.cautions).forEach { Small("• $it") }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            o.url?.let { url -> TextButton({ runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) }.onFailure { vm.say("No browser is available.") } }) { Text("Open link") } }
            if (o.origin == Origin.PROVIDER && !o.confirmed) TextButton({ vm.checkListing(o) }, Modifier.testTag("check:${o.id}")) { Text("Same item?") }
            if (o.origin != Origin.HISTORY) TextButton({ vm.removePrice(o.id) }) { Text("Remove") }
        }
    }
}

private enum class Same { YES, NO, UNSURE }

/** Adds a price the buyer found, or checks an online listing. Anything left unanswered stays unknown and is not guessed. */
@Composable
fun PriceScreen(vm: PeramViewModel, state: UiState) {
    val s = state.session ?: return
    val r = s.request
    val listing = state.editing
    val family = vm.rules.family(r.familyId)
    val known = Facts.known(family, r.attributes)
    var type by rememberSaveable { mutableStateOf(listing?.type ?: SourceType.SELLER_QUOTE) }
    var price by rememberSaveable { mutableStateOf(listing?.itemPaise?.let { Money.format(it).drop(1) } ?: "") }
    var seller by rememberSaveable { mutableStateOf(listing?.seller ?: "") }
    var city by rememberSaveable { mutableStateOf(r.place.city) }
    var url by rememberSaveable { mutableStateOf(listing?.url ?: "") }
    var date by rememberSaveable { mutableStateOf(listing?.observedDate ?: LocalDate.now().toString()) }
    var buyable by rememberSaveable { mutableStateOf(false) }
    var delivers by rememberSaveable { mutableStateOf<Boolean?>(null) }
    val same = rememberSaveable(saver = mapSaver()) { mutableStateMapOf<String, String>() }
    val fees = rememberSaveable(saver = mapSaver()) {
        mutableStateMapOf<String, String>().apply { listing?.fees?.forEach { (k, f) -> if (f.status != FeeStatus.UNKNOWN) put(k, f.paise?.let { p -> Money.format(p).drop(1) } ?: f.status.name) } }
    }
    val online = type == SourceType.RETAIL_LISTING
    val checks = buildList {
        family.fields.filter { it.key in known && it.match == MatchMode.REQUIRED }.forEach { add(it.key to "${it.label}: ${Words.value(it, known.getValue(it.key))}") }
        if (r.model.isNotBlank()) add("model" to "Model ${r.model}")
        add("condition" to "Condition: ${r.condition.name.lowercase()}")
        add("quantity" to "Quantity: ${Units.showQuantity(r.quantityMilli)} ${r.unit}")
    }
    val feeKeys = (family.mandatoryFees + if (family.fittingBundle) listOf(Fees.FITTING) else emptyList()).distinct()
    val paise = Money.parse(price)
    val day = runCatching { LocalDate.parse(date) }.getOrNull()?.takeIf { !it.isAfter(LocalDate.now()) }
    val linkOk = !online || (url.startsWith("https://") && Uri.parse(url).host != null)

    Page(if (listing == null) "Add a price" else "Is this the same item?", vm::back, bottom = {
        BigButton("Save price", Modifier.padding(16.dp).testTag("save-price"), paise != null && seller.isNotBlank() && day != null && linkOk) {
            fun answer(key: String) = same[key]?.let(Same::valueOf) ?: Same.UNSURE
            vm.savePrice(
                Observation(
                    id = listing?.id ?: "own-${UUID.randomUUID()}", sourceId = listing?.sourceId ?: "manual", type = type,
                    origin = listing?.origin ?: if (state.receiptPhotoId != null) Origin.RECEIPT else Origin.MANUAL,
                    title = listing?.title ?: s.title, url = url.ifBlank { null }, evidenceRef = state.receiptPhotoId, seller = seller.trim(),
                    observedDate = day!!.toString(), retrievedAtMillis = listing?.retrievedAtMillis ?: System.currentTimeMillis(),
                    attributes = family.fields.filter { it.key in known }.mapNotNull { f ->
                        when (answer(f.key)) { Same.YES -> f.key to known.getValue(f.key); Same.NO -> f.key to "different"; Same.UNSURE -> null }
                    }.toMap(),
                    model = if (r.model.isBlank()) null else when (answer("model")) { Same.YES -> r.model; Same.NO -> "another model"; Same.UNSURE -> null },
                    condition = when (answer("condition")) { Same.YES -> r.condition; Same.NO -> if (r.condition == Condition.NEW) Condition.USED else Condition.NEW; Same.UNSURE -> Condition.UNKNOWN },
                    unit = r.unit, quantityMilli = if (answer("quantity") == Same.YES) r.quantityMilli else 0,
                    itemPaise = paise,
                    fees = feeKeys.associateWith { k -> fees[k]?.let { f -> FeeStatus.entries.firstOrNull { it.name == f }?.let { Fee(it) } ?: Money.parse(f)?.let(Fee::of) } ?: Fee.UNKNOWN },
                    availability = if (buyable) Availability.AVAILABLE else Availability.UNKNOWN,
                    place = if (online) Place() else if (Facts.normal(city) == Facts.normal(r.place.city)) r.place else Place(city = city),
                    online = online, deliverableToPin = delivers, conditionalDiscount = listing?.conditionalDiscount ?: false,
                    confirmed = checks.all { answer(it.first) == Same.YES }, matchReasons = listOf("Details entered by you"),
                ),
            )
        }
    }) {
        if (listing == null) {
            Choices(listOf(SourceType.SELLER_QUOTE to "Another shop's quote", SourceType.RETAIL_LISTING to "Online link", SourceType.PAID to "Someone paid this", SourceType.WHOLESALE_LEAD to "Wholesale"), type, "type") { type = it }
            if (type != SourceType.RETAIL_LISTING) SideButton("Read a bill with the camera", Modifier.fillMaxWidth()) { vm.camera(PhotoUse.RECEIPT) }
            if (state.receiptPhotoId != null) {
                Text(if (state.receiptTotals.isEmpty()) "No total was found on the bill. Type it below." else "Totals found on the bill. Tap the right one, then correct it if needed.")
                Choices(state.receiptTotals.map { it to Money.format(it) }, paise, "receipt") { price = Money.format(it).drop(1) }
            }
            Small("Do not add the price from the seller you are bargaining with. Use \"Seller says\" for that.")
        } else { Text(listing.title); Small("Open the link and check the details before you answer.") }
        Line("Price ₹", price, { price = it }, Modifier.testTag("price"), number = true, error = if (price.isNotEmpty() && paise == null) "Enter an amount such as 5800" else null)
        Line(if (online) "Seller or website" else "Shop name", seller, { seller = it }, Modifier.testTag("seller"))
        if (online) Line("Link", url, { url = it.trim() }, Modifier.testTag("url"), "https://", error = if (url.isNotEmpty() && !linkOk) "The link must start with https://" else null)
        else Line("City", city, { city = it })
        Line("Date of this price", date, { date = it }, hint = "2026-12-31", error = if (day == null) "Use year-month-day, not a future date" else null)

        Title("Is it the same?")
        checks.forEach { (key, label) ->
            Text(label)
            Choices(listOf(Same.YES to "Same", Same.NO to "Different", Same.UNSURE to "Not sure"), same[key]?.let(Same::valueOf) ?: Same.UNSURE, "same:$key") { same[key] = it.name }
        }
        SideButton("All of these are the same", Modifier.fillMaxWidth().testTag("all-same")) { checks.forEach { same[it.first] = Same.YES.name } }

        Title("Charges")
        feeKeys.forEach { k ->
            val current = fees[k]
            val status = when (current) { null -> "UNKNOWN"; "INCLUDED", "NOT_APPLICABLE", "NOT_OFFERED" -> current; else -> "AMOUNT" }
            val none = if (k == Fees.FITTING) "NOT_OFFERED" to "Not offered" else "NOT_APPLICABLE" to if (k == Fees.DELIVERY) "I collect it" else "No such charge"
            Text(Words.term(k).replaceFirstChar(Char::uppercase))
            Choices(listOf("INCLUDED" to "Included", "AMOUNT" to "Extra", none, "UNKNOWN" to "Don't know"), status, "fee:$k") { pick -> if (pick == "UNKNOWN") fees.remove(k) else fees[k] = if (pick == "AMOUNT") "" else pick }
            if (status == "AMOUNT") Line("${Words.term(k)} ₹", current ?: "", { fees[k] = it }, number = true)
        }
        if (type != SourceType.PAID) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) { Switch(buyable, { buyable = it }, Modifier.testTag("buyable")); Text("I can buy it at this price today") }
            if (online) { Text("Delivers to ${r.place.pin.ifBlank { "my PIN code" }}?"); Choices(listOf(true to "Yes", false to "No"), delivers, "delivers") { delivers = it } }
        }
    }
}

private fun mapSaver() = androidx.compose.runtime.saveable.listSaver<androidx.compose.runtime.snapshots.SnapshotStateMap<String, String>, String>(
    save = { m -> m.flatMap { listOf(it.key, it.value) } },
    restore = { list -> mutableStateMapOf<String, String>().apply { list.chunked(2).forEach { put(it[0], it[1]) } } },
)
