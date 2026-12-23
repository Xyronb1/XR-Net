package com.xyron.xrnet.core

/**
 * Tunelden ping gecisi (jni/xr-ping.c): yanki istegi korunmus bir ping soketinden gercek hedefe gider, gercek cevap
 * uygulamaya doner. Kutuphane [TProxyService] ile ayni dosyadadir.
 */
object Ping {
    /** [sock]: tunel disina alinmis ping soketi (sahipligi gecer); [tun]: VPN arayuzu. */
    external fun nativeStart(sock: Int, tun: Int): Boolean

    /** VPN arayuzu kapatilmadan once cagrilir. */
    external fun nativeStop()
}
