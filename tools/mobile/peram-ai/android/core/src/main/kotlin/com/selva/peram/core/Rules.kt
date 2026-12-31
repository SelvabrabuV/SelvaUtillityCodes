package com.selva.peram.core

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

@Serializable
data class Phrase(val en: String, val ta: String, val tl: String = "") {
    fun get(lang: Lang): String = when (lang) {
        Lang.ENGLISH -> en
        Lang.TAMIL -> ta
        Lang.TANGLISH -> tl.ifBlank { en }
    }
}

@Serializable
enum class Lang { ENGLISH, TAMIL, TANGLISH }

@Serializable
enum class MatchMode {
    /** Must be known and equal before two prices are compared. */
    REQUIRED,

    /** A known difference excludes a price; an unknown is disclosed as a caution. */
    IF_KNOWN,
}

@Serializable
data class Option(
    val value: String,
    val label: Phrase,
    /** Lower-case words that mean this value in a title, label or typed name. */
    val words: List<String> = emptyList(),
    /** Word added to a price search. Blank adds nothing. */
    val search: String = "",
)

@Serializable
data class Field(
    val key: String,
    val label: String,
    val match: MatchMode = MatchMode.REQUIRED,
    /** 1–5: how much an unknown here can move the price. */
    val impact: Int,
    /** False when a spoken claim or a look at the item cannot settle it (material, purity, rating). */
    val spokenOk: Boolean = true,
    val onlyIf: Map<String, List<String>> = emptyMap(),
    val options: List<Option> = emptyList(),
    val hint: String = "",
    val ask: Phrase,
    val show: Phrase,
    val seller: Phrase,
)

@Serializable
data class Family(
    val id: String,
    val name: String,
    val words: List<String>,
    /** With a confirmed exact model, the model settles any specification that is not known separately. */
    val modelSettlesSpec: Boolean = false,
    val fittingBundle: Boolean = false,
    val mandatoryFees: List<String> = listOf(Fees.TAX, Fees.DELIVERY),
    /** Terms of this seller's deal worth asking about. */
    val askTerms: List<String> = emptyList(),
    val defaultUnit: String = "piece",
    val freshnessDays: Int = 30,
    val fields: List<Field>,
)

@Serializable
data class RuleBook(val version: String, val families: List<Family>, val terms: Map<String, Field>) {
    fun family(id: String): Family = families.firstOrNull { it.id == id } ?: families.first { it.id == GENERIC }

    /** Offline guess of the family from a typed or scanned name; the buyer can change it. */
    fun guessFamily(text: String): Family {
        val best = families.filter { it.id != GENERIC }
            .map { f -> f to f.words.filter { containsWord(text, it) }.sumOf { it.length } }
            .maxByOrNull { it.second }
        return if (best == null || best.second == 0) family(GENERIC) else best.first
    }

    /** Values a piece of text states plainly. Two different values for one field give nothing. */
    fun read(family: Family, text: String): Map<String, String> {
        val found = LinkedHashMap<String, String>()
        for (field in family.fields) {
            val hits = field.options.filter { o -> o.words.any { containsWord(text, it) } }.map { it.value }.distinct()
            if (hits.size == 1 && applies(field, found)) found[field.key] = hits.single()
        }
        return found
    }

    companion object {
        const val GENERIC = "generic"
        private val json = Json { ignoreUnknownKeys = false }

        fun parse(text: String): RuleBook = json.decodeFromString(serializer(), text)

        val bundled: RuleBook by lazy {
            parse(RuleBook::class.java.getResourceAsStream("/category_rules.json")!!.use { it.readBytes().decodeToString() })
        }

        fun applies(field: Field, known: Map<String, String>): Boolean =
            field.onlyIf.all { (k, allowed) -> known[k] in allowed }

        fun containsWord(text: String, word: String): Boolean =
            Regex("(?<![\\p{L}\\p{M}\\p{N}])${Regex.escape(word.lowercase())}(?![\\p{L}\\p{M}\\p{N}])").containsMatchIn(text.lowercase())
    }
}

/** What is known about one field once every piece of evidence is read together. */
sealed interface FieldState {
    data class Known(val value: String, val from: Attribute) : FieldState
    data class Conflict(val values: List<Attribute>) : FieldState
    /** [claims] are statements that are not good enough to settle this field. */
    data class Open(val claims: List<Attribute>, val asked: Boolean) : FieldState
}

object Facts {
    fun state(field: Field, attributes: List<Attribute>): FieldState {
        val mine = attributes.filter { it.key == field.key }
        val weak = if (field.spokenOk) setOf(Provenance.UNKNOWN)
        else setOf(Provenance.UNKNOWN, Provenance.SELLER_STATEMENT, Provenance.VISUAL)
        val strong = mine.filter { it.value != null && it.provenance !in weak }
        mine.lastOrNull { it.settlesConflict && it.value != null && it.provenance !in weak }?.let { return FieldState.Known(it.value!!, it) }
        return when (strong.map { normal(it.value!!) }.distinct().size) {
            0 -> FieldState.Open(mine.filter { it.value != null }, asked = mine.any { it.value == null })
            1 -> FieldState.Known(strong.last().value!!, strong.last())
            else -> FieldState.Conflict(strong)
        }
    }

    fun known(family: Family, attributes: List<Attribute>): Map<String, String> {
        val out = LinkedHashMap<String, String>()
        for (f in family.fields) (state(f, attributes) as? FieldState.Known)?.let { out[f.key] = it.value }
        return out
    }

    fun normal(value: String): String = value.lowercase().replace(Regex("[^\\p{L}\\p{M}\\p{N}]+"), " ").trim()

    /** Model numbers compare exactly, suffix included: "HL7756/00" is not "HL7756/01". */
    fun normalModel(value: String): String = value.uppercase().replace(Regex("[\\s\\-_/.]+"), "")
}
