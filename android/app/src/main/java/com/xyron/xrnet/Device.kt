package com.xyron.xrnet

import android.content.Context
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue

/** Uygulama disinda degisebilen izin ve kisayol durumlari; ekrana her donuste [refresh] ile yenilenir. */
object Device {
    var unrestricted by mutableStateOf(true)
        private set
    var restricted by mutableStateOf(false)
        private set
    var tile by mutableStateOf(true)
        private set
    var widget by mutableStateOf(true)
        private set

    fun refresh(ctx: Context) {
        unrestricted = Background.unrestricted(ctx)
        restricted = Background.restricted(ctx)
        // Android 7 oncesinde hizli ayarlar dugmesi yok, onerme
        tile = android.os.Build.VERSION.SDK_INT < 24 || Prefs(ctx).tileAdded
        widget = XrWidget.placed(ctx)
    }
}
