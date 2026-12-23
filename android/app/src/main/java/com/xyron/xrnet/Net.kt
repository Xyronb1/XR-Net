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
import kotlin.collections.ArrayDeque
import kotlin.math.abs

/** Hiz testi sonucu (Mbps, ms). -1 = olculemedi. */
data class SpeedResult(val pingMs: Int = -1, val jitterMs: Int = -1, val downMbps: Double = -1.0, val upMbps: Double = -1.0)

/**
 * Hiz testi: ping, indirme ve yukleme (speed.cloudflare.com, 4 paralel akis). Windows surumuyle ayni sunucular.
 * XR Net aciksa olcum diger uygulamalarla ayni yoldan, tunelin icinden gecer (gercek kullanim hizi);
 * kapaliysa hattin kendisini olcer.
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

    /**
     * Ping: ayni (acik tutulan) HTTPS baglantisinda bos istek -> ilk bayt suresi. TCP baglanti suresi olculmez:
     * VPN'de baglanti telefonun icinde aninda kurulur, gercek gidis-donusu gostermez.
     */
    private fun ping(): Pair<Int, Int> {
        val times = ArrayList<Long>()
        repeat(8) {
            if (cancelled.get()) return@repeat
            try {
                val c = URL("https://speed.cloudflare.com/__down?bytes=0").openConnection() as HttpURLConnection
                c.connectTimeout = 5000; c.readTimeout = 5000
                c.setRequestProperty("User-Agent", "XRNet")
                val t0 = System.nanoTime()
                c.inputStream.use { s -> while (s.read() >= 0) {} } // tamamen oku: baglanti tekrar kullanilsin
                times.add((System.nanoTime() - t0) / 1_000_000)
            } catch (_: IOException) {
            }
        }
        if (times.size < 4) return -1 to -1
        val use = times.drop(2) // ilk ikisi DNS + TCP + TLS kurulumu
        val avg = use.average()
        val jit = use.zipWithNext { a, b -> abs(a - b) }.average()
        onProgress("ping", avg)
        return avg.toInt() to jit.toInt()
    }

    private fun transfer(upload: Boolean): Double {
        val streams = 4
        // Yuklemenin ilk saniyeleri hatti degil, telefondaki tamponlarin dolusunu olcer: sayilmaz
        val warm = if (upload) 3.5 else 0.0
        val seconds = 8.0 + warm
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
        // Yuklemede veri once tampona toplu yazilir: 250 ms'lik dilimler bir bos bir dolu gorunur, daha uzun pencere hatti gosterir
        val window = if (upload) 5 else 1
        val marks = ArrayDeque(listOf(t0 to 0L))
        var from = t0 to 0L
        var mbps = 0.0
        while (!cancelled.get()) {
            Thread.sleep(250)
            val now = System.nanoTime()
            val el = (now - t0) / 1e9
            val b = total.get()
            if (el < warm) {
                from = now to b
                marks.clear(); marks.addLast(from)
                onProgress("up", 0.0)
                continue
            }
            // anlik hiz ekranda, sonuc olculen surenin ortalamasi
            val (lastT, lastBytes) = marks.first()
            val inst = (b - lastBytes) * 8 / ((now - lastT) / 1e9) / 1e6
            marks.addLast(now to b)
            if (marks.size > window) marks.removeFirst()
            onProgress(if (upload) "up" else "down", inst)
            if (el >= seconds) { mbps = (b - from.second) * 8 / ((now - from.first) / 1e9) / 1e6; break }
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
