package com.xyron.xrnet.core

import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.util.ArrayDeque
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutorService
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock
import kotlin.random.Random

/**
 * Kullanici alaninda TCP: uygulamanin tunele yolladigi TCP baglantisini burada karsilar, ayni hedefe
 * korunmus (VPN disi) gercek bir soketle baglanir ve veriyi iki yonde tasir. Uygulamadan gelen ilk paket
 * (TLS ClientHello / HTTP istegi) secili yonteme gore bolunerek yazilir.
 *
 * TUN yerel ve kayipsiz bir hat oldugu icin basit tutuldu: sira disi parca kabul edilmez (cekirdek zaten
 * sirali yollar), kayip olursa 1 sn sonra en eski parca tekrar yollanir, uygulamanin pencere boyutuna uyulur.
 */
class TcpStack(
    private val hooks: NetHooks,
    private val pool: ExecutorService,
    private val toTun: (ByteArray) -> Unit,
    private val method: () -> Method,
) {
    private val conns = ConcurrentHashMap<Long, Conn>()
    val bytesUp = AtomicLong()
    val bytesDown = AtomicLong()
    val active get() = conns.size

    fun handle(p: IpPacket) {
        if (p.totalLen < p.ihl + 20) return
        val t = TcpHeader(p)
        val key = (t.srcPort.toLong() shl 48) or ((p.dst.toLong() and 0xffffffffL) shl 16) or t.dstPort.toLong()
        val c = conns[key]
        if (c == null) {
            if (t.rst) return
            if (!t.syn || t.ackFlag) {
                // Bilinmeyen baglanti (ör. tunel yeniden basladi): uygulama beklemesin, sifirla
                if (t.ackFlag) {
                    toTun(Build.tcp(p.dst, t.dstPort, p.src, t.srcPort, t.ack, 0, TcpHeader.RST, 0))
                } else {
                    val ackNo = t.seq + t.payloadLen + (if (t.syn) 1 else 0) + (if (t.fin) 1 else 0)
                    toTun(Build.tcp(p.dst, t.dstPort, p.src, t.srcPort, 0, ackNo, TcpHeader.RST or TcpHeader.ACK, 0))
                }
                return
            }
            val nc = Conn(key, p.src, t.srcPort, p.dst, t.dstPort)
            if (conns.putIfAbsent(key, nc) == null) nc.onSyn(t)
            return
        }
        c.onPacket(t, p)
    }

    /** 250 ms'de bir: kayip parcalari tekrar yollar, takilan baglantilari kapatir. */
    fun tick() {
        val now = System.currentTimeMillis()
        for (c in conns.values) c.tick(now)
    }

    fun closeAll() {
        for (c in conns.values) c.abort(false)
        conns.clear()
    }

    private class Seg(val seq: Int, val data: ByteArray, val fin: Boolean) {
        var sentAt = System.currentTimeMillis()
        val end get() = seq + data.size + (if (fin) 1 else 0)
    }

    private inner class Conn(val key: Long, val src: Int, val srcPort: Int, val dst: Int, val dstPort: Int) {
        private val lk = ReentrantLock()
        private val cond = lk.newCondition()

        // uygulama -> biz
        private var rcvNxt = 0
        private var appFin = false
        // biz -> uygulama
        private val iss = Random.nextInt()
        private var sndNxt = iss + 1
        private var sndUna = iss
        private var appWnd = 65535
        private var appWs = 0
        private var ourWs = -1
        private var mss = 1360
        private val segs = ArrayDeque<Seg>()
        private var retries = 0
        private var finSent = false
        private var finAcked = false
        private var upDone = false // uygulamanin FIN'i sunucuya iletildi

        private var synAckSentAt = 0L
        private var established = false
        @Volatile private var closed = false
        private var lastAdvWnd = 0
        private var lastActivity = System.currentTimeMillis()

        private var sock: Socket? = null
        private var out: OutputStream? = null
        private val up = LinkedBlockingQueue<ByteArray>()
        private val upPending = AtomicInteger()

        private fun lt(a: Int, b: Int) = a - b < 0
        private fun le(a: Int, b: Int) = a - b <= 0

        private fun ourWindow(): Int {
            val free = maxOf(0, UP_LIMIT - upPending.get())
            val w = if (ourWs >= 0) free ushr ourWs else minOf(free, 65535)
            lastAdvWnd = w
            return w
        }

        private fun send(flags: Int, seq: Int, data: ByteArray? = null, off: Int = 0, len: Int = 0) {
            toTun(Build.tcp(dst, dstPort, src, srcPort, seq, rcvNxt, flags, ourWindow(), data, off, len))
        }

        fun onSyn(t: TcpHeader) {
            val (m, ws) = t.options()
            lk.withLock {
                rcvNxt = t.seq + 1
                if (m > 0) mss = minOf(m, 1460)
                appWnd = t.window
                if (ws >= 0) { appWs = minOf(ws, 14); ourWs = 7 }
            }
            pool.execute { connect() }
        }

        private fun connect() {
            val s = Socket()
            try {
                hooks.protect(s)
                s.tcpNoDelay = true
                s.connect(InetSocketAddress(InetAddress.getByAddress(Ip.ipBytes(dst)), dstPort), CONNECT_TIMEOUT)
            } catch (e: Exception) {
                try { s.close() } catch (_: Exception) {}
                lk.withLock {
                    if (!closed) toTun(Build.tcp(dst, dstPort, src, srcPort, 0, rcvNxt, TcpHeader.RST or TcpHeader.ACK, 0))
                }
                finish()
                return
            }
            val sendSynAck: Boolean
            lk.withLock {
                if (closed) { try { s.close() } catch (_: Exception) {}; return }
                sock = s
                out = try { s.getOutputStream() } catch (_: Exception) { closeLocked(); try { s.close() } catch (_: Exception) {}; return }
                sendSynAck = true
                synAckSentAt = System.currentTimeMillis()
                synAck()
            }
            if (sendSynAck) {
                try {
                    val input = s.getInputStream()
                    pool.execute { readLoop(input) }
                    pool.execute { writeLoop(s) }
                } catch (e: Exception) {
                    abort(true)
                }
            }
        }

        private fun synAck() {
            val pkt = Build.tcp(dst, dstPort, src, srcPort, iss, rcvNxt, TcpHeader.SYN or TcpHeader.ACK,
                minOf(UP_LIMIT, 65535), mss = mss, wscale = ourWs)
            toTun(pkt)
        }

        fun onPacket(t: TcpHeader, p: IpPacket) {
            var enqueue: ByteArray? = null
            var eof = false
            lk.withLock {
                if (closed) return
                lastActivity = System.currentTimeMillis()
                if (t.rst) { abortLocked(false); return }
                if (t.syn) { if (sock != null && !established) synAck(); return }
                if (t.ackFlag) onAck(t.ack, t.window)
                if (!established) return

                val len = t.payloadLen
                if (len > 0) {
                    val seq = t.seq
                    if (seq == rcvNxt) {
                        enqueue = p.buf.copyOfRange(t.payloadOff, t.payloadOff + len)
                    } else if (lt(seq, rcvNxt) && lt(rcvNxt, seq + len)) {
                        val skip = rcvNxt - seq
                        enqueue = p.buf.copyOfRange(t.payloadOff + skip, t.payloadOff + len)
                    }
                    val e = enqueue
                    if (e != null) {
                        rcvNxt += e.size
                        upPending.addAndGet(e.size)
                        bytesUp.addAndGet(e.size.toLong())
                    }
                }
                if (t.fin && !appFin && t.seq + len == rcvNxt) {
                    appFin = true
                    rcvNxt += 1
                    eof = true
                }
                if (len > 0 || t.fin) send(TcpHeader.ACK, sndNxt)
            }
            enqueue?.let { up.offer(it) }
            if (eof) up.offer(EOF)
        }

        /** Kilit altinda. */
        private fun onAck(ack: Int, win: Int) {
            if (!established) {
                if (ack == iss + 1 && sock != null) {
                    established = true
                    sndUna = iss + 1
                    cond.signalAll()
                } else return
            }
            if (lt(sndUna, ack) && le(ack, sndNxt)) {
                sndUna = ack
                retries = 0
                while (segs.isNotEmpty() && le(segs.peekFirst()!!.end, ack)) {
                    val s = segs.pollFirst()!!
                    if (s.fin) finAcked = true
                }
                segs.peekFirst()?.sentAt = System.currentTimeMillis()
                if (finAcked && upDone) closeLocked()
            }
            if (le(sndUna, ack)) appWnd = win shl appWs
            cond.signalAll()
        }

        /** Sunucu -> uygulama. */
        private fun readLoop(input: InputStream) {
            val buf = ByteArray(16384)
            try {
                lk.withLock { while (!established && !closed) cond.await(200, TimeUnit.MILLISECONDS) }
                while (!closed) {
                    val n = input.read(buf)
                    if (n < 0) break
                    bytesDown.addAndGet(n.toLong())
                    var off = 0
                    while (off < n) {
                        lk.withLock {
                            while (!closed) {
                                val inflight = sndNxt - sndUna
                                val room = minOf(appWnd, MAX_INFLIGHT) - inflight
                                if (room > 0) break
                                cond.await(200, TimeUnit.MILLISECONDS)
                            }
                            if (closed) return
                            val room = minOf(appWnd, MAX_INFLIGHT) - (sndNxt - sndUna)
                            val chunk = minOf(mss, n - off, maxOf(1, room))
                            val data = buf.copyOfRange(off, off + chunk)
                            val seg = Seg(sndNxt, data, false)
                            segs.addLast(seg)
                            send(TcpHeader.ACK or TcpHeader.PSH, sndNxt, data, 0, chunk)
                            sndNxt += chunk
                            off += chunk
                            lastActivity = System.currentTimeMillis()
                        }
                    }
                }
                // sunucu kapatti: uygulamaya FIN
                lk.withLock {
                    if (!closed && !finSent) {
                        finSent = true
                        segs.addLast(Seg(sndNxt, ByteArray(0), true))
                        send(TcpHeader.FIN or TcpHeader.ACK, sndNxt)
                        sndNxt += 1
                    }
                }
            } catch (_: InterruptedException) {
            } catch (_: Exception) {
                abort(true)
            }
        }

        /** Uygulama -> sunucu. Ilk veri secili yontemle bolunerek gider. */
        private fun writeLoop(s: Socket) {
            val o = out ?: return
            var first = true
            try {
                while (!closed) {
                    var d = up.poll(30, TimeUnit.SECONDS) ?: continue
                    if (d === EOF) { upFinished(s); break }
                    var taken = d.size
                    if (first) {
                        first = false
                        val m = method()
                        if (dstPort == 443 && d.isNotEmpty() && Ip.u8(d, 0) == 0x16 && m.touchesPackets) {
                            // ClientHello birden cok parcada gelebilir: kayit tamamlanana kadar topla
                            var eofAfter = false
                            while (!Desync.tlsRecordComplete(d, d.size) && d.size < 65536) {
                                val more = up.poll(300, TimeUnit.MILLISECONDS) ?: break
                                if (more === EOF) { eofAfter = true; break }
                                d += more
                                taken += more.size
                            }
                            Desync.sendTls(s, o, d, m, hooks)
                            upPending.addAndGet(-taken)
                            windowUpdate()
                            if (eofAfter) { upFinished(s); break }
                            continue
                        }
                        if (dstPort == 80 && m.httpTricks && looksHttp(d)) {
                            Desync.sendHttp(s, o, d, m, hooks)
                            upPending.addAndGet(-taken)
                            windowUpdate()
                            continue
                        }
                    }
                    o.write(d)
                    // kuyrukta bekleyenleri de toplayip tek seferde yaz
                    while (true) {
                        val nx = up.peek() ?: break
                        if (nx === EOF) break
                        up.poll()
                        o.write(nx)
                        taken += nx.size
                    }
                    o.flush()
                    upPending.addAndGet(-taken)
                    windowUpdate()
                }
            } catch (_: InterruptedException) {
            } catch (_: Exception) {
                abort(true)
            }
        }

        /** Uygulama yazmayi bitirdi: sunucuya FIN, sunucu da bitirdiyse baglantiyi kapat. */
        private fun upFinished(s: Socket) {
            if (closed) return
            try { s.shutdownOutput() } catch (_: Exception) {}
            lk.withLock {
                upDone = true
                if (finAcked) closeLocked()
            }
        }

        /** Uygulamanin gordugu pencere cok daraldiysa (yazilanlar bosaldi) guncel pencereyi bildir. */
        private fun windowUpdate() {
            lk.withLock {
                if (closed) return
                val before = lastAdvWnd
                val now = if (ourWs >= 0) maxOf(0, UP_LIMIT - upPending.get()) ushr ourWs else minOf(maxOf(0, UP_LIMIT - upPending.get()), 65535)
                val unit = if (ourWs >= 0) mss ushr ourWs else mss
                if (before <= maxOf(1, unit * 2) && now > before) send(TcpHeader.ACK, sndNxt)
            }
        }

        fun tick(now: Long) {
            lk.withLock {
                if (closed) return
                if (!established) {
                    if (sock != null && now - synAckSentAt > 1000) {
                        if (++retries > 6) { abortLocked(false); return }
                        synAckSentAt = now
                        synAck()
                    }
                    return
                }
                val s = segs.peekFirst()
                if (s != null) {
                    val rto = minOf(1000L shl minOf(retries, 4), 8000L)
                    if (now - s.sentAt > rto) {
                        if (++retries > 8) { abortLocked(true); return }
                        s.sentAt = now
                        val flags = if (s.fin) TcpHeader.FIN or TcpHeader.ACK else TcpHeader.ACK or TcpHeader.PSH
                        send(flags, s.seq, s.data, 0, s.data.size)
                    }
                }
                if (finAcked && upDone) { closeLocked(); return }
                // iki taraf da sessiz ve yarim kapali kalmissa temizle
                if (now - lastActivity > IDLE_LIMIT) abortLocked(true)
            }
        }

        fun abort(rst: Boolean) = lk.withLock { abortLocked(rst) }

        private fun abortLocked(rst: Boolean) {
            if (closed) return
            if (rst && established) send(TcpHeader.RST or TcpHeader.ACK, sndNxt)
            closeLocked()
        }

        private fun closeLocked() {
            if (closed) return
            closed = true
            cond.signalAll()
            try { sock?.close() } catch (_: Exception) {}
            up.offer(EOF)
            conns.remove(key, this)
        }

        private fun finish() = lk.withLock { closeLocked() }
    }

    companion object {
        private val EOF = ByteArray(0)
        private const val UP_LIMIT = 512 * 1024
        private const val MAX_INFLIGHT = 1024 * 1024
        private const val CONNECT_TIMEOUT = 10_000
        private const val IDLE_LIMIT = 15 * 60_000L

        private val HTTP_METHODS = listOf("GET ", "POST", "HEAD", "PUT ", "DELE", "OPTI", "PATC", "CONN")
        fun looksHttp(d: ByteArray) = d.size >= 4 && String(d, 0, 4, Charsets.US_ASCII) in HTTP_METHODS
    }
}
