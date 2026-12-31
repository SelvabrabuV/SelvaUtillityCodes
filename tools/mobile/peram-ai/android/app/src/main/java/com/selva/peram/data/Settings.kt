package com.selva.peram.data

import android.content.Context
import androidx.core.content.edit
import com.selva.peram.core.Lang
import com.selva.peram.core.Place
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

@Serializable
data class Connection(val url: String, val token: String, val pin: String)

@Serializable
data class Prefs(
    val connection: Connection? = null,
    val lang: Lang = Lang.TAMIL,
    val rememberPlace: Boolean = false,
    /** Kept only while [rememberPlace] is on. */
    val place: Place? = null,
    val targetPercent: Int = 95,
    val openingPercent: Int = 90,
    /** The last choice on the photo screen. Off until the buyer turns it on. */
    val sendPhotos: Boolean = false,
)

/** App-private preferences. Backups are off, so the pairing token does not leave the phone. */
class Settings(context: Context) {
    private val prefs = context.getSharedPreferences("peram", Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true }
    private val state = MutableStateFlow(
        prefs.getString(KEY, null)?.let { runCatching { json.decodeFromString(Prefs.serializer(), it) }.getOrNull() } ?: Prefs(),
    )
    val flow: StateFlow<Prefs> = state

    fun update(change: (Prefs) -> Prefs) {
        val next = change(state.value).let { if (it.rememberPlace) it else it.copy(place = null) }
        state.value = next
        prefs.edit { putString(KEY, json.encodeToString(Prefs.serializer(), next)) }
    }

    private companion object { const val KEY = "prefs" }
}
