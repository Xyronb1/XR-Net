package com.xyron.xrnet

import android.app.Activity
import android.content.Intent
import android.net.VpnService
import android.os.Bundle

/**
 * Widget ve uygulama kisayolunun dokunusu: ekran acmadan erisimi acar ya da kapatir. Yayin alicisi yerine etkinlik
 * kullanilir; Android 12+ arka plandan servis baslatmayi engeller, on plandaki etkinlige her zaman izin verir.
 */
class ToggleActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        XrState.init(this)
        try {
            when {
                XrState.state.value.engaged -> XrVpnService.stop(this)
                VpnService.prepare(this) != null -> openApp()
                else -> {
                    XrState.set { UiState(phase = Phase.Working, title = "Bağlanıyor", sub = "Hazırlanıyor") }
                    XrVpnService.start(this)
                }
            }
        } catch (_: Exception) {
            openApp()
        }
        finish()
    }

    /** VPN izni yok: izin penceresini uygulama acar, onaylaninca kendisi baslatir. */
    private fun openApp() = startActivity(
        Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK).putExtra(MainActivity.EXTRA_AUTOSTART, true),
    )
}
