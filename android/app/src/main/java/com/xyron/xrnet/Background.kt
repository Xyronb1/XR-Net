package com.xyron.xrnet

import android.annotation.SuppressLint
import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.annotation.RequiresApi

/** Arka planda kapanmama: pil optimizasyonu muafiyeti ve arka plan kisitlamasi. */
object Background {
    /** Pil optimizasyonundan muaf mi (Android 6 oncesinde boyle bir kisitlama yok). */
    fun unrestricted(ctx: Context): Boolean {
        if (Build.VERSION.SDK_INT < 23) return true
        val pm = ctx.getSystemService(Context.POWER_SERVICE) as PowerManager
        return pm.isIgnoringBatteryOptimizations(ctx.packageName)
    }

    /** Kullanici ya da uretici uygulamayi "kisitli" yaptiysa sistem servisi istedigi an durdurur. */
    fun restricted(ctx: Context): Boolean =
        Build.VERSION.SDK_INT >= 28 && (ctx.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager).isBackgroundRestricted

    @RequiresApi(23)
    @SuppressLint("BatteryLife") // Magaza disi dagitim; surekli calisan VPN bu iznin asil kullanim yeri
    fun requestIntent(ctx: Context) =
        Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.fromParts("package", ctx.packageName, null))

    /** Sistemin tek dokunusluk izin penceresi; acilamazsa pil listesi, o da yoksa uygulama bilgisi. */
    fun request(ctx: Context) {
        if (Build.VERSION.SDK_INT < 23) return
        open(ctx, requestIntent(ctx)) ||
            open(ctx, Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) || openAppInfo(ctx)
    }

    fun openAppInfo(ctx: Context): Boolean =
        open(ctx, Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", ctx.packageName, null)))

    private fun open(ctx: Context, i: Intent): Boolean = try {
        ctx.startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        true
    } catch (_: Exception) {
        false
    }

    /** Izne ragmen uygulama uyutan ureticiler icin elle yapilacak ek ayar; digerlerinde null. */
    fun vendorTip(): String? = when (Build.MANUFACTURER.lowercase()) {
        "samsung" -> "Samsung: Uygulama bilgisi > Pil bölümünde “Kısıtlanmamış” seç."
        "xiaomi", "redmi", "poco" -> "Xiaomi: Uygulama bilgisi'nde “Otomatik başlatma”yı aç, pil tasarrufunu “Kısıtlama yok” yap."
        "huawei", "honor" -> "Huawei/Honor: Pil > Uygulama başlatma'da XR Net'i elle yönet, üç seçeneği de aç."
        "oppo", "realme", "oneplus", "vivo" -> "Uygulama bilgisi > Pil kullanımı'nda arka plan etkinliğine izin ver."
        else -> null
    }
}
