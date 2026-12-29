package com.xyron.xrnet

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.net.Uri
import android.os.Build
import android.os.SystemClock
import android.provider.Settings
import androidx.annotation.RequiresApi
import androidx.core.content.IntentCompat
import androidx.core.content.pm.PackageInfoCompat
import com.xyron.xrnet.core.ExtraRoots
import com.xyron.xrnet.core.UpdateException
import com.xyron.xrnet.core.UpdateInfo
import com.xyron.xrnet.core.UpdateManifest
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.io.OutputStream
import java.net.HttpURLConnection
import java.net.URL
import javax.net.ssl.HttpsURLConnection
import kotlin.concurrent.thread

/** Permission: "bilinmeyen kaynak" izni bekleniyor. Confirm: sistemin kurulum penceresi onay bekliyor. */
enum class UpdateStep { None, Available, Downloading, Permission, Installing, Confirm, Failed }

data class UpdateState(
    val step: UpdateStep = UpdateStep.None,
    val info: UpdateInfo? = null,
    val progress: Float = 0f,
    val error: String? = null,
    /** Guncelleme zorunlu: kurulana kadar erisim acilmaz. */
    val locked: Boolean = false,
    /** Guncelleme ekrani acik mi. */
    val open: Boolean = false,
    /** Bundan sonra ertelenebilecek guncelleme sayisi. */
    val left: Int = UpdateInfo.MAX_LATER,
)

/**
 * GitHub'daki yeni surumu bulur, arka planda indirir ve sistemin paket kurucusuna verir. Android 12+ uygulamanin kendini
 * guncellemesinde soru sormaz; eskilerde sistemin tek onay penceresi cikar.
 */
object Updater {
    private const val BASE_URL = "https://github.com/Xyronb1/XR-Net/releases/"
    private const val FIRST_CHECK_MS = 8_000
    private const val CHECK_MS = 20_000
    private const val EVERY_MS = 3_600_000L
    /** Kilitliyken daha sik bakilir: duzeltilmis surum hemen gorulsun. */
    private const val LOCKED_EVERY_MS = 600_000L
    /** Ertelenen surum, uygulama hic kapanmasa da bu kadar sonra yeniden hatirlatilir. */
    private const val REMIND_MS = 6 * 3_600_000L
    private const val DOWNLOAD_MS = 10 * 60_000
    private const val DOWNLOAD_TRIES = 3
    /** Yeni surum uygulama one geldikten sonra bu kadar icinde bulunursa uyari cikar; gec kalirsa araya girmez. */
    private const val ASK_WITHIN_MS = 60_000L
    private const val CHANNEL = "update"
    private const val NOTIF_ID = 3

    private val flow = MutableStateFlow(UpdateState())
    val state: StateFlow<UpdateState> get() = flow

    @SuppressLint("StaticFieldLeak") // uygulama baglami
    private lateinit var app: Context
    private lateinit var prefs: Prefs
    private var current = 0L
    @Volatile private var checked = false
    @Volatile private var visible = false
    private var shownAt = 0L
    private var askedFor = 0L
    private var askedAt = 0L
    private var toldFor = 0L
    private var confirm: Intent? = null

    @Synchronized
    fun init(ctx: Context) {
        if (::app.isInitialized) return
        app = ctx.applicationContext
        prefs = Prefs(app)
        current = PackageInfoCompat.getLongVersionCode(app.packageManager.getPackageInfo(app.packageName, 0))
        thread(name = "xr-update", isDaemon = true) { watch() }
    }

    // ---------------------------------------------------------------- kontrol

    private fun watch() {
        var wait = 30_000L
        var ok = check(FIRST_CHECK_MS)
        while (true) {
            Thread.sleep(if (!ok) wait else if (flow.value.locked) LOCKED_EVERY_MS else EVERY_MS)
            if (!ok) wait = (wait * 2).coerceAtMost(900_000L)
            ok = check(CHECK_MS)
        }
    }

    /** GitHub'a bakar. Cevap dogrulandiysa true (yeni surum varsa durumda gorunur); ulasilamadiysa false. */
    private fun check(timeoutMs: Int): Boolean {
        if (busy()) return true
        val info = try {
            latest(timeoutMs)
        } catch (e: IOException) {
            XrState.log("Güncelleme kontrolü yapılamadı: ${e.message ?: e.javaClass.simpleName}")
            return false
        } catch (e: UpdateException) {
            XrState.log("Güncelleme kontrolü yapılamadı: ${e.message}")
            return false
        }
        found(info)
        checked = true
        return true
    }

    private fun latest(timeoutMs: Int): UpdateInfo {
        val t0 = SystemClock.elapsedRealtime()
        val json = text("latest/download/update.json", timeoutMs)
        val sig = text("latest/download/update.json.sig", (timeoutMs - (SystemClock.elapsedRealtime() - t0)).toInt().coerceAtLeast(1_000))
        return UpdateManifest.read(json, String(sig, Charsets.US_ASCII))
    }

    @Synchronized
    private fun found(info: UpdateInfo) {
        if (busy()) return
        val old = flow.value
        val must = info.code > current && info.forced(current)
        prefs.mustFrom = if (must) current else 0
        if (info.code <= current) {
            flow.value = UpdateState()
            File(app.cacheDir, "update").deleteRecursively()
            if (old.locked) reconnect() // zorunlu surum yayindan kaldirildi
            return
        }
        if (old.info?.code != info.code) XrState.log("Yeni sürüm var: ${info.version}")
        // Ayni surum izin ya da onay bekliyorsa ya da kurulamadiysa ekran oldugu yerde kalir; daha yenisi ciktiysa bastan baslar
        val step = if (old.info?.code == info.code) old.step else UpdateStep.Available
        if (step == UpdateStep.Available) confirm = null
        flow.update {
            it.copy(
                step = step, info = info, left = info.left(current),
                locked = must, open = must || it.open && !it.locked,
            )
        }
        if (must && !old.locked) {
            XrState.log("Güncelleme zorunlu: ${info.version} kurulana kadar erişim kapalı")
            if (XrState.state.value.engaged) XrVpnService.lock(app)
        } else if (!must && old.locked) reconnect()
        ask()
        if (!visible && toldFor != info.code) {
            toldFor = info.code
            notify("XR Net ${info.version} çıktı", if (must) "Güncellemeden erişim açılmayacak. Güncellemek için dokun." else "Güncellemek için dokun.")
        }
    }

    private fun busy() = flow.value.step.let { it == UpdateStep.Downloading || it == UpdateStep.Installing }

    /** Kilit yuzunden kapanan erisimi geri acar. */
    private fun reconnect() {
        if (!prefs.wantOn) return
        try {
            if (android.net.VpnService.prepare(app) == null) XrVpnService.start(app)
        } catch (e: Exception) { // arka plandan baslatma engeli
            XrState.log("Kendiliğinden açılamadı: ${e.javaClass.simpleName}")
        }
    }

    // ---------------------------------------------------------------- uyari ve kilit

    /** Uygulama one geldi. */
    fun shown() {
        visible = true
        shownAt = SystemClock.elapsedRealtime()
        ask()
    }

    fun hidden() { visible = false }

    /** Ertelenebilen surumun uyarisi: her surum icin acilista bir kez, uygulama acik kaldiysa [REMIND_MS] sonra yeniden. */
    @Synchronized
    private fun ask() {
        val s = flow.value
        val code = s.info?.code ?: return
        val now = SystemClock.elapsedRealtime()
        if (s.step != UpdateStep.Available || s.locked || !visible || now - shownAt > ASK_WITHIN_MS) return
        if (askedFor == code && now - askedAt < REMIND_MS) return
        askedFor = code
        askedAt = now
        flow.update { it.copy(open = true) }
    }

    /**
     * Erisim acilmadan once sorulur; true ise acilmaz. Zorunlu guncelleme bekliyorsa once GitHub'a bakilir; ulasilamazsa
     * indirme de olamayacagi icin engel olmaz. Arka plan is parcacigindan cagrilir.
     */
    fun blocks(): Boolean {
        if (!flow.value.locked && prefs.mustFrom == current && !checked) check(FIRST_CHECK_MS)
        return flow.value.locked
    }

    /** Zorunlu guncelleme bekliyor olabilir mi; [blocks]'tan farki internete cikmaz. */
    fun mayBlock(): Boolean = flow.value.locked || prefs.mustFrom == current

    fun open() = flow.update { it.copy(open = true) }

    /** Surumun GitHub sayfasini tarayicida acar; sadece kullanici dokununca. */
    fun openPage(ctx: Context, info: UpdateInfo) = openUrl(ctx, BASE_URL + "tag/" + info.tag)

    /** "Destek": projenin GitHub sayfasi. */
    fun openHome(ctx: Context) = openUrl(ctx, "https://github.com/Xyronb1/XR-Net")

    private fun openUrl(ctx: Context, url: String) {
        try {
            ctx.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (e: Exception) { // tarayici yok
            XrState.log("Sayfa açılamadı: ${e.javaClass.simpleName}")
        }
    }

    fun close() = flow.update { if (it.locked) it else it.copy(open = false) }

    // ---------------------------------------------------------------- indirme ve kurulum

    /** Guncelle / Tekrar dene / Izin ver / Kur dugmesi. */
    fun install(ctx: Context) {
        when (flow.value.step) {
            UpdateStep.Permission -> requestPermission(ctx)
            UpdateStep.Confirm -> confirm?.let { launchConfirm(ctx, it) }
            UpdateStep.Available, UpdateStep.Failed -> {
                val known = synchronized(this) {
                    val info = flow.value.info
                    if (busy() || info == null) return
                    flow.update { it.copy(step = UpdateStep.Downloading, progress = 0f, error = null) }
                    info
                }
                if (!allowed()) requestPermission(ctx) // indirme bu sirada baslar
                thread(name = "xr-download", isDaemon = true) {
                    guarded {
                        // Uyari beklerken daha yenisi cikmis olabilir; ulasilamazsa bilinen surum indirilir
                        val info = try { latest(CHECK_MS) } catch (_: IOException) { known }
                        if (info.code <= current) { // yayindan kaldirilmis: kilit varsa acilir
                            flow.update { it.copy(step = UpdateStep.Available) }
                            found(info)
                            return@guarded
                        }
                        flow.update { it.copy(info = info) }
                        val apk = download(info)
                        if (allowed()) commit(apk, info) else flow.update { it.copy(step = UpdateStep.Permission) }
                    }
                }
            }
            else -> {}
        }
    }

    /** Ekrana donuldu: beklenen izin verildiyse kurulum surer. */
    fun resumed(ctx: Context) {
        val s = flow.value
        if (s.step == UpdateStep.Permission && allowed()) synchronized(this) {
            if (flow.value.step != UpdateStep.Permission || s.info == null) return
            flow.update { it.copy(step = UpdateStep.Installing) }
            thread(name = "xr-install", isDaemon = true) { guarded { commit(apkFile(s.info), s.info) } }
        } else if (s.step == UpdateStep.Confirm && !confirmShown) confirm?.let { launchConfirm(ctx, it) }
    }

    private fun guarded(work: () -> Unit) {
        try {
            work()
        } catch (e: UpdateException) {
            giveUp(e.message ?: "Kurulamadı")
        } catch (e: IOException) {
            XrState.log("İndirme hatası: ${e.message ?: e.javaClass.simpleName}")
            giveUp("İndirilemedi. İnternetini kontrol edip tekrar dene.")
        } catch (e: Exception) {
            giveUp("Kurulum başlatılamadı: ${e.message ?: e.javaClass.simpleName}")
        }
    }

    private fun giveUp(reason: String) {
        XrState.log("Güncellenemedi: $reason")
        flow.update { it.copy(step = UpdateStep.Failed, error = reason) }
    }

    private fun apkFile(info: UpdateInfo) = File(File(app.cacheDir, "update"), "XRNet-${info.code}.apk")

    private fun download(info: UpdateInfo): File {
        val apk = apkFile(info)
        if (UpdateManifest.matches(apk, info)) return apk
        apk.parentFile?.run { deleteRecursively(); mkdirs() }
        val part = File(apk.path + ".part")
        for (attempt in 1..DOWNLOAD_TRIES) {
            try {
                part.outputStream().use { out ->
                    fetch("download/${info.tag}/${info.file}", DOWNLOAD_MS, info.size, out) { done ->
                        flow.update { it.copy(progress = done.toFloat() / info.size) }
                    }
                }
                if (part.length() != info.size) throw IOException("dosya eksik geldi")
                break
            } catch (e: IOException) {
                if (attempt == DOWNLOAD_TRIES) throw e
                XrState.log("İndirme yarıda kaldı (${e.message}), yeniden deneniyor")
                Thread.sleep(1_500L * attempt)
            }
        }
        if (!UpdateManifest.matches(part, info)) {
            part.delete()
            throw UpdateException("İnen dosya yayınlananla aynı değil, kurulmadı. Biraz sonra tekrar dene.")
        }
        if (!part.renameTo(apk)) throw IOException("dosya taşınamadı")
        XrState.log("Güncelleme indi ve doğrulandı: ${info.version}")
        return apk
    }

    /** Paketi sistem kurucusuna verir; sonuc [UpdateReceiver]'a gelir. Kurulum basarirsa sistem bu sureci kapatir. */
    private fun commit(apk: File, info: UpdateInfo) {
        flow.update { it.copy(step = UpdateStep.Installing) }
        val installer = app.packageManager.packageInstaller
        // Yarida kalmis eski oturumlar yer kaplamasin
        for (old in installer.mySessions) try { installer.abandonSession(old.sessionId) } catch (_: Exception) {}
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        params.setAppPackageName(app.packageName)
        params.setSize(info.size)
        if (Build.VERSION.SDK_INT >= 31) params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
        val id = installer.createSession(params)
        installer.openSession(id).use { session ->
            session.openWrite("base.apk", 0, info.size).use { out ->
                apk.inputStream().use { it.copyTo(out) }
                session.fsync(out)
            }
            // Sistem sonucu bu niyete ekler, o yuzden degistirilebilir olmali; alici acikca belli ve disariya kapali
            val flags = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0)
            val result = PendingIntent.getBroadcast(app, id, Intent(app, UpdateReceiver::class.java), flags)
            prefs.reopen = visible
            session.commit(result.intentSender)
        }
        XrState.log("${info.version} kuruluyor")
    }

    @Volatile private var confirmShown = false

    internal fun result(i: Intent) {
        when (val status = i.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                val ask = IntentCompat.getParcelableExtra(i, Intent.EXTRA_INTENT, Intent::class.java) ?: return
                confirm = ask
                confirmShown = false
                flow.update { it.copy(step = UpdateStep.Confirm, open = true) }
                if (visible) launchConfirm(app, ask) else notify("Kurulum onayını bekliyor", "Güncellemeyi bitirmek için dokun.")
            }
            PackageInstaller.STATUS_SUCCESS -> {} // surec zaten yenileniyor; devami BootReceiver'da
            PackageInstaller.STATUS_FAILURE_ABORTED -> { // kullanici vazgecti: kilitliyse kilit surer
                confirm = null
                flow.update { it.copy(step = UpdateStep.Available) }
                XrState.log("Kurulum onaylanmadı")
            }
            else -> {
                XrState.log("Kurucu: $status ${i.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: ""}")
                giveUp(
                    when (status) {
                        PackageInstaller.STATUS_FAILURE_STORAGE -> "Telefonda yer kalmamış. Yer açıp tekrar dene."
                        PackageInstaller.STATUS_FAILURE_BLOCKED -> "Telefon kurulumu engelledi."
                        PackageInstaller.STATUS_FAILURE_CONFLICT -> "Yüklü uygulamayla çakıştı, kurulmadı."
                        else -> "Kurulum tamamlanamadı. Tekrar dene."
                    },
                )
            }
        }
    }

    private fun launchConfirm(ctx: Context, i: Intent) {
        try {
            ctx.startActivity(Intent(i).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            confirmShown = true
        } catch (e: Exception) {
            giveUp("Kurulum penceresi açılamadı: ${e.javaClass.simpleName}")
        }
    }

    /** Android 8+: her uygulama icin ayri "bilinmeyen kaynak" izni. Eskilerde sistemin kurulum penceresi sorar. */
    fun allowed() = Build.VERSION.SDK_INT < 26 || app.packageManager.canRequestPackageInstalls()

    @RequiresApi(26)
    fun permissionIntent() = Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.fromParts("package", app.packageName, null))

    private fun requestPermission(ctx: Context) {
        if (Build.VERSION.SDK_INT < 26) return
        try {
            ctx.startActivity(permissionIntent())
        } catch (_: Exception) {
            Background.openAppInfo(ctx)
        }
    }

    /** Guncellenen surumun ilk isi. Uygulama aciksa geri gelir; Android 10+ kendiliginden acilmaya izin vermez, bildirim gosterilir. */
    fun installed(ctx: Context) {
        init(ctx)
        File(app.cacheDir, "update").deleteRecursively()
        if (!prefs.reopen) return
        prefs.reopen = false
        if (Build.VERSION.SDK_INT < 29) try {
            app.startActivity(Intent(app, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            return
        } catch (_: Exception) {
        }
        notify("XR Net güncellendi", "Sürüm ${XrState.version(app)} kuruldu. Açmak için dokun.")
    }

    private fun notify(title: String, text: String) {
        val nm = app.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        if (Build.VERSION.SDK_INT >= 26) nm.createNotificationChannel(NotificationChannel(CHANNEL, "Güncelleme", NotificationManager.IMPORTANCE_DEFAULT))
        val flags = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0)
        val b = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(app, CHANNEL) else @Suppress("DEPRECATION") Notification.Builder(app)
        val n = b.setSmallIcon(R.drawable.ic_stat).setContentTitle(title).setContentText(text).setAutoCancel(true)
            .setContentIntent(PendingIntent.getActivity(app, 3, Intent(app, MainActivity::class.java), flags)).build()
        try { nm.notify(NOTIF_ID, n) } catch (_: Exception) {}
    }

    // ---------------------------------------------------------------- ag

    private fun text(path: String, timeoutMs: Int): ByteArray =
        ByteArrayOutputStream().also { fetch(path, timeoutMs, 1L shl 20, it) {} }.toByteArray()

    private val oldPhoneTls by lazy { ExtraRoots.factory(ExtraRoots.load(app.resources.openRawResource(R.raw.github_roots))) }

    private fun fetch(path: String, timeoutMs: Int, limit: Long, out: OutputStream, progress: (Long) -> Unit) {
        val t0 = SystemClock.elapsedRealtime()
        val c = URL(BASE_URL + path).openConnection() as HttpURLConnection
        c.connectTimeout = timeoutMs.coerceAtMost(20_000)
        c.readTimeout = timeoutMs.coerceAtMost(20_000)
        if (Build.VERSION.SDK_INT < 26 && c is HttpsURLConnection) c.sslSocketFactory = oldPhoneTls
        c.useCaches = false
        c.setRequestProperty("User-Agent", "XRNet")
        try {
            if (c.responseCode != 200) throw IOException("HTTP ${c.responseCode}")
            c.inputStream.use { s ->
                val buf = ByteArray(1 shl 15)
                var total = 0L
                var shown = 0L
                while (true) {
                    val n = s.read(buf)
                    if (n < 0) break
                    total += n
                    val at = SystemClock.elapsedRealtime()
                    if (total > limit) throw IOException("gelen dosya beklenenden büyük")
                    if (at - t0 > timeoutMs) throw IOException("zaman aşımı")
                    out.write(buf, 0, n)
                    if (at - shown > 80 || total == limit) { shown = at; progress(total) }
                }
            }
        } finally {
            c.disconnect()
        }
    }
}

/** Sistem kurucusunun cevabi (sadece kendi verdigimiz PendingIntent ile gelir). */
class UpdateReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        XrState.init(context)
        Updater.init(context)
        Updater.result(intent)
    }
}
