package com.xyron.xrnet.core

import java.io.InputStream
import java.security.KeyStore
import java.security.cert.CertificateException
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.TrustManager
import javax.net.ssl.TrustManagerFactory
import javax.net.ssl.X509TrustManager

/**
 * Eski Android'lerin tanimadigi kok sertifikalar. GitHub'in indirme sunucusu Let's Encrypt kullaniyor, Android 7.0 ve
 * altinda o kok yok: guncelleme hic inmezdi. Once telefonun kendi listesi, tutmazsa uygulamadaki kokler denenir.
 */
object ExtraRoots {
    fun load(pem: InputStream): List<X509Certificate> =
        pem.use { s -> CertificateFactory.getInstance("X.509").generateCertificates(s).map { it as X509Certificate } }

    fun factory(roots: List<X509Certificate>, system: Boolean = true): SSLSocketFactory {
        val store = KeyStore.getInstance(KeyStore.getDefaultType()).apply { load(null, null) }
        roots.forEachIndexed { i, c -> store.setCertificateEntry("kok$i", c) }
        val managers = listOfNotNull(if (system) manager(null) else null, manager(store))
        return SSLContext.getInstance("TLS").run {
            init(null, arrayOf<TrustManager>(FirstMatch(managers)), null)
            socketFactory
        }
    }

    private fun manager(store: KeyStore?): X509TrustManager =
        TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm()).run {
            init(store)
            trustManagers.first { it is X509TrustManager } as X509TrustManager
        }

    /** Zinciri listelerden en az biri dogrulamali; hicbiri dogrulamazsa baglanti reddedilir. */
    private class FirstMatch(private val managers: List<X509TrustManager>) : X509TrustManager {
        override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
            var last: CertificateException? = null
            for (m in managers) try { m.checkServerTrusted(chain, authType); return } catch (e: CertificateException) { last = e }
            throw last ?: CertificateException("guvenilen kok yok")
        }

        override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) = throw CertificateException("sunucu degiliz")

        override fun getAcceptedIssuers(): Array<X509Certificate> = managers.flatMap { it.acceptedIssuers.toList() }.toTypedArray()
    }
}
