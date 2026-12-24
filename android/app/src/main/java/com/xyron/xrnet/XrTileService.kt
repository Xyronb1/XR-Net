package com.xyron.xrnet

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.Intent
import android.net.VpnService
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import androidx.annotation.RequiresApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch

/**
 * Bildirim panelindeki hizli ayarlar dugmesi (ucak modu gibi): tek dokunusla DPI ac/kapat.
 * VPN izni daha once verilmediyse ya da Android arka plandan baslatmaya izin vermezse uygulamayi acip orada baslatir.
 */
@RequiresApi(24)
class XrTileService : TileService() {
    private var watching: Job? = null

    override fun onCreate() {
        super.onCreate()
        XrState.init(this)
    }

    override fun onTileAdded() {
        super.onTileAdded()
        Prefs(this).tileAdded = true
    }

    override fun onTileRemoved() {
        super.onTileRemoved()
        Prefs(this).tileAdded = false
    }

    override fun onStartListening() {
        super.onStartListening()
        Prefs(this).tileAdded = true
        // Panel acikken durum degisirse dugme de degissin; sistem acik panelde yeniden sormaz
        watching?.cancel()
        // Sayaclar saniyede bir degisir; dugme sadece gorunen durum degisince yenilenir
        watching = MainScope().launch { XrState.state.map { Triple(it.active, it.phase, it.engaged) }.distinctUntilChanged().collect { render() } }
    }

    override fun onStopListening() {
        watching?.cancel()
        watching = null
        super.onStopListening()
    }

    override fun onDestroy() {
        watching?.cancel()
        super.onDestroy()
    }

    override fun onClick() {
        super.onClick()
        val s = XrState.state.value
        if (s.engaged) {
            try { XrVpnService.stop(this) } catch (_: Exception) { openApp(autostart = false) }
            return
        }
        if (VpnService.prepare(this) != null) { openApp(autostart = true); return }
        try {
            XrState.set { UiState(phase = Phase.Working, title = "Bağlanıyor", sub = "Hazırlanıyor") }
            XrVpnService.start(this)
        } catch (_: Exception) {
            // Android 12+ bazen arka plandan on plan servisi baslatmayi engeller: uygulama uzerinden ac
            openApp(autostart = true)
        }
    }

    private fun render() {
        val t = qsTile ?: return
        val s = XrState.state.value
        t.state = if (s.engaged) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
        t.label = "XR Net"
        val sub = when {
            s.active && s.phase == Phase.On -> "Açık"
            s.active && s.phase == Phase.Error -> "İnternet yok"
            s.engaged -> "Bağlanıyor"
            else -> "Kapalı"
        }
        if (Build.VERSION.SDK_INT >= 29) t.subtitle = sub
        t.contentDescription = "XR Net"
        if (Build.VERSION.SDK_INT >= 30) t.stateDescription = sub else t.contentDescription = "XR Net: $sub"
        t.updateTile()
    }

    @SuppressLint("StartActivityAndCollapseDeprecated")
    private fun openApp(autostart: Boolean) {
        val i = Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            .putExtra(MainActivity.EXTRA_AUTOSTART, autostart)
        if (Build.VERSION.SDK_INT >= 34) {
            startActivityAndCollapse(PendingIntent.getActivity(this, 10, i, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
        } else {
            @Suppress("DEPRECATION")
            startActivityAndCollapse(i)
        }
    }
}
