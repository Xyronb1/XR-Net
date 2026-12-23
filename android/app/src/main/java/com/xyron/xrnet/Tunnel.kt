package com.xyron.xrnet

import android.app.PendingIntent
import android.content.Intent
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.Process
import android.system.Os
import android.system.OsConstants
import com.xyron.xrnet.core.Ping
import com.xyron.xrnet.core.SocksServer
import com.xyron.xrnet.core.TProxyService
import java.io.File

/** Tunelin kurulus bicimi. Biri cihazda calismazsa siradaki denenir. */
class TunnelSetup(val mtu: Int, val selfInside: Boolean, val label: String)

/**
 * VPN arayuzu + hev-socks5-tunnel. Kurulus ByeDPIAndroid ile ayni: sadece IPv4 adres ve rota (Android boyle
 * bir VPN'de IPv6'yi kapatir, uygulamalar IPv4 kullanir), paketler hev ile yerel SOCKS sunucusuna.
 * Metotlar is parcacigi guvenli degil; XrVpnService bunlari tek kilit altinda cagirir.
 */
class Tunnel(private val service: VpnService, private val srv: SocksServer, private val user: String, private val pass: String) {
    private var pfd: ParcelFileDescriptor? = null
    private val hev = TProxyService()
    private val dir = service.noBackupFilesDir
    private val logFile = File(dir, "tunnel.log")

    /** VPN'i acip tuneli baslatir. Basarili ise null, degilse kullaniciya gosterilecek hata. */
    fun open(setup: TunnelSetup): String? {
        val cfg = File(dir, "tunnel.yml")
        try {
            logFile.delete()
            cfg.writeText(config(setup.mtu))
        } catch (_: Exception) {
            return "Ayar dosyası yazılamadı"
        }
        val fd = try {
            build(setup).establish()
        } catch (e: Exception) {
            return "VPN açılamadı (${e.message ?: e.javaClass.simpleName})"
        } ?: return "VPN izni yok ya da başka bir VPN açık"
        pfd = fd
        // Motorun is parcacigi onceligi cagirandan alir: telefon doluyken (oyun, guncelleme) paketler beklemesin
        val tid = Process.myTid()
        val old = Process.getThreadPriority(tid)
        val started = try {
            try { Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_DISPLAY) } catch (_: Exception) {}
            hev.TProxyStartService(cfg.absolutePath, fd.fd)
        } finally {
            try { Process.setThreadPriority(old) } catch (_: Exception) {}
        }
        if (!started) {
            close()
            return "Tünel motoru başlatılamadı"
        }
        pinging = startPing(fd.fd)
        return null
    }

    /** Ping gecisini acar; cihaz ping soketine izin vermezse sadece ping calismaz, baska bir seyi etkilemez. */
    private fun startPing(tun: Int): Boolean {
        val fd = try { Os.socket(OsConstants.AF_INET, OsConstants.SOCK_DGRAM, OsConstants.IPPROTO_ICMP) } catch (_: Exception) { return false }
        return try {
            val own = ParcelFileDescriptor.dup(fd)
            if (service.protect(own.fd)) Ping.nativeStart(own.detachFd(), tun) else { own.close(); false }
        } catch (_: Exception) {
            false
        } finally {
            try { Os.close(fd) } catch (_: Exception) {}
        }
    }

    /** Ping atan uygulamalar calisiyor mu (Gunluk icin). */
    var pinging = false
        private set

    private fun build(setup: TunnelSetup): VpnService.Builder {
        val b = service.Builder()
            .setSession("XR Net")
            .setMtu(setup.mtu)
            .addAddress(ADDRESS, 30)
            .addRoute("0.0.0.0", 0)
            .addDnsServer(DNS)
            .setConfigureIntent(
                PendingIntent.getActivity(service, 3, Intent(service, MainActivity::class.java),
                    PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0)),
            )
        if (Build.VERSION.SDK_INT >= 29) b.setMetered(false)
        if (!setup.selfInside) b.addDisallowedApplication(service.packageName)
        return b
    }

    private fun config(mtu: Int) = """
        tunnel:
          mtu: $mtu
          icmp: 'reply'
          offload:
            tso: false
            uso: false
            jumbo: false
        socks5:
          port: ${srv.port}
          address: 127.0.0.1
          udp: 'udp'
          pipeline: true
          username: '$user'
          password: '$pass'
        misc:
          connect-timeout: 30000
          tcp-read-write-timeout: $TCP_IDLE_MS
          udp-read-write-timeout: 180000
          udp-recv-buffer-size: 4194304
          udp-copy-buffer-nums: 32
          task-stack-size: 131072
          log-file: '${logFile.absolutePath}'
          log-level: error
    """.trimIndent() + "\n"

    val alive: Boolean get() = pfd != null && hev.TProxyIsRunning()

    /** [telefondan okunan paket, bayt, telefona yazilan paket, bayt]; tunel yoksa sifirlar. */
    fun stats(): LongArray = (if (pfd != null) hev.TProxyGetStats() else null) ?: LongArray(4)

    /** Motorun son hata satiri (varsa). */
    fun lastError(): String? = try {
        logFile.takeIf { it.length() > 0 }?.readLines()?.lastOrNull { it.isNotBlank() }?.take(160)
    } catch (_: Exception) {
        null
    }

    /**
     * Tuneli durdurur ve VPN'i kapatir. Motor zamaninda durmazsa beklenmez: VPN arayuzu her durumda kapanir,
     * telefonun interneti geri gelir. O durumda [stuck] true olur ve surec yeniden baslatilmalidir.
     */
    fun close() {
        val fd = pfd ?: return
        pfd = null
        if (pinging) { pinging = false; Ping.nativeStop() }
        val t = Thread({ hev.TProxyStopService() }, "xr-hev-stop").apply { isDaemon = true; start() }
        var interrupted = false
        try { t.join(STOP_TIMEOUT_MS) } catch (_: InterruptedException) {
            interrupted = true
            try { t.join(STOP_TIMEOUT_MS) } catch (_: InterruptedException) {}
        }
        if (t.isAlive) stuck = true
        try { fd.close() } catch (_: Exception) {}
        if (interrupted) Thread.currentThread().interrupt()
    }

    companion object {
        @Volatile var stuck = false
            private set
        private const val ADDRESS = "10.111.0.1"
        /** Tunelin icindeki sahte DNS adresi: sorgulari proxy cevaplar. */
        const val DNS = "10.111.0.2"
        private const val STOP_TIMEOUT_MS = 4_000L
        /**
         * Veri akmayan TCP baglantisi bu kadar yasar. Bildirim ve mesaj baglantilari (FCM, WhatsApp) 15-28 dakikada
         * bir konusur; motorun 5 dakikalik varsayilani onlari surekli kopariyordu.
         */
        private const val TCP_IDLE_MS = 3_600_000

        val SETUPS = listOf(
            TunnelSetup(8500, true, "standart"),
            TunnelSetup(1500, true, "küçük paket"),
            TunnelSetup(1500, false, "uygulama tünel dışında"),
        )
    }
}
