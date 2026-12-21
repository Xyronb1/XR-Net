package com.xyron.xrnet.core

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.util.concurrent.ThreadLocalRandom

/** Bayt dizisi yardimcilari (buyuk-uclu, ag sirasi). */
object Ip {
    fun u8(b: ByteArray, i: Int) = b[i].toInt() and 0xff
    fun u16(b: ByteArray, i: Int) = (u8(b, i) shl 8) or u8(b, i + 1)
    fun put16(b: ByteArray, i: Int, v: Int) { b[i] = (v ushr 8).toByte(); b[i + 1] = v.toByte() }
}

/**
 * DNS yonlendirici: uygulamalarin tum DNS sorgularini (hangi sunucuya giderse gitsin, UDP 53) Yandex DNS'in
 * standart disi portuna (1253) yollar; saglayicinin DNS engeli ve 53'u dinleyen araya girme isi bypass edilir.
 * Yandex cevap vermezse yedek sunucu, o da olmazsa Cloudflare denenir.
 * IPv6 (AAAA) ve HTTPS kaydi sorgularina bos cevap doner: uygulamalar IPv4'e yonelir (bolme yontemleri IPv4'te
 * tam calisir, TTL ayari da sadece IPv4'te).
 */
class DnsForwarder(private val hooks: NetHooks) {
    private val servers = listOf(
        InetSocketAddress("77.88.8.8", 1253),
        InetSocketAddress("77.88.8.1", 1253),
        InetSocketAddress("1.1.1.1", 53),
    )
    @Volatile private var preferred = 0

    fun resolve(q: ByteArray, len: Int): ByteArray? {
        if (len < 12) return null
        val qtype = questionType(q, len)
        if (qtype == 28 || qtype == 65) return emptyAnswer(q, len)
        val start = preferred
        for (k in servers.indices) {
            val idx = (start + k) % servers.size
            val ans = ask(servers[idx], q, len, if (idx == 2) 2500 else 1800)
            if (ans != null) {
                if (idx != preferred) { preferred = idx; hooks.log("DNS: ${servers[idx].address.hostAddress}:${servers[idx].port} kullanılıyor") }
                return ans
            }
        }
        return null
    }

    /** Alan adini IPv4 adreslerine cevirir (proxy'ye alan adiyla gelen istekler ve site testi icin). */
    fun lookupA(host: String): List<InetAddress> {
        val q = buildQuery(host) ?: return emptyList()
        val ans = resolve(q, q.size) ?: return emptyList()
        return parseA(ans)
    }

    private fun ask(server: InetSocketAddress, q: ByteArray, len: Int, timeoutMs: Int): ByteArray? {
        try {
            DatagramSocket().use { s ->
                if (!hooks.protect(s)) return null
                s.soTimeout = timeoutMs
                s.send(DatagramPacket(q, 0, len, server))
                val buf = ByteArray(4096)
                val p = DatagramPacket(buf, buf.size)
                val deadline = System.currentTimeMillis() + timeoutMs
                while (true) {
                    s.receive(p)
                    // ayni sorgu kimligi mi (gec gelen eski cevaplari atla)
                    if (p.length >= 12 && buf[0] == q[0] && buf[1] == q[1]) return buf.copyOf(p.length)
                    val left = deadline - System.currentTimeMillis()
                    if (left <= 0) return null
                    s.soTimeout = left.toInt()
                }
            }
        } catch (_: Exception) {
            return null
        }
    }

    companion object {
        /** Ilk sorunun tipi (A=1, AAAA=28, HTTPS=65); okunamazsa -1. */
        fun questionType(q: ByteArray, len: Int): Int {
            if (Ip.u16(q, 4) < 1) return -1
            val p = skipName(q, 12, len)
            return if (p + 2 <= len) Ip.u16(q, p) else -1
        }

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
