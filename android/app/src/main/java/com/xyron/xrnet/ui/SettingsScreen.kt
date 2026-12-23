package com.xyron.xrnet.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.xyron.xrnet.Background
import com.xyron.xrnet.Device
import com.xyron.xrnet.Prefs
import com.xyron.xrnet.XrState
import com.xyron.xrnet.core.Desync

private val THEMES = listOf("system" to "Sistem", "dark" to "Koyu", "light" to "Açık")

@Composable
fun SettingsScreen(actions: Actions, theme: String, onTheme: (String) -> Unit) {
    val ctx = LocalContext.current
    val prefs = remember { Prefs(ctx) }
    val s by XrState.flow.collectAsState()
    var boot by remember { mutableStateOf(prefs.startOnBoot) }
    var tileMsg by remember { mutableStateOf<String?>(null) }
    var widgetMsg by remember { mutableStateOf<String?>(null) }
    Column {
        Section("Arka plan") {
            ActionRow(
                "Pil kısıtlaması",
                if (Device.unrestricted) "Kapalı. Telefon XR Net'i uyutmaz." else "Açık. Telefon XR Net'i uyutup bağlantını kesebilir.",
                "İzin ver", done = Device.unrestricted, onClick = actions.allowBackground,
            )
            if (Device.restricted) {
                Rule()
                ActionRow("Arka plan kullanımı kısıtlı", "Uygulama bilgisi'nde pil bölümünden kısıtlamayı kaldır.", "Aç") { actions.appInfo() }
            }
            Background.vendorTip()?.let {
                Rule()
                ActionRow("Yine de kapanıyorsa", it, "Aç") { actions.appInfo() }
            }
            Rule()
            SwitchRow("Telefon açılınca başlat", "Kilidi ilk açtığında XR Net kendiliğinden açılır.", boot) { boot = it; prefs.startOnBoot = it }
        }
        Spacer(Modifier.height(34.dp))
        Section("Kısayollar") {
            ActionRow("Bildirim paneli düğmesi", tileMsg ?: "Yukarıdan kaydırıp tek dokunuşla aç, kapat.", "Ekle", done = Device.tile) { actions.addTile { tileMsg = it } }
            Rule()
            ActionRow("Ana ekran widget'ı", widgetMsg ?: "Durumu gösterir, dokununca aç/kapat.", "Ekle", done = Device.widget) { actions.addWidget { widgetMsg = it } }
        }
        Spacer(Modifier.height(34.dp))
        Method(prefs, s.engaged)
        Spacer(Modifier.height(34.dp))
        Targets(prefs)
        Spacer(Modifier.height(34.dp))
        Text("Görünüm", style = Type.heading, color = C.ink, modifier = Modifier.padding(bottom = 10.dp))
        Tabs(THEMES.map { it.second }, THEMES.indexOfFirst { it.first == theme }.coerceAtLeast(0), role = Role.RadioButton) { onTheme(THEMES[it].first) }
        Spacer(Modifier.height(20.dp))
        Text("XR Net ${XrState.version(ctx)}", style = Type.small, color = C.muted)
    }
}

/** Otomatik cogu kisiye yeter; liste ancak istenince acilir. */
@Composable
private fun Method(prefs: Prefs, engaged: Boolean) {
    var mode by remember { mutableStateOf(prefs.mode) }
    var open by remember { mutableStateOf(prefs.mode != "auto") }
    var changed by remember { mutableStateOf(false) }
    fun pick(id: String) { if (id != mode) changed = true; mode = id; prefs.mode = id }
    Section("Yöntem") {
        SwitchRow("Otomatik seç", "Her site için çalışan yöntemi XR Net bulur.", !open) { auto ->
            open = !auto
            if (auto) pick("auto") else if (mode == "auto") pick(Desync.PROFILES[0].id)
        }
        AnimatedVisibility(open, enter = expandVertically() + fadeIn(), exit = shrinkVertically() + fadeOut()) {
            Column(Modifier.selectableGroup()) {
                for (m in Desync.PROFILES) { Rule(); RadioRow(m.name, mode == m.id) { pick(m.id) } }
            }
        }
    }
    AnimatedVisibility(changed && engaged) {
        Text("Kapatıp açınca geçerli olur.", style = Type.small, color = C.muted, modifier = Modifier.padding(top = 8.dp))
    }
}

@Composable
private fun Targets(prefs: Prefs) {
    var targets by remember { mutableStateOf(prefs.targets) }
    val focus = LocalFocusManager.current
    Column {
        OutlinedTextField(
            value = targets,
            onValueChange = { targets = it; prefs.targets = it },
            label = { Text("Sende açılmayan siteler") },
            supportingText = { Text("Bağlantı bu sitelerle denenir. Virgülle ayır, en fazla 6.", style = Type.small) },
            singleLine = true,
            shape = ButtonShape,
            textStyle = Type.body,
            modifier = Modifier.fillMaxWidth(),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done, keyboardType = KeyboardType.Uri, autoCorrectEnabled = false),
            keyboardActions = KeyboardActions(onDone = { focus.clearFocus() }),
            colors = OutlinedTextFieldDefaults.colors(
                focusedTextColor = C.ink, unfocusedTextColor = C.ink, focusedBorderColor = C.amp, unfocusedBorderColor = C.faint,
                focusedLabelColor = C.ink, unfocusedLabelColor = C.muted, cursorColor = C.amp,
                focusedSupportingTextColor = C.muted, unfocusedSupportingTextColor = C.muted,
            ),
        )
    }
}
