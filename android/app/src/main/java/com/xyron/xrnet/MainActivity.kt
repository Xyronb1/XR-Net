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
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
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
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.unit.dp
import androidx.core.view.WindowCompat
import com.xyron.xrnet.ui.AccessScreen
import com.xyron.xrnet.ui.Actions
import com.xyron.xrnet.ui.C
import com.xyron.xrnet.ui.LogScreen
import com.xyron.xrnet.ui.SettingsScreen
import com.xyron.xrnet.ui.SpeedScreen
import com.xyron.xrnet.ui.Tabs
import com.xyron.xrnet.ui.UpdateButton
import com.xyron.xrnet.ui.UpdateScreen
import com.xyron.xrnet.ui.XrTheme

class MainActivity : ComponentActivity() {
    /** Acilista sirayla istenen izinlerden biri ekranda; ekran donse de unutulmaz. */
    private var asking = false
    private var startAfterVpn = false
    private val vpnPermission = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        val start = startAfterVpn
        startAfterVpn = false
        if (r.resultCode == Activity.RESULT_OK) { if (start) XrVpnService.start(this) }
        else if (start) XrState.set { UiState(phase = Phase.Error, title = "İzin verilmedi", sub = "XR Net çalışmak için VPN iznine ihtiyaç duyar.") }
        askNext()
    }
    private val notifPermission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { askNext() }
    private val settingsPage = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { askNext() }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        XrState.init(this)
        Updater.init(this)
        val actions = Actions(
            toggle = ::toggle,
            allowBackground = { if (Device.unrestricted) Background.openAppInfo(this) else Background.request(this) },
            appInfo = { Background.openAppInfo(this) },
            addTile = ::addTile,
            addWidget = { done -> if (!XrWidget.requestPin(this)) done("Ana ekranda boş yere uzun bas, Widget'lar içinden XR Net'i seç.") },
        )
        setContent {
            SideEffect { applySystemBars() }
            XrTheme { App(actions) }
        }
        // Hizli ayarlar ya da widget'tan "ac" ile gelindiyse (izin gerekiyordu) hemen baslat
        asking = savedInstanceState?.getBoolean(KEY_ASKING) == true
        startAfterVpn = savedInstanceState?.getBoolean(KEY_START) == true
        if (savedInstanceState == null) handleAutostart(intent)
        if (!asking) askNext()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putBoolean(KEY_ASKING, asking)
        outState.putBoolean(KEY_START, startAfterVpn)
    }

    override fun onResume() {
        super.onResume()
        Device.refresh(this)
        Updater.resumed(this)
    }

    override fun onStart() {
        super.onStart()
        Updater.shown()
    }

    override fun onStop() {
        super.onStop()
        Updater.hidden()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) Device.refresh(this) // sistem pencereleri (widget, dugme ekleme) ekrani durdurmadan kapanabilir
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleAutostart(intent)
    }

    /**
     * Calismak icin gereken izinleri acilista arka arkaya ister: bildirim, VPN, pil, kendini guncelleme. Verilen bir daha
     * sorulmaz, verilmeyen uygulamanin bir dahaki acilisinda yeniden sorulur. Istege bagli kisayollar ana ekranda durur.
     */
    private fun askNext() {
        asking = true
        for (step in Need.entries) if (asked.add(step) && ask(step)) return
        asking = false
        Device.refresh(this)
    }

    /** Izin eksikse sistemin penceresini acar ve true doner. */
    private fun ask(step: Need): Boolean = try {
        when (step) {
            Need.Notifications -> (Build.VERSION.SDK_INT >= 33 &&
                checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                .also { if (it) notifPermission.launch(Manifest.permission.POST_NOTIFICATIONS) }
            Need.Vpn -> VpnService.prepare(this)?.let { vpnPermission.launch(it); true } ?: false
            Need.Battery -> if (Build.VERSION.SDK_INT < 23 || Background.unrestricted(this)) false else {
                settingsPage.launch(Background.requestIntent(this))
                true
            }
            Need.Install -> if (Build.VERSION.SDK_INT < 26 || Updater.allowed()) false else {
                settingsPage.launch(Updater.permissionIntent())
                Toast.makeText(this, "XR Net kendini güncelleyebilsin: bu izni aç, sonra geri dön.", Toast.LENGTH_LONG).show()
                true
            }
        }
    } catch (e: Exception) { // bu telefonda o sayfa yok: siradaki izne gec
        XrState.log("İzin sayfası açılamadı ($step): ${e.javaClass.simpleName}")
        false
    }

    /** Durum/gezinme cubugu siyah, simgeleri beyaz. */
    @Suppress("DEPRECATION")
    private fun applySystemBars() {
        val argb = C.bg.toArgb()
        window.decorView.setBackgroundColor(argb)
        window.statusBarColor = argb
        window.navigationBarColor = argb
        val c = WindowCompat.getInsetsController(window, window.decorView)
        c.isAppearanceLightStatusBars = false
        c.isAppearanceLightNavigationBars = false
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
        XrState.set { UiState(phase = Phase.Working, title = "Bağlanıyor", sub = "Hazırlanıyor") }
        val i = VpnService.prepare(this)
        if (i == null) XrVpnService.start(this) else {
            asked.add(Need.Vpn)
            asking = true
            startAfterVpn = true
            vpnPermission.launch(i)
        }
    }

    private enum class Need { Notifications, Vpn, Battery, Install }

    companion object {
        const val EXTRA_AUTOSTART = "autostart"
        private const val KEY_ASKING = "asking"
        private const val KEY_START = "startAfterVpn"
        /** Bu surecte sorulanlar: ekran donunce ya da one gelince bastan sorulmasin. */
        private val asked = HashSet<Need>()
    }
}

private val TABS = listOf("Bağlantı", "Hız", "Ayarlar", "Günlük")

@Composable
private fun App(actions: Actions) {
    var tab by rememberSaveable { mutableStateOf(0) }
    val update by Updater.state.collectAsState()
    if (update.info != null && update.open) {
        BackHandler { if (!update.locked) Updater.close() }
        Box(Modifier.fillMaxSize().background(C.bg).statusBarsPadding().navigationBarsPadding().verticalScroll(rememberScrollState()), contentAlignment = Alignment.TopCenter) {
            UpdateScreen(update, Modifier.widthIn(max = 560.dp).fillMaxWidth().padding(start = 22.dp, end = 22.dp, top = 26.dp, bottom = 36.dp))
        }
        return
    }
    Column(Modifier.fillMaxSize().background(C.bg).statusBarsPadding().navigationBarsPadding().imePadding()) {
        if (update.info != null) UpdateButton(update, Modifier.align(Alignment.End).padding(end = 10.dp))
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
                            else -> Box(frame) { SettingsScreen(actions) }
                        }
                    }
                }
            }
        }
        Tabs(TABS, tab) { tab = it }
    }
}
