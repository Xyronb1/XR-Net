package com.xyron.xrnet.core

import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.DataInputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicInteger
import javax.net.ssl.SNIHostName
import javax.net.ssl.SSLContext
import java.nio.ByteBuffer
import kotlin.concurrent.thread

/**
 * Proxy'nin yontem secimini yerel bir "DPI'li sunucu" ile dener: 127.0.0.x:443 dinlenir, gelen ilk istege gore
 * cevap verilir, baglanti kesilir ya da susulur. Internet gerekmez.
 */
class SocksServerTest {
    private enum class Verdict { Answer, Cut, Silent, Slow }

    private val closeables = ArrayList<java.io.Closeable>()
    private val attempts = AtomicInteger()
    private var method = Desync.PROFILES[0]
    private val srv = SocksServer(object : NetHooks {}, { method }, "u", "p", FAKE_DNS, maxTcp = 40, userSites = setOf("liste.test")).also { it.start() }

    @After fun tearDown() {
        srv.stop()
        closeables.forEach { it.close() }
    }

    /** TLS istegi tek TCP parcasinda ve tek kayitta geldiyse [whole], herhangi bir sekilde bolunmusse [split]. */
    private fun dpiServer(ip: String, whole: Verdict, split: Verdict, port: Int = 443) {
        val ss = ServerSocket()
        ss.bind(InetSocketAddress(ip, port))
        closeables.add(ss)
        thread(isDaemon = true) {
            while (true) {
                val s = try { ss.accept() } catch (_: Exception) { return@thread }
                thread(isDaemon = true) {
                    attempts.incrementAndGet()
                    try {
                        val b = ByteArray(16384)
                        val n = s.getInputStream().read(b) // sadece ilk TCP parcasi
                        val complete = n > 9 && Ip.u16(b, 3) + 5 == n && (Ip.u8(b, 6) shl 16 or Ip.u16(b, 7)) + 9 == n
                        when (if (complete) whole else split) {
                            Verdict.Answer -> { s.getOutputStream().write(SERVER_HELLO); Thread.sleep(300); s.close() }
                            Verdict.Cut -> { s.setSoLinger(true, 0); s.close() }
                            Verdict.Silent -> Thread.sleep(60_000)
                            Verdict.Slow -> { Thread.sleep(3_000); s.getOutputStream().write(SERVER_HELLO); Thread.sleep(300); s.close() }
                        }
                    } catch (_: Exception) {
                    }
                }
            }
        }
    }

    private fun hello(host: String): ByteArray {
        val e = SSLContext.getDefault().createSSLEngine(host, 443)
        e.useClientMode = true
        e.sslParameters = e.sslParameters.apply { serverNames = listOf(SNIHostName(host)) }
        val out = ByteBuffer.allocate(20_000)
        e.wrap(ByteBuffer.allocate(0), out)
        return out.array().copyOf(out.position())
    }

    private fun socks(ip: String, port: Int): Socket {
        val s = Socket("127.0.0.1", srv.port)
        s.soTimeout = 40_000
        val o = s.getOutputStream()
        val i = DataInputStream(s.getInputStream())
        o.write(byteArrayOf(5, 1, 2)); i.readFully(ByteArray(2))
        o.write(byteArrayOf(1, 1, 'u'.code.toByte(), 1, 'p'.code.toByte())); i.readFully(ByteArray(2))
        o.write(byteArrayOf(5, 1, 0, 1) + InetAddress.getByName(ip).address + byteArrayOf((port ushr 8).toByte(), port.toByte()))
        val rep = ByteArray(10).also { i.readFully(it) }
        if (rep[1].toInt() != 0) { s.close(); throw java.net.ConnectException("socks ${rep[1]}") }
        return s
    }

    /** Siteyi acar; sunucunun cevabi uygulamaya aynen ulastiysa true. */
    private fun opens(ip: String, host: String, port: Int = 443): Boolean = socks(ip, port).use { s ->
        s.getOutputStream().write(hello(host))
        val got = ByteArray(SERVER_HELLO.size)
        try {
            DataInputStream(s.getInputStream()).readFully(got)
            got.contentEquals(SERVER_HELLO)
        } catch (_: java.io.IOException) {
            false
        }
    }

    @Test fun engelliSiteBolunerekAcilir() {
        dpiServer("127.0.0.11", whole = Verdict.Cut, split = Verdict.Answer)
        assertTrue(opens("127.0.0.11", "www.liste.test"))
        assertEquals("listedeki site ilk denemede yontemle acilmali", 1, attempts.get())
        assertTrue(opens("127.0.0.11", "bilinmeyen.test"))
        assertTrue("listede olmayan engelli site de acilir ve ogrenilir", srv.siteMethod("bilinmeyen.test")!!.touchesPackets)
    }

    /** Discord'un ses sunuculari: saglayici engelli adi 443 disindaki portlarda da kesiyor. */
    @Test fun sesSunucusununPortundaDaEngelAsilir() {
        dpiServer("127.0.0.20", whole = Verdict.Cut, split = Verdict.Answer, port = 2053)
        assertTrue(opens("127.0.0.20", "istanbul1.discord.media", 2053))
        assertEquals(1, attempts.get())
    }

    /** TCP parcalarini birlestirip bakan kutu: sadece kaydi bolup tek parcada yollayan yontem gecer, ilk birkac denemede bulunmali. */
    @Test fun parcalariBirlestirenKutuTekParcaKayitlaAsilir() {
        val ss = ServerSocket()
        ss.bind(InetSocketAddress("127.0.0.21", 2053))
        closeables.add(ss)
        thread(isDaemon = true) {
            while (true) {
                val s = try { ss.accept() } catch (_: Exception) { return@thread }
                attempts.incrementAndGet()
                val b = ByteArray(16384)
                val n = s.getInputStream().read(b)
                var at = 0
                var records = 0
                while (at + 5 <= n) { at += 5 + Ip.u16(b, at + 3); records++ }
                if (at == n && records > 1) { s.getOutputStream().write(SERVER_HELLO); Thread.sleep(100) } else s.setSoLinger(true, 0)
                s.close()
            }
        }
        assertTrue(opens("127.0.0.21", "istanbul1.discord.media", 2053))
        assertTrue("${attempts.get()} deneme", attempts.get() <= 3)
        assertEquals("tr-rec", srv.siteMethod("istanbul1.discord.media")!!.id)
    }

    @Test fun engelsizSiteyeDokunulmaz() {
        dpiServer("127.0.0.18", whole = Verdict.Answer, split = Verdict.Cut)
        assertTrue(opens("127.0.0.18", "normal.test"))
        assertEquals(1, attempts.get())
        assertFalse(srv.splittingBroken)
    }

    /** Zayif sinyal: cevap gec geliyorsa calisan ilk baglanti kapatilmaz, sure uzamaz. */
    @Test fun gecikenCevapBaglantiyiDusurmez() {
        dpiServer("127.0.0.19", whole = Verdict.Slow, split = Verdict.Slow)
        val t0 = System.nanoTime()
        assertTrue(opens("127.0.0.19", "yavas.test"))
        val ms = (System.nanoTime() - t0) / 1_000_000
        assertTrue("ilk baglantinin cevabi kullanilmali ($ms ms)", ms < 3_900)
        assertEquals("yavaslik engel diye hatirlanmamali", null, srv.siteMethod("yavas.test"))
    }

    @Test fun genelYontemTutmazsaCalisanBulunurVeHatirlanir() {
        method = Desync.PLAIN
        dpiServer("127.0.0.12", whole = Verdict.Cut, split = Verdict.Answer)
        assertTrue(opens("127.0.0.12", "engelli.test"))
        val first = attempts.get()
        assertTrue(first > 1)
        assertTrue(srv.siteMethod("engelli.test")!!.touchesPackets)
        assertTrue(opens("127.0.0.12", "engelli.test"))
        assertEquals("ikinci acilis dogrudan calisan yontemle baslamali", first + 1, attempts.get())
    }

    /** Asil hata: bolmeyi gecirmeyen hatta her sey kapali kaliyordu. */
    @Test fun hatBolmeyiBozuyorsaInternetYineCalisir() {
        dpiServer("127.0.0.13", whole = Verdict.Answer, split = Verdict.Cut)
        for (i in 1..3) assertTrue("site $i", opens("127.0.0.13", "site$i.liste.test"))
        assertTrue(srv.splittingBroken)
        val before = attempts.get()
        assertTrue(opens("127.0.0.13", "yeni.liste.test"))
        assertEquals("artik once dokunulmamis istek denenmeli", before + 1, attempts.get())
        srv.networkChanged()
        assertFalse(srv.splittingBroken)
    }

    /** Ogrenilen yontem bir sonraki acilista (ayni hatta) denemesiz kullanilir. */
    @Test fun ogrenilenYontemYeniOturumaTasinir() {
        method = Desync.PLAIN
        dpiServer("127.0.0.17", whole = Verdict.Cut, split = Verdict.Answer)
        assertTrue(opens("127.0.0.17", "engelli.test"))
        val saved = srv.exportMethods()
        assertEquals(1, saved.size)
        srv.networkChanged()
        srv.importMethods(saved + "bozuk" + "yok.test=olmayan")
        val before = attempts.get()
        assertTrue(opens("127.0.0.17", "engelli.test"))
        assertEquals("ilk denemede acilmali", before + 1, attempts.get())
    }

    @Test fun hatYokluguSunucuHatasindanAyrilir() {
        val inner = java.io.IOException("connect failed: ENETUNREACH (Network is unreachable)")
        assertTrue(SocksServer.noRoute(java.net.ConnectException("failed to connect to /1.1.1.1").apply { initCause(inner) }))
        assertTrue(!SocksServer.noRoute(java.net.ConnectException("connect failed: ECONNREFUSED (Connection refused)")))
        assertTrue(!SocksServer.noRoute(java.net.NoRouteToHostException("No route to host")))
    }

    @Test fun dnsOmruEnKisaKayittanOkunur() {
        val q = DnsForwarder.buildQuery("ornek.test")!!
        fun rec(ttl: Int) = byteArrayOf(0xc0.toByte(), 12, 0, 1, 0, 1, 0, 0, (ttl ushr 8).toByte(), ttl.toByte(), 0, 4, 1, 2, 3, 4)
        val a = q + rec(300) + rec(60)
        a[7] = 2
        assertEquals(60, DnsForwarder.minTtl(a))
        assertEquals(0, DnsForwarder.minTtl(q))
        assertEquals("yarim cevap", 0, DnsForwarder.minTtl(a.copyOf(q.size + 5)))
        assertEquals("IP'li cevap tam", false, DnsForwarder.dangling(a))
        val alias = q + byteArrayOf(0xC0.toByte(), 12, 0, 5, 0, 1, 0, 0, 0, 20, 0, 2, 0xC0.toByte(), 18)
        alias[7] = 1
        assertEquals("takma ad var, IP yok", true, DnsForwarder.dangling(alias))
        assertEquals("kayit yoksa normal cevap", false, DnsForwarder.dangling(q))
        DnsForwarder.setTtl(a, 100)
        assertEquals("omur sadece kisalir", 60, DnsForwarder.minTtl(a))
        DnsForwarder.setTtl(a, 5)
        assertEquals(5, DnsForwarder.minTtl(a))
        assertEquals("ornek.test", DnsForwarder.questionName(q, q.size))
    }

    @Test fun siteListesiAltAlanlariKapsar() {
        assertTrue(Sites.blocked("tr.rbxcdn.com"))
        assertTrue(Sites.blocked("discord.com"))
        assertFalse(Sites.blocked("notdiscord.com"))
        assertFalse(Sites.blocked("youtube.com"))
        assertTrue(Sites.methodFirst("www.youtube.com"))
        assertTrue(Sites.methodFirst("a.b.ozel.com", setOf("ozel.com")))
        assertFalse(Sites.methodFirst("www.google.com"))
    }

    @Test fun susanHatMakulSuredeAcilir() {
        dpiServer("127.0.0.14", whole = Verdict.Answer, split = Verdict.Silent)
        val t0 = System.nanoTime()
        assertTrue(opens("127.0.0.14", "sessiz.liste.test"))
        assertTrue("bir zaman asimindan sonra acilmali", (System.nanoTime() - t0) / 1_000_000_000 < 5)
    }

    @Test fun hicAcilmayanSiteBaglantiyiKapatir() {
        dpiServer("127.0.0.15", whole = Verdict.Cut, split = Verdict.Cut)
        assertFalse(opens("127.0.0.15", "kapali.test"))
        assertFalse(opens("127.0.0.15", "kapali.test"))
        assertEquals("her acilista 5 deneme", 10, attempts.get())
    }

    /** Yuzlerce baglanti acan uygulama fazlasini alamaz ama DNS yolu acik kalir; baglantilar kapaninca yer acilir. */
    @Test fun baglantiSiniriAsilincaServisAyaktaKalir() {
        dpiServer("127.0.0.16", whole = Verdict.Answer, split = Verdict.Answer)
        val held = ArrayList<Socket>()
        var refused = 0
        repeat(60) { try { held.add(socks("127.0.0.16", 443)) } catch (_: java.net.ConnectException) { refused++ } }
        assertEquals(40, held.size)
        assertEquals(20, refused)
        socks(FAKE_DNS, 53).close()
        held.forEach { it.close() }
        val until = System.nanoTime() + 5_000_000_000
        while (srv.active > 0 && System.nanoTime() < until) Thread.sleep(20)
        assertTrue(opens("127.0.0.16", "sonra.test"))
    }

    @Test(expected = java.net.ConnectException::class) fun sahteDnsSifreliDnsiReddeder() { socks(FAKE_DNS, 853).close() }

    @Test fun ipv6SorgusunaBosCevapTcpUzerinden() {
        val q = DnsForwarder.buildQuery("ornek.test")!!
        q[q.size - 3] = 28 // A -> AAAA
        socks(FAKE_DNS, 53).use { s ->
            s.getOutputStream().write(byteArrayOf(0, q.size.toByte()) + q)
            val i = DataInputStream(s.getInputStream())
            val a = ByteArray(i.readUnsignedShort()).also { i.readFully(it) }
            assertArrayEquals(q.copyOf(2), a.copyOf(2))
            assertEquals("cevap kaydi olmamali", 0, Ip.u16(a, 6))
            assertEquals("hata kodu olmamali", 0, Ip.u8(a, 3) and 0x0f)
        }
    }

    private companion object {
        const val FAKE_DNS = "10.111.0.2"
        val SERVER_HELLO = byteArrayOf(0x16, 3, 3, 0, 4, 2, 0, 0, 0)
    }
}
