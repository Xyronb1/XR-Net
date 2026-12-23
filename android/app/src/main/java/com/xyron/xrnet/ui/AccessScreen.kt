package com.xyron.xrnet.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import com.xyron.xrnet.Device
import com.xyron.xrnet.Line
import com.xyron.xrnet.LinePing
import com.xyron.xrnet.Phase
import com.xyron.xrnet.Prefs
import com.xyron.xrnet.UiState
import com.xyron.xrnet.XrState
import com.xyron.xrnet.core.Prober
import kotlinx.coroutines.delay
import java.util.Locale

/** Ekranin sisteme yaptirdigi isler; MainActivity saglar. */
class Actions(
    val toggle: () -> Unit,
    val allowBackground: () -> Unit,
    val appInfo: () -> Unit,
    val addTile: ((String) -> Unit) -> Unit,
    val addWidget: ((String) -> Unit) -> Unit,
)

/** Durum, hat, dugme; altinda hattin olculen hali ve siteler. [side]: govde metninin yan boslugu, hat kenardan kenara gider. */
@Composable
fun AccessScreen(actions: Actions, side: Modifier) {
    val s by XrState.flow.collectAsState()
    val line by LinePing.flow.collectAsState()
    val haptic = LocalHapticFeedback.current
    val toggle = {
        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
        actions.toggle()
    }
    val owner = LocalLifecycleOwner.current
    LaunchedEffect(owner) { owner.repeatOnLifecycle(Lifecycle.State.RESUMED) { LinePing.run() } }
    val cut = s.active && s.phase == Phase.Error
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Column(side.semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite; heading() }) {
            SwapText(s.title, Type.title, if (s.phase == Phase.Error) C.bad else C.ink)
            Spacer(Modifier.height(4.dp))
            SwapText(s.sub, Type.body, C.muted)
        }
        // Dokununca da acar/kapatir; ekran okuyucu ayni isi yapan alttaki dugmeyi gorur
        Hat(
            if (cut) Phase.On else s.phase, cut, line,
            Modifier.fillMaxWidth().height(208.dp).clickable(remember { MutableInteractionSource() }, null, onClick = toggle).clearAndSetSemantics { },
        )
        Row(side, horizontalArrangement = Arrangement.SpaceBetween) {
            Text("Telefon", style = Type.small, color = C.muted)
            Text("İnternet", style = Type.small, color = C.muted)
        }
        Column(side) {
            Spacer(Modifier.height(22.dp))
            BigButton(
                when { s.phase == Phase.Working -> "Vazgeç"; s.engaged -> "Kapat"; else -> "Aç" },
                filled = !s.engaged, onClick = toggle,
            )
            Spacer(Modifier.height(32.dp))
            LineQuality(line)
            Tips(s, actions)
            Spacer(Modifier.height(32.dp))
            Sites(s)
            AnimatedVisibility(s.active && s.method != null, enter = expandVertically() + fadeIn(), exit = shrinkVertically() + fadeOut()) {
                Section("Bağlantı", Modifier.padding(top = 32.dp)) {
                    InfoRow("Yöntem", s.method ?: "")
                    if (s.since > 0) { Rule(); InfoRow("Açık kalma", uptime(s.since)) }
                    Rule()
                    InfoRow("İndirilen / yüklenen", "${bytes(s.down)} / ${bytes(s.up)}")
                }
            }
        }
    }
}

@Composable
private fun LineQuality(line: Line) {
    val loss = line.loss
    Section("Hat, son bir dakika") {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(36.dp)) {
            Figure(line.ms?.toString() ?: "–", " ms", "gecikme", C.ink)
            Figure(if (loss == null) "–" else String.format(TR, if (loss % 1f == 0f) "%%%.0f" else "%%%.1f", loss), "", "kayıp", if (loss != null && loss > 0) C.bad else C.ink)
        }
        Spacer(Modifier.height(10.dp))
        Strip(line, Modifier.fillMaxWidth().height(64.dp).clearAndSetSemantics { })
        Text(
            when {
                !line.usable -> "Bu telefonda ping ölçülemiyor."
                line.samples.isEmpty() -> "Ölçülüyor. Ağın ping'i kapatıyorsa boş kalır."
                else -> "Saniyede bir gerçek ping. Kırmızı çizgi kaybolan paket."
            },
            style = Type.small, color = C.muted, modifier = Modifier.padding(top = 8.dp),
        )
    }
}

@Composable
private fun Figure(value: String, unit: String, label: String, color: Color) {
    Column(Modifier.semantics(mergeDescendants = true) {}) {
        Row {
            Text(value, style = Type.number, color = color, modifier = Modifier.alignByBaseline())
            if (unit.isNotEmpty()) Text(unit, style = Type.body, color = C.muted, modifier = Modifier.alignByBaseline())
        }
        Text(label, style = Type.small, color = C.muted)
    }
}

@Composable
private fun Sites(s: UiState) {
    val prefs = Prefs(LocalContext.current)
    val hosts = if (s.results.isNotEmpty()) s.results.map { it.host } else Prober.parseHosts(prefs.targets)
    if (hosts.isEmpty()) return
    Section("Test siteleri", Modifier.animateContentSize()) {
        hosts.forEachIndexed { i, host ->
            if (i > 0) Rule()
            val r = s.results.firstOrNull { it.host == host }
            InfoRow(
                host,
                when { r?.ok == true -> "açılıyor"; r != null -> r.detail; s.phase == Phase.On -> "deneniyor"; else -> "denenmedi" },
                if (r?.ok == false) C.bad else C.muted,
            )
        }
    }
}

/** Ilk acilistan sonra: arka planda kapanmama ve hizli erisim onerileri. Yapilan satir kaybolur. */
@Composable
private fun Tips(s: UiState, actions: Actions) {
    val prefs = Prefs(LocalContext.current)
    var hidden by remember { mutableStateOf(prefs.tipsHidden) }
    var msg by remember { mutableStateOf<String?>(null) }
    val battery = !Device.unrestricted || Device.restricted
    val visible = !hidden && s.phase == Phase.On && (battery || !Device.tile || !Device.widget)
    AnimatedVisibility(visible, enter = expandVertically() + fadeIn(), exit = shrinkVertically() + fadeOut()) {
        Column {
            Spacer(Modifier.height(28.dp))
            Section("Kolay kullanım", Modifier.animateContentSize()) {
                if (battery) {
                    ActionRow("Arka planda kapanmasın", "Pil tasarrufu XR Net'i uyutup bağlantını kesebilir.", "İzin ver", onClick = actions.allowBackground)
                }
                if (!Device.tile) {
                    if (battery) Rule()
                    ActionRow("Bildirim panelinden aç", "Uçak modu gibi, yukarıdan kaydırıp dokun.", "Ekle") { actions.addTile { msg = it } }
                }
                if (!Device.widget) {
                    if (battery || !Device.tile) Rule()
                    ActionRow("Ana ekrana widget", "Uygulamaya girmeden aç, kapat.", "Ekle") { actions.addWidget { msg = it } }
                }
            }
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                Text(msg ?: "", style = Type.small, color = C.muted, modifier = Modifier.weight(1f))
                Box(
                    Modifier.clip(ButtonShape).clickable { hidden = true; prefs.tipsHidden = true }.heightIn(min = 48.dp).padding(start = 16.dp),
                    contentAlignment = Alignment.Center,
                ) { Text("Gizle", style = Type.small, color = C.muted) }
            }
        }
    }
}

@Composable
private fun uptime(since: Long): String {
    var now by remember { mutableStateOf(android.os.SystemClock.elapsedRealtime()) }
    LaunchedEffect(since) { while (true) { now = android.os.SystemClock.elapsedRealtime(); delay(15_000) } }
    val min = ((now - since) / 60_000).coerceAtLeast(0)
    return when {
        min < 1 -> "az önce açıldı"
        min < 60 -> "$min dk"
        min < 1440 -> "${min / 60} sa ${min % 60} dk"
        else -> "${min / 1440} gün ${min % 1440 / 60} sa"
    }
}

private val TR = Locale("tr", "TR")

private fun bytes(b: Long) = when {
    b < 1_000_000 -> "${b / 1000} KB"
    b < 1_000_000_000 -> String.format(TR, "%.1f MB", b / 1e6)
    else -> String.format(TR, "%.2f GB", b / 1e9)
}
