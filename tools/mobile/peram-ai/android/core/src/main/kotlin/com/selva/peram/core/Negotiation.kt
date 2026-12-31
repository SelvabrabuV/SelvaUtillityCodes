package com.selva.peram.core

enum class Line { ASK_PRICE, OPENING, TARGET, FINAL, HOLD, ACCEPT, CHECK_BILL, ASK_ITEMISED, WALK_AWAY }

/**
 * Lines to show or say to the seller. They work offline. The functions take only the amount to say aloud,
 * so the private ceiling and budget cannot reach the seller-facing screen.
 */
object Negotiation {
    private val lines = mapOf(
        Line.ASK_PRICE to Phrase("What is your best price, with everything included?", "எல்லாம் சேர்த்து கடைசி விலை என்ன?", "Ellaam serthu final vilai enna?"),
        Line.OPENING to Phrase("Can you do {amount}{with}?", "{with}{amount}-க்கு முடியுமா?", "{with}{amount}-ku mudiyuma?"),
        Line.TARGET to Phrase("I can pay {amount}{with}. Shall we close it?", "{with}{amount} தர்றேன். முடிச்சுக்கலாமா?", "{with}{amount} tharen. Mudichukalaama?"),
        Line.FINAL to Phrase("If you make it {amount}{with}, I will take it now.", "{with}{amount}-க்கு கொடுத்தீங்கன்னா இப்பவே வாங்கிக்கிறேன்.", "{with}{amount}-ku kudutheengana ippove vaangikaren."),
        Line.HOLD to Phrase("My price is {amount}{with}. Is that possible?", "{with}{amount} தான் என் விலை. முடியுமா?", "{with}{amount} dhaan en vilai. Mudiyuma?"),
        Line.ACCEPT to Phrase("{amount} is fine. Please give me a bill.", "{amount} சரி. பில் கொடுங்க.", "{amount} sari. Bill kudunga."),
        Line.CHECK_BILL to Phrase("Can you write the item, material and warranty on the bill?", "பொருள், மெட்டீரியல், வாரண்டி எல்லாம் பில்லில் எழுதித் தருவீங்களா?", "Item, material, warranty ellaam bill-la ezhudhi tharuveengala?"),
        Line.ASK_ITEMISED to Phrase("Please write each item and charge separately.", "ஒவ்வொரு பொருளும் கட்டணமும் தனித்தனியா எழுதித் தாங்க.", "Ovvoru item-um charge-um thani thaniyaa ezhudhi thaanga."),
        Line.WALK_AWAY to Phrase("Thank you. I will think about it and come back.", "நன்றி. யோசிச்சிட்டு வர்றேன்.", "Nandri. Yosichittu varen."),
    )
    private val including = mapOf(
        Fees.FITTING to Phrase(" with fitting", "ஃபிட்டிங் சேர்த்து ", "Fitting serthu "),
        Fees.DELIVERY to Phrase(" with delivery", "டெலிவரி சேர்த்து ", "Delivery serthu "),
    )
    private val both = Phrase(" with fitting and delivery", "ஃபிட்டிங், டெலிவரி சேர்த்து ", "Fitting, delivery serthu ")

    fun say(line: Line, lang: Lang, sayPaise: Long? = null, services: Set<String> = emptySet()): String {
        val template = lines.getValue(line).get(lang)
        require(sayPaise != null || "{amount}" !in template) { "$line needs an amount" }
        val wanted = including.keys.filter { it in services }
        val with = when (wanted.size) {
            0 -> ""
            1 -> including.getValue(wanted.single()).get(lang)
            else -> both.get(lang)
        }
        return template.replace("{with}", with).replace("{amount}", sayPaise?.let(Money::format) ?: "")
    }

    fun lineFor(action: Action): Line = when (action) {
        Action.ASK_PRICE -> Line.ASK_PRICE
        Action.COUNTER_OPENING -> Line.OPENING
        Action.COUNTER_TARGET -> Line.TARGET
        Action.FINAL_COUNTER -> Line.FINAL
        Action.HOLD, Action.WITHIN_LIMIT -> Line.HOLD
        Action.ACCEPT -> Line.ACCEPT
        Action.CHECK_THEN_ACCEPT -> Line.CHECK_BILL
        Action.GET_EVIDENCE -> Line.ASK_ITEMISED
    }
}
