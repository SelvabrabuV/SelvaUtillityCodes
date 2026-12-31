package com.selva.peram.core

/** Builds provider queries from the product alone. It cannot see the seller's quote or the budget. */
class SearchPlanner(private val rules: RuleBook) {

    /** Enough is known to look for prices: an exact model, or a name plus the fact with the greatest effect. */
    fun ready(request: DealRequest): Boolean = request.name.trim().length >= 3 || request.model.isNotBlank()

    fun queries(request: DealRequest): List<String> {
        val family = rules.family(request.familyId)
        val known = Facts.known(family, request.attributes)
        val identity = listOf(request.brand, request.model).filter { it.isNotBlank() }.joinToString(" ")
        val terms = family.fields.mapNotNull { f ->
            val value = known[f.key] ?: return@mapNotNull null
            if (f.options.isEmpty()) value.takeIf { f.match == MatchMode.REQUIRED }
            else f.options.firstOrNull { it.value == value }?.search?.takeIf { it.isNotBlank() }
        }
        val name = toEnglish(family, request.name)
        val described = joinDistinct(listOf(request.brand, name) + terms)
        val out = if (request.model.isNotBlank()) listOf(joinDistinct(listOf(identity, name)), identity) else listOf(described)
        return out.map { it.take(120).trim() }.filter { it.length >= 3 }.distinct().take(2)
    }

    /** Tamil and Tanglish product words become the English words that listings use. */
    private fun toEnglish(family: Family, name: String): String {
        var text = name
        for (f in family.fields) for (o in f.options) if (o.search.isNotBlank()) for (w in o.words) {
            if (w.any { it in '\u0B80'..'\u0BFF' } || w in tanglish) text = text.replace(Regex(Regex.escape(w), RegexOption.IGNORE_CASE), o.search)
        }
        return text.trim()
    }

    private fun joinDistinct(parts: List<String>): String {
        val seen = mutableSetOf<String>()
        return parts.flatMap { it.split(Regex("\\s+")) }.filter { it.isNotBlank() && seen.add(it.lowercase()) }.joinToString(" ")
    }

    private companion object {
        val tanglish = setOf("mesai", "naarkaali", "kattil", "sattai", "selai", "pudavai", "vetti", "veshti")
    }
}

/** Reads facts out of a provider listing title. Titles are untrusted text and only ever become plain values. */
class ListingReader(private val rules: RuleBook) {
    data class Read(val attributes: Map<String, String>, val model: String?, val reasons: List<String>)

    fun read(request: DealRequest, title: String): Read {
        val family = rules.family(request.familyId)
        val reasons = mutableListOf<String>()
        val attributes = rules.read(family, title)
        if (attributes.isNotEmpty()) reasons += "Title states ${attributes.values.joinToString { it.replace('_', ' ') }}"
        var model: String? = null
        if (request.model.isNotBlank() && hasModel(title, request.model)) {
            val part = partWords.firstOrNull { RuleBook.containsWord(title, it) && !RuleBook.containsWord(request.name, it) }
            if (part == null) { model = request.model; reasons += "Title has the exact model ${request.model}" }
            else reasons += "Title has the model but says \"$part\", so it may be a spare part"
        }
        return Read(attributes, model, reasons)
    }

    /** Whole-token match with the suffix intact: "HL7756" does not match "HL7756/01" or "HL77561". */
    private fun hasModel(title: String, model: String): Boolean {
        val want = Facts.normalModel(model)
        val tokens = title.split(Regex("[\\s,()\\[\\]|:;]+")).filter { it.isNotBlank() }
        for (i in tokens.indices) for (n in 1..4) {
            if (i + n > tokens.size) break
            if (Facts.normalModel(tokens.subList(i, i + n).joinToString("")) == want) return true
        }
        return false
    }

    private companion object {
        val partWords = listOf("for", "jar", "spare", "spares", "replacement", "compatible", "cover", "stand", "blade", "remote", "case", "adapter", "gasket")
    }
}

/** Suggestions from OCR text. Everything here is shown for correction before it is used. */
object LabelReader {
    data class Label(val model: String?, val mrpPaise: Long?, val netWeight: String?, val capacity: String?, val watts: String?)

    fun label(text: String): Label = Label(
        model = Regex("(?i)\\bmodel\\s*(?:no|number|name)?\\s*[.:\\-]*\\s*([A-Z0-9][A-Z0-9/\\-]{2,24})").find(text)?.groupValues?.get(1)?.takeIf { m -> m.any(Char::isDigit) },
        mrpPaise = Regex("(?i)\\bM\\.?R\\.?P\\.?[^0-9\\n]{0,30}([0-9][0-9,]*(?:\\.[0-9]{1,2})?)").find(text)?.groupValues?.get(1)?.let(Money::parse),
        netWeight = Regex("(?i)\\bnet\\s*(?:wt|weight|qty|quantity)\\.?\\s*:?\\s*([0-9.]+\\s*(?:kg|g|ml|l))\\b").find(text)?.groupValues?.get(1),
        capacity = Regex("(?i)\\b([0-9]+(?:\\.[0-9]+)?\\s*(?:litres?|ltr|l|ml))\\b").find(text)?.groupValues?.get(1),
        watts = Regex("(?i)\\b([0-9]{1,5}\\s*(?:w|watts?))\\b").find(text)?.groupValues?.get(1),
    )

    /** Candidate totals from a receipt, best guess first. The buyer confirms or types the right one. */
    fun receiptTotals(text: String): List<Long> {
        val amount = Regex("[0-9][0-9,]*(?:\\.[0-9]{1,2})?")
        val lines = text.lines()
        val scored = mutableListOf<Pair<Int, Long>>()
        lines.forEachIndexed { i, line ->
            val score = when {
                Regex("(?i)sub\\s*-?total").containsMatchIn(line) -> 1
                Regex("(?i)grand\\s*total|net\\s*(amount|payable)|amount\\s*paid").containsMatchIn(line) -> 3
                Regex("(?i)\\btotal\\b").containsMatchIn(line) -> 2
                else -> return@forEachIndexed
            }
            // OCR often puts the amount on the line below its label.
            val here = amount.findAll(line).lastOrNull()?.value ?: lines.getOrNull(i + 1)?.let { amount.find(it)?.value }
            here?.let(Money::parse)?.let { scored += score to it }
        }
        return scored.sortedByDescending { it.first }.map { it.second }.distinct()
    }
}
