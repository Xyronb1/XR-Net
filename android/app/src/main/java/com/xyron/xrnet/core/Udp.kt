package com.xyron.xrnet.core

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutorService

/**
 * DNS yonlendirici: uygulamalarin tum DNS sorgularini (hangi sunucuya giderse gitsin, UDP 53) Yandex DNS'in
 * standart disi portuna (1253) yollar; saglayicinin DNS engeli ve 53'u dinleyen araya girme isi bypass edilir.
 * Yandex cevap vermezse yedek sunucu, o da olmazsa Cloudflare denenir.
 * IPv6 (AAAA) ve HTTPS kaydi sorgularina bos cevap doner: tunel sadece IPv4 tasir, uygulamalar IPv4'e yonelir.
 */
class DnsForwarder(private val hooks: NetHooks) {
    private val servers = listOf(
        InetSocketAddress("77.88.8.8", 1253),
        InetSocketAddress("77.88.8.1", 1253),
        InetSocketAddress("1.1.1.1", 53),
    )
    @Volatile var preferred = 0
        private set

    fun resolve(q: ByteArray, len: Int): ByteArray? {
        if (len < 12) return null
        val qtype = questionType(q, len)
        if (qtype == 28 || qtype == 65) return emptyAnswer(q, len)
        val start = preferred
        for (k in servers.indices) {
            val idx = (start + k) % servers.size
            val ans = ask(servers[idx], q, len, if (idx == 2) 2500 else 1800)
            if (ans != null) {
                if (idx != preferred) { preferred = idx; hooks.log("DNS: ${servers[idx]} kullanılıyor") }
                return ans
            }
        }
        return null
    }

    private fun ask(server: InetSocketAddress, q: ByteArray, len: Int, timeoutMs: Int): ByteArray? {
        try {
            DatagramSocket().use { s ->
                hooks.protect(s)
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
        } catch (_: SocketTimeoutException) {
            return null
        } catch (_: Exception) {
            return null
        }
    }

    companion object {
        /** Ilk sorunun tipi (A=1, AAAA=28, HTTPS=65); okunamazsa -1. */
        fun questionType(q: ByteArray, len: Int): Int {
            if (Ip.u16(q, 4) < 1) return -1
            var p = 12
            while (p < len) {
                val l = Ip.u8(q, p)
                if (l == 0) { p++; break }
                if (l and 0xc0 != 0) { p += 2; break }
                p += 1 + l
            }
            return if (p + 2 <= len) Ip.u16(q, p) else -1
        }

        /** Soruyu aynen geri koyan, cevapsiz (NOERROR) DNS yaniti. */
        fun emptyAnswer(q: ByteArray, len: Int): ByteArray {
            var p = 12
            while (p < len) {
                val l = Ip.u8(q, p)
                if (l == 0) { p++; break }
                p += 1 + l
            }
            val end = minOf(p + 4, len)
            val r = q.copyOf(end)
            r[2] = (0x80 or (Ip.u8(q, 2) and 0x01)).toByte() // QR + RD
            r[3] = 0x80.toByte() // RA, NOERROR
            Ip.put16(r, 4, 1); Ip.put16(r, 6, 0); Ip.put16(r, 8, 0); Ip.put16(r, 10, 0)
            return r
        }
    }
}

/**
 * Tunelden gelen UDP: DNS -> DnsForwarder, QUIC (UDP 443) -> dusurulur (uygulamalar TCP'ye doner, o da
 * bolunerek gider), digerleri (oyun trafigi vb.) korunmus bir sokete aynen aktarilir.
 */
class UdpRelay(
    private val hooks: NetHooks,
    private val dns: DnsForwarder,
    private val pool: ExecutorService,
    private val toTun: (ByteArray) -> Unit,
    private val blockQuic: () -> Boolean,
) {
    private class Flow(val sock: DatagramSocket, val src: Int, val srcPort: Int, val dst: Int, val dstPort: Int) {
        @Volatile var last = System.currentTimeMillis()
    }

    private val flows = ConcurrentHashMap<Long, Flow>()
    var dnsQueries = 0L
        private set

    fun handle(p: IpPacket) {
        val b = p.buf
        val o = p.ihl
        if (p.totalLen < o + 8) return
        val srcPort = Ip.u16(b, o)
        val dstPort = Ip.u16(b, o + 2)
        val dLen = minOf(Ip.u16(b, o + 4) - 8, p.totalLen - o - 8)
        if (dLen < 0) return
        val data = b.copyOfRange(o + 8, o + 8 + dLen)
        val src = p.src
        val dst = p.dst

        if (dstPort == 53) {
            dnsQueries++
            pool.execute {
                val ans = dns.resolve(data, data.size) ?: return@execute
                toTun(Build.udp(dst, 53, src, srcPort, ans, 0, ans.size))
            }
            return
        }
        if (dstPort == 443 && blockQuic()) return

        val key = (srcPort.toLong() shl 48) or (dst.toLong() and 0xffffffffL shl 16) or dstPort.toLong()
        var f = flows[key]
        if (f == null) {
            val s = try { DatagramSocket() } catch (_: Exception) { return }
            hooks.protect(s)
            f = Flow(s, src, srcPort, dst, dstPort)
            flows[key] = f
            val flow = f
            pool.execute { readLoop(key, flow) }
        }
        f.last = System.currentTimeMillis()
        try {
            f.sock.send(DatagramPacket(data, data.size, InetAddress.getByAddress(Ip.ipBytes(dst)), dstPort))
        } catch (_: Exception) {
        }
    }

    private fun readLoop(key: Long, f: Flow) {
        val buf = ByteArray(65535)
        val p = DatagramPacket(buf, buf.size)
        try {
            f.sock.soTimeout = 30_000
            while (!f.sock.isClosed) {
                try {
                    f.sock.receive(p)
                } catch (_: SocketTimeoutException) {
                    if (System.currentTimeMillis() - f.last > 120_000) break else continue
                }
                f.last = System.currentTimeMillis()
                // Cevap MTU'yu asarsa (parcalanma) tunele sigmaz; buyuk cevaplar zaten nadir
                if (p.length > 1472) continue
                toTun(Build.udp(f.dst, f.dstPort, f.src, f.srcPort, buf, 0, p.length))
            }
        } catch (_: Exception) {
        } finally {
            f.sock.close()
            flows.remove(key, f)
        }
    }

    fun closeAll() {
        for (f in flows.values) f.sock.close()
        flows.clear()
    }
}
