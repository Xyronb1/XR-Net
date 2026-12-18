package com.xyron.xrnet.core

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException

/**
 * Test duzenegi (sadece gelistirme): motoru Linux'ta, Android olmadan calistirir. Paketler stdin/stdout
 * uzerinden 2 bayt uzunluk + paket olarak gelir/gider; TUN cihazini acan Python koprusu (tools/tunbridge.py)
 * bunu kullanir. Uygulamada cagrilmaz, release derlemesinde R8 atar.
 *
 *   java -cp <siniflar>:kotlin-stdlib.jar com.xyron.xrnet.core.LinuxHarnessKt <yontem-id>
 */
fun main(args: Array<String>) {
    val m = Desync.find(args.firstOrNull()) ?: Desync.PROFILES[0]
    val input = DataInputStream(System.`in`.buffered(1 shl 16))
    val output = DataOutputStream(System.out.buffered(1 shl 16))
    val io = object : PacketIo {
        override fun read(buf: ByteArray): Int {
            val n = try { input.readUnsignedShort() } catch (_: EOFException) { return -1 }
            input.readFully(buf, 0, n)
            return n
        }

        override fun write(pkt: ByteArray) {
            output.writeShort(pkt.size)
            output.write(pkt)
            output.flush()
        }

        override fun close() {}
    }
    val hooks = object : NetHooks {
        override fun log(msg: String) = System.err.println(msg)
    }
    System.err.println("motor basladi: ${m.id}")
    Engine(io, hooks, m).run()
}
