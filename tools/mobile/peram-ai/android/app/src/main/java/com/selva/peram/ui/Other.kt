package com.selva.peram.ui

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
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
import com.selva.peram.Screen
import com.selva.peram.UiState
import com.selva.peram.core.*
import com.selva.peram.data.*
import java.time.LocalDate

@Composable
fun HomeScreen(vm: PeramViewModel) {
    val sessions by vm.sessions.collectAsState()
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { it?.let(vm::startImage) }
    val open = sessions.filter { it.status == Status.ACTIVE || it.status == Status.SAVED }
    Page("Peram AI", null, bottom = {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            BigButton("Take photo", Modifier.testTag("take-photo")) { vm.startPhoto() }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilledTonalButton({ pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }, Modifier.weight(1f).heightIn(min = 56.dp)) { Text("Choose image") }
                FilledTonalButton(vm::startTyping, Modifier.weight(1f).heightIn(min = 56.dp).testTag("type-product")) { Text("Type product") }
            }
        }
    }, actions = {
        TextButton({ vm.go(Screen.HISTORY) }, Modifier.testTag("history")) { Text("Purchases") }
        TextButton({ vm.go(Screen.SETTINGS) }, Modifier.testTag("settings")) { Text("Settings") }
    }) {
        Text("What are you buying?", style = MaterialTheme.typography.headlineMedium)
        Text("Find out what to offer, when to walk away and what to say.")
        if (open.isNotEmpty()) Title("Carry on")
        open.take(20).forEach { s -> SessionRow(vm, s) }
        val gone = sessions.filter { it.status == Status.WALKED_AWAY }
        if (gone.isNotEmpty()) Title("Walked away")
        gone.take(10).forEach { s -> SessionRow(vm, s) }
    }
}

@Composable
private fun SessionRow(vm: PeramViewModel, s: Session) {
    var ask by remember { mutableStateOf(false) }
    Block {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) { Text(s.title, fontWeight = FontWeight.Bold); s.sellerQuote?.let { Small("Seller said ${Money.format(it)}") } }
            TextButton({ vm.resume(s.id) }) { Text("Open") }
            TextButton({ ask = true }) { Text("Delete") }
        }
    }
    if (ask) Confirm("Delete ${s.title}?", "Its photos, prices and offers are deleted from this phone.", "Delete", { ask = false }) { vm.delete(s.id) }
}

@Composable
fun FinishScreen(vm: PeramViewModel, state: UiState) {
    val s = state.session ?: return
    val family = vm.rules.family(s.request.familyId)
    var paid by rememberSaveable { mutableStateOf(state.sellerTotal?.let { Money.format(it).drop(1) } ?: "") }
    var shop by rememberSaveable { mutableStateOf("") }
    var notes by rememberSaveable { mutableStateOf("") }
    val paise = Money.parse(paid)
    Page("How did it end?", vm::back) {
        Block {
            Title("I bought it")
            Line("Total paid ₹", paid, { paid = it }, Modifier.testTag("paid"), number = true)
            Line("Shop name", shop, { shop = it }, Modifier.testTag("shop"))
            if (family.fittingBundle || Fees.DELIVERY in family.askTerms) Small("Included in this total: ${s.request.services.joinToString { Words.term(it) }.ifBlank { "the item only" }}")
            Line("Notes", notes, { notes = it }, hint = "Free gift, warranty, exchange")
            SideButton(if (state.receiptPhotoId == null) "Add a photo of the bill" else "Bill added", Modifier.fillMaxWidth()) { vm.camera(PhotoUse.RECEIPT) }
            if (state.receiptTotals.isNotEmpty()) Choices(state.receiptTotals.map { it to Money.format(it) }, paise, "receipt") { paid = Money.format(it).drop(1) }
            BigButton("Save purchase", Modifier.testTag("bought"), paise != null) {
                val terms = buildMap {
                    put(Fees.TAX, Fee.INCLUDED); put(Fees.VISIT, Fee.INCLUDED)
                    if (family.fittingBundle) put(Fees.FITTING, if (Fees.FITTING in s.request.services) Fee.INCLUDED else Fee.NOT_OFFERED)
                    put(Fees.DELIVERY, if (Fees.DELIVERY in s.request.services) Fee.INCLUDED else Fee.NONE)
                }
                vm.bought(Purchase(paise!!, shop.trim(), LocalDate.now().toString(), terms, state.receiptPhotoId, notes.trim()))
            }
        }
        SideButton("I walked away", Modifier.fillMaxWidth().testTag("walked")) { vm.walkedAway() }
        SideButton("Save for later", Modifier.fillMaxWidth().testTag("later")) { vm.saveForLater() }
    }
}

@Composable
fun HistoryScreen(vm: PeramViewModel) {
    val sessions by vm.sessions.collectAsState()
    val resolver = LocalContext.current.contentResolver
    val export = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("text/csv")) { uri: Uri? -> uri?.let { vm.export(resolver, it) } }
    val bought = sessions.filter { it.status == Status.BOUGHT && it.purchase != null }
    var chosen by rememberSaveable { mutableStateOf(listOf<String>()) }
    var deleting by remember { mutableStateOf<Session?>(null) }
    Page("Purchases", vm::back) {
        if (bought.isEmpty()) Small("Nothing yet. Items you mark as bought appear here.")
        else SideButton("Export as a spreadsheet file", Modifier.fillMaxWidth()) { export.launch("peram-purchases.csv") }
        val pair = bought.filter { it.id in chosen }
        if (pair.size == 2) Block(MaterialTheme.colorScheme.secondaryContainer, Modifier.testTag("compare")) {
            Title("Compared")
            val (a, b) = pair
            pair.forEach { Text("${it.title}: ${Money.format(it.purchase!!.paise)} on ${Words.day(it.purchase.date)}") }
            val family = vm.rules.family(a.request.familyId)
            val different = buildList {
                if (a.request.familyId != b.request.familyId) add("category")
                val fa = Facts.known(family, a.request.attributes); val fb = Facts.known(family, b.request.attributes)
                family.fields.filter { fa[it.key]?.let(Facts::normal) != fb[it.key]?.let(Facts::normal) }.forEach { add(it.label.lowercase()) }
                if (!Units.sameAmount(a.request.quantityMilli, a.request.unit, b.request.quantityMilli, b.request.unit)) add("quantity")
                if (a.request.services != b.request.services) add("included services")
                if (a.request.condition != b.request.condition) add("condition")
            }
            Text(if (different.isEmpty()) "Same terms. The difference is ${Money.format(kotlin.math.abs(a.purchase!!.paise - b.purchase!!.paise))}." else "Not like for like. Different: ${different.joinToString()}.")
        } else if (bought.size > 1) Small("Tick two to compare them.")
        bought.forEach { s ->
            val p = s.purchase!!
            Block(modifier = Modifier.testTag("purchase")) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(s.id in chosen, { on -> chosen = if (on) (chosen + s.id).takeLast(2) else chosen - s.id })
                    Column(Modifier.weight(1f)) {
                        Text(s.title, fontWeight = FontWeight.Bold)
                        Text(Money.format(p.paise), style = MaterialTheme.typography.titleLarge)
                        Small(listOf(Words.day(p.date), p.shop, s.request.place.city).filter { it.isNotBlank() }.joinToString(" · "))
                        s.spoken.firstOrNull { it.who == Who.SELLER }?.takeIf { it.paise > p.paise }?.let { Small("First price was ${Money.format(it.paise)}") }
                    }
                    TextButton({ deleting = s }, Modifier.testTag("delete-purchase")) { Text("Delete") }
                }
            }
        }
    }
    deleting?.let { s -> Confirm("Delete ${s.title}?", "The purchase, its photos and its prices are deleted from this phone.", "Delete", { deleting = null }) { vm.delete(s.id) } }
}

@Composable
fun SettingsScreen(vm: PeramViewModel, state: UiState) {
    val prefs by vm.prefs.collectAsState()
    var code by rememberSaveable { mutableStateOf("") }
    var wipe by remember { mutableStateOf(false) }
    Page("Settings", vm::back) {
        Block {
            Title("Connect to computer")
            Text("Your computer runs the online price search and photo identification. Without it you can still add prices yourself and bargain.")
            val c = prefs.connection
            if (c == null) {
                BigButton("Scan pairing code") { vm.go(Screen.SCAN) }
                Line("Or paste the pairing line", code, { code = it }, Modifier.testTag("pair-code"))
                SideButton("Connect", Modifier.fillMaxWidth().testTag("pair"), code.isNotBlank()) { if (vm.pair(code)) code = "" }
            } else {
                Text("Paired with ${c.url}")
                state.working?.let { Working(it) }
                state.gatewayStatus?.let { g ->
                    Text("Price search: ${if (g.search.ready) "ready, ${g.search.used} of ${g.search.limit} used this month" else g.search.message}")
                    Text("Photo identification: ${if (g.vision.ready) "ready, ${g.vision.used} of ${g.vision.limit} used today" else g.vision.message}")
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) { SideButton("Check") { vm.checkConnection() }; SideButton("Disconnect") { vm.disconnect() } }
            }
        }
        Block {
            Title("Language to speak with sellers")
            Choices(listOf(Lang.TAMIL to "தமிழ்", Lang.TANGLISH to "Tanglish", Lang.ENGLISH to "English"), prefs.lang, "lang", vm::setLang)
        }
        Block {
            Title("How hard to bargain")
            Small("Your own preference. It does not change the fair price.")
            Text("Aim for ${prefs.targetPercent}% of the walk-away price")
            Slider(prefs.targetPercent.toFloat(), { x -> vm.updatePrefs { it.copy(targetPercent = x.toInt(), openingPercent = minOf(it.openingPercent, x.toInt())) } }, valueRange = 70f..100f, steps = 29)
            Text("Start at ${prefs.openingPercent}%")
            Slider(prefs.openingPercent.toFloat(), { x -> vm.updatePrefs { it.copy(openingPercent = minOf(x.toInt(), it.targetPercent)) } }, valueRange = 60f..100f, steps = 39)
            state.session?.let { s ->
                var budget by rememberSaveable(s.id) { mutableStateOf(s.budgetPaise?.let { Money.format(it).drop(1) } ?: "") }
                Line("Private budget for ${s.title} ₹", budget, { budget = it; if (it.isBlank()) vm.setBudget(null) else Money.parse(it)?.let(vm::setBudget) }, Modifier.testTag("budget"), number = true)
            }
        }
        Block {
            Title("Your data")
            Text("Items, photos and purchases are stored only on this phone. The computer keeps recent search results and a count of calls.")
            SideButton("Delete everything", Modifier.fillMaxWidth()) { wipe = true }
        }
    }
    if (wipe) Confirm("Delete everything?", "Every item, photo and purchase is deleted from this phone. This cannot be undone.", "Delete all", { wipe = false }) { vm.deleteEverything() }
}
