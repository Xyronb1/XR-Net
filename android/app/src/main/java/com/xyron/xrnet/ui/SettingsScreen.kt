package com.xyron.xrnet.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.xyron.xrnet.Background
import com.xyron.xrnet.Device
import com.xyron.xrnet.Prefs
import com.xyron.xrnet.XrState
import com.xyron.xrnet.core.Desync


@Composable
fun SettingsScreen(actions: Actions) {
    val ctx = LocalContext.current
    val prefs = remember { Prefs(ctx) }
    val s by XrState.flow.collectAsState()
    var boot by remember { mutableStateOf(prefs.startOnBoot) }
    var hide by remember { mutableStateOf(prefs.hideRecents) }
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
            for (step in Background.steps) {
                Rule()
                ActionRow(step.title, "Kapalıysa telefon XR Net'i kapatabilir.", "Aç", done = step.id in Device.granted) { actions.vendor(step) }
            }
            Rule()
            SwitchRow("Son uygulamalarda gizle", "Açıkken XR Net orada görünmez, “hepsini temizle” deyince silinmez.", hide) { hide = it; actions.hideRecents(it) }
            Rule()
            SwitchRow("Telefon açılınca başlat", "Kilidi ilk açtığında XR Net kendiliğinden açılır.", boot) { boot = it; prefs.startOnBoot = it }
        }
        Spacer(Modifier.height(34.dp))
        Section("Kısayollar") {
            if (Background.xiaomi) {
                ActionRow("VPN simgesi görünmüyorsa", "Telefonun gizlediği kendi simgesi ayarlardan açılır.", "Göster") { actions.vpnIcon() }
                Rule()
            }
            ActionRow("Bildirim paneli düğmesi", tileMsg ?: "Yukarıdan kaydırıp tek dokunuşla aç, kapat.", "Ekle", done = Device.tile) { actions.addTile { tileMsg = it } }
            Rule()
            ActionRow("Ana ekran widget'ı", widgetMsg ?: "Durumu gösterir, dokununca aç/kapat.", "Ekle", done = Device.widget) { actions.addWidget { widgetMsg = it } }
        }
        Spacer(Modifier.height(34.dp))
        Method(prefs, s.engaged)
        Spacer(Modifier.height(34.dp))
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
