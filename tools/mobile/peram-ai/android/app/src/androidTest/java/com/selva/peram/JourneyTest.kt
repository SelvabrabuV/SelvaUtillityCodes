package com.selva.peram

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.exifinterface.media.ExifInterface
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.selva.peram.data.PhotoUse
import com.selva.peram.data.PinnedTrust
import com.selva.peram.data.Status
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.tls.HandshakeCertificates
import okhttp3.tls.HeldCertificate
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.TimeUnit

/** Drives the real app on a device. Every shop, listing and price here is SYNTHETIC. */
@RunWith(AndroidJUnit4::class)
class JourneyTest {
    @get:Rule val ui = createAndroidComposeRule<MainActivity>()
    private val server = MockWebServer()
    private val searches = CopyOnWriteArrayList<String>()
    private val vm get() = ui.activity.vm

    @Before fun clean() {
        ui.runOnUiThread { vm.disconnect(); vm.deleteEverything(); vm.home() }
        ui.waitUntil(5000) { vm.sessions.value.isEmpty() }
    }
    @After fun stop() { runCatching { server.shutdown() } }

    private fun tag(t: String) = ui.onNodeWithTag(t)
    private fun tap(t: String) { waitFor(t); runCatching { tag(t).performScrollTo() }; tag(t).performClick(); ui.waitForIdle() }
    private fun type(t: String, text: String) { waitFor(t); runCatching { tag(t).performScrollTo() }; tag(t).performTextReplacement(text); ui.waitForIdle() }
    private fun waitFor(t: String) = try {
        ui.waitUntil(10_000) { ui.onAllNodesWithTag(t).fetchSemanticsNodes().isNotEmpty() }
    } catch (e: ComposeTimeoutException) {
        throw AssertionError("'$t' did not appear. On ${vm.state.value.screen}, message ${vm.state.value.message}, saved ${vm.sessions.value.map { it.status }}", e)
    }
    private fun amount(button: String, digits: String) { tap(button); digits.forEach { tap("key:$it") }; tap("keypad-done"); ui.waitUntil(5000) { ui.onAllNodesWithTag("keypad-done").fetchSemanticsNodes().isEmpty() } }
    private fun shows(t: String, text: String) { waitFor(t); tag(t).assertTextContains(text, substring = true) }

    /** Keeps a picture of the screen when the run asks for it with `-e shots <folder>`. */
    private fun shot(name: String) {
        val folder = InstrumentationRegistry.getArguments().getString("shots") ?: return
        ui.waitForIdle(); Thread.sleep(400)
        val out = File(ui.activity.getExternalFilesDir(folder), "$name.png")
        InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot().let { b -> out.outputStream().use { b.compress(Bitmap.CompressFormat.PNG, 90, it) } }
    }

    private fun answerEverything() {
        val picks = mapOf("coverage" to "full_set", "seat_rows" to "5", "fit" to "universal", "material" to "pu_leather", "warranty" to "")
        repeat(10) {
            val q = vm.state.value.question ?: return
            waitFor("question:${q.key}")
            when {
                q.isTerm -> tap("term-included")
                q.key == "warranty" -> tap("dont-know")
                else -> { tap("option:${picks.getValue(q.key)}"); if (!q.field.spokenOk) tap("from-label") }
            }
        }
    }

    private fun addPaid(shop: String, rupees: String) {
        tap("add-price"); tap("type:PAID"); type("price", rupees); type("seller", shop); tap("all-same")
        tap("fee:tax:INCLUDED"); tap("fee:delivery:NOT_APPLICABLE"); tap("fee:fitting:INCLUDED"); if (shop == "Shop A") shot("04-price"); tap("save-price")
        waitFor("result")
    }

    @Test fun shopWithoutInternetFromTypingToSavedPurchase() {
        shot("01-home"); tap("type-product"); type("name", "Seat covers"); type("city", "Thanjavur"); shot("02-product"); tap("find")
        waitFor("no-price"); shot("03-question")
        waitFor("source:not_connected")
        answerEverything()
        addPaid("Shop A", "5800"); addPaid("Shop B", "6000")
        waitFor("no-price")
        addPaid("Shop C", "6200"); shot("05-result")
        shows("target", "₹5,700"); shows("opening", "₹5,400"); shows("ceiling", "₹6,000")

        amount("seller-says", "8500")
        shows("reduction", "₹2,800"); shows("action", "₹5,400")
        shot("06-seller-spoke"); tap("evidence"); shot("07-evidence"); tap("back")
        tap("what-to-say"); tap("lang:TAMIL"); shot("08-tamil")
        shows("seller-line", "ஃபிட்டிங் சேர்த்து ₹5,400-க்கு முடியுமா?")
        ui.onAllNodesWithText("6,000", substring = true).assertCountEquals(0)
        tap("lang:TANGLISH"); shows("seller-line", "Fitting serthu ₹5,400-ku mudiyuma?")
        tap("back")

        amount("i-offered", "5400"); shows("action", "Go up to ₹5,700")
        ui.activityRule.scenario.recreate()
        shows("target", "₹5,700")
        amount("seller-says", "5500"); shows("action", "Accept ₹5,500")
        ui.onAllNodesWithTag("reduction").assertCountEquals(0)

        tap("finish"); type("paid", "5500"); type("shop", "Shop D"); shot("09-finish"); tap("bought"); shot("10-saved")
        tap("history"); waitFor("purchase"); shot("11-history")
        assertEquals(550000L, vm.sessions.value.single { it.status == Status.BOUGHT }.purchase!!.paise)
        tap("delete-purchase"); tap("confirm-yes")
        ui.waitUntil(5000) { vm.sessions.value.isEmpty() }
    }

    @Test fun premiumClaimWithoutProofGivesNoPrice() {
        tap("type-product"); type("name", "Seat covers"); tap("find")
        for (n in 1..10) {
            val q = vm.state.value.question!!
            waitFor("question:${q.key}")
            when (q.key) {
                "coverage" -> tap("option:full_set")
                "seat_rows" -> tap("option:5")
                "fit" -> tap("option:universal")
                "material" -> { tap("option:genuine_leather"); tap("from-seller"); break }
                else -> tap("dont-know")
            }
        }
        waitFor("no-price")
        ui.onNodeWithText("A claim alone cannot set a price", substring = true).assertExists()
        assertTrue("material" in vm.state.value.valuation!!.blocking)
    }

    private fun startGateway(delayFirstMs: Long = 0) {
        val cert = HeldCertificate.Builder().build()
        server.useHttps(HandshakeCertificates.Builder().heldCertificate(cert).build().sslSocketFactory(), false)
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                if (request.path != "/v1/search") return MockResponse().setBody("""{"schema_version":1,"search":{"id":"serpapi","ready":true,"message":"","used":0,"limit":9},"vision":{"id":"none","ready":false,"message":"off","used":0,"limit":9}}""")
                val body = JSONObject(request.body.readUtf8())
                val query = body.getJSONArray("queries").getString(0)
                searches += body.toString()
                val offers = listOf(3000, 3100, 3200).joinToString(",") { p ->
                    """{"id":"${query.hashCode()}-$p","source_id":"serpapi_google_shopping","title":"SYNTHETIC $query","seller":"Store $p","url":"https://example.test/$p","item_paise":${p * 100},"delivery_status":"INCLUDED","delivery_paise":null,"condition":"NEW","conditional_discount":false,"retrieved_at":"${java.time.OffsetDateTime.now()}"}"""
                }
                val r = MockResponse().setBody("""{"schema_version":1,"session_id":"${body.getString("session_id")}","revision":${body.getInt("revision")},"cached":false,"offers":[$offers],"sources":[{"source_id":"serpapi_google_shopping","status":"ok","message":"","offers":3,"dropped":0,"scope":"INDIA_ONLINE"}]}""")
                return if (searches.size == 1) r.setHeadersDelay(delayFirstMs, TimeUnit.MILLISECONDS) else r
            }
        }
        server.start()
        val code = """{"peram":1,"url":"https://localhost:${server.port}","token":"${"t".repeat(43)}","pin":"${PinnedTrust.fingerprint(cert.certificate.encoded)}"}"""
        ui.runOnUiThread { assertTrue(vm.pair(code)) }
        ui.waitUntil(10_000) { vm.state.value.gatewayStatus != null }
    }

    @Test fun onlineSearchForExactModelAndEditWhilePending() {
        startGateway(delayFirstMs = 4000)
        tap("type-product"); type("name", "Mixer"); type("brand", "Acme"); type("model", "HL1"); tap("quote")
        "4000".forEach { tap("key:$it") }; tap("keypad-done"); tap("find")
        ui.waitUntil(5000) { searches.size == 1 }
        // The model is corrected while the first search is still on its way.
        ui.runOnUiThread { vm.go(Screen.PRODUCT) }
        type("model", "HL2"); tap("find")
        waitFor("target")
        shows("target", "₹2,940")
        assertTrue(vm.state.value.observations.all { "HL2" in it.title })
        assertEquals(2, searches.size)
        assertFalse("the quote must never be sent", searches.any { "4000" in it || "400000" in it })
        tap("evidence")
        ui.onAllNodesWithText("Open link").onFirst().assertExists()
        ui.onNodeWithText("Online asking", substring = true).assertDoesNotExist()
        // The old answer would have landed by now if it had not been cancelled.
        Thread.sleep(4000)
        assertTrue(vm.state.value.observations.all { "HL2" in it.title })
    }

    @Test fun unreachableComputerIsAnHonestState() {
        startGateway(); server.shutdown()
        tap("type-product"); type("name", "Mixer"); tap("find")
        waitFor("source:offline"); waitFor("no-price"); waitFor("add-price")
    }

    @Test fun photoLosesItsLocationAndIsReadOnThePhone() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val raw = File(context.cacheDir, "raw.jpg")
        val picture = Bitmap.createBitmap(1200, 800, Bitmap.Config.ARGB_8888)
        Canvas(picture).apply {
            drawColor(Color.WHITE)
            val ink = Paint().apply { color = Color.BLACK; textSize = 72f; isAntiAlias = true }
            drawText("ACME MIXER GRINDER", 60f, 160f, ink); drawText("Model No: HL7756", 60f, 300f, ink); drawText("MRP Rs. 3,499.00", 60f, 440f, ink)
        }
        raw.outputStream().use { picture.compress(Bitmap.CompressFormat.JPEG, 95, it) }
        ExifInterface(raw).apply { setLatLong(10.787, 79.1378); saveAttributes() }
        assertTrue(ExifInterface(raw).latLong != null)

        // A system permission dialog would sit on top of the app.
        InstrumentationRegistry.getInstrumentation().uiAutomation.grantRuntimePermission(context.packageName, android.Manifest.permission.CAMERA)
        ui.runOnUiThread { vm.startPhoto() }
        ui.runOnUiThread { vm.captured(raw) }
        waitFor("use-photo")
        val app = context.applicationContext as PeramApp
        assertEquals(null, ExifInterface(app.photos.pending).latLong)
        ui.waitUntil(5000) { runCatching { tag("use-photo").assertIsEnabled() }.isSuccess }
        tap("use-photo")
        ui.waitUntil(30_000) { vm.state.value.session?.photos?.isNotEmpty() == true }
        val s = vm.state.value.session!!
        assertEquals("HL7756", s.request.model)
        assertEquals(PhotoUse.PRODUCT, s.photos.single().use)
        assertTrue(vm.state.value.observations.any { it.type == com.selva.peram.core.SourceType.MRP && it.itemPaise == 349900L })
        val folder = app.photos.file(s.id, "x").parentFile!!
        assertTrue(folder.exists())
        ui.runOnUiThread { vm.delete(s.id) }
        ui.waitUntil(5000) { !folder.exists() }
        runBlocking { assertEquals(null, app.store.load(s.id)) }
    }

    @Test fun wronglyReadBillIsCorrectedBeforeSaving() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        InstrumentationRegistry.getInstrumentation().uiAutomation.grantRuntimePermission(context.packageName, android.Manifest.permission.CAMERA)
        val raw = File(context.cacheDir, "bill.jpg")
        val picture = Bitmap.createBitmap(1200, 700, Bitmap.Config.ARGB_8888)
        Canvas(picture).apply {
            drawColor(Color.WHITE)
            val ink = Paint().apply { color = Color.BLACK; textSize = 72f; isAntiAlias = true }
            drawText("SYNTHETIC SHOP", 60f, 160f, ink); drawText("Total: Rs. 1,250.00", 60f, 340f, ink)
        }
        raw.outputStream().use { picture.compress(Bitmap.CompressFormat.JPEG, 95, it) }
        tap("type-product"); type("name", "Steel vessel"); tap("find"); tap("finish")
        ui.runOnUiThread { vm.camera(PhotoUse.RECEIPT) }
        ui.runOnUiThread { vm.captured(raw) }
        waitFor("use-photo")
        ui.waitUntil(5000) { runCatching { tag("use-photo").assertIsEnabled() }.isSuccess }
        tap("use-photo")
        ui.waitUntil(30_000) { vm.state.value.receiptTotals.isNotEmpty() }
        assertEquals(125000L, vm.state.value.receiptTotals.first())
        tap("receipt:125000"); shows("paid", "1,250")
        // The buyer knows the shop gave 50 off after printing.
        type("paid", "1200"); tap("bought")
        ui.waitUntil(5000) { vm.sessions.value.any { it.purchase != null } }
        val p = vm.sessions.value.single().purchase!!
        assertEquals(120000L, p.paise); assertTrue(p.receiptPhotoId != null)
    }

    /** Runs only with `-e code <base64 of the line from pair.ps1 -Emulator>`, against the real gateway without a search key. */
    @Test fun realGatewayWithoutKeySaysSo() {
        val code = InstrumentationRegistry.getArguments().getString("code")
        assumeTrue("no pairing code given", code != null)
        ui.runOnUiThread { assertTrue(vm.pair(String(java.util.Base64.getDecoder().decode(code)))) }
        ui.waitUntil(15_000) { vm.state.value.gatewayStatus != null }
        assertFalse(vm.state.value.gatewayStatus!!.search.ready)
        tap("type-product"); type("name", "Mixer"); tap("find")
        waitFor("no-price")
        ui.waitUntil(10_000) { vm.state.value.session!!.sources.isNotEmpty() }
        val source = vm.state.value.session!!.sources.single()
        assertEquals("missing_credentials", source.status)
        assertTrue(source.message.isNotBlank())
        shot("20-no-key")
    }
}
