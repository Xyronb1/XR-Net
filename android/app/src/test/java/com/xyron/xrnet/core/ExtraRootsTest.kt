package com.xyron.xrnet.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Test
import java.io.File
import java.util.Date

class ExtraRootsTest {
    /** Dosya bozulursa eski telefonlar guncellemeyi sessizce kaybederdi. */
    @Test fun kokSertifikalarGecerli() {
        val roots = ExtraRoots.load(File("src/main/res/raw/github_roots.pem").inputStream())
        assertEquals(listOf("ISRG Root X1", "USERTrust ECC Certification Authority", "USERTrust RSA Certification Authority"),
            roots.map { Regex("CN=([^,]+)").find(it.subjectX500Principal.name)!!.groupValues[1] })
        for (c in roots) { c.verify(c.publicKey); c.checkValidity(Date(1_893_456_000_000)) } // 2030'da da gecerli
        assertNotNull(ExtraRoots.factory(roots))
    }
}
