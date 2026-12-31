package com.selva.peram

import android.app.Application
import android.content.ContentResolver
import android.graphics.RectF
import android.net.ConnectivityManager
import android.net.Network
import android.net.Uri
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.viewModelScope
import com.selva.peram.core.*
import com.selva.peram.data.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.IOException
import java.time.LocalDate
import java.util.UUID

enum class Screen { HOME, CAPTURE, REVIEW, PRODUCT, DEAL, EVIDENCE, PRICE, SELLER, FINISH, HISTORY, SETTINGS, SCAN }

data class UiState(
    val stack: List<Screen> = listOf(Screen.HOME),
    val session: Session? = null,
    val observations: List<Observation> = emptyList(),
    val valuation: Valuation? = null,
    val plan: Plan? = null,
    val advice: Advice? = null,
    val sellerTotal: Long? = null,
    val question: Question? = null,
    val searching: Boolean = false,
    val working: String? = null,
    val message: String? = null,
    val photoUse: PhotoUse = PhotoUse.PRODUCT,
    val photoKey: String? = null,
    /** Changes whenever the pending photo file is rewritten. */
    val photoVersion: Int = 0,
    val receiptPhotoId: String? = null,
    val receiptTotals: List<Long> = emptyList(),
    /** The listing being checked on the price form, or null for a new price. */
    val editing: Observation? = null,
    val gatewayStatus: StatusDto? = null,
) {
    val screen: Screen get() = stack.last()
}

@OptIn(ExperimentalCoroutinesApi::class)
class PeramViewModel(app: Application, private val saved: SavedStateHandle) : AndroidViewModel(app) {
    private val peram = app as PeramApp
    private val photos = peram.photos
    private val store = peram.store
    val rules = RuleBook.bundled
    private val engine = PricingEngine(rules)
    private val inspection = Inspection(rules)
    private val planner = SearchPlanner(rules)
    private val reader = ListingReader(rules)
    private val locator = Locator(app)
    /** One writer, in order, so an older state can never overwrite a newer one. */
    private val disk = Dispatchers.IO.limitedParallelism(1)

    val prefs: StateFlow<Prefs> = peram.settings.flow
    val sessions = MutableStateFlow<List<Session>>(emptyList())
    private val ui = MutableStateFlow(UiState())
    val state: StateFlow<UiState> = ui

    private var searchJob: Job? = null
    private var photoJob: Job? = null

    private val networkBack = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) {
            viewModelScope.launch {
                if (ui.value.session?.sources?.any { it.status == OFFLINE } == true) search()
                flushDeletes()
            }
        }
    }

    init {
        viewModelScope.launch { store.sessions.collect { list -> sessions.value = list; recompute() } }
        val id = saved.get<String>("session")
        val stack = saved.get<ArrayList<String>>("stack")?.mapNotNull { n -> Screen.entries.firstOrNull { it.name == n } }
        if (id != null && stack != null) viewModelScope.launch {
            store.load(id)?.let { (s, obs) ->
                ui.update { it.copy(session = s, observations = obs, stack = stack.map { x -> if (x == Screen.REVIEW && !photos.pending.exists()) Screen.PRODUCT else x }, photoVersion = 1) }
                recompute()
            }
        }
        app.getSystemService(ConnectivityManager::class.java).registerDefaultNetworkCallback(networkBack)
    }

    override fun onCleared() {
        getApplication<Application>().getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(networkBack)
    }

    // --- navigation ----------------------------------------------------------
    fun go(screen: Screen) = stack { if (it.last() == screen) it else it + screen }
    fun back() {
        if (ui.value.screen == Screen.REVIEW) photoJob?.cancel()
        stack { if (it.size > 1) it.dropLast(1) else it }
        ui.update { it.copy(working = null) }
    }
    fun home() = stack { listOf(Screen.HOME) }
    private fun replace(vararg screens: Screen) = stack { listOf(Screen.HOME) + screens }
    private fun stack(change: (List<Screen>) -> List<Screen>) {
        ui.update { it.copy(stack = change(it.stack)) }
        saved["stack"] = ArrayList(ui.value.stack.map { it.name })
        saved["session"] = ui.value.session?.id
    }
    fun say(text: String?) = ui.update { it.copy(message = text) }

    // --- session -------------------------------------------------------------
    private fun fresh(): Session {
        val now = System.currentTimeMillis()
        return Session(UUID.randomUUID().toString(), createdAt = now, updatedAt = now, request = DealRequest(RuleBook.GENERIC, "", place = prefs.value.place ?: Place()))
    }

    fun startTyping() { open(fresh(), emptyList()); go(Screen.PRODUCT) }
    fun startPhoto() { open(fresh(), emptyList()); camera(PhotoUse.PRODUCT) }
    fun startImage(uri: Uri) { open(fresh(), emptyList()); pick(uri, PhotoUse.PRODUCT) }

    fun resume(id: String) = viewModelScope.launch {
        withContext(disk) { store.load(id) }?.let { (s, obs) ->
            open(s, obs)
            replace(if (s.confirmed) Screen.DEAL else Screen.PRODUCT)
        }
    }

    private fun open(session: Session, observations: List<Observation>) {
        searchJob?.cancel(); photoJob?.cancel()
        ui.update { UiState(stack = it.stack, session = session, observations = observations, gatewayStatus = it.gatewayStatus) }
        recompute()
    }

    private fun edit(material: Boolean = false, observations: List<Observation>? = null, change: (Session) -> Session) {
        val current = ui.value.session ?: return
        val next = change(current).copy(revision = current.revision + if (material) 1 else 0, updatedAt = System.currentTimeMillis())
        ui.update { it.copy(session = next, observations = observations ?: it.observations) }
        recompute()
        persist()
    }

    private fun persist() {
        val s = ui.value.session ?: return
        // An untouched new session is not worth a place in the list.
        if (s.request.name.isBlank() && s.photos.isEmpty()) return
        val obs = ui.value.observations
        viewModelScope.launch(disk) { store.save(s, obs) }
    }

    private fun recompute() {
        val u = ui.value
        val s = u.session ?: return
        val history = sessions.value.filter { it.id != s.id && it.request.familyId == s.request.familyId }.mapNotNull { it.asPaidEvidence(rules) }
        val valuation = engine.value(s.request, u.observations + history, LocalDate.now())
        val p = prefs.value
        val plan = valuation.referencePaise?.let { engine.plan(it, Strategy(p.targetPercent, p.openingPercent, s.budgetPaise)) }
        val total = s.sellerQuote?.let { engine.sellerTotal(s.request, it, s.terms) }
        val unchecked = total?.second.orEmpty()
        ui.update {
            it.copy(
                valuation = valuation, plan = plan, sellerTotal = total?.first,
                advice = engine.advise(plan, total?.first, s.myOffers, unchecked),
                question = inspection.next(s.request, s.terms, s.skipped, u.observations),
            )
        }
    }

    fun editRequest(change: (DealRequest) -> DealRequest) = edit { s ->
        var r = change(s.request)
        if (!s.familyChosen && r.name != s.request.name) {
            val family = rules.guessFamily("${r.name} ${r.brand}")
            if (family.id != r.familyId) r = defaults(r, family)
        }
        // The same item is no longer being discussed, so amounts already offered for the old one do not carry over.
        val changed = r.model != s.request.model || r.quantityMilli != s.request.quantityMilli || r.unit != s.request.unit
        s.copy(request = r, spoken = if (changed) s.spoken.filter { it.who == Who.SELLER } else s.spoken)
    }

    private fun defaults(r: DealRequest, family: Family) = r.copy(
        familyId = family.id, unit = family.defaultUnit,
        services = when { family.fittingBundle -> setOf(Fees.FITTING); Fees.DELIVERY in family.askTerms -> setOf(Fees.DELIVERY); else -> emptySet() },
        attributes = r.attributes.filter { a -> family.fields.any { it.key == a.key } },
    )

    fun chooseFamily(id: String) = edit { it.copy(request = defaults(it.request, rules.family(id)), familyChosen = true) }
    fun setExtra(variant: String, pack: String) = edit { it.copy(variant = variant, packSize = pack) }
    fun setBudget(paise: Long?) = edit { it.copy(budgetPaise = paise) }

    fun choose(c: Candidate) = edit { s ->
        val family = rules.family(c.family)
        s.copy(
            request = defaults(s.request, family).copy(name = c.name, brand = c.brand, model = c.model),
            familyChosen = true, variant = c.variant, packSize = c.packSize, candidates = emptyList(),
        )
    }
    fun noneOfThese() = edit { it.copy(candidates = emptyList()) }

    /** The buyer agrees the item is described correctly. The search starts now, alongside the questions. */
    fun confirmProduct() {
        val s = ui.value.session ?: return
        if (s.request.name.isBlank()) return say("Type what the item is first.")
        edit(material = true) { x ->
            val family = rules.family(x.request.familyId)
            val stated = rules.read(family, listOf(x.request.name, x.variant, x.packSize).joinToString(" "))
            val had = x.request.attributes.map { it.key }.toSet()
            val add = stated.filterKeys { k -> k !in had && family.fields.first { it.key == k }.spokenOk }
                .map { (k, v) -> Attribute(k, v, "typed", Provenance.BUYER_CONFIRMED) }
            x.copy(confirmed = true, request = x.request.copy(attributes = x.request.attributes + add))
        }
        if (prefs.value.rememberPlace) peram.settings.update { it.copy(place = ui.value.session!!.request.place) }
        replace(Screen.DEAL)
        search()
    }

    // --- questions -----------------------------------------------------------
    fun answer(field: Field, value: String, from: Provenance, evidenceId: String? = null) {
        val conflict = ui.value.question?.takeIf { it.key == field.key }?.conflict?.isNotEmpty() == true
        edit(material = true) {
            it.copy(
                request = it.request.with(Attribute(field.key, value.trim(), evidenceId ?: "answer-${UUID.randomUUID()}", from, settlesConflict = conflict)),
                answered = it.answered + 1, suggestion = null, skipped = it.skipped - field.key,
            )
        }
        val s = ui.value.session ?: return
        if (planner.queries(s.request) != s.searchedQueries && s.searches < AUTO_SEARCHES) search()
    }

    fun answerTerm(key: String, fee: Fee) = edit(material = true) { it.copy(terms = it.terms + (key to fee), answered = it.answered + 1) }

    fun dontKnow(key: String) = edit { s ->
        s.copy(skipped = s.skipped + key, answered = s.answered + 1, suggestion = null,
            request = s.request.with(Attribute(key, null, "asked", Provenance.UNKNOWN)))
    }

    /** Lets the buyer return to something they skipped. */
    fun askAgain() = edit { it.copy(skipped = emptySet()) }
    fun clearFact(key: String) = edit(material = true) { s ->
        s.copy(request = s.request.copy(attributes = s.request.attributes.filter { it.key != key }), terms = s.terms - key, skipped = s.skipped - key)
    }

    // --- bargaining ----------------------------------------------------------
    fun spoke(who: Who, paise: Long) = edit { it.copy(spoken = it.spoken + Spoken(who, paise, System.currentTimeMillis())) }
    fun undoSpoken() = edit { it.copy(spoken = it.spoken.dropLast(1)) }
    fun setLang(lang: Lang) = peram.settings.update { it.copy(lang = lang) }

    // --- search --------------------------------------------------------------
    fun search() {
        val s = ui.value.session ?: return
        val queries = planner.queries(s.request)
        if (!s.confirmed || queries.isEmpty() || !planner.ready(s.request)) return
        searchJob?.cancel()
        val connection = prefs.value.connection
        if (connection == null) return note("search", "not_connected", "Automatic search is off. Add shop prices below, or connect your computer in Settings.")
        ui.update { it.copy(searching = true) }
        searchJob = viewModelScope.launch {
            try {
                delay(400) // Several quick answers make one search, not several.
                val dto = Gateway(connection).search(s.id, s.revision, queries)
                val now = ui.value.session
                // The item was edited while this was on its way.
                if (now == null || now.id != s.id || planner.queries(now.request) != queries) return@launch
                val found = dto.offers.mapNotNull { it.toObservation(now.request, reader) }
                val kept = ui.value.observations.filter { it.origin != Origin.PROVIDER || it.confirmed || found.isEmpty() }
                val keptIds = kept.map { it.id }.toSet()
                edit(observations = kept + found.filter { it.id !in keptIds }) {
                    it.copy(searchedQueries = queries, searches = it.searches + 1, sources = dto.sources.map { d -> SourceNote(d.sourceId, d.status, d.message, d.offers) })
                }
            } catch (e: GatewayException) {
                when (e.error) {
                    GatewayError.PAIR_AGAIN -> note("search", "pair_again", "Your computer did not accept this phone. Pair it again in Settings.")
                    GatewayError.BUSY -> note("search", "rate_limited", "Too many searches in a minute. Try again shortly.")
                    GatewayError.BAD_ANSWER -> note("search", "bad_answer", "Your computer sent an answer this app cannot read.")
                    else -> note("search", OFFLINE, "Your computer cannot be reached. The search will run again when the internet returns.")
                }
            } finally {
                if (searchJob === coroutineContext[Job]) ui.update { it.copy(searching = false) }
            }
        }
    }

    private fun note(source: String, status: String, message: String) = edit { it.copy(sources = listOf(SourceNote(source, status, message))) }

    // --- evidence ------------------------------------------------------------
    fun checkListing(o: Observation?) { ui.update { it.copy(editing = o, receiptPhotoId = null, receiptTotals = emptyList()) }; go(Screen.PRICE) }

    fun savePrice(o: Observation) {
        edit(observations = ui.value.observations.filter { it.id != o.id } + o) { it }
        ui.update { it.copy(editing = null, receiptPhotoId = null, receiptTotals = emptyList()) }
        back()
    }

    fun removePrice(id: String) = edit(observations = ui.value.observations.filter { it.id != id }) { it }

    // --- photos --------------------------------------------------------------
    fun camera(use: PhotoUse, key: String? = null) { ui.update { it.copy(photoUse = use, photoKey = key) }; go(Screen.CAPTURE) }

    fun captured(file: java.io.File) = load { photos.importCapture(file) }
    fun pick(uri: Uri, use: PhotoUse, key: String? = null) { ui.update { it.copy(photoUse = use, photoKey = key) }; load { photos.importUri(uri) } }

    private fun load(import: suspend () -> Unit) {
        photoJob?.cancel()
        photoJob = viewModelScope.launch {
            ui.update { it.copy(working = "Opening photo") }
            try {
                import()
                stack { it.filter { s -> s != Screen.CAPTURE } + Screen.REVIEW }
                ui.update { it.copy(photoVersion = it.photoVersion + 1) }
            } catch (_: IOException) {
                say("That picture could not be opened. Try another, or type the details.")
            } catch (_: SecurityException) {
                say("That picture could not be opened. Try another, or type the details.")
            } finally {
                ui.update { it.copy(working = null) }
            }
        }
    }

    fun editPhoto(box: RectF, keep: Boolean) {
        photoJob = viewModelScope.launch {
            try { photos.edit(box, keep) } catch (_: IOException) { say("The photo could not be changed.") }
            ui.update { it.copy(photoVersion = it.photoVersion + 1) }
        }
    }

    /** [send] is the buyer's choice on this screen, made after seeing exactly what would be sent. */
    fun usePhoto(send: Boolean) {
        val s = ui.value.session ?: return
        val use = ui.value.photoUse
        val key = ui.value.photoKey
        if (use == PhotoUse.PRODUCT) peram.settings.update { it.copy(sendPhotos = send) }
        photoJob?.cancel()
        photoJob = viewModelScope.launch {
            ui.update { it.copy(working = "Reading the photo on this phone") }
            try {
                val id = UUID.randomUUID().toString()
                photos.accept(s.id, id)
                val seen = OnDeviceReader.read(photos.file(s.id, id))
                applyReading(id, use, key, seen)
                stack { x -> x.filter { it != Screen.REVIEW } }
                if (use == PhotoUse.PRODUCT) {
                    if (ui.value.screen == Screen.HOME) go(Screen.PRODUCT)
                    if (send) identify(s.id)
                }
            } catch (_: IOException) {
                say("The photo could not be read. You can type the details.")
            } finally {
                ui.update { it.copy(working = null) }
            }
        }
    }

    private fun applyReading(id: String, use: PhotoUse, key: String?, seen: PhotoText) {
        val label = LabelReader.label(seen.text)
        val s = ui.value.session ?: return
        val family = rules.family(s.request.familyId)
        var observations = ui.value.observations
        if (use != PhotoUse.RECEIPT) label.mrpPaise?.let { mrp ->
            // Kept in view as the printed maximum. The engine never uses it as a market price.
            observations = observations.filter { it.type != SourceType.MRP } + Observation(
                id = "mrp-$id", sourceId = "label", type = SourceType.MRP, origin = Origin.MANUAL, title = "MRP printed on the label", evidenceRef = id,
                observedDate = LocalDate.now().toString(), retrievedAtMillis = System.currentTimeMillis(), condition = s.request.condition,
                unit = s.request.unit, quantityMilli = s.request.quantityMilli, itemPaise = mrp)
        }
        val value = when (key) {
            null -> null
            "rating" -> label.watts
            "capacity" -> label.capacity
            "net_weight" -> label.netWeight
            else -> rules.read(family, seen.text)[key]
        }
        if (key != null && value == null) say(if (seen.text.isBlank()) "No English text could be read. Tamil labels need typing in." else "The answer was not found on that label. Pick it below if you can see it.")
        edit(observations = observations) { x ->
            x.copy(
                photos = x.photos + Photo(id, use, key, seen.text.take(4000)),
                barcode = seen.barcode ?: x.barcode,
                suggestion = if (key != null && value != null) Suggestion(key, value, id) else x.suggestion,
                request = if (use == PhotoUse.PRODUCT && x.request.model.isBlank() && label.model != null) x.request.copy(model = label.model!!) else x.request,
            )
        }
        if (use == PhotoUse.RECEIPT) ui.update { it.copy(receiptPhotoId = id, receiptTotals = LabelReader.receiptTotals(seen.text)) }
    }

    private suspend fun identify(sessionId: String) {
        val connection = prefs.value.connection ?: return say("Connect your computer in Settings to identify photos. You can type the details now.")
        ui.update { it.copy(working = "Identifying the item") }
        val s = ui.value.session?.takeIf { it.id == sessionId } ?: return
        try {
            val jpegs = s.photos.filter { it.use == PhotoUse.PRODUCT }.takeLast(3).map { photos.forUpload(s.id, it.id) }
            val dto = Gateway(connection).identify(s.id, s.revision, jpegs)
            if (ui.value.session?.id != sessionId) return
            if (dto.status != "ok") return say(dto.message.ifBlank { "The photo could not be identified. Type the details." })
            edit { x -> x.copy(candidates = dto.candidates.take(3).map { Candidate(it.name, it.brand, it.model, it.variant, it.packSize, it.family, it.features, it.confidence) }) }
        } catch (e: GatewayException) {
            say(if (e.error == GatewayError.PAIR_AGAIN) "Pair this phone again in Settings." else "Your computer cannot be reached. Type the details for now.")
        }
    }

    // --- place ---------------------------------------------------------------
    fun locate() = viewModelScope.launch {
        ui.update { it.copy(working = "Finding your area") }
        try {
            val place = locator.placeOnce()
            if (place == null || !place.isKnown) say("Your area could not be found. Type the city or PIN code.")
            else edit { it.copy(request = it.request.copy(place = place)) }
        } catch (e: CancellationException) {
            throw e
        } catch (_: Exception) { // Device location services fail in many vendor-specific ways; typing always works.
            say("Your area could not be found. Type the city or PIN code.")
        } finally {
            ui.update { it.copy(working = null) }
        }
    }

    fun locationDenied() = say("No problem. Type the city or PIN code.")

    // --- finish and history --------------------------------------------------
    fun bought(purchase: Purchase) { edit { it.copy(status = Status.BOUGHT, purchase = purchase) }; home(); say("Saved to your purchases.") }
    fun walkedAway() { edit { it.copy(status = Status.WALKED_AWAY) }; home(); say("Saved. You can come back to it.") }
    fun saveForLater() { edit { it.copy(status = Status.SAVED) }; home(); say("Saved for later.") }

    fun delete(id: String) {
        if (ui.value.session?.id == id) { searchJob?.cancel(); photoJob?.cancel(); ui.update { UiState(stack = it.stack, gatewayStatus = it.gatewayStatus) }; saved["session"] = null }
        viewModelScope.launch {
            withContext(disk) { store.delete(id); photos.delete(id) }
            flushDeletes()
        }
    }

    fun deleteEverything() {
        ui.value.session?.let { delete(it.id) }
        photos.pending.delete()
        // Asks the database, because the list on screen may still be loading.
        viewModelScope.launch { store.sessions.first().forEach { delete(it.id) } }
    }

    private suspend fun flushDeletes() = withContext(disk) {
        val connection = prefs.value.connection
        for (id in store.pendingDeletes()) {
            // Without a computer there is nothing to delete elsewhere.
            if (connection == null || runCatching { Gateway(connection).forget(id) }.isSuccess) store.clearPending(id)
        }
    }

    fun export(resolver: ContentResolver, uri: Uri) = viewModelScope.launch {
        val text = Export.csv(sessions.value.filter { it.status == Status.BOUGHT }, rules)
        val ok = withContext(Dispatchers.IO) { runCatching { resolver.openOutputStream(uri, "wt")!!.use { it.write(text.toByteArray()) } }.isSuccess }
        say(if (ok) "Purchases exported." else "The file could not be written.")
    }

    // --- settings ------------------------------------------------------------
    fun pair(text: String): Boolean {
        val c = Gateway.parsePairing(text)
        if (c == null) { say("That is not a Peram pairing code."); return false }
        peram.settings.update { it.copy(connection = c) }
        if (ui.value.screen == Screen.SCAN) back()
        checkConnection()
        return true
    }

    fun checkConnection() = viewModelScope.launch {
        val c = prefs.value.connection ?: return@launch
        ui.update { it.copy(working = "Checking your computer", gatewayStatus = null) }
        try {
            val status = Gateway(c).status()
            ui.update { it.copy(gatewayStatus = status) }
            say("Connected.")
        } catch (e: GatewayException) {
            say(if (e.error == GatewayError.PAIR_AGAIN) "Your computer did not accept this phone. Pair it again." else "Your computer cannot be reached. Check that the gateway is running and both are on the same network.")
        } finally {
            ui.update { it.copy(working = null) }
        }
    }

    fun disconnect() { peram.settings.update { it.copy(connection = null) }; ui.update { it.copy(gatewayStatus = null) } }
    fun updatePrefs(change: (Prefs) -> Prefs) { peram.settings.update(change); recompute() }

    private companion object {
        const val OFFLINE = "offline"
        /** Later searches need a tap, so answering questions cannot drain the monthly allowance. */
        const val AUTO_SEARCHES = 3
    }
}
