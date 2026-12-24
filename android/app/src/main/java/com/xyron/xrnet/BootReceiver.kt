package com.xyron.xrnet

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.net.VpnService

/** Telefon acilinca (ayar aciksa) ve uygulama guncellenince (acik birakildiysa) erisimi geri acar. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val prefs = Prefs(context)
        val resume = when (intent.action) {
            Intent.ACTION_BOOT_COMPLETED -> prefs.startOnBoot
            Intent.ACTION_MY_PACKAGE_REPLACED -> prefs.wantOn
            else -> false
        }
        XrState.init(context)
        if (intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) Updater.installed(context)
        if (!resume) return
        try {
            if (VpnService.prepare(context) == null) XrVpnService.start(context)
        } catch (e: Exception) { // arka plandan baslatma engeli: kullanici uygulamadan acar
            XrState.log("Kendiliğinden açılamadı: ${e.javaClass.simpleName}")
        }
    }
}
