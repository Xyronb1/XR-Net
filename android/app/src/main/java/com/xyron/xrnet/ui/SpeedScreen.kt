package com.xyron.xrnet.ui

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.xyron.xrnet.Phase
import com.xyron.xrnet.SpeedResult
import com.xyron.xrnet.SpeedTest
import com.xyron.xrnet.XrState
import java.util.Locale
import kotlin.concurrent.thread

/** Olcum sekme degisse de surer; sonuc ekrana donunce yerinde durur. */
private object Speed {
    var running by mutableStateOf(false)
    var phase by mutableStateOf("")
    var live by mutableStateOf(0.0)
    var result by mutableStateOf<SpeedResult?>(null)
    val down = mutableStateListOf<Float>()
    val up = mutableStateListOf<Float>()
    private var test: SpeedTest? = null

    fun toggle() {
        if (running) { test?.cancel(); return }
        running = true; result = null; live = 0.0; phase = "ping"
        down.clear(); up.clear()
        val t = SpeedTest { p, v ->
            if (p != phase && p != "ping") live = 0.0
            phase = p
            if (p != "ping") {
                live = v
                if (p == "down") down.add(v.toFloat()) else if (v > 0 || up.isNotEmpty()) up.add(v.toFloat()) // isinirken 0 gelir
            }
        }
        test = t
        thread(name = "speedtest") {
            result = try { t.run() } catch (_: Exception) { SpeedResult() }
            running = false; phase = ""
        }
    }
}

private val BIG = Type.number.copy(fontSize = 92.sp, lineHeight = 92.sp, letterSpacing = (-3).sp)

@Composable
fun SpeedScreen() {
    val vpn by XrState.flow.collectAsState()
    val r = Speed.result
    val target = if (Speed.running) Speed.live else r?.downMbps?.coerceAtLeast(0.0) ?: 0.0
    val shown by animateFloatAsState(target.toFloat(), tween(if (Speed.running) 250 else 400, easing = LinearEasing), label = "mbps")
    Column {
        Column(Modifier.semantics(mergeDescendants = true) {}) {
            Text(if (r == null && !Speed.running) "–" else num(shown.toDouble()), style = BIG, color = C.ink)
            SwapText(
                when (Speed.phase) {
                    "ping" -> "Gecikme ölçülüyor"
                    "down" -> "Mbps indirme"
                    "up" -> if (Speed.up.isEmpty()) "Yükleme hazırlanıyor" else "Mbps yükleme"
                    else -> if (r == null) "Mbps, henüz ölçülmedi" else "Mbps indirme"
                },
                Type.body, C.muted,
            )
        }
        Spacer(Modifier.height(18.dp))
        Box(Modifier.fillMaxWidth().height(190.dp).clearAndSetSemantics { }) { Trace() }
        Spacer(Modifier.height(20.dp))
        BigButton(if (Speed.running) "Durdur" else if (r == null) "Hızı ölç" else "Yeniden ölç", filled = !Speed.running) { Speed.toggle() }
        Spacer(Modifier.height(24.dp))
        Section(null) {
            InfoRow("Gecikme", value(r?.pingMs?.toDouble(), "ms", 0))
            Rule()
            InfoRow("Dalgalanma", value(r?.jitterMs?.toDouble(), "ms", 0))
            Rule()
            InfoRow("İndirme", value(r?.downMbps, "Mbps", 1))
            Rule()
            InfoRow("Yükleme", value(r?.upMbps, "Mbps", 1))
        }
        Spacer(Modifier.height(12.dp))
        val failed = r != null && !Speed.running && r.downMbps < 0 && r.pingMs < 0
        Text(
            when {
                failed -> "Ölçülemedi. İnternet bağlantını kontrol et."
                vpn.phase == Phase.On -> "XR Net açıkken ölçüm XR Net'in içinden geçer. Sunucu: Cloudflare."
                else -> "Sunucu: Cloudflare. Ölçüm yaklaşık 20 saniye sürer."
            },
            style = Type.small, color = if (failed) C.bad else C.muted, 
        )
    }
}

/** Olculen anlik hizin cizgisi: indirme dolu, yukleme akim rengi. Olcek en yuksek degere gore yumusakca buyur. */
@Composable
private fun Trace() {
    val c = C
    val path = remember { Path() }
    val top by animateFloatAsState(maxOf(10f, (Speed.down + Speed.up).maxOrNull() ?: 0f) * 1.08f, tween(300), label = "top")
    Canvas(Modifier.fillMaxSize()) {
        for (i in 0..2) {
            val y = size.height * i / 2f
            drawLine(c.line, Offset(0f, y), Offset(size.width, y), 1.dp.toPx())
        }
        for ((list, color) in listOf(Speed.up to c.amp, Speed.down to c.ink)) {
            if (list.isEmpty()) continue
            fun p(i: Int) = Offset(size.width * i / (SAMPLES - 1), size.height * (1 - list[i] / top))
            path.rewind()
            path.moveTo(p(0).x, p(0).y)
            val n = minOf(list.size, SAMPLES)
            for (i in 1 until n) {
                val a = p(i - 1); val b = p(i); val mx = (a.x + b.x) / 2
                path.cubicTo(mx, a.y, mx, b.y, b.x, b.y)
            }
            drawPath(path, color, style = Stroke(3.dp.toPx(), cap = StrokeCap.Round, join = StrokeJoin.Round))
            drawCircle(color, 4.5.dp.toPx(), p(n - 1))
        }
    }
}

/** 8 sn boyunca 250 ms'de bir ornek. */
private const val SAMPLES = 33
private val TR = Locale("tr", "TR")

private fun num(v: Double) = if (v >= 100) String.format(TR, "%.0f", v) else String.format(TR, "%.1f", v)
private fun value(v: Double?, unit: String, digits: Int) = if (v == null || v < 0) "–" else String.format(TR, "%.${digits}f $unit", v)
