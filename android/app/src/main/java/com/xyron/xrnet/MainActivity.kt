package com.xyron.xrnet

import android.Manifest
import android.app.Activity
import android.app.StatusBarManager
import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.drawable.Icon
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.unit.dp
import androidx.core.view.WindowCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import com.xyron.xrnet.ui.AccessScreen
import com.xyron.xrnet.ui.Actions
import com.xyron.xrnet.ui.C
import com.xyron.xrnet.ui.DarkPalette
import com.xyron.xrnet.ui.LightPalette
import com.xyron.xrnet.ui.LogScreen
import com.xyron.xrnet.ui.Palette
import com.xyron.xrnet.ui.SettingsScreen
import com.xyron.xrnet.ui.SpeedScreen
import com.xyron.xrnet.ui.Tabs
import com.xyron.xrnet.ui.XrTheme
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    private val vpnPermission = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        if (r.resultCode == Activity.RESULT_OK) XrVpnService.start(this)
        else XrState.set { UiState(phase = Phase.Error, title = "İzin verilmedi", sub = "XR Net çalışmak için VPN iznine ihtiyaç duyar.") }
    }
    private val notifPermission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        XrState.init(this)
        val prefs = Prefs(this)
        var theme by mutableStateOf(prefs.theme)
        val actions = Actions(
            toggle = ::toggle,
            allowBackground = { if (Device.unrestricted) Background.openAppInfo(this) else Background.request(this) },
            appInfo = { Background.openAppInfo(this) },
            addTile = ::addTile,
            addWidget = { done -> if (!XrWidget.requestPin(this)) done("Ana ekranda boş yere uzun bas, Widget'lar içinden XR Net'i seç.") },
        )
        setContent {
            val dark = when (theme) { "dark" -> true; "light" -> false; else -> isSystemInDarkTheme() }
            val p = if (dark) DarkPalette else LightPalette
            SideEffect { applySystemBars(p) }
            XrTheme(p) { App(actions, theme) { theme = it; prefs.theme = it } }
        }
        // Hizli ayarlar ya da widget'tan "ac" ile gelindiyse (izin gerekiyordu) hemen baslat
        if (savedInstanceState == null) handleAutostart(intent)
        askBatteryOnce(prefs)
    }

    override fun onResume() {
        super.onResume()
        Device.refresh(this)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) Device.refresh(this) // sistem pencereleri (widget, dugme ekleme) ekrani durdurmadan kapanabilir
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleAutostart(intent)
    }

    /** Ilk basarili acilistan sonra pil iznini bir kez kendiliginden sorar; sonrasi Ayarlar'da ve ana ekranda durur. */
    private fun askBatteryOnce(prefs: Prefs) {
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.RESUMED) {
                XrState.flow.map { it.phase == Phase.On }.distinctUntilChanged().collectLatest { on ->
                    if (!on || prefs.batteryAsked || Background.unrestricted(this@MainActivity)) return@collectLatest
                    delay(1_800) // once "Erisim acik" gorulsun
                    prefs.batteryAsked = true
                    Background.request(this@MainActivity)
                }
            }
        }
    }

    /** Durum/gezinme cubugu rengi ve simge rengi (acik temada koyu simgeler). */
    @Suppress("DEPRECATION")
    private fun applySystemBars(p: Palette) {
        val argb = p.bg.toArgb()
        window.decorView.setBackgroundColor(argb)
        window.statusBarColor = if (Build.VERSION.SDK_INT >= 23 || p.dark) argb else 0xFF000000.toInt() // Android 5: koyu simge yok
        window.navigationBarColor = if (Build.VERSION.SDK_INT >= 26 || p.dark) argb else 0xFF000000.toInt()
        val c = WindowCompat.getInsetsController(window, window.decorView)
        c.isAppearanceLightStatusBars = !p.dark
        c.isAppearanceLightNavigationBars = !p.dark
    }

    private fun handleAutostart(i: Intent?) {
        if (i?.getBooleanExtra(EXTRA_AUTOSTART, false) != true) return
        i.removeExtra(EXTRA_AUTOSTART)
        if (!XrState.state.value.engaged) toggle()
    }

    /** Android 13+: sistemin "hizli ayarlara ekle" penceresini acar. Eskilerde elle ekleme tarifi gosterilir. */
    private fun addTile(done: (String) -> Unit) {
        val manual = "Bildirim panelini iki kez aşağı çek, kalem simgesine dokun, XR Net'i yukarı sürükle."
        val sbm = if (Build.VERSION.SDK_INT >= 33) getSystemService(StatusBarManager::class.java) else null
        if (Build.VERSION.SDK_INT < 33 || sbm == null) { done(manual); return }
        sbm.requestAddTileService(
            ComponentName(this, XrTileService::class.java), "XR Net",
            Icon.createWithResource(this, R.drawable.ic_stat), mainExecutor,
        ) { r ->
            when (r) {
                StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED, StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED -> {
                    Prefs(this).tileAdded = true
                    Device.refresh(this)
                }
                StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_NOT_ADDED -> {}
                else -> done(manual)
            }
        }
    }

    private fun toggle() {
        if (XrState.state.value.engaged) { XrVpnService.stop(this); return }
        if (Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) notifPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        XrState.set { UiState(phase = Phase.Working, title = "Bağlanıyor", sub = "Hazırlanıyor") }
        val i = VpnService.prepare(this)
        if (i != null) vpnPermission.launch(i) else XrVpnService.start(this)
    }

    companion object { const val EXTRA_AUTOSTART = "autostart" }
}

private val TABS = listOf("Bağlantı", "Hız", "Ayarlar", "Günlük")

@Composable
private fun App(actions: Actions, theme: String, onTheme: (String) -> Unit) {
    var tab by rememberSaveable { mutableStateOf(0) }
    Column(Modifier.fillMaxSize().background(C.bg).statusBarsPadding().navigationBarsPadding().imePadding()) {
        AnimatedContent(
            tab, Modifier.weight(1f).fillMaxWidth(),
            transitionSpec = {
                val dir = if (targetState > initialState) 1 else -1
                (slideInHorizontally(tween(280)) { dir * it / 10 } + fadeIn(tween(220, 40))) togetherWith
                    (slideOutHorizontally(tween(200)) { -dir * it / 14 } + fadeOut(tween(120)))
            },
            label = "tab",
        ) { t ->
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
                val frame = Modifier.widthIn(max = 560.dp).fillMaxWidth().padding(horizontal = 22.dp)
                if (t == 3) LogScreen(frame.padding(top = 26.dp))
                else Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()), horizontalAlignment = Alignment.CenterHorizontally) {
                    Box(Modifier.padding(top = 26.dp, bottom = 36.dp), contentAlignment = Alignment.TopCenter) {
                        when (t) {
                            0 -> AccessScreen(actions, frame)
                            1 -> Box(frame) { SpeedScreen() }
                            else -> Box(frame) { SettingsScreen(actions, theme, onTheme) }
                        }
                    }
                }
            }
        }
        Tabs(TABS, tab) { tab = it }
    }
}
