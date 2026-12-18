package com.xyron.xrnet

import java.io.IOException
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URL
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import kotlin.math.abs

/** Bir sitenin erisim testi sonucu. */
data class ProbeResult(val host: String, val ok: Boolean, val detail: String)

/**
 * Erisim testi: DNS + TCP 443 + TLS el sikismasi (sertifika ve alan adi dogrulamali). Sayfa indirilmez.
 * VPN aciksa uygulamanin kendi soketi de tunelden gecer, yani test motorun gercek davranisini olcer.
 */
object Prober {
    const val CONTROL = "www.google.com"

    fun probe(host: String, timeoutMs: Int = 4000): ProbeResult {
        var stage = "DNS"
        try {
            val ip = InetAddress.getAllByName(host).firstOrNull { it.address.size == 4 }
                ?: return ProbeResult(host, false, "DNS boş")
            if (isBogus(ip.address)) return ProbeResult(host, false, "DNS engeli")
            stage = "Bağlantı"
            Socket().use { raw ->
                raw.connect(InetSocketAddress(ip, 443), timeoutMs)
                raw.soTimeout = timeoutMs
                stage = "TLS"
                val ssl = (SSLSocketFactory.getDefault() as SSLSocketFactory).createSocket(raw, host, 443, true) as SSLSocket
                ssl.use {
                    it.soTimeout = timeoutMs
                    it.startHandshake()
                    if (!HttpsURLConnection.getDefaultHostnameVerifier().verify(host, it.session))
                        return ProbeResult(host, false, "sahte sertifika")
                }
            }
            return ProbeResult(host, true, "açık")
        } catch (e: javax.net.ssl.SSLHandshakeException) {
            return ProbeResult(host, false, "TLS reddedildi")
        } catch (e: java.net.SocketTimeoutException) {
            return ProbeResult(host, false, "$stage zaman aşımı")
        } catch (e: java.net.UnknownHostException) {
            return ProbeResult(host, false, "DNS çözülemedi")
        } catch (e: IOException) {
            return ProbeResult(host, false, "$stage kesildi")
        }
    }

    /** Siteleri paralel dener (toplam en fazla ~timeout). */
    fun probeAll(hosts: List<String>, timeoutMs: Int = 4000): List<ProbeResult> {
        val ex = Executors.newFixedThreadPool(hosts.size.coerceAtLeast(1))
        try {
            val fs = hosts.map { h -> ex.submit(Callable { probe(h, timeoutMs) }) }
            return hosts.mapIndexed { i, h ->
                try { fs[i].get(timeoutMs * 2L + 1000, TimeUnit.MILLISECONDS) } catch (_: Exception) { ProbeResult(h, false, "zaman aşımı") }
            }
        } finally {
            ex.shutdownNow()
        }
    }

    private fun isBogus(a: ByteArray): Boolean {
        val b0 = a[0].toInt() and 255
        val b1 = a[1].toInt() and 255
        return b0 == 0 || b0 == 127 || b0 == 10 || (b0 == 192 && b1 == 168) || (b0 == 172 && b1 in 16..31) || (b0 == 169 && b1 == 254)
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

/** Hiz testi sonucu (Mbps, ms). -1 = olculemedi. */
data class SpeedResult(val pingMs: Int = -1, val jitterMs: Int = -1, val downMbps: Double = -1.0, val upMbps: Double = -1.0)

/**
 * Hiz testi: ping (Cloudflare'e TCP baglanti suresi), indirme ve yukleme (speed.cloudflare.com, 4 paralel akis).
 * Windows surumuyle ayni sunucular. XR Net aciksa olcum tunelden gecer.
 */
class SpeedTest(private val onProgress: (phase: String, value: Double) -> Unit) {
    private val cancelled = AtomicBoolean(false)

    fun cancel() = cancelled.set(true)

    fun run(): SpeedResult {
        val (ping, jitter) = ping()
        if (cancelled.get()) return SpeedResult(ping, jitter)
        val down = transfer(upload = false)
        if (cancelled.get()) return SpeedResult(ping, jitter, down)
        val up = transfer(upload = true)
        return SpeedResult(ping, jitter, down, up)
    }

    private fun ping(): Pair<Int, Int> {
        val times = ArrayList<Long>()
        val addr = InetSocketAddress("1.1.1.1", 443)
        repeat(6) {
            if (cancelled.get()) return@repeat
            try {
                Socket().use { s ->
                    val t0 = System.nanoTime()
                    s.connect(addr, 3000)
                    times.add((System.nanoTime() - t0) / 1_000_000)
                }
            } catch (_: IOException) {
            }
        }
        if (times.size < 2) return -1 to -1
        val use = times.drop(1) // ilki DNS/yol isinmasi
        val avg = use.average()
        val jit = use.zipWithNext { a, b -> abs(a - b) }.average()
        onProgress("ping", avg)
        return avg.toInt() to jit.toInt()
    }

    private fun transfer(upload: Boolean): Double {
        val streams = 4
        val seconds = 8.0
        val total = AtomicLong()
        val stop = AtomicBoolean(false)
        val ex = Executors.newFixedThreadPool(streams)
        val t0 = System.nanoTime()
        repeat(streams) {
            ex.execute {
                val buf = ByteArray(64 * 1024)
                while (!stop.get() && !cancelled.get()) {
                    try {
                        if (upload) uploadOnce(buf, total, stop) else downloadOnce(buf, total, stop)
                    } catch (_: IOException) {
                        Thread.sleep(200)
                    }
                }
            }
        }
        var lastBytes = 0L
        var lastT = t0
        var mbps = 0.0
        while (!cancelled.get()) {
            Thread.sleep(250)
            val now = System.nanoTime()
            val el = (now - t0) / 1e9
            val b = total.get()
            // anlik hiz (son 250 ms) ekranda, sonuc tum surenin ortalamasi (ilk 1 sn haric degil: basit ve tutarli)
            val inst = (b - lastBytes) * 8 / ((now - lastT) / 1e9) / 1e6
            lastBytes = b; lastT = now
            onProgress(if (upload) "up" else "down", inst)
            if (el >= seconds) { mbps = b * 8 / el / 1e6; break }
        }
        stop.set(true)
        ex.shutdownNow()
        return if (cancelled.get()) -1.0 else mbps
    }

    private fun downloadOnce(buf: ByteArray, total: AtomicLong, stop: AtomicBoolean) {
        val c = URL("https://speed.cloudflare.com/__down?bytes=50000000").openConnection() as HttpURLConnection
        c.connectTimeout = 5000; c.readTimeout = 5000
        c.setRequestProperty("User-Agent", "XRNet")
        try {
            c.inputStream.use { s ->
                while (!stop.get() && !cancelled.get()) {
                    val n = s.read(buf)
                    if (n < 0) break
                    total.addAndGet(n.toLong())
                }
            }
        } finally {
            c.disconnect()
        }
    }

    private fun uploadOnce(buf: ByteArray, total: AtomicLong, stop: AtomicBoolean) {
        val size = 25_000_000
        val c = URL("https://speed.cloudflare.com/__up").openConnection() as HttpURLConnection
        c.connectTimeout = 5000; c.readTimeout = 10000
        c.doOutput = true
        c.requestMethod = "POST"
        c.setFixedLengthStreamingMode(size)
        c.setRequestProperty("Content-Type", "application/octet-stream")
        c.setRequestProperty("User-Agent", "XRNet")
        try {
            c.outputStream.use { o ->
                var left = size
                while (left > 0 && !stop.get() && !cancelled.get()) {
                    val n = minOf(left, buf.size)
                    o.write(buf, 0, n)
                    total.addAndGet(n.toLong())
                    left -= n
                }
            }
            if (!stop.get()) c.responseCode
        } catch (e: IOException) {
            if (!stop.get()) throw e
        } finally {
            c.disconnect()
        }
    }
}
