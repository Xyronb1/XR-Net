package com.xyron.xrnet.core

import java.util.concurrent.Executors
import java.util.concurrent.ThreadFactory
import java.util.concurrent.atomic.AtomicInteger

/** TUN cihazi: her read bir IP paketi, her write bir IP paketi. */
interface PacketIo {
    fun read(buf: ByteArray): Int
    fun write(pkt: ByteArray)
    fun close()
}

/**
 * Tunelin motoru: paketleri okur, TCP'yi TcpStack'e, UDP'yi UdpRelay'e verir. run() durdurulana kadar bloklar.
 * Yontem calisirken degistirilebilir (otomatik tarama yeni baglantilarda yeni yontemi kullanir).
 */
class Engine(private val io: PacketIo, private val hooks: NetHooks, initial: Method) {
    @Volatile var method: Method = initial
    @Volatile var blockQuic = true
    @Volatile private var running = false

    private val pool = Executors.newCachedThreadPool(object : ThreadFactory {
        private val n = AtomicInteger()
        override fun newThread(r: Runnable) = Thread(null, r, "xr-" + n.incrementAndGet(), 256 * 1024).apply { isDaemon = true }
    })
    private val writeLock = Any()
    private val toTun: (ByteArray) -> Unit = { pkt ->
        synchronized(writeLock) {
            try { if (running) io.write(pkt) } catch (_: Exception) {}
        }
    }
    val dns = DnsForwarder(hooks)
    val tcp = TcpStack(hooks, pool, toTun) { method }
    val udp = UdpRelay(hooks, dns, pool, toTun) { blockQuic }

    fun run() {
        running = true
        val ticker = Thread({
            while (running) {
                try { Thread.sleep(250); tcp.tick() } catch (_: InterruptedException) { break } catch (_: Exception) {}
            }
        }, "xr-tick").apply { isDaemon = true; start() }
        val buf = ByteArray(65535)
        try {
            while (running) {
                val n = try { io.read(buf) } catch (e: Exception) { if (running) hooks.log("Tünel okunamadı: ${e.message}"); break }
                if (n < 0) break
                if (n == 0) continue
                val p = IpPacket(buf, n)
                if (!p.valid()) continue
                try {
                    when (p.proto) {
                        Ip.TCP -> tcp.handle(p)
                        Ip.UDP -> udp.handle(p)
                    }
                } catch (e: Exception) {
                    hooks.log("Paket hatası: ${e.javaClass.simpleName} ${e.message}")
                }
            }
        } finally {
            running = false
            ticker.interrupt()
            tcp.closeAll()
            udp.closeAll()
            pool.shutdownNow()
        }
    }

    fun stop() {
        running = false
        try { io.close() } catch (_: Exception) {}
    }
}
