package com.selva.peram.data

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.location.Address
import android.location.Geocoder
import android.location.Location
import android.location.LocationManager
import android.os.Build
import android.os.CancellationSignal
import androidx.core.content.ContextCompat
import androidx.core.location.LocationManagerCompat
import com.selva.peram.core.Place
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.util.Locale
import kotlin.coroutines.resume

/** One approximate reading when the buyer asks. The coordinates are turned into a place name and then dropped. */
class Locator(private val context: Context) {

    suspend fun placeOnce(): Place? = withTimeoutOrNull(12_000) { current()?.let { name(it) } }

    private suspend fun current(): Location? {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_COARSE_LOCATION) != PackageManager.PERMISSION_GRANTED) return null
        val manager = context.getSystemService(LocationManager::class.java)
        val wanted = buildList {
            if (Build.VERSION.SDK_INT >= 31) add(LocationManager.FUSED_PROVIDER)
            add(LocationManager.NETWORK_PROVIDER)
        }
        val provider = wanted.firstOrNull { it in manager.allProviders && manager.isProviderEnabled(it) } ?: return null
        return suspendCancellableCoroutine { waiting ->
            val signal = CancellationSignal()
            waiting.invokeOnCancellation { signal.cancel() }
            LocationManagerCompat.getCurrentLocation(manager, provider, signal, ContextCompat.getMainExecutor(context)) { if (waiting.isActive) waiting.resume(it) }
        }
    }

    private suspend fun name(at: Location): Place? {
        if (!Geocoder.isPresent()) return null
        val geocoder = Geocoder(context, Locale.ENGLISH)
        val address: Address? = if (Build.VERSION.SDK_INT >= 33) {
            suspendCancellableCoroutine { waiting ->
                geocoder.getFromLocation(at.latitude, at.longitude, 1, object : Geocoder.GeocodeListener {
                    override fun onGeocode(addresses: MutableList<Address>) { if (waiting.isActive) waiting.resume(addresses.firstOrNull()) }
                    override fun onError(errorMessage: String?) { if (waiting.isActive) waiting.resume(null) }
                })
            }
        } else withContext(Dispatchers.IO) {
            @Suppress("DEPRECATION")
            runCatching { geocoder.getFromLocation(at.latitude, at.longitude, 1)?.firstOrNull() }.getOrNull()
        }
        return address?.let {
            Place(it.subLocality.orEmpty(), it.locality ?: it.subAdminArea.orEmpty(), it.subAdminArea.orEmpty(), it.adminArea.orEmpty(), it.postalCode.orEmpty())
        }
    }
}
