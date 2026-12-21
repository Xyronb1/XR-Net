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
import com.xyron.xrnet.core.Method
import com.xyron.xrnet.core.NetHooks
import com.xyron.xrnet.core.ProbeResult
import com.xyron.xrnet.core.Prober
import com.xyron.xrnet.core.SocksServer
import com.xyron.xrnet.core.TProxyService
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.File
import java.net.DatagramSocket
import java.net.Socket
import java.security.SecureRandom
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
 * Yerel VPN (ByeDPI'in Android yapisi): telefonun trafigi VPN arayuzune gelir, hev-socks5-tunnel onu
 * 127.0.0.1'deki SOCKS sunucumuza tasir; biz de hedefe telefonun kendi TCP'siyle baglanip sadece ilk paketin
 * seklini degistiririz. Hicbir uzak sunucu yok. Uygulamanin kendisi VPN'in disinda kalir (dongu olmasin diye).
 */
class XrVpnService : VpnService() {
    private var tun: ParcelFileDescriptor? = null
    private var socks: SocksServer? = null
    private var tproxy: TProxyService? = null
    private var tunnelCfg: File? = null
    @Volatile private var control: Thread? = null
    @Volatile private var running = false
    @Volatile private var method: Method = Desync.PROFILES[0]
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
        startForegroundCompat("DPI açılıyor…", "Hazırlanıyor")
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
        // Proxy'nin disari giden her soketi tunelin disina alinir (yoksa trafik tekrar tunele girer, dongu olur).
        // Android'de bos Socket()'in dosya tanimlayicisi ilk ayarda olusur; ayar yapilmadan protect basarisiz olur.
        override fun protect(s: Socket) = try {
            s.tcpNoDelay = true
            this@XrVpnService.protect(s)
        } catch (_: Exception) {
            false
        }
        override fun protect(s: DatagramSocket) = try { this@XrVpnService.protect(s) } catch (_: Exception) { false }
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
        override fun log(msg: String) = XrState.log(msg)
    }

    private fun startAll() {
        TProxyService.loadError?.let {
            fail("Bu cihazda çalışmıyor", "Tünel kütüphanesi yüklenemedi: $it")
            stopSelf()
            return
        }
        val prefs = Prefs(this)
        method = initialMethod(prefs)
        // Yerel proxy'ye sadece hev baglanabilsin: her acilista rastgele kullanici adi/sifre
        val user = randomToken()
        val pass = randomToken()
        val srv = SocksServer(hooks, { method }, user, pass)
        try {
            srv.start()
        } catch (e: Exception) {
            fail("Başlatılamadı", "Yerel proxy açılamadı: ${e.message}")
            stopSelf()
            return
        }
        val pfd = try {
            Builder()
                .setSession("XR Net")
                .setMtu(MTU)
                .addAddress("10.111.0.2", 32)
                .addRoute("0.0.0.0", 0)
                .apply {
                    // IPv6 de tunele girsin; yoksa IPv6'li aglarda trafik bolunmeden disaridan gider
                    try { addAddress("fd00:7872::2", 128); addRoute("::", 0) } catch (_: Exception) {}
                }
                .addDnsServer(DNS_IP)
                // Uygulamanin kendisi de tunelin icinde: hiz testi ve site kontrolu diger uygulamalarla ayni yoldan
                // gecer. Proxy'nin disari giden soketleri protect() ile tunel disina alinir.
                .apply { if (Build.VERSION.SDK_INT >= 29) setMetered(false) }
                .establish()
        } catch (e: Exception) {
            null
        }
        if (pfd == null) {
            srv.stop()
            fail("VPN açılamadı", "İzin verilmedi ya da başka bir VPN açık")
            stopSelf()
            return
        }
        val cfg = try {
            File(noBackupFilesDir, "tunnel.yml").apply { writeText(tunnelConfig(srv.port, user, pass)) }
        } catch (e: Exception) {
            srv.stop(); closeQuietly(pfd)
            fail("Başlatılamadı", "Ayar dosyası yazılamadı")
            stopSelf()
            return
        }
        val tp = TProxyService()
        tp.TProxyStartService(cfg.absolutePath, pfd.fd)
        tun = pfd
        socks = srv
        tproxy = tp
        tunnelCfg = cfg
        running = true
        XrState.set {
            UiState(phase = Phase.Working, title = "Kontrol ediliyor…", sub = "Tünel açıldı, internet deneniyor", method = method.name, active = true)
        }
        XrState.log("Tünel açıldı, yöntem: ${method.name}")
        startForegroundCompat("DPI açılıyor…", "İnternet deneniyor")
        val verify = { host: String, session: javax.net.ssl.SSLSession ->
            javax.net.ssl.HttpsURLConnection.getDefaultHostnameVerifier().verify(host, session)
        }
        // Tunelin icinden (diger uygulamalarla ayni yol) ve disindan (hattin kendisi) iki ayri test
        val viaTunnel = Prober(verify, Prober.system())
        val direct = Prober(verify, directOpener(srv))
        control = Thread({ controlLoop(srv, viaTunnel, direct, prefs) }, "xr-control").apply { isDaemon = true; start() }
        watchNetwork()
    }

    /** Tunelin disindan baglanti: DNS'i proxy'nin kendi cozucusu yapar, soket protect edilir. */
    private fun directOpener(srv: SocksServer): (String, Int) -> Socket = { host, port ->
        val ip = srv.dns.lookupA(host).firstOrNull() ?: throw java.net.UnknownHostException(host)
        val s = Socket()
        try {
            if (!hooks.protect(s)) throw java.io.IOException("protect")
            s.connect(java.net.InetSocketAddress(ip, port), 10_000)
        } catch (e: Exception) {
            closeQuietly(s)
            throw e
        }
        s
    }

    /** Sorun yerini gosteren tek satir: tunelden okunan/yazilan paketler, proxy'ye gelen oturumlar, DNS. */
    private fun diagnostics(srv: SocksServer): String {
        val st = try { tproxy?.TProxyGetStats() } catch (_: Throwable) { null }
        val tun = if (st != null && st.size >= 4) "tünel ${st[0]} paket okundu / ${st[2]} yazıldı" else "tünel istatistiği yok"
        return "Teşhis: $tun · TCP ${srv.tcpSessions.get()} · UDP ${srv.udpSessions.get()} · DNS ${srv.dnsOk.get()} tamam ${srv.dnsFail.get()} hata"
    }

    /**
     * hev'i ayni VPN arayuzuyle yeniden baslatir (tunel takildiginda bir kez denenir). stopAll ile ayni kilit:
     * kapatma sirasinda kapanmis arayuzle yeniden baslatilmasin.
     */
    @Synchronized
    private fun restartTunnel() {
        if (!running) return
        val tp = tproxy ?: return
        val pfd = tun ?: return
        val cfg = tunnelCfg ?: return
        try { tp.TProxyStopService() } catch (_: Throwable) {}
        if (running) tp.TProxyStartService(cfg.absolutePath, pfd.fd)
    }

    private fun tunnelConfig(port: Int, user: String, pass: String) = """
        tunnel:
          mtu: $MTU
        socks5:
          port: $port
          address: 127.0.0.1
          udp: 'udp'
          username: '$user'
          password: '$pass'
        misc:
          task-stack-size: 81920
          connect-timeout: 10000
          read-write-timeout: 300000
          log-level: error
    """.trimIndent() + "\n"

    private fun randomToken(): String {
        val b = ByteArray(12)
        SecureRandom().nextBytes(b)
        return b.joinToString("") { "%02x".format(it) }
    }

    private fun initialMethod(prefs: Prefs): Method {
        if (prefs.mode != "auto") return Desync.find(prefs.mode) ?: Desync.PROFILES[0]
        return Desync.find(prefs.lastMethod) ?: Desync.PROFILES[0]
    }

    /**
     * Bekci: test sitelerini tunelin icinden (diger uygulamalarla ayni yoldan) dener ve durumu gosterir.
     * Tunelden hicbir yer acilmiyor ama hat calisiyorsa tuneli bir kez yeniden kurar; yine olmazsa VPN'i kapatir
     * ki telefonun interneti kesilmesin. Otomatik modda sitelerin cogunda ise yarayan yontemi genel yontem yapar.
     */
    private fun controlLoop(srv: SocksServer, viaTunnel: Prober, direct: Prober, prefs: Prefs) {
        val targets = Prober.parseHosts(prefs.targets).ifEmpty { Prober.parseHosts(Prefs.DEFAULT_TARGETS) }
        val hosts = listOf(Prober.CONTROL) + targets
        var broken = 0
        var verified = false
        var cycle = 0
        try {
            while (running) {
                // 30 sn'de bir hafif kontrol (tek site), her 4 turda bir tum test siteleri
                val full = cycle % 4 == 0
                var res = viaTunnel.probeAll(if (full) hosts else listOf(Prober.CONTROL), if (full) 45 else 20)
                // Hafif kontrol basarisizsa karar vermeden once tum siteleri dene
                if (!full && !res[0].ok && running) res = viaTunnel.probeAll(hosts, 32) // yeniden denemeler (4+4+4+15 sn) sigsin
                if (!running) break
                cycle++
                var next = 30_000L
                if (res.any { it.ok }) {
                    if (broken > 0 || !verified) {
                        XrState.log(if (verified) "Tünel düzeldi" else "Tünel doğrulandı: internet tünelin içinden çalışıyor")
                        XrState.log(diagnostics(srv))
                    }
                    verified = true
                    broken = 0
                    if (res.size > 1) {
                        if (prefs.mode == "auto") adoptMethod(srv, prefs, res.drop(1))
                        publishOn(res)
                    }
                } else {
                    // Tunelden hicbir yer acilmadi: hat mi yok, tunel mi bozuk? Tunelin disindan dene.
                    val line = direct.probeAll(listOf(Prober.CONTROL), 10)[0]
                    if (!running) break
                    XrState.log("Tünelden açılmadı: " + res.joinToString { "${it.host} ${it.detail}" } +
                        " · tünel dışı: ${line.detail}")
                    XrState.log(diagnostics(srv))
                    if (line.ok) {
                        broken++
                        if (broken >= 2) {
                            // Telefonun interneti kesilmesin: tunel calismiyorsa VPN'i birakmak en dogrusu
                            stopAll("Tünel bu cihazda çalışmadı, internet kesilmesin diye kapatıldı (${res[0].detail})")
                            return
                        }
                        XrState.set {
                            it.copy(phase = Phase.Working, title = "Tünel yeniden kuruluyor…", sub = "Hat çalışıyor, tünel takıldı",
                                method = method.name, results = res.drop(1))
                        }
                        restartTunnel()
                        XrState.log("Tünel yeniden başlatıldı")
                        next = 3_000
                        cycle = 0 // yeniden kurulumdan sonra tum sitelerle kontrol
                    } else {
                        broken = 0
                        XrState.set {
                            it.copy(phase = Phase.Error, title = "İnternet bekleniyor", sub = "Bağlantı gelince kendiliğinden devam eder",
                                method = method.name, results = res.drop(1))
                        }
                        startForegroundCompat("DPI açık · internet bekleniyor", "Bağlantı gelince kendiliğinden devam eder")
                        next = 10_000
                    }
                }
                updateStats(srv)
                waitFor(next)
                if (netChanged) {
                    netChanged = false
                    cycle = 0
                    srv.forgetSites()
                    XrState.log("Ağ değişti, kontrol ediliyor")
                }
            }
        } catch (_: InterruptedException) {
        }
    }

    /** Acilan sitelerin cogu ayni baska yontemle acildiysa onu genel yontem yap (yeni sitelerde ilk o denensin). */
    private fun adoptMethod(srv: SocksServer, prefs: Prefs, res: List<ProbeResult>) {
        val okHosts = res.filter { it.ok }.map { it.host }
        if (okHosts.isEmpty()) return
        val byMethod = okHosts.groupingBy { srv.siteMethod(it) ?: method }.eachCount()
        val best = byMethod.maxByOrNull { it.value }?.key ?: return
        if (best != method && byMethod[best]!! > (byMethod[method] ?: 0)) {
            method = best
            XrState.log("Genel yöntem: ${best.name}")
        }
        prefs.lastMethod = method.id
    }

    private fun publishOn(res: List<ProbeResult>) {
        val targets = res.drop(1)
        val ok = targets.count { it.ok }
        val all = ok == targets.size
        val sub = "$ok/${targets.size} test sitesi açık"
        XrState.set {
            it.copy(phase = Phase.On, title = if (all) "Erişim açık" else if (ok == 0) "Açık, siteler açılmadı" else "Kısmen açık",
                sub = sub, method = method.name, results = targets)
        }
        startForegroundCompat(if (all) "DPI açık" else "DPI kısmen açık", "${method.name} · $sub")
    }

    private fun updateStats(srv: SocksServer) {
        XrState.set { it.copy(up = srv.bytesUp.get(), down = srv.bytesDown.get(), conns = srv.active) }
    }

    private fun waitFor(ms: Long) {
        val end = System.currentTimeMillis() + ms
        while (running && !netChanged) {
            val left = end - System.currentTimeMillis()
            if (left <= 0) break
            synchronized(wake) { wake.wait(minOf(left, 1000)) }
            socks?.let { updateStats(it) }
        }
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
        XrState.set { UiState(phase = Phase.Error, title = title, sub = sub) }
        XrState.log("$title: $sub")
    }

    private fun closeQuietly(c: java.io.Closeable?) {
        try { c?.close() } catch (_: Exception) {}
    }

    @Synchronized
    private fun stopAll(reason: String?, byUser: Boolean = false) {
        val wasRunning = running
        running = false
        synchronized(wake) { wake.notifyAll() }
        control?.interrupt()
        control = null
        // Sira: once tunel (hev), sonra VPN arayuzu, en son proxy
        try { tproxy?.TProxyStopService() } catch (_: Throwable) {}
        tproxy = null
        closeQuietly(tun)
        tun = null
        socks?.stop()
        socks = null
        netCallback?.let { cb ->
            try { getSystemService(ConnectivityManager::class.java)?.unregisterNetworkCallback(cb) } catch (_: Exception) {}
        }
        netCallback = null
        if (reason != null && (wasRunning || XrState.state.value.phase != Phase.Error)) {
            XrState.set { UiState(sub = reason) }
            XrState.log(reason)
        }
        XrState.set { it.copy(active = false) }
        // Kullanici kapatmadiysa (baska VPN acildi) haber ver; kendisi kapattiysa eski uyariyi temizle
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

    /** DPI kullanici istemeden kapandiysa gorunur tek seferlik uyari. */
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
        /** VPN'de gosterilen DNS (ByeDPI gibi gercek adres): UDP 53 sorgularini zaten proxy cevaplar; Android
         *  sifreli DNS (DoT, TCP 853) denerse o da tunelden normal gider. */
        const val DNS_IP = "1.1.1.1"
        private const val MTU = 8500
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
