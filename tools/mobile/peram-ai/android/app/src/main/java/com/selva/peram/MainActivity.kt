package com.selva.peram

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.foundation.layout.*
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.selva.peram.ui.*

class MainActivity : ComponentActivity() {
    val vm: PeramViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            PeramTheme {
                val state by vm.state.collectAsStateWithLifecycle()
                // Keeps half-filled forms while the camera is open, and clears them once the screen is left.
                val forms = rememberSaveableStateHolder()
                LaunchedEffect(state.stack) { Screen.entries.filter { it !in state.stack }.forEach { forms.removeState(it.name) } }
                val snack = remember { SnackbarHostState() }
                LaunchedEffect(state.message) { state.message?.let { snack.showSnackbar(it); vm.say(null) } }
                BackHandler(state.stack.size > 1) { if (state.screen == Screen.DEAL) vm.home() else vm.back() }
                Surface(Modifier.fillMaxSize()) {
                    Column {
                        // Part of the layout, so a message never covers a button.
                        val quiet = snack.currentSnackbarData == null
                        SnackbarHost(snack, if (quiet) Modifier else Modifier.windowInsetsPadding(WindowInsets.statusBars))
                        val below = if (quiet) Modifier else Modifier.consumeWindowInsets(WindowInsets.statusBars)
                        Box(Modifier.weight(1f).then(below)) { forms.SaveableStateProvider(state.screen.name) { when (state.screen) {
                            Screen.HOME -> HomeScreen(vm)
                            Screen.CAPTURE -> CaptureScreen(vm, state)
                            Screen.REVIEW -> ReviewScreen(vm, state)
                            Screen.PRODUCT -> ProductScreen(vm, state)
                            Screen.DEAL -> DealScreen(vm, state)
                            Screen.EVIDENCE -> EvidenceScreen(vm, state)
                            Screen.PRICE -> PriceScreen(vm, state)
                            Screen.SELLER -> SellerScreen(vm, state)
                            Screen.FINISH -> FinishScreen(vm, state)
                            Screen.HISTORY -> HistoryScreen(vm)
                            Screen.SETTINGS -> SettingsScreen(vm, state)
                            Screen.SCAN -> ScanScreen(vm)
                        } } }
                    }
                }
            }
        }
    }
}
