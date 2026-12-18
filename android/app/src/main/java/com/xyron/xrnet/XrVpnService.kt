package com.xyron.xrnet

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.Os
import com.xyron.xrnet.core.Desync
import com.xyron.xrnet.core.Engine
import com.xyron.xrnet.core.Method
import com.xyron.xrnet.core.NetHooks
import com.xyron.xrnet.core.PacketIo
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.FileInputStream
import java.io.FileOutputStream
import java.net.DatagramSocket
import java.net.Socket
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

enum class Phase { Off, Working, On, Error }

data class UiState(
    val phase: Phase = Phase.Off,
    val title: String = "Kapalı",
    val sub: String = "Başlatmak için dokun",
    val method: String? = null,
    val results: List<ProbeResult> = emptyList(),
    val up: Long = 0,
    val down: Long = 0,
    val conns: Int = 0,
    /** Servis (tunel) calisiyor mu; hata durumunda da true olabilir. */
    val active: Boolean = false,
)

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
        if (old.active != new.active || old.phase != new.phase) appCtx?.let { refreshTile(it) }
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
    var theme: String
        get() = p.getString("theme", "system") ?: "system"
        set(v) = p.edit().putString("theme", v).apply()
    var targets: String
        get() = p.getString("targets", DEFAULT_TARGETS) ?: DEFAULT_TARGETS
        set(v) = p.edit().putString("targets", v).apply()

    companion object { const val DEFAULT_TARGETS = "discord.com, roblox.com" }
}

/**
 * Yerel VPN: telefonun tum IPv4 trafigi bu servise gelir ve hicbir uzak sunucuya gitmeden, dogrudan
 * hedefe baglanilarak iletilir. Sadece ilk paketlerin sekli degisir (bolme) ve DNS Yandex'in 1253 portuna gider.
 */
class XrVpnService : VpnService() {
    private var tun: ParcelFileDescriptor? = null
    private var engine: Engine? = null
    @Volatile private var control: Thread? = null
    @Volatile private var running = false
    private val wake = Object()
    @Volatile private var netChanged = false
    private var netCallback: ConnectivityManager.NetworkCallback? = null

    override fun onCreate() {
        super.onCreate()
        XrState.init(this)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopAll("Erişim kapatıldı", byUser = true)
            return START_NOT_STICKY
        }
        startForegroundCompat("DPI açılıyor…", "Uygun yöntem aranıyor")
        cancelAlert()
        if (!running) startAll()
        return START_STICKY
    }

    override fun onRevoke() {
        stopAll("Başka bir VPN açıldı, XR Net durdu")
    }

    override fun onDestroy() {
        stopAll(null)
        super.onDestroy()
    }

    private val hooks = object : NetHooks {
        override fun protect(s: Socket) = this@XrVpnService.protect(s)
        override fun protect(s: DatagramSocket) = this@XrVpnService.protect(s)
        override fun canSetTtl() = Build.VERSION.SDK_INT >= 26
        override fun setTtl(s: Socket, ttl: Int): Boolean = try {
            // Os.setsockoptInt Android 8+; eskilerde "ters sira" yontemleri otomatik taramada atlanir
            if (Build.VERSION.SDK_INT >= 26) {
                ParcelFileDescriptor.fromSocket(s).use { Os.setsockoptInt(it.fileDescriptor, IPPROTO_IP, IP_TTL, ttl) }
                true
            } else false
        } catch (_: Exception) {
            false
        }
        override fun log(msg: String) = XrState.log(msg)
    }

    private fun startAll() {
        val prefs = Prefs(this)
        val pfd = try {
            Builder()
                .setSession("XR Net")
                .addAddress("10.111.0.2", 32)
                .addRoute("0.0.0.0", 0)
                .apply {
                    // IPv6 de tunele girsin ve orada dussun; yoksa IPv6'li aglarda trafik bolunmeden disaridan gider.
                    // Uygulamalar IPv4'e doner (DNS zaten AAAA cevabi vermiyor).
                    try { addAddress("fd00:7872::2", 128); addRoute("::", 0) } catch (_: Exception) {}
                }
                .addDnsServer(DNS_IP)
                .setMtu(1500)
                .setBlocking(true)
                .apply { if (Build.VERSION.SDK_INT >= 29) setMetered(false) }
                .establish()
        } catch (e: Exception) {
            null
        }
        if (pfd == null) {
            fail("VPN açılamadı", "İzin verilmedi ya da başka bir VPN açık")
            stopSelf()
            return
        }
        tun = pfd
        val input = FileInputStream(pfd.fileDescriptor)
        val output = FileOutputStream(pfd.fileDescriptor)
        val io = object : PacketIo {
            override fun read(buf: ByteArray) = input.read(buf)
            override fun write(pkt: ByteArray) = output.write(pkt)
            override fun close() { try { pfd.close() } catch (_: Exception) {} }
        }
        val first = initialMethod(prefs)
        val e = Engine(io, hooks, first)
        engine = e
        running = true
        XrState.set { it.copy(active = true) }
        XrState.log("Tünel açıldı, yöntem: ${first.name}")
        Thread({ e.run(); if (running) stopAll("Tünel kapandı") }, "xr-engine").start()
        control = Thread({ controlLoop(e, prefs) }, "xr-control").apply { start() }
        watchNetwork()
    }

    private fun initialMethod(prefs: Prefs): Method {
        if (prefs.mode != "auto") return Desync.find(prefs.mode) ?: Desync.PROFILES[0]
        return Desync.find(prefs.lastMethod) ?: Desync.PROFILES[0]
    }

    /** Bekci: once sec, sonra izle. Kopma/ag degisiminde tekrar dener. */
    private fun controlLoop(e: Engine, prefs: Prefs) {
        val targets = Prober.parseHosts(prefs.targets).ifEmpty { Prober.parseHosts(Prefs.DEFAULT_TARGETS) }
        val hosts = listOf(Prober.CONTROL) + targets
        val ttlOk = ttlSupported()
        var fails = 0
        var needScan = true
        var offline = false
        try {
            while (running) {
                if (needScan) {
                    choose(e, prefs, hosts, targets.size, ttlOk)
                    needScan = false
                    fails = 0
                } else {
                    val res = Prober.probeAll(hosts)
                    if (!running) break
                    val ok = res.drop(1).count { it.ok }
                    offline = false
                    when {
                        !res[0].ok && res.all { !it.ok } -> {
                            offline = true
                            XrState.set { it.copy(sub = "İnternet bekleniyor…") }
                        }
                        // hata durumundaydik ve internet geldi: bastan sec
                        XrState.state.value.phase == Phase.Error -> needScan = true
                        ok == targets.size -> {
                            if (fails > 0) XrState.log("Bağlantı normale döndü")
                            fails = 0
                            publishOn(e, res, "$ok/${targets.size} test sitesi açık")
                        }
                        else -> {
                            fails++
                            XrState.log("Sorun ($fails/2): " + res.filter { !it.ok }.joinToString { "${it.host}: ${it.detail}" })
                            if (fails >= 2 && prefs.mode == "auto") needScan = true
                        }
                    }
                }
                updateStats(e)
                waitFor(if (fails > 0 || offline || needScan) 5_000 else 45_000)
                if (netChanged) { netChanged = false; e.tcp.forgetSites(); XrState.log("Ağ değişti, kontrol ediliyor") }
            }
        } catch (_: InterruptedException) {
        }
    }

    /** Otomatik modda yontemleri sirayla dener, en cok siteyi acani birakir. */
    private fun choose(e: Engine, prefs: Prefs, hosts: List<String>, n: Int, ttlOk: Boolean) {
        XrState.set { it.copy(phase = Phase.Working, title = "Bağlanıyor", sub = "${e.method.name} deneniyor", method = e.method.name) }
        var res = Prober.probeAll(hosts)
        if (!running) return
        var best = e.method
        var bestScore = score(res)
        if (prefs.mode == "auto" && bestScore < n) {
            val list = Desync.PROFILES.filter { it.id != e.method.id && (ttlOk || !it.needsTtl) }
            for ((i, m) in list.withIndex()) {
                if (!running) return
                e.method = m
                XrState.set { it.copy(sub = "Yöntem ${i + 2}/${list.size + 1}: ${m.name}", method = m.name) }
                val r = Prober.probeAll(hosts)
                val s = score(r)
                XrState.log("${m.name}: " + r.joinToString { "${it.host} ${if (it.ok) "açık" else it.detail}" })
                if (s > bestScore) { best = m; bestScore = s; res = r }
                if (s == n) break
            }
            e.method = best
        }
        if (!running) return
        if (bestScore < 0) {
            XrState.set { it.copy(phase = Phase.Error, title = "İnternet yok", sub = "Bağlantı gelince kendiliğinden denenecek", method = best.name, results = res.drop(1)) }
            startForegroundCompat("DPI açık · internet bekleniyor", "Bağlantı gelince kendiliğinden denenecek")
            XrState.log("İnternet yok: " + res.joinToString { "${it.host} ${it.detail}" })
            return
        }
        if (prefs.mode == "auto" && bestScore > 0) prefs.lastMethod = best.id
        XrState.log("Seçilen yöntem: ${best.name} ($bestScore/$n)")
        publishOn(e, res, "$bestScore/$n test sitesi açık")
    }

    private fun score(r: List<ProbeResult>) = if (r[0].ok) r.drop(1).count { it.ok } else -1

    private fun publishOn(e: Engine, res: List<ProbeResult>, sub: String) {
        val ok = res.drop(1).count { it.ok }
        val all = ok == res.size - 1
        XrState.set {
            it.copy(phase = Phase.On, title = if (all) "Erişim açık" else if (ok == 0) "Açık, siteler açılmadı" else "Kısmen açık",
                sub = sub, method = e.method.name, results = res.drop(1))
        }
        startForegroundCompat(if (all) "DPI açık" else "DPI kısmen açık", "${e.method.name} · $sub")
    }

    private fun updateStats(e: Engine) {
        XrState.set { it.copy(up = e.tcp.bytesUp.get(), down = e.tcp.bytesDown.get(), conns = e.tcp.active) }
    }

    private fun waitFor(ms: Long) {
        val end = System.currentTimeMillis() + ms
        while (running && !netChanged) {
            val left = end - System.currentTimeMillis()
            if (left <= 0) break
            synchronized(wake) { wake.wait(minOf(left, 1000)) }
            engine?.let { updateStats(it) }
        }
    }

    /** TTL ayari bu cihazda calisiyor mu ("ters sira" yontemleri icin). */
    private fun ttlSupported(): Boolean = try {
        Socket().use { s -> hooks.setTtl(s, 64) }
    } catch (_: Exception) {
        false
    }

    private fun watchNetwork() {
        if (Build.VERSION.SDK_INT < 24) return
        val cm = getSystemService(ConnectivityManager::class.java) ?: return
        val cb = object : ConnectivityManager.NetworkCallback() {
            private var first = true
            override fun onAvailable(network: Network) {
                if (first) { first = false; return }
                netChanged = true
                synchronized(wake) { wake.notifyAll() }
            }
        }
        try { cm.registerDefaultNetworkCallback(cb); netCallback = cb } catch (_: Exception) {}
    }

    private fun fail(title: String, sub: String) {
        XrState.set { it.copy(phase = Phase.Error, title = title, sub = sub) }
        XrState.log("$title: $sub")
    }

    @Synchronized
    private fun stopAll(reason: String?, byUser: Boolean = false) {
        val wasRunning = running
        running = false
        synchronized(wake) { wake.notifyAll() }
        control?.interrupt()
        control = null
        engine?.stop()
        engine = null
        try { tun?.close() } catch (_: Exception) {}
        tun = null
        netCallback?.let { cb ->
            try { getSystemService(ConnectivityManager::class.java)?.unregisterNetworkCallback(cb) } catch (_: Exception) {}
        }
        netCallback = null
        if (reason != null && (wasRunning || XrState.state.value.phase != Phase.Error)) {
            XrState.set { UiState(sub = reason) }
            XrState.log(reason)
        }
        XrState.set { it.copy(active = false) }
        // Kullanici kapatmadiysa (baska VPN, tunel koptu) haber ver; kendisi kapattiysa eski uyariyi temizle
        if (byUser) cancelAlert() else if (wasRunning && reason != null) postAlert(reason)
        if (Build.VERSION.SDK_INT >= 24) stopForeground(STOP_FOREGROUND_REMOVE) else @Suppress("DEPRECATION") stopForeground(true)
        stopSelf()
    }

    private fun ensureChannels(nm: NotificationManager) {
        if (Build.VERSION.SDK_INT < 26) return
        if (nm.getNotificationChannel(CHANNEL) == null)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "DPI durumu", NotificationManager.IMPORTANCE_LOW))
        if (nm.getNotificationChannel(CHANNEL_ALERT) == null)
            nm.createNotificationChannel(NotificationChannel(CHANNEL_ALERT, "DPI kapandı uyarısı", NotificationManager.IMPORTANCE_DEFAULT))
    }

    private val piFlags get() = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0)

    private fun builder(channel: String) =
        if (Build.VERSION.SDK_INT >= 26) Notification.Builder(this, channel) else @Suppress("DEPRECATION") Notification.Builder(this)

    /** Kalici durum bildirimi: "DPI açık" + yontem. Ayni kimlikle tekrar cagrilinca guncellenir. */
    private fun startForegroundCompat(title: String, text: String) {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        ensureChannels(nm)
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), piFlags)
        val stop = PendingIntent.getService(this, 1, Intent(this, XrVpnService::class.java).setAction(ACTION_STOP), piFlags)
        val n = builder(CHANNEL).setSmallIcon(R.drawable.ic_stat)
            .setContentTitle(title)
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .setShowWhen(false)
            .addAction(@Suppress("DEPRECATION") Notification.Action.Builder(0, "Kapat", stop).build())
            .build()
        if (Build.VERSION.SDK_INT >= 34) startForeground(NOTIF_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        else startForeground(NOTIF_ID, n)
    }

    /** DPI kullanici istemeden kapandiysa sesli/gorunur tek seferlik uyari. */
    private fun postAlert(reason: String) {
        try {
            val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            ensureChannels(nm)
            val open = PendingIntent.getActivity(this, 2, Intent(this, MainActivity::class.java), piFlags)
            val n = builder(CHANNEL_ALERT).setSmallIcon(R.drawable.ic_stat)
                .setContentTitle("DPI kapandı")
                .setContentText("$reason. Tekrar açmak için dokun.")
                .setContentIntent(open)
                .setAutoCancel(true)
                .build()
            nm.notify(ALERT_ID, n)
        } catch (_: Exception) {
        }
    }

    private fun cancelAlert() {
        try { (getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager).cancel(ALERT_ID) } catch (_: Exception) {}
    }

    companion object {
        const val ACTION_STOP = "com.xyron.xrnet.STOP"
        const val DNS_IP = "10.111.0.53"
        private const val CHANNEL = "status"
        private const val NOTIF_ID = 1
        private const val CHANNEL_ALERT = "alert"
        private const val ALERT_ID = 2
        private const val IPPROTO_IP = 0
        private const val IP_TTL = 2

        fun start(ctx: Context) {
            val i = Intent(ctx, XrVpnService::class.java)
            if (Build.VERSION.SDK_INT >= 26) ctx.startForegroundService(i) else ctx.startService(i)
        }

        fun stop(ctx: Context) {
            ctx.startService(Intent(ctx, XrVpnService::class.java).setAction(ACTION_STOP))
        }
    }
}
