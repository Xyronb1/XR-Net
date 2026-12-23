package com.xyron.xrnet.core

/**
 * Hangi siteye nasil davranilacagi. Listede olmayan sitelere hic dokunulmaz (XR Net kapaliyken nasilsa oyle acilir);
 * onlardan biri de engelliyse ilk denemede anlasilir ve yontemi hatirlanir.
 */
object Sites {
    /** Turkiye'de engelli: ilk istek dogrudan yontemle gider, QUIC kapali tutulur (uygulama TCP'ye doner). */
    private val BLOCKED = setOf(
        "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media", "discord.dev", "discord.gift", "discordcdn.com",
        "roblox.com", "rbxcdn.com", "rbx.com", "robloxlabs.com",
    )

    /** Ara sira yavaslatilan ya da kapatilan yerler: ilk istek yontemle gider, QUIC'e dokunulmaz. */
    private val OFTEN_SLOWED = setOf(
        "x.com", "twitter.com", "twimg.com", "t.co", "instagram.com", "cdninstagram.com", "facebook.com", "fbcdn.net", "fb.com",
        "whatsapp.com", "whatsapp.net", "threads.net", "threads.com", "youtube.com", "googlevideo.com", "ytimg.com", "youtu.be",
        "tiktok.com", "tiktokcdn.com", "tiktokv.com", "telegram.org", "t.me", "signal.org", "wikipedia.org", "wattpad.com",
        "imgur.com", "pastebin.com", "eksisozluk.com",
    )

    fun blocked(host: String?, extra: Set<String> = emptySet()) = host != null && (inSet(host, BLOCKED) || inSet(host, extra))

    /** Ilk istek yontemle mi gitsin. */
    fun methodFirst(host: String?, extra: Set<String> = emptySet()) = blocked(host, extra) || (host != null && inSet(host, OFTEN_SLOWED))

    /** [host] listedeki bir alan adi ya da onun alt alani mi. */
    private fun inSet(host: String, set: Set<String>): Boolean {
        var h = host
        while (true) {
            if (h in set) return true
            val dot = h.indexOf('.')
            if (dot < 0) return false
            h = h.substring(dot + 1)
        }
    }
}
