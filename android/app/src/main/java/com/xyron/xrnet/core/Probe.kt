package com.xyron.xrnet.core

import java.io.DataInputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLSession
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

/** Bir sitenin erisim testi sonucu. */
data class ProbeResult(val host: String, val ok: Boolean, val detail: String)

/**
 * Erisim testi: siteye yerel SOCKS sunucumuz uzerinden TLS el sikismasi (sertifika dogrulamali). Uygulamalarla
 * ayni yoldan gecer: DNS (Yandex 1253), yontemle bolunmus ClientHello, acilmazsa diger yontemler.
 * Sayfa indirilmez.
 */
class Prober(
    private val socksPort: Int,
    private val user: String,
    private val pass: String,
    private val verifyName: (String, SSLSession) -> Boolean,
) {
    fun probe(host: String): ProbeResult {
        var stage = "Bağlantı"
        try {
            Socket().use { raw ->
                raw.connect(InetSocketAddress("127.0.0.1", socksPort), 2000)
                raw.soTimeout = 40_000 // yeniden denemeler 4+4+4+15 sn surebilir
                when (val rep = socksConnect(raw, host, 443)) {
                    0 -> {}
                    4 -> return ProbeResult(host, false, "ulaşılamadı")
                    5 -> return ProbeResult(host, false, "bağlantı reddedildi")
                    else -> return ProbeResult(host, false, "proxy hatası $rep")
                }
                stage = "TLS"
                val ssl = (SSLSocketFactory.getDefault() as SSLSocketFactory).createSocket(raw, host, 443, true) as SSLSocket
                ssl.use {
                    it.startHandshake()
                    if (!verifyName(host, it.session)) return ProbeResult(host, false, "sahte sertifika")
                }
            }
            return ProbeResult(host, true, "açık")
        } catch (_: SSLHandshakeException) {
            return ProbeResult(host, false, "TLS reddedildi")
        } catch (_: java.net.SocketTimeoutException) {
            return ProbeResult(host, false, "$stage zaman aşımı")
        } catch (_: IOException) {
            return ProbeResult(host, false, "$stage kesildi")
        }
    }

    /** SOCKS5 CONNECT (alan adiyla); sunucunun cevap kodunu dondurur (0 = tamam). */
    private fun socksConnect(s: Socket, host: String, port: Int): Int {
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

    /** Siteleri paralel dener. */
    fun probeAll(hosts: List<String>): List<ProbeResult> {
        val ex = Executors.newFixedThreadPool(hosts.size.coerceAtLeast(1))
        try {
            val fs = hosts.map { h -> ex.submit(Callable { probe(h) }) }
            return hosts.mapIndexed { i, h ->
                try { fs[i].get(45, TimeUnit.SECONDS) } catch (_: Exception) { ProbeResult(h, false, "zaman aşımı") }
            }
        } finally {
            ex.shutdownNow()
        }
    }

    companion object {
        const val CONTROL = "www.google.com"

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
