package com.xyron.xrnet.core

import java.io.BufferedInputStream
import java.io.Closeable
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ConcurrentLinkedDeque
import java.util.concurrent.Executors
import java.util.concurrent.FutureTask
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.ThreadLocalRandom
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

/** Bayt dizisi yardimcilari (buyuk-uclu, ag sirasi). */
object Ip {
    fun u8(b: ByteArray, i: Int) = b[i].toInt() and 0xff
    fun u16(b: ByteArray, i: Int) = (u8(b, i) shl 8) or u8(b, i + 1)
    fun put16(b: ByteArray, i: Int, v: Int) { b[i] = (v ushr 8).toByte(); b[i + 1] = v.toByte() }
}

/** Tek bir DNS kaynagi; [ask] cevap alamazsa null doner. */
private class Upstream(val name: String, val trusted: Boolean, val ask: (q: ByteArray, len: Int) -> ByteArray?)

/**
 * DNS yonlendirici: tunele giren butun DNS sorgularini kendisi cozer.
 *  1. OpenDNS (443) ve sifreli Google DNS: saglayicinin DNS engeli atlanir. Ikisi de sorana YAKIN sunucuyu dondurur;
 *     Quad9 ve Yandex oyle yapmadigi icin Roblox resimleri, TikTok, Steam gibi siteler 10 ms yerine 50-75 ms uzaktaki
 *     sunuculardan geliyordu (2026-12-23 olcumu). O ikisi artik sadece yedek.
 *  2. Hattin kendi DNS'i ve 1.1.1.1:53: hepsi susarsa en azindan engelsiz siteler acilsin, internet kesilmesin.
 * Kaynaklar arka arkaya degil kademeli olarak birlikte denenir: ilki gecikirse digeri baslar, ilk gecerli cevap
 * kazanir. (Sirayla denemek kotu hatta sorgu basina 5+ sn surer, telefon da "internet yok" derdi.)
 * Eksik cevap (takma ad var, IP yok) kabul edilmez, siradakine sorulur: Yandex, Roblox'un resim sunucusuna
 * (tr.rbxcdn.com) boyle cevap verdigi icin oyun resimleri yuklenmiyordu.
 * IPv6 (AAAA) ve HTTPS kaydi sorgularina bos cevap doner: tunel sadece IPv4 tasir.
 */
class DnsForwarder(private val hooks: NetHooks, private val isBlocked: (String) -> Boolean = { false }) : Closeable {
    private val pool = Executors.newCachedThreadPool { r -> Thread(null, r, "xr-dns", 128 * 1024).apply { isDaemon = true } }
    private val cloudflare = DohClient("1.1.1.1", hooks)
    private val google = DohClient("8.8.8.8", hooks)

    private val trusted = listOf(
        Upstream("OpenDNS", true) { q, n -> udp(InetSocketAddress("208.67.222.222", 443), q, n) },
        Upstream("Google (şifreli)", true) { q, n -> google.query(q, n) },
        Upstream("OpenDNS 2", true) { q, n -> udp(InetSocketAddress("208.67.220.220", 443), q, n) },
        Upstream("Quad9", true) { q, n -> udp(InetSocketAddress("9.9.9.10", 9953), q, n) },
        Upstream("Cloudflare (şifreli)", true) { q, n -> cloudflare.query(q, n) },
        Upstream("Yandex", true) { q, n -> udp(InetSocketAddress("77.88.8.8", 1253), q, n) },
    )
    private val fallback = listOf(
        Upstream("hattın DNS'i", false) { q, n -> hooks.lineDns().firstNotNullOfOrNull { udp(InetSocketAddress(it, 53), q, n, 1500) } },
        Upstream("1.1.1.1", false) { q, n -> udp(InetSocketAddress("1.1.1.1", 53), q, n) },
    )

    /** En son cevap veren guvenilir kaynak; sonraki sorguda ilk o denenir. */
    @Volatile private var preferred: Upstream = trusted[0]
    @Volatile private var lastUsed: Upstream? = null
    /** Guvenilir kaynaklarin hepsi ust uste sustuysa yedekler beklemeden devreye girer; bu ana kadar gecerli. */
    @Volatile private var degradedUntil = 0L

    /** Gunluk icin: su an cevap veren kaynak. */
    val source: String get() = lastUsed?.name ?: "yok"

    private class Cached(val answer: ByteArray, val freshUntil: Long, val staleUntil: Long)

    /** Soru -> son cevap. */
    private val cache = ConcurrentHashMap<String, Cached>()
    /** Su an sorulan sorular: ayni anda gelen ayni soru ikinci kez disari gitmez. */
    private val inFlight = ConcurrentHashMap<String, FutureTask<ByteArray?>>()
    /** Engelli sitelerin adresleri: bunlara QUIC gonderilmez, uygulama bolunebilen TCP'ye doner. */
    private val blockedAddresses: MutableSet<InetAddress> = Collections.newSetFromMap(ConcurrentHashMap())

    fun isBlockedAddress(a: InetAddress) = a in blockedAddresses

    fun resolve(q: ByteArray, len: Int): ByteArray? {
        if (len < 12) return null
        val qtype = questionType(q, len)
        if (qtype == 28 || qtype == 64 || qtype == 65) return emptyAnswer(q, len)
        val key = questionKey(q, len) ?: return ask(q, len)
        val hit = cache[key]
        val t = now()
        if (hit != null && t < hit.freshUntil) return hit.answer.forQuery(q, ((hit.freshUntil - t) / 1000).toInt() + 1)
        val task = FutureTask { lookup(q.copyOf(len), len, key, hit) }
        val running = inFlight.putIfAbsent(key, task)
        if (hit != null && t < hit.freshUntil + CACHE_GRACE_MS) {
            // Yeni bitmis cevap: uygulama beklemesin, tazesi arkadan gelsin
            if (running == null) try { pool.execute { runTask(key, task) } } catch (_: Throwable) { inFlight.remove(key, task) }
            return hit.answer.forQuery(q, STALE_TTL)
        }
        if (running == null) runTask(key, task)
        return try { (running ?: task).get(TOTAL_MS + OUTAGE_MS, TimeUnit.MILLISECONDS)?.forQuery(q, null) } catch (_: Exception) { null }
    }

    private fun runTask(key: String, task: FutureTask<ByteArray?>) {
        try { task.run() } finally { inFlight.remove(key, task) }
    }

    private fun lookup(q: ByteArray, len: Int, key: String, hit: Cached?): ByteArray? {
        val start = now()
        var ans = ask(q, len)
        // Kaynaklarin hepsi aninda hata verdiyse hat o an yok demektir: eski cevap da yoksa hattin donmesini bekle
        while (ans == null && (hit == null || now() >= hit.staleUntil) && now() - start < OUTAGE_MS) {
            Thread.sleep(250)
            ans = ask(q, len)
        }
        if (ans != null && Ip.u8(ans, 3) and 0x0f == 0) {
            questionName(q, len)?.let { if (isBlocked(it)) rememberBlocked(ans) }
            val ttl = minTtl(ans)
            // Kesik (TC) cevap saklanmaz: uygulama ayni soruyu TCP'den tekrar sorar
            if (ttl > 0 && Ip.u8(ans, 2) and 0x02 == 0) {
                if (cache.size > CACHE_MAX) cache.clear()
                cache[key] = Cached(ans, now() + ttl.coerceIn(CACHE_TTL_MIN, CACHE_TTL_MAX) * 1000L, now() + CACHE_STALE_MS)
            }
            return ans
        }
        val failed = ans == null || Ip.u8(ans, 3) and 0x0f != 3 // "boyle bir site yok" gecerli bir cevaptir
        // Kaynaklar bir an sustu: suresi gecmis cevap verilir, adres genelde hala dogrudur
        if (failed && hit != null && now() < hit.staleUntil) return hit.answer.forQuery(q, STALE_TTL)
        return ans
    }

    private fun rememberBlocked(ans: ByteArray) {
        if (blockedAddresses.size > 2000) blockedAddresses.clear()
        blockedAddresses.addAll(parseA(ans))
    }

    /** Cevabin kopyasi: soranin sorgu kimligi ve ([ttl] verildiyse) kalan omru ile. */
    private fun ByteArray.forQuery(q: ByteArray, ttl: Int?) = copyOf().also {
        it[0] = q[0]; it[1] = q[1]
        if (ttl != null) setTtl(it, ttl)
    }

    private fun ask(q: ByteArray, len: Int): ByteArray? {
        val order = ArrayList<Upstream>()
        order.add(preferred)
        trusted.filterTo(order) { it !== preferred }
        val degraded = now() < degradedUntil
        val results = LinkedBlockingQueue<Pair<Upstream, ByteArray?>>()
        val start = now()
        var started = 0
        var failed = 0
        var fallbackStarted = false
        var refused: ByteArray? = null
        var partial: ByteArray? = null
        fun launch(u: Upstream) {
            try {
                pool.execute { results.add(u to try { u.ask(q, len) } catch (_: Exception) { null }) }
            } catch (_: Throwable) { // havuz kapandi ya da is parcacigi acilamadi
                results.add(u to null)
            }
        }
        while (true) {
            val el = now() - start
            if (el >= TOTAL_MS) break
            while (started < order.size && (el >= started * HEDGE_MS || failed >= started)) launch(order[started++])
            // Guvenilir kaynaklarin hepsi eksik diyorsa cevap odur; saglayicinin DNS'ine sorup sahte adres alma
            if (partial != null && failed >= order.size) return partial
            if (!fallbackStarted && (el >= (if (degraded) HEDGE_MS else FALLBACK_AFTER_MS) || failed >= order.size)) {
                fallbackStarted = true
                fallback.forEach(::launch)
            }
            if (fallbackStarted && failed >= order.size + fallback.size) break
            val nextEvent = if (started < order.size) started * HEDGE_MS
                else if (!fallbackStarted) (if (degraded) HEDGE_MS else FALLBACK_AFTER_MS) else TOTAL_MS
            val (u, ans) = results.poll((minOf(nextEvent, TOTAL_MS) - el).coerceAtLeast(1), TimeUnit.MILLISECONDS) ?: continue
            if (ans == null) { failed++; continue }
            val rcode = Ip.u8(ans, 3) and 0x0f
            if (rcode != 0 && rcode != 3) { refused = ans; failed++; continue } // SERVFAIL/REFUSED: digerine sor
            if (dangling(ans)) { if (u.trusted) partial = ans; failed++; continue }
            // Baskasinin eksik biraktigi tek bir ad icin genel tercih degismesin
            if (u.trusted) { if (partial == null) preferred = u; degradedUntil = 0 } else degradedUntil = now() + DEGRADED_MS
            if (lastUsed?.trusted != u.trusted) hooks.log("DNS: ${u.name} cevap veriyor" + if (u.trusted) "" else " (engelsiz DNS'lere ulaşılamıyor)")
            lastUsed = u
            return ans
        }
        return partial ?: refused
    }

    /** Ag degisince eski hattin tercihleri gecersiz. */
    fun reset() {
        preferred = trusted[0]
        degradedUntil = 0
        cache.clear()
        blockedAddresses.clear()
        cloudflare.close(); google.close()
    }

    override fun close() {
        pool.shutdownNow()
        cloudflare.close(); google.close()
    }

    /** Alan adini IPv4 adreslerine cevirir (proxy'ye alan adiyla gelen istekler ve site testi icin). */
    fun lookupA(host: String): List<InetAddress> {
        val q = buildQuery(host) ?: return emptyList()
        val ans = resolve(q, q.size) ?: return emptyList()
        return parseA(ans)
    }

    private fun udp(server: InetSocketAddress, q: ByteArray, len: Int, timeoutMs: Int = 2500): ByteArray? {
        DatagramSocket().use { s ->
            if (!hooks.protect(s)) return null
            s.send(DatagramPacket(q, 0, len, server))
            val buf = ByteArray(4096)
            val p = DatagramPacket(buf, buf.size)
            val deadline = now() + timeoutMs
            while (true) {
                val left = deadline - now()
                if (left <= 0) return null
                s.soTimeout = left.toInt()
                p.length = buf.size
                s.receive(p)
                // ayni sorgu kimligi mi (gec gelen eski cevaplari atla)
                if (p.length >= 12 && buf[0] == q[0] && buf[1] == q[1]) return buf.copyOf(p.length)
            }
        }
    }

    companion object {
        /** Bir kaynak bu kadar surede cevap vermezse siradaki de baslatilir. */
        private const val HEDGE_MS = 200L
        private const val FALLBACK_AFTER_MS = 2200L
        /** Android bir sorguyu 5 sn bekler; ondan once karar verilmeli. */
        private const val TOTAL_MS = 4500L
        private const val OUTAGE_MS = 3_000L
        private const val DEGRADED_MS = 60_000L
        private const val CACHE_MAX = 2000
        /** 10-20 sn omurlu kayitlar her tiklamada yeniden sorulmasin. */
        private const val CACHE_TTL_MIN = 30
        private const val CACHE_TTL_MAX = 900
        /** Omru biten cevap bu sure boyunca hemen verilir, tazesi arkadan sorulur. */
        private const val CACHE_GRACE_MS = 300_000L
        private const val STALE_TTL = 5
        private const val CACHE_STALE_MS = 3_600_000L

        private fun now() = System.nanoTime() / 1_000_000

        /** Ilk sorunun tipi (A=1, AAAA=28, HTTPS=65); okunamazsa -1. */
        fun questionType(q: ByteArray, len: Int): Int {
            if (Ip.u16(q, 4) < 1) return -1
            val p = skipName(q, 12, len)
            return if (p + 2 <= len) Ip.u16(q, p) else -1
        }

        /**
         * Onbellek anahtari: sorunun kimlik disindaki butun baytlari (EDNS dahil), yani sadece birebir ayni soru
         * eslesir. Tek sorulu normal sorgu degilse null.
         */
        private fun questionKey(q: ByteArray, len: Int): String? =
            if (Ip.u16(q, 4) == 1 && Ip.u16(q, 6) == 0) String(q, 2, len - 2, Charsets.ISO_8859_1) else null

        /** Cevap kayitlarinin en kisa omru (sn); kayit yoksa ya da okunamazsa 0. */
        fun minTtl(r: ByteArray): Int {
            try {
                var p = 12
                repeat(Ip.u16(r, 4)) { p = skipName(r, p, r.size) + 4 }
                var min = Int.MAX_VALUE
                repeat(Ip.u16(r, 6)) {
                    p = skipName(r, p, r.size)
                    val ttl = (Ip.u16(r, p + 4) shl 16) or Ip.u16(r, p + 6)
                    if (ttl in 0 until min) min = ttl
                    p += 10 + Ip.u16(r, p + 8)
                }
                return if (min == Int.MAX_VALUE) 0 else min
            } catch (_: IndexOutOfBoundsException) {
                return 0
            }
        }

        /** Butun cevap kayitlarinin omrunu en cok [ttl] saniye yapar. */
        fun setTtl(r: ByteArray, ttl: Int) {
            try {
                var p = 12
                repeat(Ip.u16(r, 4)) { p = skipName(r, p, r.size) + 4 }
                repeat(Ip.u16(r, 6)) {
                    p = skipName(r, p, r.size)
                    val old = (Ip.u16(r, p + 4) shl 16) or Ip.u16(r, p + 6)
                    if (old < 0 || old > ttl) { Ip.put16(r, p + 4, ttl ushr 16); Ip.put16(r, p + 6, ttl) }
                    p += 10 + Ip.u16(r, p + 8)
                }
            } catch (_: IndexOutOfBoundsException) {
            }
        }

        /** Sorulan alan adi (kucuk harf); okunamazsa null. */
        fun questionName(q: ByteArray, len: Int): String? {
            val sb = StringBuilder()
            var p = 12
            while (p < len) {
                val l = Ip.u8(q, p)
                if (l == 0) return sb.toString().lowercase()
                if (l > 63 || p + 1 + l > len) return null
                if (sb.isNotEmpty()) sb.append('.')
                sb.append(String(q, p + 1, l, Charsets.US_ASCII))
                p += 1 + l
            }
            return null
        }

        /** Eksik cevap: A sorgusuna takma ad (CNAME) donmus ama IP yok. */
        fun dangling(r: ByteArray): Boolean = r.size >= 12 && Ip.u8(r, 3) and 0x0f == 0 && Ip.u8(r, 2) and 0x02 == 0 &&
            Ip.u16(r, 6) > 0 && questionType(r, r.size) == 1 && parseA(r).isEmpty()

        /** Soruyu aynen geri koyan, cevapsiz (NOERROR) DNS yaniti. */
        fun emptyAnswer(q: ByteArray, len: Int): ByteArray {
            val end = minOf(skipName(q, 12, len) + 4, len)
            val r = q.copyOf(end)
            r[2] = (0x80 or (Ip.u8(q, 2) and 0x01)).toByte() // QR + RD
            r[3] = 0x80.toByte() // RA, NOERROR
            Ip.put16(r, 4, 1); Ip.put16(r, 6, 0); Ip.put16(r, 8, 0); Ip.put16(r, 10, 0)
            return r
        }

        /** Ad alanini atlar (etiketler ya da sikistirma isaretcisi); adin bittigi konumu dondurur. */
        private fun skipName(b: ByteArray, start: Int, len: Int): Int {
            var p = start
            while (p < len) {
                val l = Ip.u8(b, p)
                if (l == 0) return p + 1
                if (l and 0xc0 == 0xc0) return p + 2
                p += 1 + l
            }
            return len
        }

        /** "discord.com" icin A sorgusu; ad gecersizse null. */
        fun buildQuery(host: String): ByteArray? {
            val labels = host.trim('.').split('.')
            if (labels.any { it.isEmpty() || it.length > 63 } || host.length > 253) return null
            val out = java.io.ByteArrayOutputStream()
            val id = ThreadLocalRandom.current().nextInt(1, 65535)
            out.write(byteArrayOf((id ushr 8).toByte(), id.toByte(), 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0))
            for (l in labels) {
                val b = l.toByteArray(Charsets.US_ASCII)
                out.write(b.size); out.write(b)
            }
            out.write(byteArrayOf(0, 0, 1, 0, 1))
            return out.toByteArray()
        }

        /** Cevaptaki A kayitlarini okur. */
        fun parseA(r: ByteArray): List<InetAddress> {
            val out = ArrayList<InetAddress>()
            try {
                if (r.size < 12 || Ip.u8(r, 3) and 0x0f != 0) return out
                val qd = Ip.u16(r, 4)
                val an = Ip.u16(r, 6)
                var p = 12
                repeat(qd) { p = skipName(r, p, r.size) + 4 }
                repeat(an) {
                    p = skipName(r, p, r.size)
                    val type = Ip.u16(r, p)
                    val rdlen = Ip.u16(r, p + 8)
                    p += 10
                    if (type == 1 && rdlen == 4 && p + 4 <= r.size) out.add(InetAddress.getByAddress(r.copyOfRange(p, p + 4)))
                    p += rdlen
                }
            } catch (_: IndexOutOfBoundsException) {
            }
            return out
        }
    }
}

/**
 * Sifreli DNS (DoH, RFC 8484) istemcisi. IP adresine baglanildigi icin site adi (SNI) gitmez, DPI ismi goremez.
 * Acik TLS baglantilari sonraki sorgular icin saklanir.
 */
private class DohClient(private val ip: String, private val hooks: NetHooks) {
    private class Conn(val sock: SSLSocket) { val inp = BufferedInputStream(sock.inputStream); var last = System.nanoTime() }

    private val idle = ConcurrentLinkedDeque<Conn>()

    fun query(q: ByteArray, len: Int): ByteArray? {
        while (true) {
            val c = idle.pollFirst() ?: break
            if (System.nanoTime() - c.last < IDLE_NS) {
                // Sunucu bekleyen baglantiyi kapatmis olabilir; o zaman yenisiyle bir kez daha denenir
                try { return exchange(c, q, len) } catch (_: IOException) {}
            }
            SocksServer.closeQuietly(c.sock)
        }
        val c = open()
        return try {
            exchange(c, q, len)
        } catch (e: IOException) {
            SocksServer.closeQuietly(c.sock)
            throw e
        }
    }

    fun close() {
        while (true) SocksServer.closeQuietly((idle.pollFirst() ?: return).sock)
    }

    private fun open(): Conn {
        val raw = Socket()
        try {
            if (!hooks.protect(raw)) throw IOException("protect")
            raw.connect(InetSocketAddress(ip, 443), TIMEOUT_MS)
            raw.soTimeout = TIMEOUT_MS
            val ssl = (SSLSocketFactory.getDefault() as SSLSocketFactory).createSocket(raw, ip, 443, true) as SSLSocket
            ssl.startHandshake()
            if (!hooks.verifyTls(ip, ssl.session)) throw IOException("sertifika")
            return Conn(ssl)
        } catch (e: Exception) {
            SocksServer.closeQuietly(raw)
            throw e as? IOException ?: IOException(e)
        }
    }

    private fun exchange(c: Conn, q: ByteArray, len: Int): ByteArray {
        val head = "POST /dns-query HTTP/1.1\r\nHost: $ip\r\nContent-Type: application/dns-message\r\n" +
            "Accept: application/dns-message\r\nContent-Length: $len\r\n\r\n"
        c.sock.outputStream.apply { write(head.toByteArray(Charsets.US_ASCII) + q.copyOf(len)); flush() }
        val status = readLine(c)
        var size = -1
        var keep = true
        while (true) {
            val line = readLine(c)
            if (line.isEmpty()) break
            val key = line.substringBefore(':').trim().lowercase()
            val value = line.substringAfter(':', "").trim()
            if (key == "content-length") size = value.toIntOrNull() ?: -1
            if (key == "connection" && value.equals("close", ignoreCase = true)) keep = false
        }
        if (status.split(' ').getOrNull(1) != "200" || size !in 12..65535) throw IOException("DoH: $status")
        val body = ByteArray(size)
        var off = 0
        while (off < size) {
            val n = c.inp.read(body, off, size - off)
            if (n < 0) throw IOException("DoH: yarım cevap")
            off += n
        }
        c.last = System.nanoTime()
        if (keep && idle.size < 4) idle.addFirst(c) else SocksServer.closeQuietly(c.sock)
        return body
    }

    private fun readLine(c: Conn): String {
        val sb = StringBuilder()
        while (sb.length < 8192) {
            val b = c.inp.read()
            if (b < 0) throw IOException("DoH: bağlantı kapandı")
            if (b == '\n'.code) return sb.toString().trimEnd('\r')
            sb.append(b.toChar())
        }
        throw IOException("DoH: satır çok uzun")
    }

    private companion object {
        const val TIMEOUT_MS = 3500
        const val IDLE_NS = 20_000_000_000L
    }
}
