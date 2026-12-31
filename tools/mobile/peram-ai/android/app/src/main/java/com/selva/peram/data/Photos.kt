package com.selva.peram.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.RectF
import android.net.Uri
import androidx.exifinterface.media.ExifInterface
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.text.TextRecognition
import com.google.mlkit.vision.text.latin.TextRecognizerOptions
import com.google.android.gms.tasks.Task
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

/** Every stored photo is redrawn from pixels, so location and camera metadata never survive. */
class PhotoStore(private val context: Context) {
    private val root = File(context.filesDir, "photos")
    /** The photo being cropped or redacted. Not part of any session until it is accepted. */
    val pending: File get() = File(context.cacheDir, "pending.jpg")
    fun captureTarget(): File = File(context.cacheDir, "capture.jpg")

    fun file(sessionId: String, photoId: String) = File(File(root, sessionId), "$photoId.jpg")

    suspend fun importCapture(raw: File) = withContext(Dispatchers.IO) {
        try { prepare { raw.inputStream() } } finally { raw.delete() }
    }

    suspend fun importUri(uri: Uri) = withContext(Dispatchers.IO) {
        prepare { context.contentResolver.openInputStream(uri) ?: throw IOException("cannot open image") }
    }

    private fun prepare(open: () -> java.io.InputStream) {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        open().use { BitmapFactory.decodeStream(it, null, bounds) }
        if (bounds.outWidth <= 0) throw IOException("not an image")
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= MAX_SIDE) sample *= 2
        val bitmap = open().use { BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample }) } ?: throw IOException("not an image")
        val degrees = open().use { ExifInterface(it).rotationDegrees }
        val scale = minOf(1f, MAX_SIDE.toFloat() / maxOf(bitmap.width, bitmap.height))
        val upright = Bitmap.createBitmap(bitmap, 0, 0, bitmap.width, bitmap.height, Matrix().apply { postScale(scale, scale); postRotate(degrees.toFloat()) }, true)
        write(pending, upright)
    }

    /** [box] is in fractions of the picture, 0..1. */
    suspend fun edit(box: RectF, keep: Boolean) = withContext(Dispatchers.IO) {
        val source = BitmapFactory.decodeFile(pending.path) ?: throw IOException("no photo")
        val l = (box.left * source.width).toInt().coerceIn(0, source.width - 1)
        val t = (box.top * source.height).toInt().coerceIn(0, source.height - 1)
        val r = (box.right * source.width).toInt().coerceIn(l + 1, source.width)
        val b = (box.bottom * source.height).toInt().coerceIn(t + 1, source.height)
        val out = if (keep) Bitmap.createBitmap(source, l, t, r - l, b - t)
        else source.copy(Bitmap.Config.ARGB_8888, true).also {
            Canvas(it).drawRect(l.toFloat(), t.toFloat(), r.toFloat(), b.toFloat(), Paint().apply { color = Color.BLACK })
        }
        write(pending, out)
    }

    suspend fun accept(sessionId: String, photoId: String) = withContext(Dispatchers.IO) {
        val target = file(sessionId, photoId)
        target.parentFile!!.mkdirs()
        pending.copyTo(target, overwrite = true)
        pending.delete()
        Unit
    }

    /** Small enough for the gateway, whatever the camera produced. */
    suspend fun forUpload(sessionId: String, photoId: String): ByteArray = withContext(Dispatchers.IO) {
        val bitmap = BitmapFactory.decodeFile(file(sessionId, photoId).path) ?: throw IOException("no photo")
        var quality = 85
        var bytes: ByteArray
        do {
            bytes = ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.JPEG, quality, it) }.toByteArray()
            quality -= 15
        } while (bytes.size > 1_900_000 && quality > 20)
        bytes
    }

    fun delete(sessionId: String) { File(root, sessionId).deleteRecursively() }

    private fun write(file: File, bitmap: Bitmap) {
        val temp = File(file.path + ".tmp")
        temp.outputStream().use { bitmap.compress(Bitmap.CompressFormat.JPEG, 88, it) }
        file.delete()
        if (!temp.renameTo(file)) throw IOException("cannot save photo")
    }

    private companion object { const val MAX_SIDE = 1600 }
}

data class PhotoText(val text: String, val barcode: String?)

/** Runs on the phone. Latin script only: ML Kit does not read Tamil, so Tamil labels need typing or the photo service. */
object OnDeviceReader {
    suspend fun read(file: File): PhotoText = withContext(Dispatchers.Default) {
        val image = InputImage.fromBitmap(BitmapFactory.decodeFile(file.path) ?: throw IOException("no photo"), 0)
        val text = TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS).use { runCatching { it.process(image).await().text }.getOrDefault("") }
        val code = BarcodeScanning.getClient().use { runCatching { it.process(image).await().firstOrNull()?.rawValue }.getOrNull() }
        PhotoText(text, code)
    }
}

suspend fun <T> Task<T>.await(): T = suspendCancellableCoroutine { waiting ->
    addOnSuccessListener { if (waiting.isActive) waiting.resume(it) }
    addOnFailureListener { if (waiting.isActive) waiting.resumeWithException(it) }
}
