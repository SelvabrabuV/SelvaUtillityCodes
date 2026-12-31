package com.selva.peram.ui

import android.Manifest
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.graphics.RectF
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.ExperimentalGetImage
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageCapture
import androidx.camera.core.ImageCaptureException
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.lifecycle.awaitInstance
import androidx.camera.view.PreviewView
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.common.InputImage
import com.selva.peram.PeramApp
import com.selva.peram.PeramViewModel
import com.selva.peram.UiState
import com.selva.peram.data.PhotoUse
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

@Composable
fun CaptureScreen(vm: PeramViewModel, state: UiState) {
    val app = LocalContext.current.applicationContext as PeramApp
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri -> uri?.let { vm.pick(it, state.photoUse, state.photoKey) } }
    val capture = remember { ImageCapture.Builder().setCaptureMode(ImageCapture.CAPTURE_MODE_MINIMIZE_LATENCY).build() }
    var ready by remember { mutableStateOf(false) }
    val title = when (state.photoUse) { PhotoUse.PRODUCT -> "Photograph the item"; PhotoUse.LABEL -> "Photograph the label"; PhotoUse.RECEIPT -> "Photograph the bill" }
    CameraPage(title, vm, capture, { ready = it }) {
        BigButton("Take photo", Modifier.testTag("shutter"), ready) {
            val file = app.photos.captureTarget()
            capture.takePicture(
                ImageCapture.OutputFileOptions.Builder(file).build(), ContextCompat.getMainExecutor(app),
                object : ImageCapture.OnImageSavedCallback {
                    override fun onImageSaved(result: ImageCapture.OutputFileResults) { vm.captured(file) }
                    override fun onError(e: ImageCaptureException) = vm.say("The camera did not take the photo. Try again.")
                },
            )
        }
        SideButton("Choose from gallery", Modifier.fillMaxWidth()) { pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }
    }
}

@androidx.annotation.OptIn(ExperimentalGetImage::class)
@Composable
fun ScanScreen(vm: PeramViewModel) {
    val context = LocalContext.current
    val scanner = remember { BarcodeScanning.getClient() }
    var done by remember { mutableStateOf(false) }
    val analysis = remember {
        ImageAnalysis.Builder().setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST).build().also { a ->
            a.setAnalyzer(ContextCompat.getMainExecutor(context)) { proxy ->
                val image = proxy.image
                if (image == null || done) return@setAnalyzer proxy.close()
                scanner.process(InputImage.fromMediaImage(image, proxy.imageInfo.rotationDegrees))
                    .addOnSuccessListener { codes ->
                        val text = codes.firstNotNullOfOrNull { it.rawValue }
                        if (text != null && !done && "\"peram\"" in text) { done = true; vm.pair(text) }
                    }
                    .addOnCompleteListener { proxy.close() }
            }
        }
    }
    DisposableEffect(Unit) { onDispose { scanner.close() } }
    CameraPage("Scan the pairing code", vm, analysis, {}) { Small("The code appears on your computer when you run pair.ps1.") }
}

@Composable
private fun CameraPage(title: String, vm: PeramViewModel, useCase: androidx.camera.core.UseCase, onReady: (Boolean) -> Unit, controls: @Composable ColumnScope.() -> Unit) {
    val context = LocalContext.current
    val owner = LocalLifecycleOwner.current
    var allowed by remember { mutableStateOf(ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) }
    var problem by remember { mutableStateOf<String?>(null) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { allowed = it; if (!it) problem = "The camera is not allowed. You can choose a picture or go back and type." }
    LaunchedEffect(Unit) { if (!allowed) ask.launch(Manifest.permission.CAMERA) }
    Scaffold(contentWindowInsets = WindowInsets.safeDrawing) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) { TextButton(vm::back, Modifier.testTag("back")) { Text("Back") }; Text(title, style = MaterialTheme.typography.titleLarge) }
            Box(Modifier.weight(1f).fillMaxWidth(), Alignment.Center) {
                if (allowed) {
                    val view = remember { PreviewView(context) }
                    AndroidView({ view }, Modifier.fillMaxSize())
                    LaunchedEffect(owner) {
                        try {
                            val provider = ProcessCameraProvider.awaitInstance(context)
                            provider.unbindAll()
                            provider.bindToLifecycle(owner, CameraSelector.DEFAULT_BACK_CAMERA, Preview.Builder().build().also { it.surfaceProvider = view.surfaceProvider }, useCase)
                            onReady(true)
                        } catch (e: IllegalArgumentException) { // No such camera on this device.
                            problem = "No camera is available. Choose a picture instead."
                        } catch (e: IllegalStateException) {
                            problem = "The camera is busy. Choose a picture instead."
                        }
                    }
                    DisposableEffect(owner) { onDispose { ProcessCameraProvider.getInstance(context).let { f -> if (f.isDone) f.get().unbindAll() } } }
                }
                problem?.let { Text(it, Modifier.testTag("camera-problem")) }
            }
            controls()
        }
    }
}

/** Shows exactly what will be kept or sent. Dragging draws a box to crop to or to black out. */
@Composable
fun ReviewScreen(vm: PeramViewModel, state: UiState) {
    val app = LocalContext.current.applicationContext as PeramApp
    val prefs by vm.prefs.collectAsState()
    var send by remember { mutableStateOf(prefs.sendPhotos && prefs.connection != null && state.photoUse == PhotoUse.PRODUCT) }
    var from by remember(state.photoVersion) { mutableStateOf<Offset?>(null) }
    var to by remember(state.photoVersion) { mutableStateOf<Offset?>(null) }
    val bitmap by produceState<android.graphics.Bitmap?>(null, state.photoVersion) { value = withContext(Dispatchers.IO) { BitmapFactory.decodeFile(app.photos.pending.path) } }
    Scaffold(contentWindowInsets = WindowInsets.safeDrawing) { pad ->
        Column(Modifier.padding(pad).fillMaxSize().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) { TextButton(vm::back) { Text("Back") }; Text("Check the photo", style = MaterialTheme.typography.titleLarge) }
            Small("Drag a box to crop, or to hide a face, phone number or address.")
            Box(Modifier.weight(1f).fillMaxWidth(), Alignment.Center) {
                bitmap?.let { b ->
                    Box(Modifier.aspectRatio(b.width.toFloat() / b.height, matchHeightConstraintsFirst = b.height > b.width)) {
                        Image(b.asImageBitmap(), "The photo you took", Modifier.fillMaxSize(), contentScale = ContentScale.FillBounds)
                        Canvas(Modifier.fillMaxSize().pointerInput(state.photoVersion) {
                            detectDragGestures(onDragStart = { from = Offset(it.x / size.width, it.y / size.height); to = from }) { change, _ ->
                                to = Offset((change.position.x / size.width).coerceIn(0f, 1f), (change.position.y / size.height).coerceIn(0f, 1f))
                            }
                        }) {
                            val a = from; val z = to
                            if (a != null && z != null) {
                                val top = Offset(minOf(a.x, z.x) * size.width, minOf(a.y, z.y) * size.height)
                                val box = Size(kotlin.math.abs(a.x - z.x) * size.width, kotlin.math.abs(a.y - z.y) * size.height)
                                drawRect(Color.Black, top, box, style = Stroke(8f)); drawRect(Color.Yellow, top, box, style = Stroke(4f))
                            }
                        }
                    }
                }
            }
            val a = from; val z = to
            val box = if (a != null && z != null) RectF(minOf(a.x, z.x), minOf(a.y, z.y), maxOf(a.x, z.x), maxOf(a.y, z.y)).takeIf { it.width() > 0.03f && it.height() > 0.03f } else null
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SideButton("Crop to box", Modifier.weight(1f), box != null) { box?.let { vm.editPhoto(it, keep = true) } }
                SideButton("Hide box", Modifier.weight(1f), box != null) { box?.let { vm.editPhoto(it, keep = false) } }
            }
            if (state.photoUse == PhotoUse.PRODUCT && prefs.connection != null) Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Switch(send, { send = it }, Modifier.testTag("send-photo"))
                Text("Send this photo to the photo service set up on your computer, to identify the item")
            } else Small("This photo is read on your phone and stays here.")
            state.working?.let { Working(it) }
            BigButton("Use photo", Modifier.testTag("use-photo"), bitmap != null && state.working == null) { vm.usePhoto(send) }
        }
    }
}
