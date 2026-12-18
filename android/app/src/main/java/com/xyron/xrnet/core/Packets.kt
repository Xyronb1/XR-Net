package com.xyron.xrnet.core

/**
 * IPv4 / TCP / UDP paketlerini okur ve yazar. TUN cihazindan gelen her okuma tek bir IP paketidir.
 * Android'e bagli degil: ayni kod Linux'ta (test duzeneginde) da calisir.
 */
object Ip {
    const val TCP = 6
    const val UDP = 17

    fun u8(b: ByteArray, i: Int) = b[i].toInt() and 0xff
    fun u16(b: ByteArray, i: Int) = (u8(b, i) shl 8) or u8(b, i + 1)
    fun u32(b: ByteArray, i: Int) = (u16(b, i) shl 16) or u16(b, i + 2)
    fun put16(b: ByteArray, i: Int, v: Int) { b[i] = (v ushr 8).toByte(); b[i + 1] = v.toByte() }
    fun put32(b: ByteArray, i: Int, v: Int) { put16(b, i, v ushr 16); put16(b, i + 2, v) }

    /** Internet checksum (RFC 1071) toplami; [init] onceki parcalarin toplamidir. */
    fun sum(b: ByteArray, off: Int, len: Int, init: Long = 0): Long {
        var s = init
        var i = off
        val end = off + len
        while (i + 1 < end) { s += u16(b, i); i += 2 }
        if (i < end) s += u8(b, i) shl 8
        return s
    }

    fun fold(s0: Long): Int {
        var s = s0
        while (s ushr 16 != 0L) s = (s and 0xffff) + (s ushr 16)
        return s.toInt().inv() and 0xffff
    }

    fun ipStr(a: Int) = "${a ushr 24}.${(a ushr 16) and 255}.${(a ushr 8) and 255}.${a and 255}"

    fun ipBytes(a: Int) = byteArrayOf((a ushr 24).toByte(), (a ushr 16).toByte(), (a ushr 8).toByte(), a.toByte())

    fun ipInt(b: ByteArray) = ((b[0].toInt() and 255) shl 24) or ((b[1].toInt() and 255) shl 16) or
        ((b[2].toInt() and 255) shl 8) or (b[3].toInt() and 255)

    /** IPv4 basligini yazar (20 bayt, secenek yok) ve checksum'ini hesaplar. */
    fun writeIpHeader(b: ByteArray, totalLen: Int, proto: Int, src: Int, dst: Int, id: Int) {
        b[0] = 0x45; b[1] = 0
        put16(b, 2, totalLen)
        put16(b, 4, id)
        put16(b, 6, 0x4000) // DF
        b[8] = 64; b[9] = proto.toByte()
        put16(b, 10, 0)
        put32(b, 12, src); put32(b, 16, dst)
        put16(b, 10, fold(sum(b, 0, 20)))
    }

    /** TCP/UDP sozde baslik (pseudo header) toplami. */
    fun pseudo(src: Int, dst: Int, proto: Int, len: Int): Long =
        (src ushr 16).toLong() + (src and 0xffff) + (dst ushr 16) + (dst and 0xffff) + proto + len
}

/** Okunmus bir IPv4 paketinin ozeti (veri kopyalanmaz). */
class IpPacket(val buf: ByteArray, val len: Int) {
    val version = (buf[0].toInt() ushr 4) and 15
    val ihl = (buf[0].toInt() and 15) * 4
    val proto get() = Ip.u8(buf, 9)
    val src get() = Ip.u32(buf, 12)
    val dst get() = Ip.u32(buf, 16)
    val totalLen get() = minOf(Ip.u16(buf, 2), len)
    val isFragment get() = (Ip.u16(buf, 6) and 0x3fff) != 0

    fun valid() = len >= 20 && version == 4 && ihl >= 20 && totalLen >= ihl && !isFragment
}

class TcpHeader(p: IpPacket) {
    private val b = p.buf
    private val o = p.ihl
    val srcPort = Ip.u16(b, o)
    val dstPort = Ip.u16(b, o + 2)
    val seq = Ip.u32(b, o + 4)
    val ack = Ip.u32(b, o + 8)
    val dataOff = ((Ip.u8(b, o + 12) ushr 4) and 15) * 4
    val flags = Ip.u8(b, o + 13)
    val window = Ip.u16(b, o + 14)
    val payloadOff = o + dataOff
    val payloadLen = p.totalLen - o - dataOff

    val syn get() = flags and SYN != 0
    val ackFlag get() = flags and ACK != 0
    val fin get() = flags and FIN != 0
    val rst get() = flags and RST != 0

    /** SYN seceneklerinden MSS ve pencere olcegi (yoksa -1). */
    fun options(): Pair<Int, Int> {
        var mss = -1
        var ws = -1
        var i = o + 20
        val end = minOf(o + dataOff, b.size)
        while (i < end) {
            val kind = Ip.u8(b, i)
            if (kind == 0) break
            if (kind == 1) { i++; continue }
            if (i + 1 >= end) break
            val l = Ip.u8(b, i + 1)
            if (l < 2) break
            if (kind == 2 && l == 4) mss = Ip.u16(b, i + 2)
            if (kind == 3 && l == 3) ws = Ip.u8(b, i + 2)
            i += l
        }
        return mss to ws
    }

    companion object {
        const val FIN = 1
        const val SYN = 2
        const val RST = 4
        const val PSH = 8
        const val ACK = 16
    }
}

object Build {
    @Volatile private var ipId = 1

    /** Uygulamaya donecek TCP paketi: kaynak = uzak sunucu, hedef = uygulama. */
    fun tcp(
        src: Int, srcPort: Int, dst: Int, dstPort: Int, seq: Int, ack: Int, flags: Int, window: Int,
        data: ByteArray? = null, dOff: Int = 0, dLen: Int = 0, mss: Int = -1, wscale: Int = -1,
    ): ByteArray {
        var optLen = 0
        if (mss > 0) optLen += 4
        if (wscale >= 0) optLen += 4 // NOP + WS(3)
        val tcpLen = 20 + optLen + dLen
        val total = 20 + tcpLen
        val b = ByteArray(total)
        Ip.writeIpHeader(b, total, Ip.TCP, src, dst, ipId++ and 0xffff)
        val o = 20
        Ip.put16(b, o, srcPort); Ip.put16(b, o + 2, dstPort)
        Ip.put32(b, o + 4, seq); Ip.put32(b, o + 8, ack)
        b[o + 12] = (((20 + optLen) / 4) shl 4).toByte()
        b[o + 13] = flags.toByte()
        Ip.put16(b, o + 14, window.coerceIn(0, 65535))
        var p = o + 20
        if (mss > 0) { b[p] = 2; b[p + 1] = 4; Ip.put16(b, p + 2, mss); p += 4 }
        if (wscale >= 0) { b[p] = 1; b[p + 1] = 3; b[p + 2] = 3; b[p + 3] = wscale.toByte(); p += 4 }
        if (dLen > 0 && data != null) System.arraycopy(data, dOff, b, p, dLen)
        val s = Ip.sum(b, o, tcpLen, Ip.pseudo(src, dst, Ip.TCP, tcpLen))
        Ip.put16(b, o + 16, Ip.fold(s))
        return b
    }

    fun udp(src: Int, srcPort: Int, dst: Int, dstPort: Int, data: ByteArray, dOff: Int, dLen: Int): ByteArray {
        val udpLen = 8 + dLen
        val total = 20 + udpLen
        val b = ByteArray(total)
        Ip.writeIpHeader(b, total, Ip.UDP, src, dst, ipId++ and 0xffff)
        Ip.put16(b, 20, srcPort); Ip.put16(b, 22, dstPort); Ip.put16(b, 24, udpLen)
        System.arraycopy(data, dOff, b, 28, dLen)
        var c = Ip.fold(Ip.sum(b, 20, udpLen, Ip.pseudo(src, dst, Ip.UDP, udpLen)))
        if (c == 0) c = 0xffff
        Ip.put16(b, 26, c)
        return b
    }
}
