package com.selva.peram.data

import com.selva.peram.core.FeeStatus
import com.selva.peram.core.RuleBook
import com.selva.peram.core.Units
import java.math.BigDecimal

object Export {
    fun csv(sessions: List<Session>, rules: RuleBook): String = buildString {
        append("\uFEFFdate,item,brand,model,category,quantity,unit,paid_inr,first_quote_inr,shop,city,included,notes\r\n")
        for (s in sessions) {
            val p = s.purchase ?: continue
            append(
                listOf(
                    p.date, s.request.name, s.request.brand, s.request.model, rules.family(s.request.familyId).name,
                    Units.showQuantity(s.request.quantityMilli), s.request.unit, rupees(p.paise),
                    s.spoken.firstOrNull { it.who == Who.SELLER }?.paise?.let(::rupees).orEmpty(),
                    p.shop, s.request.place.city, p.terms.filterValues { it.status == FeeStatus.INCLUDED }.keys.joinToString(" "), p.notes,
                ).joinToString(",", postfix = "\r\n", transform = ::cell),
            )
        }
    }

    private fun rupees(paise: Long) = BigDecimal(paise).movePointLeft(2).toPlainString()

    /** Quotes every cell, and stops typed or scanned text from running as a spreadsheet formula. */
    private fun cell(text: String): String {
        val safe = if (text.isNotEmpty() && text[0] in "=+-@\t\r") "'$text" else text
        return "\"" + safe.replace("\"", "\"\"") + "\""
    }
}
