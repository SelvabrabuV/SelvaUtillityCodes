package com.selva.peram.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.selva.peram.PeramViewModel
import com.selva.peram.Screen
import com.selva.peram.UiState
import com.selva.peram.core.*
import com.selva.peram.data.PhotoUse
import com.selva.peram.data.Who
import java.text.DateFormat
import java.util.Date

@Composable
fun DealScreen(vm: PeramViewModel, state: UiState) {
    val s = state.session ?: return
    val v = state.valuation ?: return
    var keypad by rememberSaveable { mutableStateOf<Who?>(null) }
    Page(s.title, vm::home, showTopWhenChanged = "${v.kind} ${state.plan?.targetPaise} ${s.spoken.size}", bottom = {
        Column(Modifier.padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilledTonalButton({ keypad = Who.SELLER }, Modifier.weight(1f).heightIn(min = 56.dp).testTag("seller-says")) { Text("Seller says ₹") }
                FilledTonalButton({ keypad = Who.ME }, Modifier.weight(1f).heightIn(min = 56.dp).testTag("i-offered")) { Text("I offered ₹") }
            }
            BigButton("What to say", Modifier.testTag("what-to-say")) { vm.go(Screen.SELLER) }
        }
    }, actions = { TextButton({ vm.go(Screen.PRODUCT) }) { Text("Edit item") } }) {
        ResultBlock(state, v)
        state.question?.let { q ->
            if (s.answered >= Inspection.QUESTIONS_BEFORE_FALLBACK && v.kind != ResultKind.FIRM) Small("You can keep answering, or add a price from another shop now.")
            key(q.key, q.claim, s.suggestion) { QuestionBlock(vm, state, q) }
        }
        if (s.skipped.isNotEmpty()) TextButton(vm::askAgain) { Text("Return to ${s.skipped.size} skipped question${if (s.skipped.size == 1) "" else "s"}") }
        SearchBlock(vm, state)
        SideButton("Add a price from another shop, link or bill", Modifier.fillMaxWidth().testTag("add-price")) { vm.checkListing(null) }
        SideButton("See all prices and how this was worked out", Modifier.fillMaxWidth().testTag("evidence")) { vm.go(Screen.EVIDENCE) }
        if (s.spoken.isNotEmpty()) Block {
            Title("So far")
            s.spoken.takeLast(6).forEach { Text("${if (it.who == Who.SELLER) "Seller" else "You"}: ${Money.format(it.paise)}") }
            TextButton(vm::undoSpoken) { Text("Undo last") }
        }
        SideButton("Finish: bought, walked away or save", Modifier.fillMaxWidth().testTag("finish")) { vm.go(Screen.FINISH) }
    }
    keypad?.let { who ->
        Keypad(if (who == Who.SELLER) "What did the seller say?" else "What did you offer?", if (who == Who.SELLER) "Enter it as the seller said it. Extra charges are asked separately." else "Enter the total you offered.", { keypad = null }) { vm.spoke(who, it); keypad = null }
    }
}

@Composable
private fun ResultBlock(state: UiState, v: Valuation) {
    val advice = state.advice ?: return
    val plan = state.plan
    val s = state.session!!
    Block(if (plan != null) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.tertiaryContainer, Modifier.testTag("result")) {
        if (plan != null) {
            Text("Aim for")
            Text(Money.format(plan.targetPaise), Modifier.testTag("target"), style = MaterialTheme.typography.displayMedium, fontWeight = FontWeight.Bold)
            Row(horizontalArrangement = Arrangement.spacedBy(24.dp)) {
                Column { Text("Start at", style = MaterialTheme.typography.bodyMedium); Text(Money.format(plan.openingPaise), Modifier.testTag("opening"), style = MaterialTheme.typography.titleLarge) }
                Column { Text("Walk away above", style = MaterialTheme.typography.bodyMedium); Text(Money.format(plan.ceilingPaise), Modifier.testTag("ceiling"), style = MaterialTheme.typography.titleLarge) }
            }
        } else when (v.kind) {
            ResultKind.DISPUTED -> Text("The prices do not agree", style = MaterialTheme.typography.headlineSmall)
            else -> Text("I can't verify a fair price yet.", Modifier.testTag("no-price"), style = MaterialTheme.typography.headlineSmall)
        }
        state.sellerTotal?.let { total ->
            Text("Seller's latest: ${Money.format(total)}" + if (total != s.sellerQuote) " with extra charges" else "", Modifier.testTag("seller-latest"))
        }
        Text(Words.action(advice), Modifier.testTag("action"), style = MaterialTheme.typography.titleMedium)
        advice.possibleReductionPaise?.let { Text("Possible reduction: ${Money.format(it)}", Modifier.testTag("reduction")) }
        if (plan != null) {
            if (advice.unchecked.isNotEmpty()) Text("Not confirmed with this seller: ${advice.unchecked.joinToString { Words.term(it) }}")
            if (plan.budgetLimited) Text("Limited by your budget. The market reference is ${Money.format(v.referencePaise!!)}.")
            Text("${Words.benchmark(v)}. Evidence: ${Words.confidence(v.price.level)}.")
            v.cohort.maxOfOrNull { it.observation.retrievedAtMillis }?.let { Small("Last checked ${DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT).format(Date(it))}. Use until ${v.validUntil?.let(Words::day)}.") }
        } else {
            Text(Words.next(v.nextStep))
            v.alternatives.take(2).forEach { a ->
                HorizontalDivider()
                Text("A checked price to compare: ${Money.format(a.judged.allInPaise!!)}", Modifier.testTag("alternative"), fontWeight = FontWeight.Bold)
                Text("${a.judged.observation.title}${a.judged.observation.seller?.let { ", $it" } ?: ""}")
                if (a.conditions.isNotEmpty()) Text("Only fair for this item if ${a.conditions.entries.joinToString { (k, x) -> "${k.replace('_', ' ')} is ${x.replace('_', ' ')}" }}.")
            }
        }
    }
}

@Composable
private fun QuestionBlock(vm: PeramViewModel, state: UiState, q: Question) {
    val prefs by vm.prefs.collectAsState()
    val s = state.session!!
    val suggestion = s.suggestion?.takeIf { it.key == q.key }
    var picked by rememberSaveable { mutableStateOf(suggestion?.value ?: "") }
    var show by rememberSaveable { mutableStateOf(false) }
    var ask by rememberSaveable { mutableStateOf(false) }
    var charge by rememberSaveable { mutableStateOf(false) }
    val lang = prefs.lang
    Block(modifier = Modifier.testTag("question:${q.key}")) {
        Text(q.field.ask.en, style = MaterialTheme.typography.titleMedium)
        if (lang == Lang.TAMIL) Text(q.field.ask.ta)
        if (q.conflict.isNotEmpty()) q.conflict.forEach { Text("${PricingEngine.words(it.provenance)}: ${Words.value(q.field, it.value!!)}") }
        q.claim?.let { Text("Claimed so far: ${Words.value(q.field, it)}. A claim alone cannot set a price.") }
        suggestion?.let { Text("The label seems to say: ${Words.value(q.field, it.value)}. Is that right?") }
        if (q.isTerm) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SideButton("Included", Modifier.weight(1f).testTag("term-included")) { vm.answerTerm(q.key, Fee.INCLUDED) }
                SideButton("Extra charge", Modifier.weight(1f).testTag("term-extra")) { charge = true }
            }
            if (q.key != Fees.TAX) TextButton({ vm.answerTerm(q.key, if (q.key == Fees.VISIT) Fee.NONE else Fee.NOT_OFFERED) }) { Text(if (q.key == Fees.VISIT) "No such fee" else "They do not offer it") }
        } else {
            if (q.field.options.isEmpty()) Line("Answer", picked, { picked = it }, Modifier.testTag("answer"), q.field.hint)
            else Choices(q.field.options.map { it.value to Words.value(q.field, it.value, lang) }, picked, "option") { choice ->
                picked = choice
                if (q.field.spokenOk) vm.answer(q.field, choice, Provenance.BUYER_CONFIRMED)
            }
            if (q.field.spokenOk) {
                if (q.field.options.isEmpty()) SideButton("Save answer", Modifier.fillMaxWidth().testTag("save-answer"), picked.isNotBlank()) { vm.answer(q.field, picked, Provenance.BUYER_CONFIRMED) }
            } else if (picked.isNotBlank()) {
                Text("How do you know?")
                SideButton("It is printed on the label", Modifier.fillMaxWidth().testTag("from-label")) { vm.answer(q.field, picked, Provenance.LABEL_TEXT, suggestion?.photoId) }
                SideButton("The seller will write it on the bill", Modifier.fillMaxWidth().testTag("from-bill")) { vm.answer(q.field, picked, Provenance.SELLER_WRITTEN) }
                SideButton("The seller only told me", Modifier.fillMaxWidth().testTag("from-seller")) { vm.answer(q.field, picked, Provenance.SELLER_STATEMENT) }
            }
            SideButton("Photograph the label", Modifier.fillMaxWidth()) { vm.camera(PhotoUse.LABEL, q.key) }
        }
        TextButton({ vm.dontKnow(q.key) }, Modifier.testTag("dont-know")) { Text("I don't know") }
        TextButton({ show = !show }) { Text("Show me where to look") }
        if (show) { Text(q.field.show.en); if (lang == Lang.TAMIL) Text(q.field.show.ta) }
        TextButton({ ask = !ask }) { Text("Ask the seller") }
        if (ask) Text(q.field.seller.get(lang), style = MaterialTheme.typography.titleLarge)
    }
    if (charge) Keypad("How much extra?", "Enter only the extra charge.", { charge = false }) { vm.answerTerm(q.key, Fee.of(it)); charge = false }
}

@Composable
private fun SearchBlock(vm: PeramViewModel, state: UiState) {
    val s = state.session!!
    Block {
        Title("Price search")
        if (state.searching) Working("Searching online prices")
        s.sources.forEach { n ->
            Text(if (n.status == "ok") "${n.offers} online prices found. Check one to use it." else n.message, Modifier.testTag("source:${n.status}"))
        }
        if (s.sources.isEmpty() && !state.searching) Small("Not searched yet.")
        if (!state.searching && s.sources.none { it.status == "not_connected" }) TextButton(vm::search) { Text("Search again") }
        if (s.sources.any { it.status == "not_connected" || it.status == "pair_again" }) TextButton({ vm.go(Screen.SETTINGS) }) { Text("Open Settings") }
    }
}

/** The only screen meant to be turned towards the seller. It never receives the ceiling, budget or evidence. */
@Composable
fun SellerScreen(vm: PeramViewModel, state: UiState) {
    val s = state.session ?: return
    val advice = state.advice ?: return
    val prefs by vm.prefs.collectAsState()
    var picked by rememberSaveable { mutableStateOf<Line?>(null) }
    val suggested = Negotiation.lineFor(advice.action)
    val line = picked ?: suggested
    val amount = advice.sayPaise
    Page("Show the seller", vm::back) {
        Choices(listOf(Lang.TAMIL to "தமிழ்", Lang.TANGLISH to "Tanglish", Lang.ENGLISH to "English"), prefs.lang, "lang", vm::setLang)
        Block(MaterialTheme.colorScheme.primaryContainer) {
            Text(Negotiation.say(line, prefs.lang, amount, s.request.services), Modifier.testTag("seller-line"), style = MaterialTheme.typography.headlineLarge)
        }
        state.question?.let { q -> Block { Text(q.field.seller.get(prefs.lang), style = MaterialTheme.typography.titleLarge) } }
        val others = listOf(suggested, Line.ASK_PRICE, Line.CHECK_BILL, Line.ASK_ITEMISED, Line.WALK_AWAY).distinct()
        others.filter { it != line }.forEach { other ->
            SideButton(Negotiation.say(other, prefs.lang, amount, s.request.services), Modifier.fillMaxWidth()) { picked = other }
        }
    }
}
