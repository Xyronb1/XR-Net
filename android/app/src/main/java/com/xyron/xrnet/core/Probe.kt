package com.xyron.xrnet.core

import java.io.DataInputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.net.UnknownHostException
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLSession
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

/** Bir sitenin erisim testi sonucu. */
data class ProbeResult(val host: String, val ok: Boolean, val detail: String)

/**
 * Erisim testi: siteyle TLS el sikismasi (sertifika dogrulamali), sayfa indirilmez. Ham TCP soketini [open]
 * acar; boylece ayni test hem tunelin icinden (telefondaki diger uygulamalarla birebir ayni yol: sistem DNS'i,
 * VPN, hev, proxy, bolme) hem de tunelin disindan (hattin kendisi calisiyor mu) yapilabilir.
 */
class Prober(
    private val verifyName: (String, SSLSession) -> Boolean,
    private val open: (host: String, port: Int) -> Socket,
) {
    fun probe(host: String): ProbeResult {
        var stage = "Bağlantı"
        try {
            open(host, 443).use { raw ->
                raw.soTimeout = 40_000 // yeniden denemeler 4+4+4+15 sn surebilir
                stage = "TLS"
                val ssl = (SSLSocketFactory.getDefault() as SSLSocketFactory).createSocket(raw, host, 443, true) as SSLSocket
                ssl.use {
                    it.startHandshake()
                    if (!verifyName(host, it.session)) return ProbeResult(host, false, "sahte sertifika")
                }
            }
            return ProbeResult(host, true, "açık")
        } catch (_: UnknownHostException) {
            return ProbeResult(host, false, "DNS çözülemedi")
        } catch (_: SSLHandshakeException) {
            return ProbeResult(host, false, "TLS reddedildi")
        } catch (_: java.net.SocketTimeoutException) {
            return ProbeResult(host, false, "$stage zaman aşımı")
        } catch (e: SocksRefused) {
            return ProbeResult(host, false, e.message ?: "proxy hatası")
        } catch (_: IOException) {
            return ProbeResult(host, false, "$stage kesildi")
        } catch (_: SecurityException) {
            return ProbeResult(host, false, "izin yok")
        }
    }

    /** Siteleri paralel dener; [timeoutSec] icinde bitmeyen site "zaman asimi" sayilir. */
    fun probeAll(hosts: List<String>, timeoutSec: Long = 45): List<ProbeResult> = run(hosts, timeoutSec) { false }

    /** Ilk acilan site yeter: engelli ya da yavas bir sitenin denemeleri bitsin diye beklenmez. */
    fun probeAny(hosts: List<String>, timeoutSec: Long): List<ProbeResult> = run(hosts, timeoutSec) { it.ok }

    private fun run(hosts: List<String>, timeoutSec: Long, enough: (ProbeResult) -> Boolean): List<ProbeResult> {
        val ex = Executors.newFixedThreadPool(hosts.size.coerceAtLeast(1)) { r -> Thread(r, "xr-probe").apply { isDaemon = true } }
        val done = LinkedBlockingQueue<Pair<Int, ProbeResult>>()
        val out = arrayOfNulls<ProbeResult>(hosts.size)
        try {
            hosts.forEachIndexed { i, h -> ex.execute { done.add(i to probe(h)) } }
            val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(timeoutSec)
            for (n in hosts.indices) {
                val (i, r) = done.poll((deadline - System.nanoTime()).coerceAtLeast(1), TimeUnit.NANOSECONDS) ?: break
                out[i] = r
                if (enough(r)) break
            }
        } finally {
            ex.shutdownNow()
        }
        return hosts.mapIndexed { i, h -> out[i] ?: ProbeResult(h, false, "zaman aşımı") }
    }

    class SocksRefused(msg: String) : IOException(msg)

    companion object {
        const val CONTROL = "www.google.com"

        /** Normal soket: telefonun varsayilan agi (VPN aciksa tunelin ici). Alan adini sistem DNS'i cozer. */
        fun system(connectTimeout: Int = 10_000): (String, Int) -> Socket = { host, port ->
            val s = Socket()
            try {
                s.connect(InetSocketAddress(host, port), connectTimeout)
            } catch (e: Exception) {
                try { s.close() } catch (_: Exception) {}
                throw e
            }
            s
        }

        /** Yerel SOCKS5 sunucusu uzerinden (Linux test duzenegi icin). */
        fun socks(port: Int, user: String, pass: String): (String, Int) -> Socket = { host, p ->
            val s = Socket()
            try {
                s.connect(InetSocketAddress("127.0.0.1", port), 2000)
                s.soTimeout = 40_000
                when (val rep = socksConnect(s, host, p, user, pass)) {
                    0 -> {}
                    4 -> throw SocksRefused("ulaşılamadı")
                    5 -> throw SocksRefused("bağlantı reddedildi")
                    else -> throw SocksRefused("proxy hatası $rep")
                }
            } catch (e: Exception) {
                try { s.close() } catch (_: Exception) {}
                throw e
            }
            s
        }

        /** SOCKS5 CONNECT (alan adiyla); sunucunun cevap kodunu dondurur (0 = tamam). */
        private fun socksConnect(s: Socket, host: String, port: Int, user: String, pass: String): Int {
            val out = s.getOutputStream()
            val inp = DataInputStream(s.getInputStream())
            out.write(byteArrayOf(5, 1, 2)); out.flush()
            if (inp.readUnsignedByte() != 5 || inp.readUnsignedByte() != 2) return 1
            val u = user.toByteArray()
            val p = pass.toByteArray()
            out.write(byteArrayOf(1, u.size.toByte()) + u + byteArrayOf(p.size.toByte()) + p); out.flush()
            inp.readUnsignedByte()
            if (inp.readUnsignedByte() != 0) return 1
            val h = host.toByteArray(Charsets.US_ASCII)
            out.write(byteArrayOf(5, 1, 0, 3, h.size.toByte()) + h + byteArrayOf((port ushr 8).toByte(), port.toByte())); out.flush()
            val head = ByteArray(4).also { inp.readFully(it) }
            val skip = when (head[3].toInt()) { 1 -> 4; 4 -> 16; 3 -> inp.readUnsignedByte(); else -> 0 } + 2
            inp.readFully(ByteArray(skip))
            return head[1].toInt() and 0xff
        }

        /** "discord.com, roblox.com" gibi listeyi temiz alan adlarina cevirir. */
        fun parseHosts(raw: String, max: Int = 6): List<String> {
            val out = ArrayList<String>()
            for (part in raw.split(',', ';', ' ', '\n', '\t')) {
                var h = part.trim().lowercase()
                h = h.substringAfter("://")
                h = h.substringBefore('/').substringBefore('?').substringBefore('#').substringBefore(':').trim('.')
                val ok = h.length in 3..253 && '.' in h && h.all { it in 'a'..'z' || it in '0'..'9' || it == '-' || it == '.' }
                if (ok && h !in out) out.add(h)
                if (out.size >= max) break
            }
            return out
        }
    }
}
