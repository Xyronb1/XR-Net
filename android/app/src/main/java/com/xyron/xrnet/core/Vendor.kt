package com.xyron.xrnet.core

/** Telefonun kendi ayar sayfasi: ya [cls] ile dogrudan ya da [action] ile acilir. [own]: sayfaya bu uygulamanin adi da yollanir. */
data class VendorPage(val pkg: String, val cls: String? = null, val action: String? = null, val list: Int? = null, val own: Boolean = false)

/**
 * Ureticinin Android'e ekledigi bir arka plan kisitlamasi. [how] sayfa dogrudan acilinca, [howInfo] acilamayip uygulama
 * bilgisine dusulunce yapilacak is.
 */
data class VendorStep(val id: String, val title: String, val how: String, val howInfo: String, val pages: List<VendorPage>)

/**
 * Xiaomi, Samsung, Huawei, Oppo, Vivo... standart pil izni verilse de uygulamayi kapatabilir. Hangi markada hangi ayarin
 * istenecegi burada; Android'in bu ayarlari sormak ya da okumak icin ortak bir yolu yok.
 */
object Vendor {
    const val AUTOSTART = "autostart"

    private const val MIUI = "com.miui.securitycenter"
    private const val HUAWEI = "com.huawei.systemmanager"
    private const val COLOROS = "com.coloros.safecenter"
    private const val VIVO = "com.iqoo.secure"

    /** Sayfalari aranan paketler; Android 11+ bunlari gorebilmek icin manifest'teki queries ile ayni olmali. */
    val PACKAGES: Set<String> get() = ALL.flatMap { it.pages }.map { it.pkg }.toSet()

    private val xiaomi = listOf(
        VendorStep(
            AUTOSTART, "Otomatik başlatma",
            "Açılan listede XR Net'i bul, yanındaki anahtarı aç, sonra geri dön.",
            "Açılan sayfada “Otomatik başlatma” ya da “Arka planda otomatik başlatma” anahtarını aç, sonra geri dön.",
            listOf(VendorPage(MIUI, "com.miui.permcenter.autostart.AutoStartManagementActivity")),
        ),
        VendorStep(
            "battery", "Pil tasarrufu",
            "Açılan sayfada “Kısıtlama yok” seçeneğini işaretle, sonra geri dön.",
            "Açılan sayfada “Pil tasarrufu” bölümüne gir, “Kısıtlama yok” seç, sonra geri dön.",
            listOf(VendorPage("com.miui.powerkeeper", "com.miui.powerkeeper.ui.HiddenAppsConfigActivity", own = true)),
        ),
    )
    private val samsung = listOf(
        VendorStep(
            "sleep", "Uykuya alınmasın",
            "Açılan listede artıya dokun, XR Net'i seçip ekle, sonra geri dön.",
            "Açılan sayfada “Pil” bölümüne gir, “Kısıtlanmamış” seç, sonra geri dön.",
            listOf(
                VendorPage("com.samsung.android.lool", action = "com.samsung.android.sm.ACTION_OPEN_CHECKABLE_LISTACTIVITY", list = 2),
                VendorPage("com.samsung.android.lool", "com.samsung.android.sm.battery.ui.BatteryActivity"),
                VendorPage("com.samsung.android.lool", "com.samsung.android.sm.ui.battery.BatteryActivity"),
            ),
        ),
    )
    private val huawei = listOf(
        VendorStep(
            AUTOSTART, "Uygulama başlatma",
            "Açılan listede XR Net'i elle yönetmeye al, çıkan üç anahtarı da aç, sonra geri dön.",
            "Açılan sayfada “Pil” bölümünden “Uygulama başlatma”ya gir, elle yönet, üç anahtarı da aç, sonra geri dön.",
            listOf(
                VendorPage(HUAWEI, "com.huawei.systemmanager.startupmgr.ui.StartupNormalAppListActivity"),
                VendorPage(HUAWEI, "com.huawei.systemmanager.optimize.process.ProtectActivity"),
            ),
        ),
    )
    private val oppo = listOf(
        VendorStep(
            AUTOSTART, "Otomatik başlatma",
            "Açılan listede XR Net'in anahtarını aç, sonra geri dön.",
            "Açılan sayfada “Pil kullanımı”na gir, otomatik başlatmaya ve arka plan etkinliğine izin ver, sonra geri dön.",
            listOf(
                VendorPage(COLOROS, "com.coloros.safecenter.permission.startup.StartupAppListActivity"),
                VendorPage(COLOROS, "com.coloros.safecenter.startupapp.StartupAppListActivity"),
                VendorPage("com.oppo.safe", "com.oppo.safe.permission.startup.StartupAppListActivity"),
                VendorPage("com.oneplus.security", "com.oneplus.security.chainlaunch.view.ChainLaunchAppListActivity"),
            ),
        ),
    )
    private val vivo = listOf(
        VendorStep(
            AUTOSTART, "Otomatik başlatma",
            "Açılan listede XR Net'in anahtarını aç, sonra geri dön.",
            "Açılan sayfada “Pil” ya da “İzinler” bölümünden arka planda çalışmaya ve otomatik başlatmaya izin ver, sonra geri dön.",
            listOf(
                VendorPage("com.vivo.permissionmanager", "com.vivo.permissionmanager.activity.BgStartUpManagerActivity"),
                VendorPage(VIVO, "com.iqoo.secure.ui.phoneoptimize.AddWhiteListActivity"),
                VendorPage(VIVO, "com.iqoo.secure.ui.phoneoptimize.BgStartUpManager"),
            ),
        ),
    )
    private val asus = listOf(
        VendorStep(
            AUTOSTART, "Otomatik başlatma",
            "Açılan sayfada XR Net'in otomatik başlamasına izin ver, sonra geri dön.",
            "Açılan sayfada “Pil” bölümünden arka planda çalışmaya izin ver, sonra geri dön.",
            listOf(
                VendorPage("com.asus.mobilemanager", "com.asus.mobilemanager.autostart.AutoStartActivity"),
                VendorPage("com.asus.mobilemanager", "com.asus.mobilemanager.powersaver.PowerSaverSettings"),
            ),
        ),
    )
    private val ALL = xiaomi + samsung + huawei + oppo + vivo + asus

    fun isXiaomi(manufacturer: String, brand: String) = names(manufacturer, brand).any { it in setOf("xiaomi", "redmi", "poco", "blackshark") }

    /** Bu telefonda istenecek ek ayarlar; saf Android'e yakin markalarda bos (standart pil izni yetiyor). */
    fun steps(manufacturer: String, brand: String): List<VendorStep> {
        val n = names(manufacturer, brand)
        return when {
            isXiaomi(manufacturer, brand) -> xiaomi
            "samsung" in n -> samsung
            n.any { it == "huawei" || it == "honor" } -> huawei
            n.any { it == "oppo" || it == "realme" || it == "oneplus" } -> oppo
            n.any { it == "vivo" || it == "iqoo" } -> vivo
            "asus" in n -> asus
            else -> emptyList()
        }
    }

    private fun names(manufacturer: String, brand: String) = listOf(manufacturer.trim().lowercase(java.util.Locale.ROOT), brand.trim().lowercase(java.util.Locale.ROOT))

    /**
     * Acilista sorulsun mu. [granted] telefondan okunabildiyse izin durumu, okunamadiysa null. Okunamayan bir kez sorulur;
     * kapali oldugu bilinen en cok [MAX_ASKS] acilista yeniden sorulur, sonra Ayarlar'da durur.
     */
    fun shouldAsk(granted: Boolean?, asks: Int): Boolean = when (granted) {
        true -> false
        false -> asks < MAX_ASKS
        null -> asks < 1
    }

    const val MAX_ASKS = 3
}
