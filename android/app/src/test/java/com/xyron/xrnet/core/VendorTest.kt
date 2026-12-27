package com.xyron.xrnet.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.util.Locale

class VendorTest {
    private fun ids(m: String, b: String) = Vendor.steps(m, b).map { it.id }

    @Test fun xiaomiAilesiIkiAyarIster() {
        for ((m, b) in listOf("Xiaomi" to "Redmi", "Xiaomi" to "POCO", "Xiaomi" to "Xiaomi", "Redmi" to "", " XIAOMI " to "xiaomi"))
            assertEquals("$m/$b", listOf(Vendor.AUTOSTART, "battery"), ids(m, b))
    }

    @Test fun digerMarkalar() {
        assertEquals(listOf("sleep"), ids("samsung", "samsung"))
        for (m in listOf("HUAWEI", "HONOR", "OPPO", "realme", "OnePlus", "vivo", "asus")) assertEquals(m, listOf(Vendor.AUTOSTART), ids(m, m))
        assertEquals(listOf(Vendor.AUTOSTART), ids("vivo", "iQOO"))
        for (m in listOf("Google", "motorola", "HMD Global", "Sony", "innotek GmbH", "")) assertEquals(m, emptyList<String>(), ids(m, m))
    }

    @Test fun turkceTelefondaDaTanir() {
        val old = Locale.getDefault()
        try {
            Locale.setDefault(Locale("tr", "TR")) // "XIAOMI".lowercase() Turkcede "xıaomı" olur
            assertEquals(2, Vendor.steps("XIAOMI", "REDMI").size)
        } finally {
            Locale.setDefault(old)
        }
    }

    @Test fun sormaSayisiSinirli() {
        assertFalse(Vendor.shouldAsk(true, 0))
        assertTrue(Vendor.shouldAsk(null, 0))
        assertFalse(Vendor.shouldAsk(null, 1))
        assertTrue(Vendor.shouldAsk(false, Vendor.MAX_ASKS - 1))
        assertFalse(Vendor.shouldAsk(false, Vendor.MAX_ASKS))
    }

    /** Manifest'te yazmayan paketin sayfasi Android 11+'da bulunamaz. */
    @Test fun manifestTumPaketleriGoruyor() {
        val xml = File("src/main/AndroidManifest.xml").readText()
        val seen = Regex("<package android:name=\"([^\"]+)\"").findAll(xml).map { it.groupValues[1] }.toSet()
        assertEquals(Vendor.PACKAGES, seen)
    }
}
