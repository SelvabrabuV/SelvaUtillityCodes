package com.selva.peram.ui

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Intent
import android.speech.RecognizerIntent
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.dp
import com.selva.peram.PeramViewModel
import com.selva.peram.UiState
import com.selva.peram.core.*
import com.selva.peram.data.PhotoUse
import com.selva.peram.data.Who

@Composable
fun ProductScreen(vm: PeramViewModel, state: UiState) {
    val s = state.session ?: return
    val r = s.request
    var more by rememberSaveable { mutableStateOf(false) }
    var keypad by rememberSaveable { mutableStateOf(false) }
    val listen = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        result.data?.getStringArrayListExtra(RecognizerIntent.EXTRA_RESULTS)?.firstOrNull()?.let { said -> vm.editRequest { it.copy(name = said) } }
    }
    val locate = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { if (it) vm.locate() else vm.locationDenied() }
    fun speak(tag: String) = try {
        listen.launch(Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM).putExtra(RecognizerIntent.EXTRA_LANGUAGE, tag))
    } catch (_: ActivityNotFoundException) { vm.say("Voice typing is not available on this phone.") }

    Page("What is the item?", vm::back, bottom = {
        BigButton("Find a fair price", Modifier.padding(16.dp).testTag("find"), r.name.isNotBlank() && state.working == null) { vm.confirmProduct() }
    }) {
        state.working?.let { Working(it) }
        if (s.candidates.isNotEmpty()) Block(MaterialTheme.colorScheme.secondaryContainer) {
            Title("Which one is it?")
            s.candidates.forEachIndexed { i, c ->
                SideButton(listOf(listOf(c.brand, c.model, c.name).filter { it.isNotBlank() }.joinToString(" "), c.variant, c.packSize, c.features.joinToString()).filter { it.isNotBlank() }.joinToString("\n"), Modifier.fillMaxWidth().testTag("candidate:$i")) { vm.choose(c) }
            }
            TextButton(vm::noneOfThese) { Text("None of these") }
        }
        Line("Item name", r.name, { v -> vm.editRequest { it.copy(name = v) } }, Modifier.testTag("name"), "Seat covers, சீட் கவர், mixer")
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            SideButton("Speak Tamil", Modifier.weight(1f)) { speak("ta-IN") }
            SideButton("Speak English", Modifier.weight(1f)) { speak("en-IN") }
        }
        Title("Category")
        Choices(vm.rules.families.map { it.id to it.name }, r.familyId, "family", vm::chooseFamily)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Line("Brand", r.brand, { v -> vm.editRequest { it.copy(brand = v) } }, Modifier.weight(1f).testTag("brand"))
            Line("Model number", r.model, { v -> vm.editRequest { it.copy(model = v) } }, Modifier.weight(1f).testTag("model"))
        }
        SideButton(if (s.photos.isEmpty()) "Add a photo" else "Add another photo (${s.photos.size} so far)", Modifier.fillMaxWidth()) { vm.camera(PhotoUse.PRODUCT) }
        s.barcode?.let { Small("Barcode read: $it") }
        s.photos.lastOrNull { it.text.isNotBlank() }?.let { p ->
            Block {
                Title("Text on the photo")
                Small("Tap a line to use it as the name.")
                p.text.lines().map { it.trim() }.filter { it.length >= 3 }.take(6).forEach { line -> TextButton({ vm.editRequest { it.copy(name = line) } }) { Text(line) } }
            }
        }
        Block {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Title("Seller's price")
                    Small(s.sellerQuote?.let(Money::format) ?: "Optional. It never changes the fair price.")
                }
                SideButton(if (s.sellerQuote == null) "Add" else "Change", Modifier.testTag("quote")) { keypad = true }
            }
        }
        val family = vm.rules.family(r.familyId)
        if (family.fittingBundle || Fees.DELIVERY in family.askTerms) Block {
            Title("I want the total to include")
            val options = buildList { if (family.fittingBundle) add(Fees.FITTING to if (family.id == "repairs") "Labour" else "Fitting"); if (Fees.DELIVERY in family.askTerms) add(Fees.DELIVERY to "Delivery to my home") }
            options.forEach { (key, label) ->
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Switch(key in r.services, { on -> vm.editRequest { it.copy(services = if (on) it.services + key else it.services - key) } }); Text(label)
                }
            }
        }
        PlaceBlock(vm, r.place) { locate.launch(Manifest.permission.ACCESS_COARSE_LOCATION) }
        TextButton({ more = !more }) { Text(if (more) "Fewer details" else "Quantity, condition, variant") }
        if (more) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                var quantity by rememberSaveable(r.unit) { mutableStateOf(Units.showQuantity(r.quantityMilli)) }
                Line("Quantity", quantity, { v -> quantity = v; Units.parseQuantity(v)?.let { q -> vm.editRequest { it.copy(quantityMilli = q) } } }, Modifier.weight(1f), number = true, error = if (Units.parseQuantity(quantity) == null) "Enter a number" else null)
                Line("Variant or colour", s.variant, { vm.setExtra(it, s.packSize) }, Modifier.weight(1f))
            }
            Choices(Units.all.map { it to it }, r.unit, "unit") { u -> vm.editRequest { it.copy(unit = u) } }
            Line("Pack size", s.packSize, { vm.setExtra(s.variant, it) })
            Choices(listOf(Condition.NEW to "New", Condition.REFURBISHED to "Refurbished", Condition.USED to "Used"), r.condition, "condition") { c -> vm.editRequest { it.copy(condition = c) } }
        }
    }
    if (keypad) Keypad("What is the seller asking?", "Enter the price as the seller said it.", { keypad = false }) { vm.spoke(Who.SELLER, it); keypad = false }
}

@Composable
private fun PlaceBlock(vm: PeramViewModel, place: Place, onLocate: () -> Unit) {
    val prefs by vm.prefs.collectAsState()
    fun set(change: (Place) -> Place) = vm.editRequest { it.copy(place = change(it.place)) }
    Block {
        Title("Where are you?")
        Small("Used to pick nearby prices. It stays on this phone.")
        SideButton("Use my approximate location once", Modifier.fillMaxWidth(), onClick = onLocate)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Line("City", place.city, { v -> set { it.copy(city = v) } }, Modifier.weight(1f).testTag("city"))
            Line("PIN code", place.pin, { v -> set { it.copy(pin = v.filter(Char::isDigit).take(6)) } }, Modifier.weight(1f), number = true)
        }
        if (place.isKnown) {
            Line("Locality", place.locality, { v -> set { it.copy(locality = v) } })
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Line("District", place.district, { v -> set { it.copy(district = v) } }, Modifier.weight(1f))
                Line("State", place.state, { v -> set { it.copy(state = v) } }, Modifier.weight(1f))
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Switch(prefs.rememberPlace, { on -> vm.updatePrefs { it.copy(rememberPlace = on) } }); Text("Remember this place for next time")
        }
    }
}
