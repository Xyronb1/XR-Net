package com.xyron.xrnet

import android.annotation.SuppressLint
import android.app.ActivityManager
import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.net.VpnService
import android.os.Build
import android.os.SystemClock

/**
 * Telefon XR Net'i kullanici istemeden kapatirsa geri acar. Bazi ureticiler "son uygulamalar"dan silinen uygulamanin
 * surecini oldurur; VPN de onunla gider. Uc onlem: acikken kart orada gorunmez ([syncRecents]), silinme aninda ve
 * 15 dakikada bir calisan alarm eksigi gorup yeniden baslatir, uygulama acilinca da kaldigi yerden surer.
 */
class Guard : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        XrState.init(context)
        Updater.init(context)
        if (Prefs(context).wantOn) resume(context, "Telefon XR Net'i kapatmıştı, geri açılıyor") else stop(context)
    }

    companion object {
        private const val SOON_MS = 1_500L

        /** Erisim acikken duzenli yoklama. Telefon uyurken uyandirmaz, uyaninca bakar. */
        fun watch(ctx: Context) {
            val every = AlarmManager.INTERVAL_FIFTEEN_MINUTES
            alarms(ctx).setInexactRepeating(AlarmManager.ELAPSED_REALTIME, SystemClock.elapsedRealtime() + every, every, pending(ctx, 10))
        }

        fun stop(ctx: Context) {
            alarms(ctx).cancel(pending(ctx, 10))
            alarms(ctx).cancel(pending(ctx, 11))
        }

        /** Uygulama son uygulamalardan silindi: surec birazdan oldurulebilir, hemen sonrasina yoklama birak. */
        @SuppressLint("MissingPermission") // tam zamanli alarm sadece sistem izin veriyorsa kurulur
        fun soon(ctx: Context) {
            val at = SystemClock.elapsedRealtime() + SOON_MS
            val am = alarms(ctx)
            try {
                // Pil izni olan uygulama tam zamanli alarm kurabilir; izin yoksa sistem biraz geciktirir
                if (Build.VERSION.SDK_INT >= 31 && !am.canScheduleExactAlarms()) am.setAndAllowWhileIdle(AlarmManager.ELAPSED_REALTIME_WAKEUP, at, pending(ctx, 11))
                else if (Build.VERSION.SDK_INT >= 23) am.setExactAndAllowWhileIdle(AlarmManager.ELAPSED_REALTIME_WAKEUP, at, pending(ctx, 11))
                else am.setExact(AlarmManager.ELAPSED_REALTIME_WAKEUP, at, pending(ctx, 11))
            } catch (e: SecurityException) {
                XrState.log("Yoklama kurulamadı: ${e.javaClass.simpleName}")
            }
        }

        /** Acik birakilmis ama calismiyorsa baslatir. Baska VPN acildiysa ya da zorunlu guncelleme varsa karismaz. */
        fun resume(ctx: Context, why: String) {
            val s = XrState.state.value
            if (!Prefs(ctx).wantOn || s.engaged || s.phase != Phase.Off || Updater.mayBlock()) return
            try {
                if (VpnService.prepare(ctx) != null) { stop(ctx); return }
                XrState.log(why)
                XrVpnService.start(ctx)
            } catch (e: Exception) { // arka plandan baslatma engeli: kullanici haberdar olsun
                XrState.log("Kendiliğinden açılamadı: ${e.javaClass.simpleName}")
                XrVpnService.alert(ctx, "Telefon XR Net'i kapattı.")
            }
        }

        /** Erisim acikken kart son uygulamalarda gorunmez: "hepsini temizle" silinecek XR Net bulamaz. Kapaninca geri gelir. */
        fun syncRecents(ctx: Context) {
            val hide = XrState.state.value.engaged && Prefs(ctx).hideRecents
            try {
                for (task in (ctx.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager).appTasks) task.setExcludeFromRecents(hide)
            } catch (e: Exception) {
                XrState.log("Son uygulamalar ayarlanamadı: ${e.javaClass.simpleName}")
            }
        }

        private fun alarms(ctx: Context) = ctx.getSystemService(Context.ALARM_SERVICE) as AlarmManager

        private fun pending(ctx: Context, id: Int) = PendingIntent.getBroadcast(
            ctx, id, Intent(ctx, Guard::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0),
        )
    }
}
