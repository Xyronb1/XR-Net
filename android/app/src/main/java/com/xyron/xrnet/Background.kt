package com.xyron.xrnet

import android.annotation.SuppressLint
import android.app.ActivityManager
import android.app.AppOpsManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.os.Process
import android.provider.Settings
import androidx.annotation.RequiresApi
import com.xyron.xrnet.core.Vendor
import com.xyron.xrnet.core.VendorStep

/** Arka planda kapanmama: pil optimizasyonu muafiyeti, arka plan kisitlamasi ve ureticilerin kendi ayarlari ([Vendor]). */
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
        open(ctx, infoIntent(ctx))

    private fun open(ctx: Context, i: Intent): Boolean = try {
        ctx.startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        true
    } catch (_: Exception) {
        false
    }

    // ---------------------------------------------------------------- ureticinin kendi kisitlamalari

    val xiaomi: Boolean get() = Vendor.isXiaomi(Build.MANUFACTURER, Build.BRAND)

    val steps: List<VendorStep> by lazy { Vendor.steps(Build.MANUFACTURER, Build.BRAND) }

    /** Izin acik mi; telefon soylemiyorsa null. Simdilik sadece Xiaomi'nin otomatik baslatmasi okunabiliyor. */
    fun granted(ctx: Context, step: VendorStep): Boolean? =
        if (step.id == Vendor.AUTOSTART && xiaomi) miuiAutostart(ctx) else null

    /** Ayarin kendi sayfasi; bu telefonda yoksa null ([infoIntent]'e dusulur). */
    fun pageIntent(ctx: Context, step: VendorStep): Intent? = step.pages.firstNotNullOfOrNull { page ->
        val i = if (page.cls != null) Intent().setComponent(ComponentName(page.pkg, page.cls)) else Intent(page.action).setPackage(page.pkg)
        page.list?.let { i.putExtra("activity_type", it) }
        if (page.own) i.putExtra("package_name", ctx.packageName).putExtra("package_label", ctx.getString(R.string.app_name))
        // Bazi surumlerde sayfa var ama disariya kapali: acmaya calismak hata verir
        val a = try { ctx.packageManager.resolveActivity(i, 0)?.activityInfo } catch (_: Exception) { null }
        i.takeIf { a != null && a.exported && (a.permission == null || ctx.checkCallingOrSelfPermission(a.permission) == PackageManager.PERMISSION_GRANTED) }
    }

    fun infoIntent(ctx: Context) = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", ctx.packageName, null))

    /** MIUI/HyperOS otomatik baslatma izni (sisteme eklenmis 10008 numarali islem). Beklenmeyen cevapta null. */
    private fun miuiAutostart(ctx: Context): Boolean? {
        val mode = try {
            val ops = ctx.getSystemService(Context.APP_OPS_SERVICE) as AppOpsManager
            AppOpsManager::class.java.getMethod("checkOpNoThrow", Int::class.javaPrimitiveType, Int::class.javaPrimitiveType, String::class.java)
                .invoke(ops, OP_AUTO_START, Process.myUid(), ctx.packageName) as Int
        } catch (_: Exception) {
            null
        }
        return when (mode) { AppOpsManager.MODE_ALLOWED -> true; AppOpsManager.MODE_IGNORED -> false; else -> null }
    }

    private const val OP_AUTO_START = 10008
}
