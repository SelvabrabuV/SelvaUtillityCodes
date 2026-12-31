package com.selva.peram

import android.app.Application
import com.selva.peram.data.PeramDb
import com.selva.peram.data.PhotoStore
import com.selva.peram.data.Settings
import com.selva.peram.data.Store

/** Holds the few objects that live as long as the app. */
class PeramApp : Application() {
    val settings by lazy { Settings(this) }
    val photos by lazy { PhotoStore(this) }
    val store by lazy { Store(PeramDb.open(this).dao()) }
}
