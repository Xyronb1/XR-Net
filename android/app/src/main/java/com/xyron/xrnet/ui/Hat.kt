package com.xyron.xrnet.ui

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.Canvas
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.unit.dp
import com.xyron.xrnet.Line
import com.xyron.xrnet.Phase
import kotlinx.coroutines.channels.Channel
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin

/**
 * Salterin hareketi. Kol gercek bir yayla kapanir, kontaga degince seker; degdigi an akim iki yana yurur.
 * Hattan gecen her nokta gercek bir pingdir: gider, cevabi doner; cevap gelmezse yolda soner. Goz yormasin diye
 * hatta tek nokta suzulur; o yoldayken gelen pingler alttaki cubuklarda gorunur.
 */
private class Lever(phase: Phase) {
    class Dot(val lost: Boolean) { var at = 0f }

    var phase = phase
        private set
    var angle = rest(phase)
        private set
    /** Akimin hatta yurudugu oran, 0..1. */
    var current = if (phase == Phase.On) 1f else 0f
        private set
    var dot: Dot? = null
        private set
    /** Nokta yoldayken kaybolan paket: siradaki nokta onu gosterir. */
    private var lostWaiting = false
    private var speed = 0f
    private var touched = phase == Phase.On
    private var clock = 0f

    fun go(next: Phase, still: Boolean) {
        if (next == phase) return
        phase = next; clock = 0f; touched = false
        if (still) { angle = rest(next); speed = 0f; touched = next == Phase.On; current = if (touched) 1f else 0f }
    }

    fun send(lost: Boolean) {
        if (phase != Phase.On || current < 1f) return
        if (dot == null) dot = Dot(lost) else lostWaiting = lostWaiting || lost
    }

    /** Bir kare ilerletir; hareket surmuyorsa false. */
    fun step(dt: Float): Boolean {
        clock += dt
        val (goal, stiff, damp) = when (phase) {
            Phase.On -> Triple(-0.05f, 430f, 9f)
            Phase.Working -> Triple(if (clock % 1.15f < 0.5f) 0.13f else 0.42f, 120f, 13f)
            else -> Triple(OPEN, 190f, 15f)
        }
        repeat(4) {
            val h = dt / 4
            speed += (-stiff * (angle - goal) - damp * speed) * h
            angle += speed * h
            if (angle < 0f) {
                angle = 0f
                if (phase == Phase.On) touched = true
                speed = if (abs(speed) > 0.5f) -speed * 0.34f else 0f
            }
        }
        val live = phase == Phase.On && touched
        current = if (live) min(1f, current + dt / 0.75f) else max(0f, current - dt / 0.3f)
        if (!live) { dot = null; lostWaiting = false }
        dot?.let {
            it.at += dt / GLIDE
            if (it.at >= if (it.lost) 1f else 2f) { dot = if (lostWaiting) Dot(true) else null; lostWaiting = false }
        }
        return phase == Phase.Working || abs(speed) > 0.01f || abs(angle - max(0f, goal)) > 0.004f ||
            (if (live) current < 1f else current > 0f) || dot != null
    }

    companion object {
        const val OPEN = 0.56f
        /** Noktanin hatti bir uctan oburune gecme suresi (sn). */
        const val GLIDE = 2.4f
        fun rest(p: Phase) = when (p) { Phase.On -> 0f; Phase.Working -> 0.3f; else -> OPEN }
    }
}

/** Ekrani boydan boya gecen hat ve ortasindaki salter. [cut]: XR Net acik ama internet kesik. */
@Composable
fun Hat(phase: Phase, cut: Boolean, line: Line, modifier: Modifier = Modifier) {
    val lever = remember { Lever(phase) }
    val still = reducedMotion
    var frame by remember { mutableIntStateOf(0) }
    val c = C
    val seen = remember { longArrayOf(line.seq) }
    val wake = remember { Channel<Unit>(Channel.CONFLATED) }
    LaunchedEffect(phase, cut, line.seq) {
        lever.go(phase, still)
        if (line.seq != seen[0]) { seen[0] = line.seq; if (!still && !cut) lever.send(line.samples.lastOrNull() == null) }
        frame++
        wake.trySend(Unit)
    }
    // Tek dongu: her pingde bastan kurulsaydi saniyede bir kare atlar, nokta takilirdi
    LaunchedEffect(still) {
        if (still) return@LaunchedEffect
        for (ignored in wake) {
            var last = withFrameNanos { it }
            do {
                val now = withFrameNanos { it }
                val more = lever.step(min(0.05f, (now - last) / 1e9f))
                last = now
                frame++
            } while (more)
        }
    }
    Canvas(modifier) {
        frame // her karede yeniden ciz
        val y = size.height * 0.68f
        val gap = min(190.dp.toPx(), size.width * 0.4f)
        val a = size.width / 2 - gap / 2
        val b = size.width / 2 + gap / 2
        val w = 5.dp.toPx()
        val e = 1 - (1 - lever.current).pow(3)
        val on = lever.current > 0f
        val off = if (phase == Phase.Error || cut) c.bad else c.idle
        fun seg(x0: Float, x1: Float, color: Color, dashed: Boolean = false) = drawLine(
            color, Offset(x0, y), Offset(x1, y), w, StrokeCap.Round,
            if (dashed) PathEffect.dashPathEffect(floatArrayOf(2f, w * 3)) else null,
        )
        seg(-w * 2, a, c.idle)
        seg(b, size.width + w * 2, off, cut)
        if (on) {
            seg(a - (a + w * 2) * e, a, c.wire)
            if (!cut) seg(b, b + (size.width + w * 2 - b) * e, c.wire)
        }
        val arm = if (on) c.amp else c.ink
        drawLine(arm, Offset(a, y), Offset(a + cos(lever.angle) * gap, y - sin(lever.angle) * gap), w + 3.dp.toPx(), StrokeCap.Round)
        for ((x, color) in listOf(a to arm, b to if (on && !cut) c.amp else off)) {
            drawCircle(c.bg, 10.dp.toPx(), Offset(x, y))
            drawCircle(color, 10.dp.toPx(), Offset(x, y), style = Stroke(w))
        }
        lever.dot?.let { drawDot(it, y, w, c) }
    }
}

private fun ease(t: Float) = t.coerceIn(0f, 1f).let { it * it * (3 - 2 * it) }

/** Nokta ve arkasinda hat boyunca sonen izi. Uclarda yavasca belirir ve kaybolur. */
private fun DrawScope.drawDot(d: Lever.Dot, y: Float, w: Float, c: Palette) {
    val back = d.at > 1
    val q = if (back) 2 - d.at else d.at
    val x = size.width * (0.6f * q + 0.4f * ease(q))
    val alpha = ease(min(x, size.width - x) / (size.width * 0.12f)) * if (d.lost) max(0f, 1 - d.at * d.at) else if (back) 0.5f else 0.9f
    val color = if (d.lost) lerp(c.ink, c.bad, ((d.at - 0.3f) / 0.25f).coerceIn(0f, 1f)) else c.ink
    val tail = 56.dp.toPx() * if (back) 1 else -1
    drawRect(
        Brush.horizontalGradient(if (back) listOf(color, color.copy(alpha = 0f)) else listOf(color.copy(alpha = 0f), color), min(x, x + tail), max(x, x + tail)),
        Offset(min(x, x + tail), y - w / 2), Size(abs(tail), w), alpha * 0.5f,
    )
    drawCircle(c.bg, 7.5.dp.toPx(), Offset(x, y), alpha) // siyah halka: beyaz kolun ustunde de secilsin
    drawCircle(color, 5.dp.toPx(), Offset(x, y), alpha)
}

/** Son bir dakikanin pingleri: her cubuk bir paket, kirmizi cizgi kaybolan paket. */
@Composable
fun Strip(line: Line, modifier: Modifier = Modifier) {
    val c = C
    val still = reducedMotion
    // Dizi: kayma, olcek
    val anim = remember { floatArrayOf(0f, 40f) }
    var frame by remember { mutableIntStateOf(0) }
    val seen = remember { longArrayOf(line.seq) }
    LaunchedEffect(line.seq, line.samples.size) {
        val top = max(36f, line.samples.maxOfOrNull { it ?: 0f } ?: 0f) * 1.1f
        if (still) { anim[1] = top; frame++; return@LaunchedEffect }
        if (line.seq == seen[0] + 1) anim[0] = 1f
        seen[0] = line.seq
        var last = withFrameNanos { it }
        do {
            val now = withFrameNanos { it }
            val dt = min(0.05f, (now - last) / 1e9f)
            last = now
            anim[0] = max(0f, anim[0] - dt / 0.35f)
            anim[1] += (top - anim[1]) * (1 - exp(-dt * 8))
            frame++
        } while (anim[0] > 0f || abs(top - anim[1]) > 1f)
    }
    Canvas(modifier) {
        frame
        val slot = size.width / 60
        val w = min(6.dp.toPx(), slot * 0.5f)
        val base = size.height - 1.dp.toPx()
        drawRect(c.line, Offset(0f, base), Size(size.width, 1.dp.toPx()))
        line.samples.forEachIndexed { i, ms ->
            val x = size.width - (line.samples.size - i) * slot + anim[0] * slot + (slot - w) / 2
            if (ms == null) drawRect(c.bad, Offset(x + w / 2 - 1.dp.toPx(), 0f), Size(2.dp.toPx(), base))
            else {
                val h = max(3.dp.toPx(), (base - 3.dp.toPx()) * min(1f, ms / anim[1]))
                drawRoundRect(if (i == line.samples.lastIndex) c.amp else c.muted, Offset(x, base - h), Size(w, h), CornerRadius(w / 2))
            }
        }
    }
}

/** Ac/kapa anahtari: ayni salterin kucugu. */
@Composable
fun MiniSwitch(on: Boolean, modifier: Modifier = Modifier) {
    val angle by animateFloatAsState(if (on) 0f else 30f, spring(dampingRatio = 0.5f, stiffness = 500f), label = "kol")
    val post by animateColorAsState(if (on) C.amp else C.faint, label = "uc")
    val arm by animateColorAsState(if (on) C.amp else C.muted, label = "kolRengi")
    Canvas(modifier) { miniSwitch(angle, post, arm) }
}

private fun DrawScope.miniSwitch(angle: Float, post: Color, arm: Color) {
    val y = size.height * 0.66f
    val w = 3.dp.toPx()
    val r = 4.dp.toPx()
    val a = size.width * 0.2f
    val b = size.width * 0.8f
    drawLine(post, Offset(0f, y), Offset(a, y), w)
    drawLine(post, Offset(b, y), Offset(size.width, y), w)
    val rad = Math.toRadians(max(0f, angle).toDouble())
    drawLine(arm, Offset(a, y), Offset(a + (cos(rad) * (b - a)).toFloat(), y - (sin(rad) * (b - a)).toFloat()), w + 0.5.dp.toPx(), StrokeCap.Round)
    drawCircle(post, r, Offset(a, y))
    drawCircle(post, r, Offset(b, y))
}
