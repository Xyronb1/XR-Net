package com.xyron.xrnet.core

/**
 * Test duzenegi (sadece gelistirme): SOCKS sunucusunu Linux'ta, Android olmadan calistirir. Uygulamada
 * cagrilmaz, release derlemesinde R8 atar.
 *
 *   java -cp <siniflar>:kotlin-stdlib.jar com.xyron.xrnet.core.LinuxHarnessKt <yontem-id> [port] [probe site...]
 *
 * Kullanici adi/sifre: xr / xr. "probe" verilirse siteleri proxy uzerinden test edip cikar.
 */
fun main(args: Array<String>) {
    val m = Desync.find(args.getOrNull(0)) ?: Desync.PROFILES[0]
    val port = args.getOrNull(1)?.toIntOrNull() ?: 1080
    val hooks = object : NetHooks {
        override fun log(msg: String) = System.err.println(msg)
    }
    val srv = SocksServer(hooks, { m }, "xr", "xr", "10.111.0.53")
    srv.start(port)
    System.err.println("socks basladi: ${m.id} 127.0.0.1:${srv.port}")
    if (args.getOrNull(2) == "probe") {
        val p = Prober({ _, _ -> true }, Prober.socks(srv.port, "xr", "xr"))
        for (r in p.probeAll(args.drop(3))) {
            println("${r.host} ${if (r.ok) "ACIK" else "KAPALI"} ${r.detail} yontem=${srv.siteMethod(r.host)?.id ?: m.id}")
        }
        srv.stop()
        return
    }
    while (true) Thread.sleep(60_000)
}
