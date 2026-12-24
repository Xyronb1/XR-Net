package com.xyron.xrnet.core

import java.io.BufferedInputStream
import java.io.Closeable
import java.io.DataInputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.ConnectException
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketAddress
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.nio.channels.DatagramChannel
import java.nio.channels.SelectionKey
import java.nio.channels.Selector
import java.security.MessageDigest
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.Semaphore
import java.util.concurrent.ThreadFactory
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

/**
 * Yerel SOCKS5 sunucusu (sadece 127.0.0.1, kullanici adi/sifreli). Telefonun trafigini VPN'den alan
 * hev-socks5-tunnel buraya baglanir; biz de hedefe telefonun kendi TCP'siyle baglanip ilk paketi
 * (TLS ClientHello / HTTP istegi) secilen yontemle bolerek yollariz. ByeDPI'in Android'deki yapisi da budur.
 *
 * Engelli oldugu bilinmeyen sitelere dokunulmaz ([Sites]). Site acilmazsa (baglanti kesildi, TLS uyarisi) ayni
 * hedefe yeni soketle siradaki yontem denenir; sadece cevap gecikiyorsa ilk baglanti KAPATILMAZ, digeri onunla yarisir
 * ve ilk cevap veren kazanir: zayif sinyalde calisan baglanti bosa gitmez. Tutan yontem o site icin hatirlanir.
 * Denemelerden biri her zaman hic dokunulmamis istektir: XR Net'siz acilan her yer XR Net aciken de acilir.
 *
 * Android'e bagli degil: ayni kod Linux'ta test duzeneginde calisir (LinuxHarness).
 */
class SocksServer(
    private val hooks: NetHooks,
    private val method: () -> Method,
    private val user: String,
    private val pass: String,
    /**
     * VPN'de DNS sunucusu olarak gosterilen sahte adres. TCP 53 de burada cozulur; diger portlar reddedilir ki
     * Android'in otomatik sifreli DNS'i (853) hemen vazgecip normal sorguya donsun.
     */
    private val fakeDns: String? = null,
    /** Ayni anda en cok bu kadar TCP baglantisi: yuzlerce baglanti acan uygulama (torrent) bellegi bitirip servisi cokertmesin. */
    maxTcp: Int = 600,
    /** Kullanicinin listesindeki siteler; engelli kabul edilir. */
    private val userSites: Set<String> = emptySet(),
    /** Yontemi kullanici elle sectiyse her siteye uygulanir. */
    private val everySite: Boolean = false,
) {
    private val tcpSlots = Semaphore(maxTcp)
    /** TCP'ye ek pay: baglantilar dolsa bile DNS ve UDP calismaya devam eder. */
    private val sessionSlots = Semaphore(maxTcp + 300)
    private val fullWarned = java.util.concurrent.atomic.AtomicBoolean(false)
    private val server = ServerSocket()
    val port: Int get() = server.localPort
    @Volatile private var running = false

    private val pool = Executors.newCachedThreadPool(object : ThreadFactory {
        private val n = AtomicInteger()
        override fun newThread(r: Runnable) = Thread(null, r, "xr-" + n.incrementAndGet(), 256 * 1024).apply { isDaemon = true }
    })
    private val open: MutableSet<Closeable> = Collections.newSetFromMap(ConcurrentHashMap()) // newKeySet API 24 ister
    val dns = DnsForwarder(hooks) { Sites.blocked(it, userSites) }
    private val udpSel: Selector = Selector.open()
    private val udpQueue = ConcurrentLinkedQueue<Pair<DatagramChannel, Assoc>>()

    /** Hangi sitede hangi yontem calisti (bir sonraki baglanti dogrudan onunla baslar). */
    private val siteMethods = ConcurrentHashMap<String, Method>()
    /** Sitede ise yaramadigi gorulen yontemler: sonraki baglantilarda once denenmemisler gelir. */
    private val siteFailed = ConcurrentHashMap<String, Set<String>>()
    /** Bolunmus istekle acilmayip dokunulmamis istekle acilan site sayisi (hat bolmeyi bozuyor demektir). */
    private val plainWins = AtomicInteger()
    /** Bolunmus istekle acilan site baglantisi sayisi. */
    private val splitWins = AtomicInteger()
    val bytesUp = AtomicLong()
    val bytesDown = AtomicLong()
    val retried = AtomicLong()
    /** Teshis sayaclari (Gunluk'te gosterilir): hev'den gelen TCP/UDP oturumlari, DNS cevaplari. */
    val tcpSessions = AtomicLong()
    val udpSessions = AtomicLong()
    val dnsOk = AtomicLong()
    val dnsFail = AtomicLong()
    private val activeConns = AtomicInteger()
    private val udpProtectWarned = java.util.concurrent.atomic.AtomicBoolean(false)
    private val tcpProtectWarned = java.util.concurrent.atomic.AtomicBoolean(false)
    val active: Int get() = activeConns.get()

    fun start(bindPort: Int = 0) {
        server.reuseAddress = true
        server.bind(InetSocketAddress(LOOPBACK, bindPort), 512)
        running = true
        Thread({ acceptLoop() }, "xr-socks").apply { isDaemon = true; start() }
        Thread({ hooks.realtime(); udpLoop() }, "xr-udp").apply { isDaemon = true; start() }
    }

    fun stop() {
        running = false
        closeQuietly(server)
        closeQuietly(udpSel)
        for (c in open) closeQuietly(c)
        open.clear()
        pool.shutdownNow()
        dns.close()
    }

    /** Ag degisti: site yontemleri ve DNS tercihi eski hatta aitti. */
    fun networkChanged() {
        siteMethods.clear()
        siteFailed.clear()
        responseMs = 0
        plainWins.set(0)
        splitWins.set(0)
        dns.reset()
    }

    /** Ogrenilen site yontemleri ("site=yontem"): ayni hatta bir sonraki acilis denemesiz baslasin diye saklanir. */
    fun exportMethods(max: Int = 300): Set<String> = siteMethods.entries
        .filter { it.value != Desync.PLAIN } // tek seferlik bir aksama "bu sitede bolme" diye kalici olmasin
        .take(max).mapTo(HashSet()) { "${it.key}=${it.value.id}" }

    fun importMethods(saved: Set<String>) {
        for (line in saved) {
            val m = Desync.find(line.substringAfter('=', "")) ?: continue
            if (m.needsTtl && !hooks.canSetTtl()) continue
            siteMethods.putIfAbsent(line.substringBefore('='), m)
        }
    }

    /** Bu hat bolunmus istekleri gecirmiyor mu (dokunulmamis istek calisiyor, bolunmusler calismiyor). */
    val splittingBroken: Boolean get() = plainWins.get() >= 3 && splitWins.get() == 0

    /** Site icin hatirlanan yontem (yoksa null: genel yontem calisiyor demektir). */
    fun siteMethod(host: String): Method? = siteMethods[host]

    private fun acceptLoop() {
        while (running) {
            val c = try {
                server.accept()
            } catch (_: Exception) {
                if (!running) break
                Thread.sleep(50) // dosya tanimlayicisi bittiyse donup durmasin
                continue
            }
            if (!sessionSlots.tryAcquire()) { closeQuietly(c); continue }
            open.add(c)
            try {
                pool.execute { try { handle(c) } finally { sessionSlots.release() } }
            } catch (_: Throwable) { // is parcacigi acilamadi (bellek) dahil: servis cokmesin, bu baglanti dussun
                sessionSlots.release()
                open.remove(c)
                closeQuietly(c)
            }
        }
    }

    // ---- SOCKS5 el sikismasi (RFC 1928 + kullanici/sifre RFC 1929) ----

    private class Request(val cmd: Int, val addr: InetAddress, val port: Int)

    private fun handle(c: Socket) {
        open.add(c)
        if (!running) { closeQuietly(c); open.remove(c); return }
        try {
            c.tcpNoDelay = true
            c.soTimeout = HANDSHAKE_TIMEOUT
            val inp = DataInputStream(BufferedInputStream(c.getInputStream(), 16384))
            val out = c.getOutputStream()
            if (!greet(inp, out)) return
            val req = readRequest(inp, out) ?: return
            c.soTimeout = 0
            when (req.cmd) {
                1 -> connect(c, inp, out, req)
                3 -> udpAssociate(c, inp, out)
                else -> reply(out, 7)
            }
        } catch (_: Throwable) { // bellek hatasi dahil: sadece bu baglanti dussun
        } finally {
            open.remove(c)
            closeQuietly(c)
        }
    }

    private fun greet(inp: DataInputStream, out: OutputStream): Boolean {
        if (inp.readUnsignedByte() != 5) return false
        val methods = ByteArray(inp.readUnsignedByte())
        inp.readFully(methods)
        if (methods.none { it.toInt() == 2 }) {
            out.write(byteArrayOf(5, 0xff.toByte())); out.flush()
            return false
        }
        out.write(byteArrayOf(5, 2)); out.flush()
        if (inp.readUnsignedByte() != 1) return false
        val u = ByteArray(inp.readUnsignedByte()).also { inp.readFully(it) }
        val p = ByteArray(inp.readUnsignedByte()).also { inp.readFully(it) }
        val ok = MessageDigest.isEqual(u, user.toByteArray()) and MessageDigest.isEqual(p, pass.toByteArray())
        out.write(byteArrayOf(1, if (ok) 0 else 1)); out.flush()
        return ok
    }

    private fun readRequest(inp: DataInputStream, out: OutputStream): Request? {
        if (inp.readUnsignedByte() != 5) return null
        val cmd = inp.readUnsignedByte()
        inp.readUnsignedByte()
        val addr: InetAddress? = when (inp.readUnsignedByte()) {
            1 -> InetAddress.getByAddress(ByteArray(4).also { inp.readFully(it) })
            4 -> InetAddress.getByAddress(ByteArray(16).also { inp.readFully(it) })
            3 -> {
                val name = String(ByteArray(inp.readUnsignedByte()).also { inp.readFully(it) }, Charsets.US_ASCII)
                dns.lookupA(name).firstOrNull()
            }
            else -> { reply(out, 8); return null }
        }
        val port = inp.readUnsignedShort()
        if (addr == null) { reply(out, 4); return null }
        return Request(cmd, addr, port)
    }

    private fun reply(out: OutputStream, rep: Int, bind: InetAddress? = null, bindPort: Int = 0) {
        val a = (bind as? Inet4Address)?.address ?: byteArrayOf(0, 0, 0, 0)
        out.write(byteArrayOf(5, rep.toByte(), 0, 1, a[0], a[1], a[2], a[3], (bindPort ushr 8).toByte(), bindPort.toByte()))
        out.flush()
    }

    // ---- TCP ----

    /**
     * Hedefe tunel disindan baglanir. Hat degisirken telefonda birkac saniye hic cikis yolu olmaz; baglantiyi o anda
     * reddetmek uygulamalarda "baglanti koptu" diye gorunur, o yuzden yol geri gelene kadar beklenir.
     */
    private fun dial(target: InetSocketAddress): Socket {
        val start = System.nanoTime()
        while (true) {
            val s = Socket()
            open.add(s)
            try {
                if (!running) throw IOException("durduruldu")
                if (!hooks.protect(s)) throw IOException("protect")
                s.connect(target, CONNECT_TIMEOUT)
                return s
            } catch (e: Exception) {
                closeQuietly(s); open.remove(s)
                val waited = (System.nanoTime() - start) / 1_000_000
                if (!running || waited > OUTAGE_MS || target.address !is Inet4Address || !noRoute(e)) throw e
            }
            Thread.sleep(200)
        }
    }

    private fun openSocket(target: InetSocketAddress): Socket? = try { dial(target) } catch (_: Exception) { null }

    private fun connect(c: Socket, cin: InputStream, cout: OutputStream, req: Request) {
        val target = InetSocketAddress(req.addr, req.port)
        if (fakeDns != null && req.addr.hostAddress == fakeDns) {
            if (req.port != 53) { reply(cout, 5); return }
            reply(cout, 0)
            dnsOverTcp(c, cin, cout)
            return
        }
        if (!tcpSlots.tryAcquire()) {
            if (fullWarned.compareAndSet(false, true)) hooks.log("Çok fazla bağlantı açıldı, fazlası reddediliyor")
            reply(cout, 5)
            return
        }
        try { connectTo(c, cin, cout, target) } finally { tcpSlots.release() }
    }

    private fun connectTo(c: Socket, cin: InputStream, cout: OutputStream, target: InetSocketAddress) {
        val s = try {
            dial(target)
        } catch (e: Exception) {
            if (e.message == "protect" && tcpProtectWarned.compareAndSet(false, true)) hooks.log("TCP soketi tünel dışına alınamadı")
            reply(cout, if (e is ConnectException) 5 else 4)
            return
        }
        reply(cout, 0)
        tcpSessions.incrementAndGet()
        activeConns.incrementAndGet()
        try {
            relay(c, cin, cout, s, target)
        } finally {
            activeConns.decrementAndGet()
        }
    }

    /** Uygulama DNS'i TCP ile sordu (buyuk cevap): 2 bayt uzunluk + sorgu (RFC 1035 4.2.2). */
    private fun dnsOverTcp(c: Socket, cin: InputStream, cout: OutputStream) {
        c.soTimeout = 15_000
        val inp = DataInputStream(cin)
        while (running) {
            val q = ByteArray(inp.readUnsignedShort()).also { inp.readFully(it) }
            val ans = dns.resolve(q, q.size)
            if (ans == null) { dnsFail.incrementAndGet(); return }
            dnsOk.incrementAndGet()
            cout.write(byteArrayOf((ans.size ushr 8).toByte(), ans.size.toByte()) + ans)
            cout.flush()
        }
    }

    /** Uygulama ile hedef arasinda veri tasir; web portlarinda ilk istegi yontemle yollar ve gerekirse yeniden dener. */
    private fun relay(c: Socket, cin: InputStream, cout: OutputStream, s0: Socket, target: InetSocketAddress) {
        var s = s0
        val done = CountDownLatch(1)
        var downStarted = false
        fun startDown(sock: Socket) {
            pool.execute {
                try {
                    pump(sock.getInputStream(), cout, bytesDown)
                    try { c.shutdownOutput() } catch (_: Exception) {}
                } catch (_: Throwable) {
                    closeQuietly(c); closeQuietly(sock)
                } finally {
                    done.countDown()
                }
            }
            downStarted = true
        }
        try {
            val port = target.port
            var upEof = false
            if (port == 80 || port in TLS_PORTS) {
                val buf = ByteArray(16384)
                c.soTimeout = FIRST_WAIT
                var n = try { cin.read(buf) } catch (_: SocketTimeoutException) { 0 }
                c.soTimeout = 0
                if (n == 0) {
                    // Uygulama 2 sn bir sey yollamadi: once sunucunun konustugu bir protokol olabilir. Okumayi
                    // baslat, ilk veri gelince yine de yontemle yolla (tekrar denemeden).
                    startDown(s)
                    n = cin.read(buf)
                }
                if (n < 0) {
                    upEof = true
                } else {
                    var d = buf.copyOf(n)
                    val tls = port != 80 && Ip.u8(d, 0) == 0x16
                    if (tls) {
                        // ClientHello birden cok parcada gelebilir: kayit tamamlanana kadar topla
                        c.soTimeout = 3_000
                        try {
                            while (!Desync.tlsRecordComplete(d, d.size) && d.size < 65536) {
                                val m = cin.read(buf)
                                if (m < 0) { upEof = true; break }
                                d += buf.copyOf(m)
                            }
                        } catch (_: SocketTimeoutException) {
                        }
                        c.soTimeout = 0
                    }
                    val http = port == 80 && looksHttp(d)
                    if (!downStarted && (tls || http)) {
                        val ex = firstExchange(s, target, d, tls) ?: return
                        s = ex.sock
                        cout.write(ex.resp, 0, ex.n); cout.flush()
                        bytesDown.addAndGet(ex.n.toLong())
                    } else if (tls || http) {
                        val m = attemptPlan(if (tls) Desync.parseSni(d, d.size).first else Desync.httpHost(d), http).first()
                        if (tls) Desync.sendTls(s, s.getOutputStream(), d, m, hooks) else Desync.sendHttp(s, s.getOutputStream(), d, m, hooks)
                    } else {
                        s.getOutputStream().write(d)
                    }
                    bytesUp.addAndGet(d.size.toLong())
                }
            }
            if (!downStarted) startDown(s)
            if (!upEof) pump(cin, s.getOutputStream(), bytesUp)
            try { s.shutdownOutput() } catch (_: Exception) {}
            // Uygulama yazmayi bitirdi; sunucunun cevabi bitene kadar bekle ama sonsuza kadar degil
            // (soTimeout zaten bloklanmis okumaya islemez, o yuzden sureli bekleyip soketi kapatiyoruz)
            done.await(HALF_CLOSE_TIMEOUT, TimeUnit.MILLISECONDS)
        } catch (_: Exception) {
        } finally {
            closeQuietly(s); open.remove(s)
            closeQuietly(c)
            if (downStarted) try { done.await(5, TimeUnit.SECONDS) } catch (_: InterruptedException) {}
        }
    }

    private fun pump(i: InputStream, o: OutputStream, counter: AtomicLong) {
        val b = ByteArray(32768)
        while (true) {
            val n = i.read(b)
            if (n < 0) return
            if (n == 0) continue
            o.write(b, 0, n)
            counter.addAndGet(n.toLong())
        }
    }

    private class Exchange(val sock: Socket, val resp: ByteArray, val n: Int)

    /**
     * Ilk istek icin denenecek yontem sirasi. Bilinen site kendi yontemiyle, engelli listesindekiler genel yontemle,
     * digerleri dokunulmamis istekle baslar; sonra ByeDPI tarzi liste gelir.
     */
    private fun attemptPlan(host: String?, http: Boolean = false): List<Method> {
        val known = host?.let { siteMethods[it] }
        val general = method()
        val retries = Desync.RETRY_ORDER.mapNotNull(Desync::find).filter { !it.needsTtl || hooks.canSetTtl() }
        // Daha once bu sitede basarisiz olanlar sona: her acma denemesi yeni yontemlere ulassin
        val failed = host?.let { siteFailed[it] } ?: emptySet()
        val split = LinkedHashSet<Method>()
        for (m in listOf(general) + retries) if (m != known && m != Desync.PLAIN && m.id !in failed) split.add(m)
        for (m in listOf(general) + retries) if (m != known && m != Desync.PLAIN) split.add(m)
        val list = ArrayList<Method>()
        known?.let { list.add(it) }
        // Engellenen HTTP istegine saglayici sahte sayfa doner (hata gorunmez), o yuzden HTTP hep yontemle gider
        val plainFirst = general == Desync.PLAIN || splittingBroken || !(everySite || http || Sites.methodFirst(host, userSites))
        if (known == null && plainFirst) list.add(Desync.PLAIN)
        for (m in split) {
            // Dokunulmamis istege hep yer kalsin
            if (list.size < if (Desync.PLAIN in list) MAX_ATTEMPTS else MAX_ATTEMPTS - 1) list.add(m)
            // Bu hatta bolmenin calistigi henuz hic gorulmediyse ikinci deneme dokunulmamis istek olsun: hat bolmeyi
            // bozuyorsa her site icin butun yontemlerin zaman asimi beklenmez
            if (splitWins.get() == 0 && Desync.PLAIN !in list) list.add(Desync.PLAIN)
        }
        if (Desync.PLAIN !in list) list.add(Desync.PLAIN)
        return list
    }

    private fun remember(host: String?, m: Method) {
        if (host == null) return
        if (siteMethods.size > 4000) siteMethods.clear()
        siteMethods[host] = m
        siteFailed.remove(host)
    }

    private fun rememberFailed(host: String?, tried: List<Method>) {
        if (host == null) return
        siteMethods.remove(host)
        if (siteFailed.size > 2000) siteFailed.clear()
        val all = (siteFailed[host] ?: emptySet()) + tried.map { it.id }
        // Hepsi denendiyse bastan basla
        siteFailed[host] = if (Desync.RETRY_ORDER.all { it in all }) emptySet() else all
    }

    /** Bir denemenin sonucu; [ex] null ise baglanti kesildi. [alert]: sunucu TLS uyarisi dondurdu. */
    private class Outcome(val index: Int, val method: Method, val ex: Exchange?, val alert: Boolean = false)

    /** Son cevap surelerinin ortalamasi (ms): bu hatta ne kadar beklemenin "gecikme" sayilacagini belirler. */
    @Volatile private var responseMs = 0L

    /** HTTP'de sunucu cevabi hazirlarken bekletebilir; ayni istegi erken tekrarlama. */
    private fun hedgeMs(tls: Boolean) = if (!tls) HTTP_HEDGE else if (responseMs == 0L) HEDGE_START else (responseMs * 3 + 300).coerceIn(HEDGE_MIN, HEDGE_MAX)

    /** Istegi [m] ile yollayip ilk cevabi okur. Cevap [waitMs] icinde gelmezse SocketTimeoutException (soket acik kalir). */
    private fun send(s: Socket, d: ByteArray, tls: Boolean, m: Method) =
        if (tls) Desync.sendTls(s, s.getOutputStream(), d, m, hooks) else Desync.sendHttp(s, s.getOutputStream(), d, m, hooks)

    private fun readFirst(s: Socket, tls: Boolean, waitMs: Int, i: Int, m: Method): Outcome {
        val buf = ByteArray(16384)
        s.soTimeout = waitMs.coerceAtLeast(1)
        val n = s.getInputStream().read(buf)
        if (n <= 0) return Outcome(i, m, null)
        s.soTimeout = 0
        return Outcome(i, m, Exchange(s, buf, n), tls && Ip.u8(buf, 0) == 0x15)
    }

    /**
     * Ilk istegi (ClientHello / HTTP) yontemle yollar ve sunucunun ilk cevabini bekler. Baglanti kesilirse hemen,
     * cevap gecikirse [hedgeMs] sonra ayni hedefe yeni soketle sonraki yontem de baslar; bekleyenler acik kalir, ilk
     * cevap veren kazanir. TLS el sikismasini tekrarlamak zararsizdir: sunucu henuz istek almamistir.
     * Basarili yontem site icin hatirlanir. Hepsi basarisizsa null (soketler kapatilmis olur).
     */
    private fun firstExchange(s0: Socket, target: InetSocketAddress, d: ByteArray, tls: Boolean): Exchange? {
        val host = if (tls) Desync.parseSni(d, d.size).first else Desync.httpHost(d)
        // Tekrar gondermek sadece guvenli isteklerde: TLS el sikismasi ve GET/HEAD/OPTIONS
        val plan = attemptPlan(host, !tls).let { if (tls || isSafeHttp(d)) it else it.take(1) }
        val socks = Collections.synchronizedList(ArrayList<Socket>())
        val results = LinkedBlockingQueue<Outcome>()
        val start = now()
        var alertReply: Outcome? = null
        var winner: Outcome? = null
        var splitCut = false // bolunmus bir istek acikca reddedildi (gecikme degil)
        socks.add(s0)

        // Ilk deneme bu is parcaciginda: siteler neredeyse hep burada acilir, fazladan is parcacigi acilmaz
        try {
            send(s0, d, tls, plan[0])
            results.add(readFirst(s0, tls, if (plan.size == 1) LAST_TIMEOUT else hedgeMs(tls).toInt(), 0, plan[0]))
        } catch (_: SocketTimeoutException) {
            if (plan.size > 1) pool.execute { results.add(tryRead(s0, tls, 0, plan[0])) } // yavas ama yasiyor: dinlemeye devam
        } catch (_: IOException) {
            results.add(Outcome(0, plan[0], null))
        }
        var launched = 1
        var finished = 0
        try {
            var nextAt = now()
            while (running) {
                if (launched < plan.size && finished == launched) nextAt = now() // bekleyen kalmadi
                val limit = start + RACE_LIMIT
                val wait = if (launched < plan.size) minOf(nextAt, limit) - now() else limit - now()
                val r = if (wait > 0 || results.isNotEmpty()) results.poll(maxOf(wait, 0), TimeUnit.MILLISECONDS) else null
                if (r != null) {
                    finished++
                    if (r.ex != null && !r.alert) { winner = r; break }
                    if (r.alert && alertReply == null) alertReply = r
                    if (r.method.touchesPackets) splitCut = true
                    if (finished >= plan.size) break
                    nextAt = now() // kesildi: siradaki hemen
                    continue
                }
                if (now() >= limit) break
                if (launched < plan.size) {
                    val i = launched++
                    retried.incrementAndGet()
                    pool.execute { results.add(attempt(target, d, tls, i, plan[i], socks)) }
                    nextAt = now() + hedgeMs(tls)
                }
            }
        } catch (_: InterruptedException) {
        } catch (_: java.util.concurrent.RejectedExecutionException) { // kapaniyor
        }
        // Butun denemeler uyari aldiysa uyari sunucunun gercek cevabidir, uygulamaya aynen iletilir
        val chosen = winner ?: alertReply
        val keep = chosen?.ex?.sock
        synchronized(socks) {
            for (s in socks) if (s !== keep) { closeQuietly(s); open.remove(s) }
            socks.clear()
            keep?.let(socks::add)
        }
        if (!running) { closeQuietly(keep); return null }
        if (winner != null) {
            val m = winner.method
            val i = winner.index
            if (i == 0) responseMs = (now() - start).let { if (responseMs == 0L) it else (responseMs * 7 + it) / 8 }
            if (tls && host != null) {
                if (m == Desync.PLAIN) { if (splitCut) plainWins.incrementAndGet() } else splitWins.incrementAndGet()
            }
            if (i > 0) {
                hooks.log("${host ?: target.address.hostAddress}: ${m.name} ile açıldı (${i + 1}. deneme)")
                // Dokunulmamis istek zaten varsayilan; engelli listesindeki site icin kalici sayilmaz
                if (m != Desync.PLAIN || splitCut) remember(host, m)
            }
            return winner.ex
        }
        if (tls) rememberFailed(host, plan.take(launched))
        hooks.log("${host ?: target.address.hostAddress}: açılamadı ($launched yöntem denendi)")
        return alertReply?.ex
    }

    private fun attempt(target: InetSocketAddress, d: ByteArray, tls: Boolean, i: Int, m: Method, socks: MutableList<Socket>): Outcome {
        val s = openSocket(target) ?: return Outcome(i, m, null)
        synchronized(socks) {
            // Yaris bu arada bittiyse (liste bosaltildi) soket sahipsiz kalmasin
            if (socks.isEmpty() || !running) { closeQuietly(s); open.remove(s); return Outcome(i, m, null) }
            socks.add(s)
        }
        return try { send(s, d, tls, m); tryRead(s, tls, i, m) } catch (_: Exception) { Outcome(i, m, null) }
    }

    private fun tryRead(s: Socket, tls: Boolean, i: Int, m: Method): Outcome =
        try { readFirst(s, tls, RACE_LIMIT.toInt(), i, m) } catch (_: Exception) { Outcome(i, m, null) }

    // ---- UDP (SOCKS5 UDP ASSOCIATE) ----

    /** Bir UDP iliskilendirmesi: hev'in gonderdigi paketler [relay]'e gelir, disari [ext] ile gider. */
    private class Assoc(val relay: DatagramChannel, val control: Socket) {
        @Volatile var client: SocketAddress? = null
        @Volatile var ext: DatagramChannel? = null
        @Volatile var last = System.currentTimeMillis()
        /** Simdiye kadar sadece DNS mi tasidi (oyleyse cevaptan kisa sure sonra kapatilir). */
        @Volatile var onlyDns = true
        val dnsPending = AtomicInteger()
        /** ext olusturma/kapatma bu kilitle; kapandiktan sonra yeni soket acilmaz. */
        var closed = false
    }

    /**
     * hev her UDP akisi icin (her DNS sorgusu dahil) bir iliskilendirme acar. Tum UDP soketleri tek bir
     * is parcaciginda (selector) okunur; iliskilendirme basina sadece kontrol baglantisini bekleyen bir is
     * parcacigi kalir. Bosta kalanlari [udpLoop] kapatir.
     * DNS (53) -> DnsForwarder, engelli sitelerin QUIC'i (443) -> dusurulur (uygulama TCP'ye doner, o da bolunerek
     * gider), digerleri (oyun, sesli arama, diger sitelerin QUIC'i) korunmus bir sokete aynen aktarilir.
     */
    private fun udpAssociate(c: Socket, cin: InputStream, cout: OutputStream) {
        val relay = DatagramChannel.open()
        val a = Assoc(relay, c)
        try {
            bigBuffers(relay)
            relay.socket().bind(InetSocketAddress(LOOPBACK, 0))
            relay.configureBlocking(false)
            assocs.add(a)
            udpRegister(relay, a)
            reply(cout, 0, LOOPBACK, relay.socket().localPort)
            udpSessions.incrementAndGet()
            while (cin.read() >= 0) { /* hev iliskilendirmeyi bitirince ya da udpLoop soketi kapatinca doner */ }
        } catch (_: Exception) {
        } finally {
            assocs.remove(a)
            synchronized(a) {
                a.closed = true
                closeQuietly(relay)
                closeQuietly(a.ext)
            }
        }
    }

    private val assocs: MutableSet<Assoc> = Collections.newSetFromMap(ConcurrentHashMap())

    /**
     * Varsayilan tampon ~90 paket alir: 25 Mbit/sn akista is parcacigi 30 ms gecikince paketler dusuyordu (olculen kayip
     * %26). Cekirdek buyuk istegi kendi sinirina indirir, bellek sadece doldukca kullanilir.
     */
    private fun bigBuffers(ch: DatagramChannel) {
        try { ch.socket().receiveBufferSize = UDP_BUFFER } catch (_: Exception) {}
        try { ch.socket().sendBufferSize = UDP_BUFFER } catch (_: Exception) {}
    }

    private fun closeIdle() {
        val t = System.currentTimeMillis()
        for (a in assocs) {
            val idle = t - a.last
            if (a.dnsPending.get() == 0 && ((a.onlyDns && idle > DNS_ASSOC_IDLE) || idle > UDP_IDLE)) closeQuietly(a.control)
        }
    }

    private fun udpRegister(ch: DatagramChannel, a: Assoc) {
        udpQueue.add(ch to a)
        udpSel.wakeup()
    }

    private fun udpLoop() {
        val arr = ByteArray(65535 + 22)
        var swept = now()
        while (running) {
            try {
                udpSel.select(if (assocs.isEmpty()) 30_000 else 2_000)
                if (now() - swept >= 2_000) { swept = now(); closeIdle() }
                while (true) {
                    val (ch, a) = udpQueue.poll() ?: break
                    try { ch.register(udpSel, SelectionKey.OP_READ, a) } catch (_: Exception) {}
                }
                val it = udpSel.selectedKeys().iterator()
                while (it.hasNext()) {
                    val k = it.next()
                    it.remove()
                    if (!k.isValid) continue
                    val a = k.attachment() as Assoc
                    val ch = k.channel() as DatagramChannel
                    try {
                        if (ch === a.relay) udpFromApp(a, arr) else udpFromNet(a, ch, arr)
                    } catch (_: Exception) {
                        k.cancel()
                    }
                }
            } catch (_: Throwable) {
                if (!running) break
            }
        }
    }

    private fun udpFromApp(a: Assoc, arr: ByteArray) {
        repeat(UDP_BURST) { // yogun bir akis digerlerini bekletmesin; kalani sonraki turda
            val bb = ByteBuffer.wrap(arr)
            val src = a.relay.receive(bb) ?: return
            val len = bb.position()
            if (len < 10 || arr[2].toInt() != 0) return@repeat // parcali SOCKS UDP desteklenmez
            a.client = src
            a.last = System.currentTimeMillis()
            val addrLen = when (arr[3].toInt()) { 1 -> 4; 4 -> 16; else -> return@repeat }
            if (len < 4 + addrLen + 2) return@repeat
            val addr = InetAddress.getByAddress(arr.copyOfRange(4, 4 + addrLen))
            val port = Ip.u16(arr, 4 + addrLen)
            val dataOff = 4 + addrLen + 2
            if (port == 53) {
                val q = arr.copyOfRange(dataOff, len)
                a.dnsPending.incrementAndGet()
                pool.execute {
                    try {
                        val ans = dns.resolve(q, q.size)
                        if (ans == null) { dnsFail.incrementAndGet(); return@execute }
                        dnsOk.incrementAndGet()
                        a.relay.send(ByteBuffer.wrap(wrap(addr, 53, ans, 0, ans.size)), src)
                    } catch (_: Throwable) {
                    } finally {
                        a.last = System.currentTimeMillis()
                        a.dnsPending.decrementAndGet()
                    }
                }
                return@repeat
            }
            if (port == 443 && dns.isBlockedAddress(addr)) return@repeat
            a.onlyDns = false
            val ext = a.ext ?: synchronized(a) {
                if (a.closed) return
                val ch = DatagramChannel.open()
                try {
                    // Tunel disina alinamayan soketle gonderilmez (paket tunele geri girer); bu paket dusurulur
                    if (!hooks.protect(ch.socket())) throw IOException("protect")
                    bigBuffers(ch)
                    ch.configureBlocking(false)
                    ch.register(udpSel, SelectionKey.OP_READ, a)
                    a.ext = ch
                    ch
                } catch (e: Exception) { // ClosedSelectorException (durdurma sirasinda) dahil
                    closeQuietly(ch)
                    if (e.message == "protect" && udpProtectWarned.compareAndSet(false, true)) hooks.log("UDP soketi tünel dışına alınamadı: ${e.message}")
                    null
                }
            } ?: return@repeat
            try { ext.send(ByteBuffer.wrap(arr, dataOff, len - dataOff), InetSocketAddress(addr, port)) } catch (_: IOException) {}
        }
    }

    private fun udpFromNet(a: Assoc, ch: DatagramChannel, arr: ByteArray) {
        repeat(UDP_BURST) {
            // Cevap 22. bayttan itibaren okunur; onune SOCKS UDP basligi yazilir (kopyasiz)
            val bb = ByteBuffer.wrap(arr, 22, arr.size - 22)
            val src = ch.receive(bb) as? InetSocketAddress ?: return
            val n = bb.position() - 22
            val to = a.client ?: return@repeat
            a.last = System.currentTimeMillis()
            val ip = src.address.address
            val h = 4 + ip.size + 2
            val start = 22 - h
            arr[start] = 0; arr[start + 1] = 0; arr[start + 2] = 0
            arr[start + 3] = if (ip.size == 4) 1 else 4
            System.arraycopy(ip, 0, arr, start + 4, ip.size)
            Ip.put16(arr, start + 4 + ip.size, src.port)
            try { a.relay.send(ByteBuffer.wrap(arr, start, h + n), to) } catch (_: IOException) {}
        }
    }

    private fun wrap(addr: InetAddress, port: Int, data: ByteArray, off: Int, len: Int): ByteArray {
        val a = addr.address
        val h = 4 + a.size + 2
        val w = ByteArray(h + len)
        w[3] = if (a.size == 4) 1 else 4
        System.arraycopy(a, 0, w, 4, a.size)
        Ip.put16(w, 4 + a.size, port)
        System.arraycopy(data, off, w, h, len)
        return w
    }

    companion object {
        private const val HANDSHAKE_TIMEOUT = 10_000
        /** Zayif sinyalde SYN 1, 3, 7 ve 15. saniyede yeniden gider; erken pes etmek calisacak baglantiyi dusurur. */
        private const val CONNECT_TIMEOUT = 20_000
        private const val FIRST_WAIT = 2_000
        private const val HALF_CLOSE_TIMEOUT = 120_000L
        /**
         * Discord'un ses sunuculari 443 disindaki TLS portlarini da kullanir; saglayici engelli adi orada da kesiyor ve
         * arama "RTC baglaniyor"da takiliyordu.
         */
        private val TLS_PORTS = setOf(443, 2053, 2083, 2087, 2096, 8443)
        private const val UDP_IDLE = 180_000
        private const val UDP_BUFFER = 4 * 1024 * 1024
        private const val UDP_BURST = 64
        private const val DNS_ASSOC_IDLE = 3_000
        private val LOOPBACK: InetAddress = InetAddress.getByAddress(byteArrayOf(127, 0, 0, 1))
        /** Biri her zaman dokunulmamis istek ([Desync.PLAIN]). */
        private const val MAX_ATTEMPTS = 5
        /** Cevap bu kadar gecikirse siradaki yontem de yarisa girer (hattin hizina gore, bkz. [hedgeMs]). */
        private const val HEDGE_START = 1_500L
        private const val HEDGE_MIN = 700L
        private const val HEDGE_MAX = 4_000L
        private const val HTTP_HEDGE = 8_000L
        /** Butun denemelerin toplam suresi. */
        private const val RACE_LIMIT = 30_000L
        /** Tekrarlanamayan istekte (POST) sunucunun cevabi icin. */
        private const val LAST_TIMEOUT = 60_000
        private val HTTP_METHODS = setOf("GET ", "POST", "HEAD", "PUT ", "DELE", "OPTI", "PATC", "CONN")
        private val SAFE_HTTP = setOf("GET ", "HEAD", "OPTI")

        /** Hat yokken baglanti beklenecek en uzun sure. */
        private const val OUTAGE_MS = 8_000L

        private fun now() = System.nanoTime() / 1_000_000

        /** ENETUNREACH: telefonun su an disariya hic yolu yok (sunucuya ulasilamamasindan farkli). */
        fun noRoute(e: Throwable): Boolean =
            generateSequence(e) { it.cause }.take(4).any { it.message?.contains("Network is unreachable", ignoreCase = true) == true }

        fun looksHttp(d: ByteArray) = d.size >= 4 && String(d, 0, 4, Charsets.US_ASCII) in HTTP_METHODS
        private fun isSafeHttp(d: ByteArray) = d.size >= 4 && String(d, 0, 4, Charsets.US_ASCII) in SAFE_HTTP

        fun closeQuietly(c: Closeable?) {
            try { c?.close() } catch (_: Exception) {}
        }
    }
}
