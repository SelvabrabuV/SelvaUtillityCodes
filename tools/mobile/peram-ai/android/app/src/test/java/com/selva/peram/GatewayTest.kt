package com.selva.peram

import com.selva.peram.core.*
import com.selva.peram.data.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.SocketPolicy
import okhttp3.tls.HandshakeCertificates
import okhttp3.tls.HeldCertificate
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test

/** Every price in this file is SYNTHETIC. */
class GatewayTest {
    private val cert = HeldCertificate.Builder().commonName("not the hostname").build()
    private val pin = PinnedTrust.fingerprint(cert.certificate.encoded)
    private val server = MockWebServer()
    private val token = "t".repeat(43)
    private val offer = """{"id":"abc","source_id":"serpapi_google_shopping","title":"SYNTHETIC Acme HL7756/00 mixer","seller":"Example","url":"https://example.test/x","item_paise":349900,"delivery_status":"INCLUDED","delivery_paise":null,"condition":"NEW","conditional_discount":false,"retrieved_at":"2026-12-31T04:00:00.123456+00:00"}"""

    @Before fun start() {
        server.useHttps(HandshakeCertificates.Builder().heldCertificate(cert).build().sslSocketFactory(), false)
        server.start()
    }
    @After fun stop() = server.shutdown()

    private fun gateway(withPin: String = pin) = Gateway(Connection(server.url("/").toString(), token, withPin))
    private fun reply(session: String = "session-1", revision: Int = 2, offers: String = offer) =
        MockResponse().setBody("""{"schema_version":1,"session_id":"$session","revision":$revision,"cached":false,"offers":[$offers],"sources":[{"source_id":"x","status":"ok","message":"","offers":1,"dropped":0,"scope":"INDIA_ONLINE"}],"later_field":1}""")

    private fun failure(work: suspend () -> Unit): GatewayError = runBlocking {
        try { work(); fail("expected a failure"); error("") } catch (e: GatewayException) { e.error }
    }

    @Test fun `search sends only the product words`() = runBlocking {
        server.enqueue(reply())
        val dto = gateway().search("session-1", 2, listOf("Acme HL7756/00"))
        assertEquals(1, dto.offers.size)
        val sent = server.takeRequest()
        assertEquals("""{"schema_version":1,"session_id":"session-1","revision":2,"queries":["Acme HL7756/00"]}""", sent.body.readUtf8())
        assertEquals("Bearer $token", sent.getHeader("Authorization"))
    }

    @Test fun `another certificate is refused before the token is sent`() {
        assertEquals(GatewayError.OFFLINE, failure { gateway("0".repeat(64)).status() })
        assertEquals(0, server.requestCount)
    }

    @Test fun `answers for another revision or session are refused`() {
        server.enqueue(reply(revision = 1))
        assertEquals(GatewayError.BAD_ANSWER, failure { gateway().search("session-1", 2, listOf("abc")) })
        server.enqueue(reply(session = "session-9"))
        assertEquals(GatewayError.BAD_ANSWER, failure { gateway().search("session-1", 2, listOf("abc")) })
    }

    @Test fun `failures are told apart`() {
        for ((response, error) in listOf(
            MockResponse().setResponseCode(401) to GatewayError.PAIR_AGAIN, MockResponse().setResponseCode(429) to GatewayError.BUSY,
            MockResponse().setResponseCode(500) to GatewayError.BAD_ANSWER, MockResponse().setBody("<html>") to GatewayError.BAD_ANSWER,
            MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) to GatewayError.OFFLINE,
        )) {
            server.enqueue(response)
            assertEquals(error, failure { gateway().search("session-1", 2, listOf("abc")) })
        }
    }

    @Test fun `cancelling an old search stops waiting at once`() = runBlocking {
        server.enqueue(MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE))
        val job = CoroutineScope(Dispatchers.IO).async { gateway().search("session-1", 2, listOf("abc")) }
        server.takeRequest()
        val began = System.nanoTime()
        job.cancelAndJoin()
        assertTrue((System.nanoTime() - began) / 1_000_000 < 2000)
    }

    @Test fun `offers become evidence with unknowns left unknown`() = runBlocking {
        server.enqueue(reply())
        val dto = gateway().search("session-1", 2, listOf("abc")).offers.single()
        val request = DealRequest("electrical", "Mixer", "Acme", "HL7756/00")
        val o = dto.toObservation(request, ListingReader(RuleBook.bundled))!!
        assertEquals("HL7756/00", o.model)
        assertEquals(Origin.PROVIDER, o.origin)
        assertFalse(o.confirmed)
        assertNull(o.deliverableToPin)
        assertEquals(FeeStatus.UNKNOWN, o.fees.getValue(Fees.FITTING).status)
        assertNull(dto.copy(url = "http://example.test").toObservation(request, ListingReader(RuleBook.bundled)))
        assertNull(dto.copy(itemPaise = 0).toObservation(request, ListingReader(RuleBook.bundled)))
        assertNull(dto.copy(retrievedAt = "today").toObservation(request, ListingReader(RuleBook.bundled)))
    }

    @Test fun `pairing codes must be https and complete`() {
        fun code(url: String = "https://192.168.1.5:8750", t: String = token, p: String = pin, v: Int = 1) = Gateway.parsePairing("""{"peram":$v,"url":"$url","token":"$t","pin":"$p"}""")
        assertNotNull(code())
        assertNotNull(code(url = "https://pc.example.ts.net", p = ""))
        assertNull(code(url = "http://192.168.1.5:8750"))
        assertNull(code(t = "short"))
        assertNull(code(p = "zz"))
        assertNull(code(v = 2))
        assertNull(Gateway.parsePairing("hello"))
    }
}
