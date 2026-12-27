package com.xyron.xrnet

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.PowerManager
import android.os.SystemClock
import android.system.Os
import com.xyron.xrnet.core.Desync
import com.xyron.xrnet.core.Method
import com.xyron.xrnet.core.NetHooks
import com.xyron.xrnet.core.ProbeResult
import com.xyron.xrnet.core.Prober
import com.xyron.xrnet.core.SocksServer
import com.xyron.xrnet.core.TProxyService
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.net.DatagramSocket
import java.net.Socket
import java.security.SecureRandom
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLSession

enum class Phase { Off, Working, On, Error }

data class UiState(
    val phase: Phase = Phase.Off,
    val title: String = "Kapalı",
    val sub: String = "Engelli siteler açılmaz",
    val method: String? = null,
    val up: Long = 0,
    val down: Long = 0,
    val conns: Int = 0,
    /** Servis (tunel) calisiyor mu; hata durumunda da true olabilir. */
    val active: Boolean = false,
    /** Erisimin acildigi an (SystemClock.elapsedRealtime); kapaliysa 0. */
    val since: Long = 0,
) {
    /** Ac/kapat dugmesi "kapat" anlamina mi geliyor. */
    val engaged: Boolean get() = active || phase == Phase.Working
}

/** Uygulama genelinde durum ve gunluk (servis yazar, arayuz okur). */
object XrState {
    val state = MutableStateFlow(UiState())
    private val logLines = ArrayDeque<String>()
    val log = MutableStateFlow<List<String>>(emptyList())

    fun log(msg: String) {
        val line = SimpleDateFormat("HH:mm:ss", Locale.US).format(Date()) + "  " + msg
        synchronized(logLines) {
            logLines.addLast(line)
            while (logLines.size > 300) logLines.removeFirst()
            log.value = logLines.toList()
        }
    }

    @Volatile private var appCtx: Context? = null

    /** Hizli ayarlar dugmesini guncelleyebilmek icin uygulama baglamini tutar. */
    fun init(ctx: Context) { if (appCtx == null) appCtx = ctx.applicationContext }

    fun set(f: (UiState) -> UiState) {
        val old: UiState
        val new: UiState
        synchronized(this) {
            old = state.value
            new = f(old)
            state.value = new
        }
        if (old.active != new.active || old.phase != new.phase) appCtx?.let {
            refreshTile(it)
            XrWidget.refresh(it)
            Guard.syncRecents(it)
        }
    }

    /** Durum degisince sistemden hizli ayarlar dugmesini yeniden cizmesini ister (Android 7+). */
    private fun refreshTile(ctx: Context) {
        if (Build.VERSION.SDK_INT < 24) return
        try {
            android.service.quicksettings.TileService.requestListeningState(ctx, android.content.ComponentName(ctx, XrTileService::class.java))
        } catch (_: Exception) {
        }
    }
    val flow: StateFlow<UiState> get() = state

    /** Kurulu surum adi (build.gradle.kts'teki versionName). */
    fun version(ctx: Context): String = try { ctx.packageManager.getPackageInfo(ctx.packageName, 0).versionName } catch (_: Exception) { null } ?: "?"

    /** Gunlugun ilk satiri: sorun bildirirken surum ve cihaz hep yaninda olsun. */
    fun about(): String = "XR Net ${appCtx?.let(::version) ?: "?"} · ${Build.MANUFACTURER} ${Build.MODEL} · " +
        "Android ${Build.VERSION.RELEASE} (${Build.VERSION.SDK_INT}) · ${Build.SUPPORTED_ABIS.firstOrNull()}"
}

/** Ayarlar (SharedPreferences). */
class Prefs(ctx: Context) {
    private val p = ctx.getSharedPreferences("xrnet", Context.MODE_PRIVATE)
    var mode: String
        get() = p.getString("mode", "auto") ?: "auto"
        set(v) = p.edit().putString("mode", v).apply()
    var lastMethod: String?
        get() = p.getString("lastMethod", null)
        set(v) = p.edit().putString("lastMethod", v).apply()
    /** Kullanici en son acik mi birakti (guncelleme ve telefon acilisinda kaldigi yerden devam icin). */
    var wantOn: Boolean
        get() = p.getBoolean("wantOn", false)
        set(v) = p.edit().putBoolean("wantOn", v).apply()
    var startOnBoot: Boolean
        get() = p.getBoolean("startOnBoot", false)
        set(v) = p.edit().putBoolean("startOnBoot", v).apply()
    var tileAdded: Boolean
        get() = p.getBoolean("tileAdded", false)
        set(v) = p.edit().putBoolean("tileAdded", v).apply()
    /** Ana ekrandaki kisayol onerileri kullanici tarafindan kapatildi mi. */
    var tipsHidden: Boolean
        get() = p.getBoolean("tipsHidden", false)
        set(v) = p.edit().putBoolean("tipsHidden", v).apply()

    /** Erisim acikken kart son uygulamalarda gorunmesin ([Guard]). */
    var hideRecents: Boolean
        get() = p.getBoolean("hideRecents", true)
        set(v) = p.edit().putBoolean("hideRecents", v).apply()
    /** Ureticinin ek ayari ([com.xyron.xrnet.core.VendorStep]) acilista kac kez soruldu. */
    fun asks(step: String): Int = p.getInt("ask_$step", 0)
    fun asked(step: String) = p.edit().putInt("ask_$step", asks(step) + 1).apply()

    /** Son kontrolde guncelleme zorunluydu: deger, o sirada kurulu surum numarasi. */
    var mustFrom: Long
        get() = p.getLong("updMust", 0)
        set(v) = p.edit().putLong("updMust", v).apply()
    /** Guncelleme uygulama ekrandayken basladi: bitince geri acilsin. */
    var reopen: Boolean
        get() = p.getBoolean("updReopen", false)
        set(v) { p.edit().putBoolean("updReopen", v).commit() } // kurulum bu sureci hemen kapatir

    companion object { const val DEFAULT_TARGETS = "discord.com, roblox.com" }
}

/** Her hatta (ev Wi-Fi'i, mobil veri...) ogrenilen yontemler; o hatta donunce deneme yapmadan baslanir. */
private class LineMemory(ctx: Context) {
    private val p = ctx.getSharedPreferences("xrnet-lines", Context.MODE_PRIVATE)

    fun method(key: String): String? = p.getString("m:$key", null)
    fun sites(key: String): Set<String> = p.getStringSet("s:$key", null) ?: emptySet()

    fun save(key: String, method: String?, sites: Set<String>) {
        val e = p.edit()
        if (p.all.size > MAX_ENTRIES && !p.contains("s:$key")) e.clear()
        if (method != null) e.putString("m:$key", method)
        e.putStringSet("s:$key", sites).apply()
    }

    private companion object { const val MAX_ENTRIES = 40 }
}

/**
 * Yerel VPN (ByeDPI'in Android yapisi): telefonun trafigi VPN arayuzune gelir, hev-socks5-tunnel onu
 * 127.0.0.1'deki SOCKS sunucumuza tasir; biz de hedefe telefonun kendi TCP'siyle baglanip sadece ilk paketin
 * seklini degistiririz. Hicbir uzak sunucu yok.
 *
 * Interneti kesmeme kurallari:
 *  - VPN, proxy hattin internetini gercekten gecirdigi gorulmeden acilmaz.
 *  - Acilinca tunelin icinden bir site denenir; olmazsa baska kurulus bicimleri, onlar da olmazsa VPN kapanir.
 *  - Calisirken tunel bozulursa ayni sira tekrarlanir.
 */
class XrVpnService : VpnService() {
    @Volatile private var session: Session? = null
    @Volatile private var lastStartId = 0

    override fun onCreate() {
        super.onCreate()
        XrState.init(this)
        Updater.init(this)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        lastStartId = startId
        if (intent?.action == ACTION_STOP) {
            Prefs(this).wantOn = false
            shutdown("Erişim kapatıldı", byUser = true)
            return START_NOT_STICKY
        }
        if (intent?.action == ACTION_SHOW) { // Android 14+: kalici bildirim kaydirilip silinebiliyor, simgesi de gidiyor
            if (session == null) finish(startId) else try { goForeground(shownTitle, shownText) } catch (_: Exception) {}
            return if (session == null) START_NOT_STICKY else START_STICKY
        }
        if (intent == null && !Prefs(this).wantOn) { // surec olmus, sistem servisi geri getirmis; ama kullanici kapatmisti
            finish(startId)
            return START_NOT_STICKY
        }
        if (intent == null) XrState.log("Telefon XR Net'i kapatmıştı, sistem geri açtı")
        if (intent?.action == ACTION_LOCK) {
            shutdown(LOCKED, byUser = true)
            return START_NOT_STICKY
        }
        try {
            goForeground("DPI açılıyor…", "Hazırlanıyor")
        } catch (e: Exception) { // Android 12+: arka plandan baslatma engeli
            fail("Başlatılamadı", "Sistem arka planda açmaya izin vermedi, uygulamadan aç")
            postAlert("Telefon XR Net'i kapattı.")
            stopSelf(startId)
            return START_NOT_STICKY
        }
        cancelAlert()
        Guard.watch(this)
        // Ac/kapat isleri tek sirada ve ana is parcacigi disinda: hizli ac-kapa yarisi ve donma olmasin
        lifecycle.execute {
            if (session == null) {
                TProxyService.loadError?.let {
                    fail("Bu cihazda çalışmıyor", "Tünel kütüphanesi yüklenemedi: $it")
                    finish(startId)
                    return@execute
                }
                if (Updater.blocks()) {
                    fail("Güncelleme gerekiyor", LOCKED)
                    postAlert(LOCKED)
                    finish(startId)
                    return@execute
                }
                session = Session().also { it.start() }
            }
        }
        return START_STICKY
    }

    /** Kart son uygulamalardan silindi. Servis yasamaya devam eder, ama bazi telefonlar surecin tamamini oldurur. */
    override fun onTaskRemoved(rootIntent: Intent?) {
        if (Prefs(this).wantOn) Guard.soon(this)
        super.onTaskRemoved(rootIntent)
    }

    override fun onRevoke() = shutdown("Başka bir VPN açıldı, XR Net durdu")

    override fun onDestroy() {
        if (session != null) shutdown(null)
        super.onDestroy()
    }

    private fun shutdown(reason: String?, byUser: Boolean = false) {
        if (reason != null) Guard.stop(this) // null: servisi sistem kapatti, yoklama geri acsin
        val id = lastStartId
        session?.running = false
        lifecycle.execute {
            val s = session
            session = null
            s?.close()
            if (reason != null) {
                XrState.set {
                    if (byUser) UiState(sub = reason) else UiState(phase = Phase.Error, title = "XR Net kapandı", sub = reason)
                }
                if (s != null) XrState.log(reason)
            }
            XrState.set { it.copy(active = false) }
            // Kullanici kapatmadiysa haber ver; kendisi kapattiysa eski uyariyi temizle
            if (byUser) cancelAlert() else if (s != null && reason != null) postAlert(reason)
            finish(id)
            if (Tunnel.stuck) {
                // Motor durmadi: ayni surecte bir daha baslatilamaz. VPN zaten kapandi, temiz surecle devam edilsin.
                XrState.log("Tünel motoru takıldı, uygulama yeniden başlatılmalı")
                Thread.sleep(500)
                android.os.Process.killProcess(android.os.Process.myPid())
            }
        }
    }

    /** Servisi kapatir; bu arada yeni bir baslatma istegi geldiyse ([startId] eskidiyse) acik kalir. */
    private fun finish(startId: Int) {
        if (startId != lastStartId) return
        if (Build.VERSION.SDK_INT >= 24) stopForeground(STOP_FOREGROUND_REMOVE) else @Suppress("DEPRECATION") stopForeground(true)
        stopSelf(startId)
    }

    private fun fail(title: String, sub: String) {
        XrState.set { UiState(phase = Phase.Error, title = title, sub = sub) }
        XrState.log("$title: $sub")
    }

    /** Bir "ac" ile "kapat" arasindaki her sey: proxy, tunel, hat izleme ve bekci is parcacigi. */
    private inner class Session : Thread("xr-control") {
        @Volatile var running = true
        private val prefs = Prefs(this@XrVpnService)
        private val memory = LineMemory(this@XrVpnService)
        /** Su an kullanilan hattin kimligi; ogrenilenler bununla saklanir. */
        private var lineKey: String? = null
        private val power = getSystemService(Context.POWER_SERVICE) as PowerManager
        private var openedAt = 0L
        @Volatile private var method = initialMethod()
        /** Uygulama tunelin icindeyken disari cikarilamayan soket donguye girer; o yuzden o durumda sart. */
        @Volatile private var protectRequired = false
        @Volatile private var lineChanged = false
        private val wake = Object()
        private val hosts = listOf(Prober.CONTROL) +
            Prober.parseHosts(Prefs.DEFAULT_TARGETS)
        private val line = LineMonitor(this@XrVpnService) {
            lineChanged = true
            wakeUp()
        }
        private val hooks = Hooks()
        // Yerel proxy'ye sadece tunel baglanabilsin: her acilista rastgele kullanici adi/sifre
        private val user = randomToken()
        private val pass = randomToken()
        private val srv = SocksServer(
            hooks, { method }, user, pass, Tunnel.DNS,
            userSites = hosts.drop(1).toSet(), everySite = prefs.mode != "auto",
        )
        private val tunnel = Tunnel(this@XrVpnService, srv, user, pass)
        private var setup = Tunnel.SETUPS[0]
        private var dnsAtOpen = 0L
        /** Tunelin icinden (diger uygulamalarla ayni yol: sistem DNS'i, VPN, hev, proxy). */
        private val viaTunnel = Prober(hooks::verifyTls, Prober.system(6_000))
        /** Dogrudan proxy'ye: tunel karismadan hat + DNS + yontem. */
        private val viaProxy by lazy { Prober(hooks::verifyTls, Prober.socks(srv.port, user, pass)) }

        init { isDaemon = true }

        override fun run() {
            try {
                XrState.log(XrState.about())
                line.start()
                srv.start()
                recallLine()
                if (!awaitLine()) return
                if (!openTunnel()) return
                watch()
            } catch (_: InterruptedException) {
            } catch (e: Throwable) {
                // Beklenmeyen hata VPN'i sahipsiz birakmasin
                XrState.log("Beklenmeyen hata: ${e.javaClass.simpleName} ${e.message ?: ""}")
                if (running) shutdown("Beklenmeyen hata, internet kesilmesin diye kapatıldı")
            }
        }

        fun close() {
            running = false
            interrupt()
            wakeUp()
            saveLine()
            synchronized(tunnel) { tunnel.close() }
            srv.stop()
            line.stop()
        }

        /** VPN acilmadan once hatti ve yontemleri proxy uzerinden dener; internet yoksa gelene kadar bekler. */
        private fun awaitLine(): Boolean {
            var tries = 0
            while (running) {
                working("Bağlanıyor", "Hattın deneniyor")
                // Hattin calistigi gorulsun yeter; engelli siteler acildiktan sonra denenir
                val res = viaProxy.probeAny(VERIFY_HOSTS, 14)
                if (!running) break
                if (res.any { it.ok }) {
                    XrState.log(line.describe())
                    XrState.log("Hat tamam: " + summary(res) + " · DNS: ${srv.dns.source}")
                    adoptMethod(res)
                    return true
                }
                if (tries++ % 6 == 0) XrState.log("Hat henüz çalışmıyor: " + summary(res) + " · " + line.describe())
                waiting(res)
                pause(5_000)
                consumeLineChange()
            }
            return false
        }

        /** Kurulus bicimlerini sirayla dener; tunelin icinden internet gecen ilki kalir. Hicbiri olmazsa VPN kapanir. */
        private fun openTunnel(): Boolean {
            var reason = ""
            for (s in Tunnel.SETUPS) {
                if (!running) return false
                working("Bağlanıyor", "Tünel kuruluyor")
                val err = synchronized(tunnel) {
                    if (!running) return false
                    protectRequired = s.selfInside
                    dnsAtOpen = srv.dnsOk.get()
                    tunnel.open(s)
                }
                if (err != null) {
                    // Izin/VPN hatasi her bicimde ayni olur, digerlerini denemenin anlami yok
                    shutdown(err)
                    return false
                }
                setup = s
                val problem = verifyTunnel(s)
                if (problem == null) {
                    XrState.log("Tünel doğrulandı (${s.label}), yöntem: ${method.name}")
                    XrState.log(diagnostics())
                    publishOpen()
                    return true
                }
                if (!running) return false
                reason = problem
                XrState.log("Tünel çalışmadı (${s.label}): $problem")
                XrState.log(diagnostics())
                synchronized(tunnel) { tunnel.close() }
                protectRequired = false
                if (Tunnel.stuck) break
            }
            val hint = line.privateDnsHost()?.let { " Telefonda Özel DNS açık ($it); Ayarlar'dan Otomatik yapıp tekrar dene." } ?: ""
            shutdown("Tünel bu cihazda çalışmadı, internetin kesilmesin diye kapatıldı ($reason).$hint")
            return false
        }

        /** Tunelden gercekten internet geciyor mu; geciyorsa null, yoksa sebep. */
        private fun verifyTunnel(s: TunnelSetup): String? {
            val end = now() + VERIFY_MS
            var last = "cevap yok"
            while (running && now() < end) {
                if (!tunnel.alive) return "motor durdu"
                if (s.selfInside) {
                    val r = viaTunnel.probeAny(VERIFY_HOSTS, 6)
                    // VPN yeni acilinca ilk baglantilar henuz tunele yonlenmemis olabilir: site acildi diye yetinme,
                    // cevaplar gercekten tunelden donmus olmali
                    if (r.any { it.ok } && tunnel.stats()[2] >= MIN_REPLIES) return null
                    last = if (r.any { it.ok }) "trafik tünele girmedi" else summary(r)
                } else {
                    // Uygulama disarida: kendi testimiz tunele girmez, telefonun kendi trafigine bakilir
                    if (srv.dnsOk.get() > dnsAtOpen && tunnel.stats()[2] >= MIN_REPLIES) return null
                    last = "telefonun trafiği tünelden geçmedi"
                }
                pause(300)
            }
            return last
        }

        /** Bekci: durumu gosterir, hat degisince yontemi yeniden secer, tunel bozulursa yeniden kurar. */
        private fun watch() {
            var cycle = 0
            var hiccups = 0
            var received = 0L
            while (running) {
                val full = cycle == 0 || (cycle % FULL_EVERY == 0 && power.isInteractive)
                val before = tunnel.stats()[2]
                // Telefonun kendi trafigi zaten akiyorsa ayrica yoklamaya gerek yok (pil ve mobil veri)
                val busy = !full && hiccups == 0 && before - received >= BUSY_REPLIES
                received = before
                var res = if (busy) listOf(ProbeResult(Prober.CONTROL, true, "trafik akıyor")) else probe(if (full) hosts else hosts.take(1))
                if (!full && running && res.none { it.ok }) res = probe(VERIFY_HOSTS)
                if (!running) return
                cycle++
                var next = if (power.isInteractive) CHECK_MS else CHECK_IDLE_MS
                if (res.any { it.ok }) {
                    hiccups = 0
                    if (full) {
                        adoptMethod(res)
                        publishOn(res)
                    }
                } else if (setup.selfInside) {
                    // Tunelden hicbir yer acilmadi: hat mi yok, tunel mi bozuk?
                    val direct = viaProxy.probeAll(VERIFY_HOSTS, 10)
                    if (!running) return
                    XrState.log("Tünelden açılmadı: ${summary(res)} · tünelsiz: ${summary(direct)}")
                    if (direct.any { it.ok }) {
                        // Yeniden kurmak telefondaki butun baglantilari koparir. Tunelden cevap akiyorsa hic yapilmaz (zayif
                        // sinyal), akmiyorsa da ust uste birkac kez gorulmeden yapilmaz.
                        val flowing = tunnel.stats()[2] - before >= MIN_REPLIES
                        if (tunnel.alive && (flowing || hiccups < MAX_HICCUPS)) {
                            if (flowing) hiccups = 0 else hiccups++
                            XrState.log(if (flowing) "Hat yavaş, tünel çalışıyor" else "Tünelden cevap gelmedi, yeniden bakılacak ($hiccups/$MAX_HICCUPS)")
                            next = if (flowing) 15_000 else 3_000
                        } else {
                            hiccups = 0
                            if (!rebuild()) return
                            next = 0
                        }
                    } else {
                        waiting(res)
                        next = 8_000
                    }
                    cycle = 0
                } else {
                    waiting(res)
                    next = 8_000
                    cycle = 0
                }
                pause(next)
                if (consumeLineChange()) {
                    XrState.log("Hat değişti. " + line.describe())
                    cycle = 0
                }
                if (running && !tunnel.alive) {
                    XrState.log("Tünel motoru durdu")
                    if (!rebuild()) return
                    cycle = 0
                }
            }
        }

        private fun rebuild(): Boolean {
            XrState.log(diagnostics())
            XrState.log("Tünel yeniden kuruluyor")
            synchronized(tunnel) { tunnel.close() }
            protectRequired = false
            if (Tunnel.stuck) {
                shutdown("Tünel takıldı, internetin kesilmesin diye kapatıldı")
                return false
            }
            return openTunnel()
        }

        private fun probe(list: List<String>) = (if (setup.selfInside) viaTunnel else viaProxy).probeAll(list, if (list.size > 2) 28 else 10)

        private fun initialMethod(): Method =
            Desync.find(if (prefs.mode != "auto") prefs.mode else lineKey?.let(memory::method) ?: prefs.lastMethod) ?: Desync.PROFILES[0]

        /** Hattin kimligi belli olunca (genelde birkac ms) o hatta ogrenilenleri geri yukler. */
        private fun recallLine() {
            val end = now() + LINE_KEY_MS
            lineKey = line.key()
            while (running && lineKey == null && now() < end) {
                Thread.sleep(25)
                lineKey = line.key()
            }
            method = initialMethod()
            lineKey?.let { srv.importMethods(memory.sites(it)) }
        }

        private fun saveLine() {
            lineKey?.let { memory.save(it, method.id.takeIf { prefs.mode == "auto" && method != Desync.PLAIN }, srv.exportMethods()) }
        }

        /** Otomatik mod: acilan sitelerin cogu baska bir yontemle acildiysa genel yontem o olur. */
        private fun adoptMethod(res: List<ProbeResult>) {
            if (prefs.mode != "auto") return
            if (srv.siteMethod(Prober.CONTROL) == Desync.PLAIN || srv.splittingBroken) {
                // Bu hat bolunmus istekleri gecirmiyor: genelde dokunma, engelli siteler kendi yontemini bulur
                if (method != Desync.PLAIN) {
                    method = Desync.PLAIN
                    XrState.log("Bu hat bölmeyi kaldırmıyor; sadece engelli sitelerde kullanılacak")
                }
                return
            }
            val okHosts = res.drop(1).filter { it.ok }.map { it.host }
            if (okHosts.isEmpty()) return
            val byMethod = okHosts.groupingBy { srv.siteMethod(it) ?: method }.eachCount()
            val best = byMethod.maxByOrNull { it.value }?.key ?: return
            if (best != method && best != Desync.PLAIN && byMethod[best]!! > (byMethod[method] ?: 0)) {
                method = best
                XrState.log("Genel yöntem: ${best.name}")
            }
            if (method != Desync.PLAIN) prefs.lastMethod = method.id
        }

        private fun consumeLineChange(): Boolean {
            if (!lineChanged) return false
            saveLine()
            lineChanged = false
            srv.networkChanged()
            recallLine()
            return true
        }

        // ---- durum ----

        private fun summary(res: List<ProbeResult>) = res.joinToString { "${it.host} ${it.detail}" }

        /** Sorun yerini gosteren tek satir. */
        private fun diagnostics(): String {
            val st = tunnel.stats()
            return "Teşhis: tünel ${st[0]} paket okundu / ${st[2]} yazıldı · TCP ${srv.tcpSessions.get()} · UDP ${srv.udpSessions.get()} · " +
                "DNS ${srv.dnsOk.get()} tamam ${srv.dnsFail.get()} hata (${srv.dns.source}) · çıkış hatası ${hooks.failures.get()} · " +
                "ping ${if (tunnel.pinging) "var" else "yok"}" +
                (tunnel.lastError()?.let { " · motor: $it" } ?: "")
        }

        private fun working(title: String, sub: String) =
            XrState.set { UiState(phase = Phase.Working, title = title, sub = sub, method = method.name, active = true) }

        private fun waiting(res: List<ProbeResult>) {
            XrState.set {
                it.copy(phase = Phase.Error, title = "İnternet bekleniyor", sub = "Bağlantı gelince kendiliğinden devam eder",
                    method = method.name, active = true)
            }
            updateNotification("İnternet bekleniyor", "Bağlantı gelince kendiliğinden devam eder")
        }

        /** Tunel dogrulandi: internet ve acilan siteler hazir; test sitelerinin sonucu arkadan gelir. */
        private fun publishOpen() {
            if (openedAt == 0L) openedAt = SystemClock.elapsedRealtime()
            XrState.set {
                UiState(phase = Phase.On, title = "Erişim açık", sub = "Test siteleri deneniyor", method = method.name, active = true, since = openedAt)
            }
            updateNotification("DPI açık", method.name)
        }

        private fun publishOn(res: List<ProbeResult>) {
            val targets = res.drop(1)
            val ok = targets.count { it.ok }
            val all = ok == targets.size
            val sub = "$ok/${targets.size} test sitesi açık"
            XrState.set {
                it.copy(phase = Phase.On, title = if (all) "Erişim açık" else if (ok == 0) "Açık, siteler açılmadı" else "Kısmen açık",
                    sub = sub, method = method.name, active = true, since = openedAt)
            }
            saveLine()
            updateNotification(if (all) "DPI açık" else "DPI kısmen açık", "${method.name} · $sub")
        }

        // ---- bekleme ----

        private fun wakeUp() = synchronized(wake) { wake.notifyAll() }

        private fun pause(ms: Long) {
            val end = now() + ms
            val awake = power.isInteractive
            while (running && !lineChanged) {
                if (!awake && power.isInteractive) break // ekran acildi: kullanmadan once kontrol et
                val left = end - now()
                if (left <= 0) break
                synchronized(wake) { wake.wait(minOf(left, 1000)) }
                XrState.set { it.copy(up = srv.bytesUp.get(), down = srv.bytesDown.get(), conns = srv.active) }
                if (left > 2_000 && protectRequired && (!tunnel.alive || stalled())) break // motor durdu, hemen ilgilen
            }
        }

        private var sentSeen = 0L
        private var receivedSeen = 0L
        private var receivedAt = 0L

        /** Tunel tikandi mi: paket giriyor ama hic cikmiyor. */
        private fun stalled(): Boolean {
            val st = tunnel.stats()
            if (st[2] != receivedSeen || receivedAt == 0L) {
                receivedSeen = st[2]; sentSeen = st[0]; receivedAt = now()
                return false
            }
            if (st[0] - sentSeen < STALL_PACKETS || now() - receivedAt < STALL_MS) return false
            receivedAt = 0 // bir kez haber ver, karari asil kontrol versin
            return true
        }

        private inner class Hooks : NetHooks {
            val failures = AtomicLong()

            // Proxy'nin disari giden her soketi tunelin disina alinir (yoksa trafik tekrar tunele girer, dongu olur).
            // Android'de bos Socket()'in dosya tanimlayicisi ilk ayarda olusur; ayar yapilmadan protect basarisiz olur.
            override fun protect(s: Socket) = outside(
                { s.tcpNoDelay = true; this@XrVpnService.protect(s) }, { line.bind(s) },
            )

            override fun protect(s: DatagramSocket) = outside({ this@XrVpnService.protect(s) }, { line.bind(s) })

            private fun outside(first: () -> Boolean, second: () -> Boolean): Boolean {
                for (f in listOf(first, second)) {
                    try { if (f()) return true } catch (_: Exception) {}
                }
                if (!protectRequired) return true // uygulama zaten tunelin disinda (ya da VPN henuz kapali)
                failures.incrementAndGet()
                return false
            }

            override fun lineDns() = line.dns()
            override fun verifyTls(host: String, session: SSLSession) =
                HttpsURLConnection.getDefaultHostnameVerifier().verify(host, session)

            override fun canSetTtl() = Build.VERSION.SDK_INT >= 26
            override fun setTtl(s: Socket, ttl: Int): Boolean = try {
                // Os.setsockoptInt Android 8+; eskilerde "ters sira" yontemleri yeniden deneme listesine girmez
                if (Build.VERSION.SDK_INT >= 26) {
                    ParcelFileDescriptor.fromSocket(s).use { Os.setsockoptInt(it.fileDescriptor, IPPROTO_IP, IP_TTL, ttl) }
                    true
                } else false
            } catch (_: Exception) {
                false
            }

            override fun realtime() {
                try { android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO) } catch (_: Exception) {}
            }

            override fun log(msg: String) = XrState.log(msg)
        }
    }

    @Volatile private var shownTitle = ""
    @Volatile private var shownText = ""

    private val notifications get() = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager

    private fun goForeground(title: String, text: String) {
        val n = statusNotification(title, text)
        if (Build.VERSION.SDK_INT >= 34) startForeground(NOTIF_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        else startForeground(NOTIF_ID, n)
    }

    private fun updateNotification(title: String, text: String) {
        try { notifications.notify(NOTIF_ID, statusNotification(title, text)) } catch (_: Exception) {}
    }

    /** Kalici durum bildirimi: "DPI açık" + yontem. */
    private fun statusNotification(title: String, text: String): Notification {
        shownTitle = title
        shownText = text
        ensureChannels(notifications)
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), piFlags)
        val stop = PendingIntent.getService(this, 1, Intent(this, XrVpnService::class.java).setAction(ACTION_STOP), piFlags)
        val show = PendingIntent.getService(this, 4, Intent(this, XrVpnService::class.java).setAction(ACTION_SHOW), piFlags)
        // Telefonun kendi VPN simgesi bazi modellerde gizli (HyperOS, One UI 7); bu bildirimin simgesi "VPN" yazar
        return builder(this, CHANNEL).setSmallIcon(R.drawable.ic_vpn)
            .setContentTitle(title)
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .setShowWhen(false)
            .setOnlyAlertOnce(true)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setDeleteIntent(show)
            .apply { if (Build.VERSION.SDK_INT >= 31) setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE) }
            .addAction(@Suppress("DEPRECATION") Notification.Action.Builder(0, "Kapat", stop).build())
            .build()
    }

    /** DPI kullanici istemeden kapandiysa gorunur tek seferlik uyari. */
    private fun postAlert(reason: String) = alert(this, reason)

    private fun cancelAlert() {
        try { notifications.cancel(ALERT_ID) } catch (_: Exception) {}
    }

    companion object {
        const val ACTION_STOP = "com.xyron.xrnet.STOP"
        private const val ACTION_SHOW = "com.xyron.xrnet.SHOW"
        private const val ACTION_LOCK = "com.xyron.xrnet.LOCK"
        private const val LOCKED = "Güncelleyince erişim yeniden açılır."
        /** Ac/kapat isleri surec genelinde tek sirada (hev surecte tek ornek calisir). */
        private val lifecycle = Executors.newSingleThreadExecutor { r -> Thread(r, "xr-lifecycle") }

        /** Tunel dogrulamasi: iki ayri sirket, biri kapali olsa da karar dogru ciksin. */
        private val VERIFY_HOSTS = listOf(Prober.CONTROL, "www.cloudflare.com")
        private const val VERIFY_MS = 10_000L
        private const val CHECK_MS = 30_000L
        /** Ekran kapaliyken yoklama araligi (telefon trafigi tikanirsa [stalled] yine hemen haber verir). */
        private const val CHECK_IDLE_MS = 300_000L
        /** Iki kontrol arasinda bu kadar paket geldiyse tunel calisiyor demektir. */
        private const val BUSY_REPLIES = 40L
        private const val MAX_HICCUPS = 2
        private const val LINE_KEY_MS = 600L
        /** Telefon tunele paket yollayip bu sure hic cevap almadiysa siradaki kontrol beklenmez. */
        private const val STALL_MS = 6_000L
        private const val STALL_PACKETS = 8
        /** Bir DNS cevabi + bir TLS el sikismasi en az bu kadar paket eder. */
        private const val MIN_REPLIES = 5L
        private const val FULL_EVERY = 10
        /** Ilk surumlerin "status" kanali dusuk onemliydi: bazi telefonlar simgesini durum cubuguna koymuyordu. */
        private const val CHANNEL_OLD = "status"
        private const val CHANNEL = "status2"
        private const val NOTIF_ID = 1
        private const val CHANNEL_ALERT = "alert"
        private const val ALERT_ID = 2
        private const val IPPROTO_IP = 0
        private const val IP_TTL = 2

        private val piFlags get() = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0)

        private fun builder(ctx: Context, channel: String) =
            if (Build.VERSION.SDK_INT >= 26) Notification.Builder(ctx, channel) else @Suppress("DEPRECATION") Notification.Builder(ctx)

        private fun ensureChannels(nm: NotificationManager) {
            if (Build.VERSION.SDK_INT < 26) return
            if (nm.getNotificationChannel(CHANNEL) == null) {
                nm.deleteNotificationChannel(CHANNEL_OLD)
                // Orta onem simgeyi durum cubugunda tutar; ses ve titresim yok
                nm.createNotificationChannel(NotificationChannel(CHANNEL, "VPN durumu", NotificationManager.IMPORTANCE_DEFAULT).apply {
                    setSound(null, null)
                    enableVibration(false)
                    enableLights(false)
                    setShowBadge(false)
                })
            }
            if (nm.getNotificationChannel(CHANNEL_ALERT) == null)
                nm.createNotificationChannel(NotificationChannel(CHANNEL_ALERT, "DPI kapandı uyarısı", NotificationManager.IMPORTANCE_DEFAULT))
        }

        /** Servis ayakta degilken de ([Guard]) "kapandi" bildirimi. */
        fun alert(ctx: Context, reason: String) {
            try {
                val nm = ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
                ensureChannels(nm)
                val open = PendingIntent.getActivity(ctx, 2, Intent(ctx, MainActivity::class.java), piFlags)
                nm.notify(
                    ALERT_ID,
                    builder(ctx, CHANNEL_ALERT).setSmallIcon(R.drawable.ic_stat)
                        .setContentTitle("DPI kapandı")
                        .setContentText(reason)
                        .setStyle(Notification.BigTextStyle().bigText("$reason Tekrar açmak için dokun."))
                        .setContentIntent(open)
                        .setOnlyAlertOnce(true)
                        .setAutoCancel(true)
                        .build(),
                )
            } catch (_: Exception) {
            }
        }

        private fun now() = System.nanoTime() / 1_000_000

        private fun randomToken(): String {
            val b = ByteArray(12)
            SecureRandom().nextBytes(b)
            return b.joinToString("") { "%02x".format(it) }
        }

        fun start(ctx: Context) {
            Prefs(ctx).wantOn = true
            val i = Intent(ctx, XrVpnService::class.java)
            if (Build.VERSION.SDK_INT >= 26) ctx.startForegroundService(i) else ctx.startService(i)
        }

        /** Zorunlu guncelleme: kapatir ama kullanicinin acik biraktigini unutmaz, guncellenince geri acilir. */
        fun lock(ctx: Context) {
            ctx.startService(Intent(ctx, XrVpnService::class.java).setAction(ACTION_LOCK))
        }

        fun stop(ctx: Context) {
            Prefs(ctx).wantOn = false
            ctx.startService(Intent(ctx, XrVpnService::class.java).setAction(ACTION_STOP))
        }
    }
}
