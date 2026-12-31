package com.selva.peram.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.selva.peram.core.Money

private val Light = lightColorScheme(
    primary = Color(0xFF0B5D4E), onPrimary = Color.White, primaryContainer = Color(0xFFBDEBDD), onPrimaryContainer = Color(0xFF00201A),
    secondaryContainer = Color(0xFFE3EBE7), onSecondaryContainer = Color(0xFF17201D),
    tertiaryContainer = Color(0xFFFFE2B0), onTertiaryContainer = Color(0xFF2A1800),
    background = Color(0xFFF8FAF8), surface = Color(0xFFF8FAF8), surfaceContainerLow = Color(0xFFEFF4F1), surfaceContainerHighest = Color(0xFFE1E8E4),
)
private val Dark = darkColorScheme(
    primary = Color(0xFF8FD8C4), onPrimary = Color(0xFF00382E), primaryContainer = Color(0xFF0A4F42), onPrimaryContainer = Color(0xFFBDEBDD),
    secondaryContainer = Color(0xFF2F3B37), onSecondaryContainer = Color(0xFFDCE6E1),
    tertiaryContainer = Color(0xFF5A3F0A), onTertiaryContainer = Color(0xFFFFE2B0),
    background = Color(0xFF0F1513), surface = Color(0xFF0F1513), surfaceContainerLow = Color(0xFF171E1B), surfaceContainerHighest = Color(0xFF2A322F),
)

@Composable
fun PeramTheme(content: @Composable () -> Unit) = MaterialTheme(if (isSystemInDarkTheme()) Dark else Light, content = content)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Page(title: String, onBack: (() -> Unit)?, showTopWhenChanged: String = "", bottom: @Composable () -> Unit = {}, actions: @Composable RowScope.() -> Unit = {}, content: @Composable ColumnScope.() -> Unit) {
    val scroll = rememberScrollState()
    var shown by rememberSaveable { mutableStateOf(showTopWhenChanged) }
    LaunchedEffect(showTopWhenChanged) { if (shown != showTopWhenChanged) { shown = showTopWhenChanged; scroll.scrollTo(0) } }
    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(title, Modifier.semantics { heading() }, maxLines = 2) },
                navigationIcon = { if (onBack != null) TextButton(onBack, Modifier.testTag("back")) { Text("Back") } },
                actions = actions,
            )
        },
        bottomBar = { Surface(tonalElevation = 2.dp) { Box(Modifier.navigationBarsPadding()) { bottom() } } },
        contentWindowInsets = WindowInsets.safeDrawing,
    ) { pad ->
        Column(
            Modifier.padding(pad).consumeWindowInsets(pad).fillMaxSize().verticalScroll(scroll).padding(horizontal = 16.dp, vertical = 8.dp).testTag("page"),
            verticalArrangement = Arrangement.spacedBy(12.dp), content = content,
        )
    }
}

@Composable
fun Block(color: Color = MaterialTheme.colorScheme.surfaceContainerLow, modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) =
    Surface(modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp), color = color) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = content)
    }

@Composable
fun Title(text: String) = Text(text, Modifier.semantics { heading() }, style = MaterialTheme.typography.titleMedium)

@Composable
fun Small(text: String) = Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)

@Composable
fun BigButton(text: String, modifier: Modifier = Modifier, enabled: Boolean = true, onClick: () -> Unit) =
    Button(onClick, modifier.fillMaxWidth().heightIn(min = 56.dp), enabled) { Text(text, style = MaterialTheme.typography.titleMedium, textAlign = TextAlign.Center) }

@Composable
fun SideButton(text: String, modifier: Modifier = Modifier, enabled: Boolean = true, onClick: () -> Unit) =
    OutlinedButton(onClick, modifier.heightIn(min = 48.dp), enabled) { Text(text, textAlign = TextAlign.Center) }

@Composable
fun Line(label: String, value: String, onChange: (String) -> Unit, modifier: Modifier = Modifier, hint: String = "", number: Boolean = false, error: String? = null) =
    OutlinedTextField(
        value, onChange, modifier.fillMaxWidth(), label = { Text(label) }, singleLine = true,
        placeholder = if (hint.isEmpty()) null else ({ Text(hint) }), isError = error != null, supportingText = error?.let { { Text(it) } },
        keyboardOptions = KeyboardOptions(keyboardType = if (number) KeyboardType.Decimal else KeyboardType.Text),
    )

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun <T> Choices(options: List<Pair<T, String>>, selected: T?, tag: String = "", onPick: (T) -> Unit) =
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        options.forEach { (value, label) ->
            // The tick shows the choice without relying on colour.
            FilterChip(value == selected, { onPick(value) }, { Text((if (value == selected) "✓ " else "") + label) }, Modifier.heightIn(min = 44.dp).testTag("$tag:$value"))
        }
    }

/** A thumb-sized rupee keypad that stays at the bottom of the screen. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Keypad(title: String, note: String, onDismiss: () -> Unit, onDone: (Long) -> Unit) {
    var digits by rememberSaveable { mutableStateOf("") }
    val paise = Money.parse(digits)
    ModalBottomSheet(onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.padding(horizontal = 16.dp).padding(bottom = 16.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium)
            Small(note)
            Text(paise?.let(Money::format) ?: "₹", Modifier.fillMaxWidth().testTag("keypad-amount"), style = MaterialTheme.typography.displaySmall, textAlign = TextAlign.Center)
            for (row in listOf("123", "456", "789")) Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                row.forEach { c -> Key("$c", Modifier.weight(1f)) { if (digits.length < 8) digits += c } }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Key("00", Modifier.weight(1f)) { if (digits.isNotEmpty() && digits.length < 7) digits += "00" }
                Key("0", Modifier.weight(1f)) { if (digits.isNotEmpty() && digits.length < 8) digits += "0" }
                Key("Delete", Modifier.weight(1f)) { digits = digits.dropLast(1) }
            }
            BigButton("Save amount", Modifier.testTag("keypad-done"), paise != null) { paise?.let(onDone) }
        }
    }
}

@Composable
private fun Key(text: String, modifier: Modifier, onClick: () -> Unit) =
    FilledTonalButton(onClick, modifier.heightIn(min = 56.dp).testTag("key:$text"), contentPadding = PaddingValues(4.dp)) { Text(text, style = MaterialTheme.typography.titleLarge) }

@Composable
fun Working(text: String) = Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
    CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
    Text(text)
}

@Composable
fun Confirm(title: String, text: String, yes: String, onDismiss: () -> Unit, onYes: () -> Unit) = AlertDialog(
    onDismiss, { TextButton({ onYes(); onDismiss() }, Modifier.testTag("confirm-yes")) { Text(yes) } },
    dismissButton = { TextButton(onDismiss) { Text("Cancel") } }, title = { Text(title) }, text = { Text(text) },
)
