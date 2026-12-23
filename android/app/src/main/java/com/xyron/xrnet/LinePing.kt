package com.xyron.xrnet

import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import android.system.StructPollfd
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withContext
import java.io.FileDescriptor
import java.net.InetAddress

/** Son bir dakikanin pingleri; [samples] icinde null: cevap gelmedi. */
data class Line(val seq: Long = 0, val samples: List<Float?> = emptyList(), val usable: Boolean = true) {
    val ms: Int? get() = samples.filterNotNull().sorted().let { if (it.isEmpty()) null else Math.round(it[it.size / 2]) }
    /** Kayip yuzdesi; birkac olcum birikmeden bilinmez. */
    val loss: Float? get() = if (samples.size < 5) null else 100f * samples.count { it == null } / samples.size
}

/**
 * Ekran acikken saniyede bir gercek ping. XR Net acikken paketler tunelin icinden gecer, yani uygulamalarin
 * yasadigi gecikme ve kayip olculur.
 */
object LinePing {
    val flow = MutableStateFlow(Line())
    private val targets = listOf("1.1.1.1", "8.8.8.8")
    private const val KEEP = 60
    private const val TIMEOUT_MS = 1000L

    /** Cagiran ekran kapanana kadar olcer. */
    suspend fun run() = withContext(Dispatchers.IO) {
        flow.value = Line(seq = flow.value.seq)
        var misses = 0
        while (currentCoroutineContext().isActive) {
            val start = System.nanoTime()
            val line = flow.value
            val ms = try {
                ping(targets[misses / 3 % targets.size], (line.seq + misses).toInt() and 0xFFFF)
            } catch (_: ErrnoException) {
                flow.value = line.copy(usable = false) // bazi cihazlar ping soketine izin vermez
                return@withContext
            }
            // Hic cevap gelmediyse bu kayip degil: bazi aglar ping'i toptan kapatir
            if (ms == null && line.samples.isEmpty()) misses++
            else flow.value = line.copy(seq = line.seq + 1, samples = (line.samples + ms).takeLast(KEEP))
            delay((1000 - (System.nanoTime() - start) / 1_000_000).coerceAtLeast(50))
        }
    }

    /** Gecikme (ms) ya da cevap gelmezse null. Soket acilamazsa ErrnoException. */
    private fun ping(host: String, seq: Int): Float? {
        val fd: FileDescriptor = Os.socket(OsConstants.AF_INET, OsConstants.SOCK_DGRAM, OsConstants.IPPROTO_ICMP)
        try {
            val out = ByteArray(24)
            out[0] = 8 // echo; kimligi ve saglama toplamini cekirdek yazar
            out[6] = (seq shr 8).toByte()
            out[7] = seq.toByte()
            val start = System.nanoTime()
            fun passed() = (System.nanoTime() - start) / 1e6f
            try {
                Os.sendto(fd, out, 0, out.size, 0, InetAddress.getByName(host), 0)
                val poll = StructPollfd().apply { this.fd = fd; events = OsConstants.POLLIN.toShort() }
                val buf = ByteArray(256)
                while (true) {
                    val left = TIMEOUT_MS - passed().toLong()
                    if (left <= 0 || Os.poll(arrayOf(poll), left.toInt()) == 0) return null
                    val n = Os.read(fd, buf, 0, buf.size)
                    if (n >= 8 && buf[0].toInt() == 0 && buf[6] == out[6] && buf[7] == out[7]) return passed()
                }
            } catch (_: Exception) { // hat yok: gonderilemeyen paket de kayiptir
                return null
            }
        } finally {
            try { Os.close(fd) } catch (_: ErrnoException) {}
        }
    }
}
