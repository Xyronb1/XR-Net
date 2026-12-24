package com.xyron.xrnet.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.Signature
import java.security.interfaces.RSAPublicKey
import java.util.Base64

class UpdateManifestTest {
    private val keys = KeyPairGenerator.getInstance("RSA").apply { initialize(2048) }.generateKeyPair()
    private val modulus: String = Base64.getEncoder().encodeToString((keys.public as RSAPublicKey).modulus.toByteArray().dropWhile { it == 0.toByte() }.toByteArray())

    private fun sign(data: ByteArray): String = Base64.getEncoder().encodeToString(
        Signature.getInstance("SHA256withRSA").run { initSign(keys.private); update(data); sign() },
    )

    private fun json(tag: String = "v1.4.0", file: String = "XRNet.apk", size: Long = 10, format: Int = 1) =
        """{"format":$format,"tag":"$tag","platforms":{"android":{"version":"3.2.0","code":9,"file":"$file","size":$size,"sha256":"AB","notes":["Güncelleme"],"history":[8,9]}}}""".toByteArray()

    private fun read(b: ByteArray, sig: String = sign(b)) = UpdateManifest.read(b, sig, modulus)

    @Test fun imzaliBilgiOkunur() {
        val i = read(json())
        assertEquals(UpdateInfo("v1.4.0", "3.2.0", 9, "XRNet.apk", 10, "ab", listOf("Güncelleme"), listOf(8, 9)), i)
        read(json(), sign(json()) + "\r\n")
    }

    @Test fun oynanmisYaDaBozukImzaReddedilir() {
        val b = json()
        for (sig in listOf("", "bozuk!", "AAAA", sign(json(size = 11)))) assertFalse(sig, UpdateManifest.verify(b, sig, modulus))
        assertFalse("gercek anahtar deneme imzasini kabul etmemeli", UpdateManifest.verify(b, sign(b)))
        assertThrows(UpdateException::class.java) { read(b, "AAAA") }
    }

    @Test fun tehlikeliAlanlarReddedilir() {
        for (b in listOf(json(tag = "v1/../x"), json(file = "../a.apk"), json(size = 0), json(size = 1L shl 40), json(format = 2), "{}".toByteArray(), "x".toByteArray()))
            assertThrows(String(b), UpdateException::class.java) { read(b) }
    }

    @Test fun dosyaOzetiKontrolEdilir() {
        val f = File.createTempFile("xrnet", ".apk").apply { writeBytes(ByteArray(100_000) { it.toByte() }) }
        val sha = MessageDigest.getInstance("SHA-256").digest(f.readBytes()).joinToString("") { "%02x".format(it) }
        val info = read(json()).copy(size = f.length(), sha256 = sha)
        assertTrue(UpdateManifest.matches(f, info))
        assertFalse(UpdateManifest.matches(f, info.copy(size = 5)))
        f.writeBytes(ByteArray(100_000))
        assertFalse(UpdateManifest.matches(f, info))
        f.delete()
        assertFalse(UpdateManifest.matches(f, info))
    }

    @Test fun ilkUcGuncellemeErtelenirDorduncusuZorunlu() {
        val base = read(json())
        fun release(code: Long, vararg history: Long) = base.copy(code = code, history = history.toList())
        for ((n, r) in listOf(release(10, 9, 10), release(11, 9, 10, 11), release(12, 9, 10, 11, 12)).withIndex()) {
            assertFalse(r.forced(9))
            assertEquals(2 - n, r.left(9))
        }
        val fourth = release(13, 9, 10, 11, 12, 13, 13, 14)
        assertEquals(4, fourth.behind(9))
        assertTrue(fourth.forced(9))
        assertFalse("bir guncelleme yapan yeniden uc hak kazanir", fourth.forced(10))
        assertFalse("gecmis bossa zorunlu sayilmaz", release(99).forced(9))
    }
}
