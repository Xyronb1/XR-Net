package com.xyron.xrnet

import android.Manifest
import android.app.Activity
import android.app.StatusBarManager
import android.content.ComponentName
import android.content.Intent
import android.graphics.drawable.Icon
import android.content.pm.PackageManager
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.ui.graphics.toArgb
import androidx.core.view.WindowCompat
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.xyron.xrnet.core.Desync
import java.util.Locale
import kotlin.concurrent.thread

/** Renk paleti; koyu ve acik tema ayni yapiyi kullanir. */
private class Palette(
    val bg: Color, val card: Color, val line: Color, val text: Color, val muted: Color,
    val green: Color, val cyan: Color, val red: Color, val amber: Color, val dark: Boolean,
)

private val DarkPalette = Palette(
    bg = Color(0xFF0E0F1A), card = Color(0xFF181A2B), line = Color(0xFF2C3048), text = Color(0xFFF0F2FA),
    muted = Color(0xFF9AA0B8), green = Color(0xFF2EE59D), cyan = Color(0xFF1DD6E7), red = Color(0xFFFF5C7A),
    amber = Color(0xFFFFB547), dark = true,
)

private val LightPalette = Palette(
    bg = Color(0xFFF4F5F9), card = Color(0xFFFFFFFF), line = Color(0xFFDCDFE9), text = Color(0xFF14151F),
    muted = Color(0xFF5D6277), green = Color(0xFF0B9A5E), cyan = Color(0xFF0A8796), red = Color(0xFFD3365A),
    amber = Color(0xFFA86A12), dark = false,
)

private val LocalPalette = staticCompositionLocalOf { DarkPalette }

/** Gecerli tema renkleri (sadece @Composable icinden). */
private val C: Palette
    @Composable @ReadOnlyComposable get() = LocalPalette.current

/** Tema secimi: "system", "dark", "light". Ekrandan degisince aninda uygulanir. */
private object ThemeChoice { var value by mutableStateOf("system") }

class MainActivity : ComponentActivity() {
    private val vpnPermission = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        if (r.resultCode == Activity.RESULT_OK) XrVpnService.start(this)
        else XrState.set { UiState(phase = Phase.Error, title = "İzin verilmedi", sub = "XR Net çalışmak için VPN iznine ihtiyaç duyar") }
    }
    private val notifPermission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        XrState.init(this)
        ThemeChoice.value = Prefs(this).theme
        setContent {
            val dark = when (ThemeChoice.value) { "dark" -> true; "light" -> false; else -> isSystemInDarkTheme() }
            val p = if (dark) DarkPalette else LightPalette
            SideEffect { applySystemBars(p) }
            CompositionLocalProvider(LocalPalette provides p) { App(onToggle = ::toggle, onAddTile = ::addTile) }
        }
        // Hizli ayarlar dugmesinden "ac" ile gelindiyse (izin gerekiyordu) hemen baslat
        if (savedInstanceState == null) handleAutostart(intent)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleAutostart(intent)
    }

    /** Durum/gezinme cubugu rengi ve simge rengi (acik temada koyu simgeler). */
    private fun applySystemBars(p: Palette) {
        val argb = p.bg.toArgb()
        window.statusBarColor = argb
        window.navigationBarColor = argb
        val c = WindowCompat.getInsetsController(window, window.decorView)
        c.isAppearanceLightStatusBars = !p.dark
        c.isAppearanceLightNavigationBars = !p.dark
    }

    private fun handleAutostart(i: Intent?) {
        if (i?.getBooleanExtra(EXTRA_AUTOSTART, false) != true) return
        i.removeExtra(EXTRA_AUTOSTART)
        if (!XrState.state.value.active) toggle()
    }

    /** Android 13+: sistemin "hizli ayarlara ekle" penceresini acar. Eskilerde elle ekleme tarifi gosterilir. */
    private fun addTile(done: (String) -> Unit) {
        if (Build.VERSION.SDK_INT < 33) {
            done("Bildirim panelini iki kez aşağı çek → kalem (düzenle) simgesi → XR Net'i yukarı sürükle.")
            return
        }
        val sbm = getSystemService(StatusBarManager::class.java)
        if (sbm == null) { done("Bu cihaz desteklemiyor; panelden elle ekle."); return }
        sbm.requestAddTileService(
            ComponentName(this, XrTileService::class.java), "XR Net",
            Icon.createWithResource(this, R.drawable.ic_stat), mainExecutor,
        ) { r ->
            done(
                when (r) {
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED -> "Eklendi. Bildirim panelinden aç/kapat."
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED -> "Zaten ekli."
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_NOT_ADDED -> "Eklenmedi."
                    else -> "Eklenemedi; panelden elle ekle: kalem simgesi → XR Net."
                },
            )
        }
    }

    companion object { const val EXTRA_AUTOSTART = "autostart" }

    private fun toggle() {
        val s = XrState.state.value
        when {
            s.active || s.phase == Phase.Working -> XrVpnService.stop(this)
            else -> {
                if (Build.VERSION.SDK_INT >= 33 &&
                    checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                ) notifPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
                XrState.set { UiState(phase = Phase.Working, title = "Bağlanıyor", sub = "Hazırlanıyor") }
                val i = VpnService.prepare(this)
                if (i != null) vpnPermission.launch(i) else XrVpnService.start(this)
            }
        }
    }
}

@Composable
private fun App(onToggle: () -> Unit, onAddTile: ((String) -> Unit) -> Unit) {
    var tab by remember { mutableStateOf(0) }
    Column(Modifier.fillMaxSize().background(C.bg).statusBarsPadding().navigationBarsPadding()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 14.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("XR Net", color = C.text, fontSize = 20.sp, fontWeight = FontWeight.Bold)
            Spacer(Modifier.weight(1f))
            Text("v" + XrState.version(androidx.compose.ui.platform.LocalContext.current), color = C.muted, fontSize = 12.sp)
        }
        Box(Modifier.weight(1f)) {
            when (tab) {
                0 -> AccessScreen(onToggle, onAddTile)
                1 -> SpeedScreen()
                else -> LogScreen()
            }
        }
        Row(Modifier.fillMaxWidth().background(C.card)) {
            listOf("Erişim", "Hız testi", "Günlük").forEachIndexed { i, name ->
                val sel = i == tab
                Column(
                    Modifier.weight(1f).clickable { tab = i }.padding(vertical = 12.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text(name, color = if (sel) C.text else C.muted, fontSize = 14.sp, fontWeight = if (sel) FontWeight.SemiBold else FontWeight.Normal)
                    Spacer(Modifier.height(6.dp))
                    Box(Modifier.width(24.dp).height(2.dp).background(if (sel) C.cyan else Color.Transparent))
                }
            }
        }
    }
}

@Composable
private fun AccessScreen(onToggle: () -> Unit, onAddTile: ((String) -> Unit) -> Unit) {
    val s by XrState.flow.collectAsState()
    val ctx = androidx.compose.ui.platform.LocalContext.current
    val prefs = remember { Prefs(ctx) }
    var mode by remember { mutableStateOf(prefs.mode) }
    var targets by remember { mutableStateOf(prefs.targets) }
    val ring = when (s.phase) {
        Phase.On -> C.green
        Phase.Working -> C.cyan
        Phase.Error -> C.red
        Phase.Off -> C.line
    }
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Spacer(Modifier.height(24.dp))
        Box(
            Modifier.size(190.dp).clip(CircleShape).border(BorderStroke(6.dp, ring), CircleShape)
                .background(C.card).clickable(onClick = onToggle),
            contentAlignment = Alignment.Center,
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Text(
                    when { s.active && s.phase == Phase.On -> "AÇIK"; s.active || s.phase == Phase.Working -> "DUR"; else -> "AÇ" },
                    color = if (s.phase == Phase.On) C.green else C.text, fontSize = 40.sp, fontWeight = FontWeight.Bold,
                )
                Text(
                    if (s.active || s.phase == Phase.Working) "kapatmak için dokun" else "otomatik",
                    color = C.muted, fontSize = 13.sp,
                )
            }
        }
        Spacer(Modifier.height(22.dp))
        Text(s.title, color = when (s.phase) { Phase.On -> C.green; Phase.Error -> C.red; else -> C.text }, fontSize = 22.sp, fontWeight = FontWeight.SemiBold)
        Spacer(Modifier.height(4.dp))
        Text(s.sub, color = C.muted, fontSize = 14.sp, textAlign = androidx.compose.ui.text.style.TextAlign.Center)
        Spacer(Modifier.height(24.dp))

        Card {
            InfoRow("Yöntem", s.method ?: "—", if (s.method != null) C.cyan else C.muted)
            Divider()
            if (s.results.isEmpty()) InfoRow("Test siteleri", "Test edilmedi", C.muted)
            else for (r in s.results) InfoRow(r.host, if (r.ok) "açılıyor" else r.detail, if (r.ok) C.green else C.red)
            if (s.phase == Phase.On) {
                Divider()
                InfoRow("Trafik", "↑ ${mb(s.up)}  ↓ ${mb(s.down)} · ${s.conns} bağlantı", C.text)
            }
        }

        Spacer(Modifier.height(18.dp))
        Text("YÖNTEM", color = C.muted, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.fillMaxWidth())
        Spacer(Modifier.height(8.dp))
        Card {
            val options = listOf("auto" to "Otomatik (önerilen)") + Desync.PROFILES.map { it.id to it.name }
            options.forEachIndexed { i, (id, name) ->
                if (i > 0) Divider()
                Row(
                    Modifier.fillMaxWidth().clickable { mode = id; prefs.mode = id }.padding(vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Box(
                        Modifier.size(18.dp).clip(CircleShape).border(2.dp, if (mode == id) C.cyan else C.line, CircleShape),
                        contentAlignment = Alignment.Center,
                    ) { if (mode == id) Box(Modifier.size(8.dp).clip(CircleShape).background(C.cyan)) }
                    Spacer(Modifier.width(12.dp))
                    Text(name, color = C.text, fontSize = 15.sp)
                }
            }
        }
        Text("Değişiklik bir sonraki açılışta geçerli olur.", color = C.muted, fontSize = 12.sp,
            modifier = Modifier.fillMaxWidth().padding(top = 6.dp))

        Spacer(Modifier.height(18.dp))
        var tileMsg by remember { mutableStateOf<String?>(null) }
        Card {
            Row(
                Modifier.fillMaxWidth().clickable { onAddTile { tileMsg = it } }.padding(vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(Modifier.weight(1f)) {
                    Text("Hızlı ayarlara ekle", color = C.text, fontSize = 15.sp)
                    Text("Bildirim panelinden tek dokunuşla aç/kapat", color = C.muted, fontSize = 12.sp)
                }
                Text("EKLE", color = C.cyan, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
            }
        }
        tileMsg?.let { Text(it, color = C.muted, fontSize = 12.sp, modifier = Modifier.fillMaxWidth().padding(top = 6.dp)) }

        Spacer(Modifier.height(18.dp))
        Text("AÇILMAYAN SİTELER", color = C.muted, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.fillMaxWidth())
        Spacer(Modifier.height(8.dp))
        OutlinedTextField(
            value = targets,
            onValueChange = { targets = it; prefs.targets = it },
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
            colors = OutlinedTextFieldDefaults.colors(
                focusedTextColor = C.text, unfocusedTextColor = C.text, focusedBorderColor = C.cyan,
                unfocusedBorderColor = C.line, cursorColor = C.cyan,
            ),
        )
        Text("Bağlantı testi bu sitelerle yapılır; virgülle ayır.", color = C.muted, fontSize = 12.sp,
            modifier = Modifier.fillMaxWidth().padding(top = 6.dp))

        Spacer(Modifier.height(18.dp))
        Text("GÖRÜNÜM", color = C.muted, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.fillMaxWidth())
        Spacer(Modifier.height(8.dp))
        Row(
            Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).background(C.card)
                .border(1.dp, C.line, RoundedCornerShape(12.dp)).padding(4.dp),
        ) {
            for ((id, name) in listOf("system" to "Sistem", "dark" to "Koyu", "light" to "Açık")) {
                val sel = ThemeChoice.value == id
                Box(
                    Modifier.weight(1f).clip(RoundedCornerShape(9.dp)).background(if (sel) C.line else Color.Transparent)
                        .clickable { ThemeChoice.value = id; prefs.theme = id }.padding(vertical = 9.dp),
                    contentAlignment = Alignment.Center,
                ) { Text(name, color = if (sel) C.text else C.muted, fontSize = 14.sp, fontWeight = if (sel) FontWeight.SemiBold else FontWeight.Normal) }
            }
        }
        Spacer(Modifier.height(24.dp))
    }
}

@Composable
private fun SpeedScreen() {
    var running by remember { mutableStateOf(false) }
    var phase by remember { mutableStateOf("") }
    var live by remember { mutableStateOf(0.0) }
    var result by remember { mutableStateOf<SpeedResult?>(null) }
    var test by remember { mutableStateOf<SpeedTest?>(null) }
    val vpn by XrState.flow.collectAsState()

    Column(Modifier.fillMaxSize().padding(20.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Spacer(Modifier.height(28.dp))
        val big = when {
            running && phase != "ping" -> String.format(Locale.US, "%.1f", live)
            result != null && result!!.downMbps >= 0 -> String.format(Locale.US, "%.1f", result!!.downMbps)
            else -> "0.0"
        }
        Text(big, color = C.text, fontSize = 64.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
        Text(
            when {
                running && phase == "ping" -> "gecikme ölçülüyor"
                running && phase == "down" -> "Mbps · indirme"
                running && phase == "up" -> "Mbps · yükleme"
                else -> "Mbps · indirme"
            },
            color = C.muted, fontSize = 14.sp,
        )
        Spacer(Modifier.height(28.dp))
        Card {
            val r = result
            Row(Modifier.fillMaxWidth().padding(vertical = 8.dp), horizontalArrangement = Arrangement.SpaceEvenly) {
                Stat("PING", if (r != null && r.pingMs >= 0) "${r.pingMs} ms" else "—")
                Stat("JITTER", if (r != null && r.jitterMs >= 0) "${r.jitterMs} ms" else "—")
                Stat("İNDİRME", if (r != null && r.downMbps >= 0) String.format(Locale.US, "%.1f", r.downMbps) else "—")
                Stat("YÜKLEME", if (r != null && r.upMbps >= 0) String.format(Locale.US, "%.1f", r.upMbps) else "—")
            }
        }
        Spacer(Modifier.height(28.dp))
        Box(
            Modifier.fillMaxWidth().height(52.dp).clip(RoundedCornerShape(12.dp))
                .background(if (running) C.card else C.cyan)
                .border(1.dp, if (running) C.line else C.cyan, RoundedCornerShape(12.dp))
                .clickable {
                    if (running) { test?.cancel(); return@clickable }
                    running = true; result = null; live = 0.0; phase = "ping"
                    val t = SpeedTest { p, v ->
                        phase = p
                        if (p != "ping") live = v
                    }
                    test = t
                    thread(name = "speedtest") {
                        val r = try { t.run() } catch (_: Exception) { SpeedResult() }
                        result = r; running = false; phase = ""
                    }
                },
            contentAlignment = Alignment.Center,
        ) {
            Text(if (running) "DURDUR" else "HIZ TESTİ", color = if (running) C.text else C.bg, fontSize = 16.sp, fontWeight = FontWeight.Bold)
        }
        Spacer(Modifier.height(12.dp))
        Text(
            if (vpn.phase == Phase.On) "XR Net açık: ölçüm XR Net üzerinden yapılıyor." else "Sunucu: speed.cloudflare.com",
            color = C.muted, fontSize = 12.sp,
        )
        result?.let { r ->
            if (!running && r.downMbps < 0 && r.pingMs < 0) {
                Spacer(Modifier.height(8.dp))
                Text("Ölçülemedi. İnternet bağlantını kontrol et.", color = C.amber, fontSize = 13.sp)
            }
        }
    }
}

@Composable
private fun LogScreen() {
    val lines by XrState.log.collectAsState()
    val ctx = androidx.compose.ui.platform.LocalContext.current
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 8.dp)) {
        if (lines.isNotEmpty()) {
            // Sorun bildirmek icin: butun gunluk tek dokunusla mesaja eklenir
            Text(
                "GÜNLÜĞÜ PAYLAŞ", color = C.cyan, fontSize = 13.sp, fontWeight = FontWeight.SemiBold,
                modifier = Modifier.align(Alignment.End).clickable {
                    val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, lines.joinToString("\n"))
                    ctx.startActivity(Intent.createChooser(send, "Günlüğü paylaş"))
                }.padding(vertical = 10.dp),
            )
        }
        if (lines.isEmpty()) Text("Henüz kayıt yok. Erişimi açınca burada ne olduğunu görürsün.", color = C.muted, fontSize = 13.sp)
        for (line in lines) Text(line, color = C.text, fontSize = 12.sp, fontFamily = FontFamily.Monospace, modifier = Modifier.padding(vertical = 2.dp))
    }
}

@Composable
private fun Card(content: @Composable () -> Unit) {
    Column(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(C.card)
            .border(1.dp, C.line, RoundedCornerShape(14.dp)).padding(horizontal = 16.dp, vertical = 4.dp),
    ) { content() }
}

@Composable
private fun InfoRow(label: String, value: String, color: Color) {
    Row(Modifier.fillMaxWidth().padding(vertical = 11.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(label, color = C.muted, fontSize = 14.sp)
        Spacer(Modifier.weight(1f))
        Text(value, color = color, fontSize = 14.sp, fontWeight = FontWeight.Medium)
    }
}

@Composable
private fun Divider() = Box(Modifier.fillMaxWidth().height(1.dp).background(C.line))

@Composable
private fun Stat(label: String, value: String) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(label, color = C.muted, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
        Spacer(Modifier.height(4.dp))
        Text(value, color = C.text, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
    }
}

private fun mb(b: Long) = if (b < 1_000_000) "${b / 1000} KB" else String.format(Locale.US, "%.1f MB", b / 1e6)
