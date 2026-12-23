package com.xyron.xrnet

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.Socket

/**
 * VPN'in altindaki gercek hatti (Wi-Fi / mobil veri) izler. Varsayilan ag geri cagrisi bu ise yaramaz: VPN
 * acikken varsayilan ag VPN'in kendisidir, Wi-Fi'dan mobil veriye gecis hic gorunmez.
 */
class LineMonitor(ctx: Context, private val onChange: () -> Unit) {
    private class Line(var caps: NetworkCapabilities? = null, var link: LinkProperties? = null)

    private val cm = ctx.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
    private val lines = LinkedHashMap<Network, Line>()
    private var current: Network? = null
    private var registered = false

    private val callback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) = update(network) { }
        override fun onCapabilitiesChanged(network: Network, caps: NetworkCapabilities) = update(network) { it.caps = caps }
        override fun onLinkPropertiesChanged(network: Network, link: LinkProperties) = update(network) { it.link = link }
        override fun onLost(network: Network) = update(null) { synchronized(lines) { lines.remove(network) } }
    }

    fun start() {
        val req = NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build()
        try {
            cm.registerNetworkCallback(req, callback)
            registered = true
        } catch (_: Exception) { // SecurityException: bazi ureticilerde izin/limit hatasi; izleme olmadan da calisir
        }
    }

    fun stop() {
        if (registered) try { cm.unregisterNetworkCallback(callback) } catch (_: Exception) {}
        registered = false
    }

    private fun update(network: Network?, change: (Line) -> Unit) {
        val switched = synchronized(lines) {
            change(if (network == null) Line() else lines.getOrPut(network) { Line() })
            val best = lines.entries.maxByOrNull { score(it.value) }?.key
            // Hat tamamen giderse (tunel, asansor) eskisini unutma; geri gelince ya da baskasina gecince haber ver
            val changed = best != null && current != null && best != current
            if (best != null) current = best
            changed
        }
        if (switched) onChange()
    }

    private fun score(l: Line): Int {
        val c = l.caps ?: return 0
        var s = 1
        if (Build.VERSION.SDK_INT >= 23 && c.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)) s += 4
        if (!c.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) s += 2
        return s
    }

    private fun link(): LinkProperties? = synchronized(lines) { lines[current]?.link }

    /** Hattin kendi DNS sunuculari (IPv4). */
    fun dns(): List<InetAddress> = link()?.dnsServers?.filterIsInstance<Inet4Address>() ?: emptyList()

    /**
     * Ayni hatta donuldugunu tanimak icin kisa kimlik (tur + DNS + ag gecidi). Wi-Fi adi okunmaz: konum izni ister.
     * Hat henuz bilinmiyorsa null.
     */
    fun key(): String? {
        val (caps, link) = synchronized(lines) { lines[current]?.let { it.caps to it.link } } ?: return null
        if (caps == null || link == null) return null
        val cell = caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)
        val gateway = if (cell) "" else link.routes.firstOrNull { it.isDefaultRoute && it.gateway is Inet4Address }?.gateway?.hostAddress ?: ""
        val dns = link.dnsServers.mapNotNull { it.hostAddress }.sorted().joinToString(",")
        return "${if (cell) "m" else "w"}|$gateway|$dns"
    }

    /** Ayarlarda elle yazilmis "Ozel DNS" sunucusu; yoksa null. */
    fun privateDnsHost(): String? = if (Build.VERSION.SDK_INT >= 28) link()?.privateDnsServerName else null

    /** protect() basarisiz olursa ikinci yol: soketi dogrudan gercek hatta baglar. */
    fun bind(s: Socket): Boolean = bindTo { it.bindSocket(s) }
    fun bind(s: DatagramSocket): Boolean = Build.VERSION.SDK_INT >= 22 && bindTo { it.bindSocket(s) }

    private fun bindTo(f: (Network) -> Unit): Boolean {
        val n = synchronized(lines) { current } ?: return false
        return try { f(n); true } catch (_: Exception) { false }
    }

    /** Gunluk icin tek satir ozet. */
    fun describe(): String {
        val (caps, link) = synchronized(lines) { lines[current]?.let { it.caps to it.link } } ?: return "Hat: bağlantı yok"
        val kind = when {
            caps == null -> "?"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "Wi-Fi"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "mobil veri"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> "kablo"
            else -> "diğer"
        }
        val addrs = link?.linkAddresses?.map { it.address } ?: emptyList()
        val v4 = addrs.any { it is Inet4Address }
        val v6 = addrs.any { it !is Inet4Address && !it.isLinkLocalAddress }
        return "Hat: $kind · IPv4 ${if (v4) "var" else "yok"} · IPv6 ${if (v6) "var" else "yok"} · Özel DNS ${privateDnsHost() ?: "yok"}"
    }
}
