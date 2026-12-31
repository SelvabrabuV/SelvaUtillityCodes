package com.selva.peram.data

import com.selva.peram.core.Availability
import com.selva.peram.core.Condition
import com.selva.peram.core.DealRequest
import com.selva.peram.core.Fee
import com.selva.peram.core.Fees
import com.selva.peram.core.ListingReader
import com.selva.peram.core.Observation
import com.selva.peram.core.Origin
import com.selva.peram.core.SourceType
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import okhttp3.Call
import okhttp3.Callback
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import java.io.IOException
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.time.Instant
import java.time.ZoneId
import java.util.Base64
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

@Serializable
data class OfferDto(
    val id: String,
    @SerialName("source_id") val sourceId: String,
    val title: String,
    val seller: String? = null,
    val url: String,
    @SerialName("item_paise") val itemPaise: Long,
    @SerialName("delivery_status") val deliveryStatus: String,
    @SerialName("delivery_paise") val deliveryPaise: Long? = null,
    val condition: String,
    @SerialName("conditional_discount") val conditionalDiscount: Boolean,
    @SerialName("retrieved_at") val retrievedAt: String,
)

@Serializable
data class SourceDto(@SerialName("source_id") val sourceId: String, val status: String, val message: String, val offers: Int = 0)

@Serializable
data class SearchDto(
    @SerialName("schema_version") val schema: Int,
    @SerialName("session_id") val sessionId: String,
    val revision: Int,
    val offers: List<OfferDto>,
    val sources: List<SourceDto>,
)

@Serializable
data class CandidateDto(
    val name: String, val brand: String, val model: String, val variant: String,
    @SerialName("pack_size") val packSize: String, val family: String, val features: List<String>, val confidence: String,
)

@Serializable
data class IdentifyDto(
    @SerialName("schema_version") val schema: Int,
    @SerialName("session_id") val sessionId: String,
    val revision: Int,
    val status: String,
    val message: String,
    val candidates: List<CandidateDto> = emptyList(),
)

@Serializable
data class ProviderDto(val id: String, val ready: Boolean, val message: String, val used: Int, val limit: Int)

@Serializable
data class StatusDto(@SerialName("schema_version") val schema: Int, val search: ProviderDto, val vision: ProviderDto)

@Serializable
private data class SearchBody(
    @SerialName("schema_version") val schema: Int, @SerialName("session_id") val sessionId: String, val revision: Int, val queries: List<String>,
)

@Serializable
private data class ImageBody(@SerialName("media_type") val type: String, val data: String)

@Serializable
private data class IdentifyBody(
    @SerialName("schema_version") val schema: Int, @SerialName("session_id") val sessionId: String, val revision: Int, val consent: Boolean, val images: List<ImageBody>,
)

@Serializable
private data class PairingCode(val peram: Int, val url: String, val token: String, val pin: String)

enum class GatewayError { NOT_CONNECTED, OFFLINE, PAIR_AGAIN, BUSY, BAD_ANSWER }

class GatewayException(val error: GatewayError) : IOException(error.name)

/** Talks to the buyer's own computer. Sends product words or an agreed photo, never the quote, budget or location. */
class Gateway(private val connection: Connection) {
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val client = client(connection.pin)

    suspend fun status(): StatusDto = decode(StatusDto.serializer(), send(request("v1/status").get().build())).also { schema(it.schema) }

    suspend fun search(sessionId: String, revision: Int, queries: List<String>): SearchDto {
        val body = json.encodeToString(SearchBody.serializer(), SearchBody(1, sessionId, revision, queries))
        val dto = decode(SearchDto.serializer(), send(request("v1/search").post(body.toRequestBody(JSON)).build()))
        schema(dto.schema)
        if (dto.sessionId != sessionId || dto.revision != revision) throw GatewayException(GatewayError.BAD_ANSWER)
        return dto
    }

    suspend fun identify(sessionId: String, revision: Int, jpegs: List<ByteArray>): IdentifyDto {
        val images = jpegs.map { ImageBody("image/jpeg", Base64.getEncoder().encodeToString(it)) }
        val body = json.encodeToString(IdentifyBody.serializer(), IdentifyBody(1, sessionId, revision, true, images))
        val dto = decode(IdentifyDto.serializer(), send(request("v1/identify").post(body.toRequestBody(JSON)).build()))
        schema(dto.schema)
        if (dto.sessionId != sessionId || dto.revision != revision) throw GatewayException(GatewayError.BAD_ANSWER)
        return dto
    }

    suspend fun forget(sessionId: String) { send(request("v1/sessions/$sessionId").delete().build()) }

    private fun schema(version: Int) { if (version != 1) throw GatewayException(GatewayError.BAD_ANSWER) }

    private fun request(path: String) = Request.Builder().url(connection.url.trimEnd('/') + "/" + path).header("Authorization", "Bearer ${connection.token}")

    private fun <T> decode(serializer: kotlinx.serialization.KSerializer<T>, text: String): T = try {
        json.decodeFromString(serializer, text)
    } catch (_: SerializationException) {
        throw GatewayException(GatewayError.BAD_ANSWER)
    }

    /** Cancelling the coroutine cancels the call, so an edit stops the search it replaces. */
    private suspend fun send(request: Request): String = suspendCancellableCoroutine { waiting ->
        val call = client.newCall(request)
        waiting.invokeOnCancellation { call.cancel() }
        call.enqueue(object : Callback {
            override fun onFailure(call: Call, e: IOException) {
                if (waiting.isActive) waiting.resumeWithException(GatewayException(GatewayError.OFFLINE))
            }

            override fun onResponse(call: Call, response: Response) {
                val result = runCatching {
                    response.use {
                        when {
                            it.code == 401 -> throw GatewayException(GatewayError.PAIR_AGAIN)
                            it.code == 429 -> throw GatewayException(GatewayError.BUSY)
                            !it.isSuccessful -> throw GatewayException(GatewayError.BAD_ANSWER)
                            else -> it.body?.string().orEmpty()
                        }
                    }
                }
                if (!waiting.isActive) return
                result.fold(waiting::resume) { waiting.resumeWithException(it as? GatewayException ?: GatewayException(GatewayError.OFFLINE)) }
            }
        })
    }

    companion object {
        private val JSON = "application/json".toMediaType()
        private val shared = OkHttpClient.Builder()
            .connectTimeout(6, TimeUnit.SECONDS).readTimeout(40, TimeUnit.SECONDS).callTimeout(45, TimeUnit.SECONDS)
            .followRedirects(false).build()

        /** Reads a scanned or pasted pairing code. Null when it is not one, or when it is not HTTPS. */
        fun parsePairing(text: String): Connection? {
            val code = runCatching { Json { ignoreUnknownKeys = true }.decodeFromString(PairingCode.serializer(), text.trim()) }.getOrNull() ?: return null
            val url = code.url.toHttpUrlOrNull() ?: return null
            val pinOk = code.pin.isEmpty() || Regex("[0-9a-f]{64}").matches(code.pin)
            return if (code.peram == 1 && url.isHttps && code.token.length >= 32 && pinOk) Connection(code.url, code.token, code.pin) else null
        }

        /** With a pin, exactly that certificate is trusted and nothing else. Without one, normal web certificates apply. */
        private fun client(pin: String): OkHttpClient {
            if (pin.isEmpty()) return shared
            val trust = PinnedTrust(pin)
            val context = SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), null) }
            return shared.newBuilder().sslSocketFactory(context.socketFactory, trust)
                .hostnameVerifier { _, session -> runCatching { PinnedTrust.fingerprint(session.peerCertificates[0].encoded) == pin }.getOrDefault(false) }
                .build()
        }
    }
}

@android.annotation.SuppressLint("CustomX509TrustManager") // Stricter than the default: one exact certificate.
internal class PinnedTrust(private val pin: String) : X509TrustManager {
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw CertificateException("not a server")
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        if (chain.isNullOrEmpty() || fingerprint(chain[0].encoded) != pin) throw CertificateException("unknown computer")
    }
    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

    companion object {
        fun fingerprint(der: ByteArray): String = MessageDigest.getInstance("SHA-256").digest(der).joinToString("") { "%02x".format(it) }
    }
}

/** Turns a provider entry into evidence. Anything the entry does not state stays unknown. Null if it cannot be real evidence. */
fun OfferDto.toObservation(request: DealRequest, reader: ListingReader): Observation? {
    if (!url.startsWith("https://") || itemPaise <= 0 || title.isBlank()) return null
    val at = runCatching { java.time.OffsetDateTime.parse(retrievedAt).toInstant() }.getOrNull() ?: return null
    val read = reader.read(request, title)
    val delivery = when {
        deliveryStatus == "INCLUDED" -> Fee.INCLUDED
        deliveryStatus == "AMOUNT" && deliveryPaise != null -> Fee.of(deliveryPaise)
        else -> Fee.UNKNOWN
    }
    return Observation(
        id = "web-$id", sourceId = sourceId, type = SourceType.RETAIL_LISTING, origin = Origin.PROVIDER, title = title, url = url, seller = seller,
        observedDate = Instant.ofEpochMilli(at.toEpochMilli()).atZone(ZoneId.systemDefault()).toLocalDate().toString(), retrievedAtMillis = at.toEpochMilli(),
        attributes = read.attributes, model = read.model,
        condition = when (condition) { "NEW" -> Condition.NEW; "REFURBISHED" -> Condition.REFURBISHED; "USED" -> Condition.USED; else -> Condition.UNKNOWN },
        unit = request.unit.takeIf { it in setOf("set", "job") } ?: "piece", quantityMilli = 1000, itemPaise = itemPaise,
        // Indian consumer listings must show the price with tax. Fitting is never assumed.
        fees = mapOf(Fees.TAX to Fee.INCLUDED, Fees.DELIVERY to delivery, Fees.FITTING to Fee.UNKNOWN, Fees.VISIT to Fee.UNKNOWN),
        availability = Availability.UNKNOWN, online = true, deliverableToPin = null, conditionalDiscount = conditionalDiscount,
        matchReasons = read.reasons + "GST taken as included, as consumer listings in India must show it",
    )
}
