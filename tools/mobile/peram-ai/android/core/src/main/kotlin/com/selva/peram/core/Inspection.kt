package com.selva.peram.core

data class Question(
    val key: String,
    val field: Field,
    /** True for deal terms (fitting, GST), false for facts about the product. */
    val isTerm: Boolean,
    /** Values that disagree, when the question is about a conflict. */
    val conflict: List<Attribute> = emptyList(),
    /** A claim already made that is not enough on its own. */
    val claim: String? = null,
)

/** Chooses the one question that would change the decision most. */
class Inspection(private val rules: RuleBook) {

    /**
     * [skipped] holds keys the buyer answered "I don't know" to. They stay unsettled but are not asked again.
     * [listings] make a field more urgent when candidate prices disagree on it.
     */
    fun next(request: DealRequest, terms: Map<String, Fee>, skipped: Set<String>, listings: List<Observation>): Question? {
        val family = rules.family(request.familyId)
        val known = Facts.known(family, request.attributes)
        val settledByModel = request.model.isNotBlank() && family.modelSettlesSpec
        val scored = mutableListOf<Pair<Int, Question>>()
        for (field in family.fields) {
            if (field.key in skipped || !RuleBook.applies(field, known)) continue
            when (val s = Facts.state(field, request.attributes)) {
                is FieldState.Known -> {}
                is FieldState.Conflict -> scored += 1000 + field.impact to Question(field.key, field, false, conflict = s.values)
                is FieldState.Open -> {
                    val separates = listings.mapNotNull { it.attributes[field.key] }.map(Facts::normal).distinct().size
                    val base = if (field.match == MatchMode.REQUIRED && !settledByModel) 100 else 0
                    scored += base + field.impact * 10 + (if (separates > 1) separates * 5 else 0) to
                        Question(field.key, field, false, claim = s.claims.lastOrNull()?.value)
                }
            }
        }
        for (key in family.askTerms) {
            val field = rules.terms[key] ?: continue
            if (key in skipped || (terms[key] ?: Fee.UNKNOWN).status != FeeStatus.UNKNOWN) continue
            if ((key == Fees.FITTING || key == Fees.DELIVERY) && key !in request.services) continue
            scored += 45 + field.impact * 10 to Question(key, field, true)
        }
        // Stable: equal scores keep the order the rules file gives.
        return scored.maxByOrNull { it.first }?.second
    }

    companion object {
        /** After this many answers the screen offers what it has instead of only asking more. */
        const val QUESTIONS_BEFORE_FALLBACK = 3
    }
}
