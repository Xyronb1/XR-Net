package com.xyron.xrnet.core

import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.math.BigInteger
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.MessageDigest
import java.security.Signature
import java.security.spec.RSAPublicKeySpec

/** Imzasi dogrulanmis yayin bilgisi. [code]: Android'in karsilastirdigi surum numarasi (versionCode). */
data class UpdateInfo(
    val tag: String,
    val version: String,
    val code: Long,
    val file: String,
    val size: Long,
    val sha256: String,
    val notes: List<String>,
    /** Bugune kadar yayinlanan surum numaralari; kac guncelleme atlandigi buradan sayilir. */
    val history: List<Long> = emptyList(),
) {
    /** [current] surumu kac guncelleme geride (en az 1). */
    fun behind(current: Long): Int = history.filter { it in (current + 1)..code }.distinct().size.coerceAtLeast(1)

    /** Yayinlanan ilk uc guncelleme ertelenebilir, dorduncusu ciktigi an zorunlu olur. */
    fun forced(current: Long): Boolean = behind(current) > MAX_LATER

    /** Bundan sonra daha kac guncelleme ertelenebilir. */
    fun left(current: Long): Int = (MAX_LATER - behind(current)).coerceAtLeast(0)

    companion object { const val MAX_LATER = 3 }
}

/** Kullaniciya aynen gosterilebilen guncelleme hatasi. */
class UpdateException(message: String) : Exception(message)

/** update.json: hangi platformda hangi surum var. Imzasi tutmayan dosyaya hic bakilmaz. */
object UpdateManifest {
    // Ozel anahtar repoda degil (tools/yayinla.ps1). Burada sadece dogrulamaya yarayan acik anahtar durur.
    private const val PUBLIC_MODULUS =
        "r/ORm07LK029S3a5dDK3a9mkqA+ITsccW+JUYqkC6EJFPYtwODZCM+3Hx5Ks3q8d5EM/uTQfLVWjwTfrR8GmZh9XCKStd1rI" +
        "Ai4bXSvB4fVUQoXQnGZrWzs2FycsLNJizSHfnSQ0HOuhIfhjLp2xoVDKrjmORRqwQD77I6mQXSYK9oH9o+Cqx7sz71PwvD7J" +
        "CaiHqbmdLpv6D4s814NruKbJMU3BenE0hwDjgACWurq8DhxFjg0kKeyQISI/DhGfLcyzbzuqjGgPqydz79Uj/ksNolwU9eCi" +
        "Cbkvg5OqRtl7GvlklrM/211mJ/PSy/xdvVXXAFOrHBPifrr4eYSwImpXcI93B9izYvHRPMqN3I3dKeVVoW4kDR+Hvj3z+6+s" +
        "LQ44stWoKsZ3dyGYmzPlEGCLEFOJhuSYZfciwtDTsDftFEwIZwUSKDQNVeZq9yXscjXzW2Y427x4tPVDanVBFvVHI7GrCr/h" +
        "3g7cDxGhPu0gbuqNX93/PrmhZRBL0Pr1"
    private const val MAX_SIZE = 200L shl 20

    fun read(json: ByteArray, signature: String, modulus: String = PUBLIC_MODULUS): UpdateInfo {
        if (!verify(json, signature, modulus)) throw UpdateException("Güncelleme bilgisinin imzası tutmuyor")
        val info = try {
            val root = JSONObject(String(json, Charsets.UTF_8))
            if (root.getInt("format") != 1) throw UpdateException("Güncelleme bilgisi bu sürümün tanımadığı biçimde")
            val p = root.getJSONObject("platforms").getJSONObject("android")
            val notes = p.getJSONArray("notes")
            val history = p.getJSONArray("history")
            UpdateInfo(
                root.getString("tag"), p.getString("version"), p.getLong("code"), p.getString("file"), p.getLong("size"),
                p.getString("sha256").lowercase(), List(notes.length()) { notes.getString(it) }, List(history.length()) { history.getLong(it) },
            )
        } catch (e: org.json.JSONException) {
            throw UpdateException("Güncelleme bilgisi okunamadı")
        }
        if (!Regex("^v[0-9.]+$").matches(info.tag) || !Regex("^[A-Za-z0-9._-]+$").matches(info.file) || info.size !in 1..MAX_SIZE)
            throw UpdateException("Güncelleme bilgisi geçersiz")
        return info
    }

    fun verify(data: ByteArray, signature: String, modulus: String = PUBLIC_MODULUS): Boolean = try {
        val key = KeyFactory.getInstance("RSA").generatePublic(RSAPublicKeySpec(BigInteger(1, base64(modulus)), BigInteger.valueOf(65537)))
        Signature.getInstance("SHA256withRSA").run {
            initVerify(key)
            update(data)
            verify(base64(signature.trim()))
        }
    } catch (_: GeneralSecurityException) {
        false
    } catch (_: IllegalArgumentException) {
        false
    }

    fun matches(file: File, info: UpdateInfo): Boolean {
        if (file.length() != info.size) return false
        val sha = MessageDigest.getInstance("SHA-256")
        try {
            file.inputStream().use { s ->
                val buf = ByteArray(1 shl 16)
                while (true) { val n = s.read(buf); if (n < 0) break; sha.update(buf, 0, n) }
            }
        } catch (_: IOException) {
            return false
        }
        return sha.digest().joinToString("") { "%02x".format(it) } == info.sha256
    }

    /** java.util.Base64 Android 8'den once yok, android.util.Base64 da birim testinde calismiyor. */
    private fun base64(text: String): ByteArray {
        val body = text.trimEnd('=')
        require(body.length % 4 != 1)
        val out = ByteArray(body.length * 3 / 4)
        var bits = 0
        var have = 0
        var at = 0
        for (c in body) {
            val v = ALPHABET.indexOf(c)
            require(v >= 0)
            bits = (bits shl 6 or v) and 0xFFFFF
            have += 6
            if (have >= 8) { have -= 8; out[at++] = (bits shr have).toByte() }
        }
        return out
    }

    private const val ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"
}
