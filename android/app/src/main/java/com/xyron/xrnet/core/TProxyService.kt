package com.xyron.xrnet.core

/**
 * hev-socks5-tunnel'in JNI arayuzu (libhev-socks5-tunnel.so). Metot adlari ve sinif adi C tarafinda
 * sabit (jni/Application.mk'deki PKGNAME/CLSNAME); degistirilirse kutuphane metotlari bulamaz.
 */
class TProxyService {
    /** Tuneli ayri bir yerel is parcaciginda baslatir, hemen doner. [fd]: VPN arayuzunun dosya tanimlayicisi. */
    external fun TProxyStartService(configPath: String, fd: Int)

    /** Tuneli durdurur ve bitmesini bekler. fd'yi kapatmaz. */
    external fun TProxyStopService()

    /** [tx paket, tx bayt, rx paket, rx bayt] */
    external fun TProxyGetStats(): LongArray?

    companion object {
        /** Kutuphane yuklenemezse (desteklenmeyen islemci) hata mesaji, yoksa null. */
        val loadError: String? = try {
            System.loadLibrary("hev-socks5-tunnel")
            null
        } catch (e: Throwable) {
            e.message ?: e.javaClass.simpleName
        }
    }
}
