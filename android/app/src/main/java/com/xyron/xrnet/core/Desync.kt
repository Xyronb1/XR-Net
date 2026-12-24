package com.xyron.xrnet.core

import java.io.OutputStream
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.Socket
import javax.net.ssl.SSLSession

/** Platforma ozel isler: Android'de VpnService.protect() ve soket TTL'si; test duzeneginde bos. */
interface NetHooks {
    /** Soketi VPN'in disina cikarir (yoksa kendi trafigimiz yine tunele girer). */
    fun protect(s: Socket): Boolean = true
    fun protect(s: DatagramSocket): Boolean = true
    /** Soketin IP TTL'sini ayarlar; desteklenmiyorsa false ("ters sira" yontemi o zaman kullanilamaz). */
    fun setTtl(s: Socket, ttl: Int): Boolean = false
    /** setTtl bu cihazda calisiyor mu (yeniden deneme listesine "ters sira" yontemlerini koymak icin). */
    fun canSetTtl(): Boolean = false
    /** Telefonun bagli oldugu hattin (VPN degil) kendi DNS sunuculari; bilinmiyorsa bos. */
    fun lineDns(): List<InetAddress> = emptyList()
    /** TLS sertifikasi [host] icin gecerli mi. */
    fun verifyTls(host: String, session: SSLSession): Boolean = true
    /** Cagiran is parcacigina yuksek oncelik verir: oyun paketleri telefon doluyken de beklemesin. */
    fun realtime() {}
    fun log(msg: String) {}
}

/**
 * DPI atlatma yontemi. Linux surumundeki desync.py'nin karsiligi (sahte paket haric: root ister).
 *  tlsRec   : TLS kaydini site adinin (SNI) ortasindan ikiye boler
 *  split    : ilk paketi iki TCP parcasina boler: "1", "2", "sni" (site adinin basi), "midsni" (ortasi)
 *  disorder : ilk parca TTL=1 ile gider, yolda kaybolur; cekirdek onu sonra tekrar yollar,
 *             sunucu parcalari ters sirada alir (GoodbyeDPI --reverse-frag)
 *  oob      : bolme noktasina TCP "acil" (URG) bayti eklenir. Sunucunun cekirdegi bu bayti veriden ayirir,
 *             DPI ise akisa katar ve site adini okuyamaz (ByeDPI --oob / --disoob)
 */
data class Method(
    val id: String,
    val name: String,
    val tlsRec: Boolean = false,
    val split: String = "none",
    val disorder: Boolean = false,
    val oob: Boolean = false,
    val httpTricks: Boolean = true,
) {
    val needsTtl get() = disorder
    val touchesPackets get() = tlsRec || split != "none" || disorder || oob
}

object Desync {
    val PROFILES = listOf(
        Method("tr-std", "TR Standart", tlsRec = true, split = "sni"),
        Method("tr-rec", "Sadece TLS kaydı", tlsRec = true),
        Method("tr-mix", "Kayıt + ters sıra", tlsRec = true, split = "midsni", disorder = true),
        Method("tr-split", "Parçalama", split = "2"),
        Method("tr-dis", "Ters sıra", split = "1", disorder = true),
        Method("tr-oob", "OOB", split = "sni", oob = true),
        Method("tr-recoob", "Kayıt + OOB", tlsRec = true, split = "sni", oob = true),
        Method("tr-disoob", "Ters sıra + OOB", split = "sni", disorder = true, oob = true),
        Method("dns-only", "Sadece DNS", httpTricks = false),
    )

    /** Pakete dokunmayan yontem: digerleri hatti bozuyorsa interneti acik tutan son care. */
    val PLAIN = PROFILES.last()

    fun find(id: String?) = PROFILES.firstOrNull { it.id == id }

    /**
     * Bir baglanti acilmazsa sirayla denenecek yontemler (ByeDPI'in otomatik modu gibi). tr-rec kaydi boler ama tek TCP
     * parcasinda yollar: TCP parcalarini birlestirip bakan kutulardan gecen odur (Discord'un ses portlarinda olculdu).
     */
    val RETRY_ORDER = listOf("tr-rec", "tr-std", "tr-recoob", "tr-mix", "tr-oob", "tr-disoob", "tr-split")

    /** HTTP isteginin Host degeri (kucuk harf); yoksa null. */
    fun httpHost(d: ByteArray): String? {
        val i = findHost(d)
        if (i < 0) return null
        var vs = i + 5
        while (vs < d.size && (d[vs] == ' '.code.toByte() || d[vs] == '\t'.code.toByte())) vs++
        var ve = vs
        while (ve < d.size && d[ve] != '\r'.code.toByte()) ve++
        return if (ve > vs) String(d, vs, ve - vs, Charsets.US_ASCII).substringBefore(':').lowercase() else null
    }

    /** ClientHello icindeki site adi ve verideki baslangic konumu; yoksa (null, -1). */
    fun parseSni(d: ByteArray, len: Int): Pair<String?, Int> {
        try {
            if (len < 9 || Ip.u8(d, 0) != 0x16 || Ip.u8(d, 5) != 0x01) return null to -1
            var p = 9 + 2 + 32
            p += 1 + Ip.u8(d, p)
            p += 2 + Ip.u16(d, p)
            p += 1 + Ip.u8(d, p)
            val extEnd = minOf(p + 2 + Ip.u16(d, p), len)
            p += 2
            while (p + 4 <= extEnd) {
                val type = Ip.u16(d, p)
                val elen = Ip.u16(d, p + 2)
                p += 4
                if (type == 0 && p + 5 <= extEnd) {
                    val n = Ip.u16(d, p + 3)
                    val start = p + 5
                    return if (start + n <= len) String(d, start, n, Charsets.US_ASCII).lowercase() to start else null to -1
                }
                p += elen
            }
        } catch (_: IndexOutOfBoundsException) {
        }
        return null to -1
    }

    /** Ilk TLS kaydi tamamen geldi mi (ClientHello birden cok TCP parcasina bolunmus olabilir). */
    fun tlsRecordComplete(d: ByteArray, len: Int): Boolean {
        if (len < 5) return false
        if (Ip.u8(d, 0) != 0x16) return true
        return len >= 5 + Ip.u16(d, 3)
    }

    /** Ilk TLS kaydini [cutAbs] konumundan ikiye boler: (yeni veri, ilk kaydin bittigi konum). */
    fun splitRecord(d: ByteArray, cutAbs: Int): Pair<ByteArray, Int> {
        if (d.size < 5 || Ip.u8(d, 0) != 0x16) return d to 0
        val length = Ip.u16(d, 3)
        val cut = cutAbs - 5
        if (cut <= 0 || cut >= length || 5 + length > d.size) return d to 0
        val out = ByteArray(d.size + 5)
        // 1. kayit: baslik + payload[:cut]
        System.arraycopy(d, 0, out, 0, 3)
        Ip.put16(out, 3, cut)
        System.arraycopy(d, 5, out, 5, cut)
        // 2. kayit: baslik + payload[cut:]
        val r2 = 5 + cut
        System.arraycopy(d, 0, out, r2, 3)
        Ip.put16(out, r2 + 3, length - cut)
        System.arraycopy(d, 5 + cut, out, r2 + 5, d.size - 5 - cut)
        return out to r2
    }

    private fun splitPos(kind: String, sniOff: Int, sniLen: Int): Int = when (kind) {
        "1" -> 1
        "2" -> 2
        "sni" -> if (sniOff > 0) sniOff else 0
        "midsni" -> if (sniOff > 0) sniOff + maxOf(1, sniLen / 2) else 0
        else -> 0
    }

    /** Ilk TLS verisini yonteme gore sokete yazar. */
    fun sendTls(sock: Socket, out: OutputStream, data0: ByteArray, m: Method, hooks: NetHooks) {
        var data = data0
        val (host, off) = parseSni(data, data.size)
        val hlen = host?.length ?: 0
        if (m.tlsRec && off > 0) {
            data = splitRecord(data, off + maxOf(1, hlen / 2)).first
        }
        val pos = splitPos(m.split, off, hlen)
        sendParts(sock, out, data, pos, m, hooks)
    }

    /** Host basligini bulur ("\r\nHost:" sonrasi); yoksa -1. Donen konum "Host:" kelimesinin basidir. */
    fun findHost(d: ByteArray): Int {
        val limit = minOf(d.size, 8192)
        var i = 0
        while (i + 7 < limit) {
            if (d[i] == '\r'.code.toByte() && d[i + 1] == '\n'.code.toByte() &&
                (d[i + 2].toInt() or 0x20) == 'h'.code && (d[i + 3].toInt() or 0x20) == 'o'.code &&
                (d[i + 4].toInt() or 0x20) == 's'.code && (d[i + 5].toInt() or 0x20) == 't'.code &&
                d[i + 6] == ':'.code.toByte()
            ) return i + 2
            i++
        }
        return -1
    }

    /** Ilk HTTP istegini Host hilesiyle yazar: "hoSt:" ve Host degerinin ortasindan bolme. */
    fun sendHttp(sock: Socket, out: OutputStream, data: ByteArray, m: Method, hooks: NetHooks) {
        val i = findHost(data)
        if (i < 0 || !m.httpTricks) { out.write(data); out.flush(); return }
        val d = data.copyOf()
        // Host -> hoSt
        d[i] = 'h'.code.toByte(); d[i + 1] = 'o'.code.toByte(); d[i + 2] = 'S'.code.toByte(); d[i + 3] = 't'.code.toByte()
        var vs = i + 5
        while (vs < d.size && (d[vs] == ' '.code.toByte() || d[vs] == '\t'.code.toByte())) vs++
        var ve = vs
        while (ve < d.size && d[ve] != '\r'.code.toByte()) ve++
        val pos = if (ve > vs) vs + maxOf(1, (ve - vs) / 2) else 0
        sendParts(sock, out, d, pos, m.copy(disorder = false, oob = false), hooks)
    }

    private fun sendParts(sock: Socket, out: OutputStream, data: ByteArray, pos: Int, m: Method, hooks: NetHooks) {
        try { sock.tcpNoDelay = true } catch (_: Exception) {}
        if (pos <= 0 || pos >= data.size) {
            if (m.oob && data.size > 1) { sendParts(sock, out, data, 1, m, hooks); return }
            out.write(data); out.flush(); return
        }
        if (m.disorder && hooks.setTtl(sock, 1)) {
            out.write(data, 0, pos); out.flush()
            Thread.sleep(12) // cekirdek parcayi aga versin, sonra TTL geri
            hooks.setTtl(sock, 64)
        } else {
            out.write(data, 0, pos); out.flush()
            Thread.sleep(8) // ayri TCP parcasi olarak gitsin
        }
        if (m.oob) {
            // tek baytlik URG parcasi: alici cekirdek akistan cikarir, DPI ise araya katar
            sock.sendUrgentData('a'.code)
            Thread.sleep(8)
        }
        out.write(data, pos, data.size - pos); out.flush()
    }
}
