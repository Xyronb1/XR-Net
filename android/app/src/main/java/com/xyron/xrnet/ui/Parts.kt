package com.xyron.xrnet.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.scale
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp

val ButtonShape = RoundedCornerShape(17.dp)

/** Ana dugme: altin dolgulu ya da sadece cizgi. Basinca hafifce coker. */
@Composable
fun BigButton(text: String, filled: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val press = remember { MutableInteractionSource() }
    val down by press.collectIsPressedAsState()
    val scale by animateFloatAsState(if (down) 0.97f else 1f, spring(dampingRatio = 0.55f, stiffness = 700f), label = "press")
    val fill by animateFloatAsState(if (filled) 1f else 0f, tween(260), label = "fill")
    val fg by animateColorAsState(if (filled) C.onGold else C.ink, tween(260), label = "fg")
    val gold = Brush.verticalGradient(listOf(C.gold, C.gold2))
    Box(
        modifier.fillMaxWidth().scale(scale).heightIn(min = 60.dp).clip(ButtonShape).background(gold, alpha = fill)
            .border(1.5.dp, C.faint.copy(alpha = (1 - fill) * 0.8f), ButtonShape)
            .clickable(press, ripple(color = fg), role = Role.Button, onClick = onClick).padding(horizontal = 20.dp, vertical = 14.dp),
        contentAlignment = Alignment.Center,
    ) { SwapText(text, Type.action, fg) }
}

/** Metin degisince eskisi yukari cekilir, yenisi alttan gelir. */
@Composable
fun SwapText(text: String, style: TextStyle, color: Color, modifier: Modifier = Modifier, align: TextAlign = TextAlign.Start) {
    AnimatedContent(
        text, modifier,
        transitionSpec = {
            (slideInVertically(tween(260)) { it / 2 } + fadeIn(tween(220, 60))) togetherWith
                (slideOutVertically(tween(200)) { -it / 2 } + fadeOut(tween(140))) using SizeTransform(clip = false)
        },
        label = "swap",
    ) { Text(it, style = style, color = color, textAlign = align) }
}

/** Baslikli bolum: kutu yok, satirlari ince cizgi ayirir. */
@Composable
fun Section(title: String?, modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    Column(modifier.fillMaxWidth()) {
        if (title != null) Text(title, style = Type.heading, color = C.ink, modifier = Modifier.padding(bottom = 6.dp).semantics { heading() })
        content()
    }
}

@Composable
fun Rule() = Box(Modifier.fillMaxWidth().height(1.dp).background(C.line))

/** Ad solda, deger sagda; ekran okuyucu tek cumle okur. */
@Composable
fun InfoRow(label: String, value: String, color: Color = C.muted) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 48.dp).padding(vertical = 10.dp).semantics(mergeDescendants = true) {},
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text(label, style = Type.body, color = C.ink, modifier = Modifier.weight(1f))
        Box(Modifier.weight(1.2f), contentAlignment = Alignment.CenterEnd) { SwapText(value, Type.small, color, align = TextAlign.End) }
    }
}

/** Dokununca bir sey yapan satir; [done] ise is tamam, dokunulmaz. */
@Composable
fun ActionRow(title: String, detail: String, action: String, done: Boolean = false, onClick: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().then(if (done) Modifier else Modifier.clickable(role = Role.Button, onClickLabel = action, onClick = onClick))
            .heightIn(min = 60.dp).padding(vertical = 11.dp).semantics(mergeDescendants = true) {},
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, style = Type.body, color = C.ink)
            Text(detail, style = Type.small, color = C.muted)
        }
        Text(if (done) "Tamam" else action, style = Type.small.copy(fontWeight = FontWeight.Bold), color = if (done) C.muted else C.amp)
    }
}

@Composable
fun SwitchRow(title: String, detail: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(
        Modifier.fillMaxWidth().toggleable(checked, role = Role.Switch, onValueChange = onChange).heightIn(min = 60.dp).padding(vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, style = Type.body, color = C.ink)
            Text(detail, style = Type.small, color = C.muted)
        }
        MiniSwitch(checked, Modifier.size(52.dp, 30.dp))
    }
}

@Composable
fun RadioRow(title: String, selected: Boolean, onClick: () -> Unit) {
    val bar by animateFloatAsState(if (selected) 1f else 0f, spring(dampingRatio = 0.8f, stiffness = 600f), label = "bar")
    val color by animateColorAsState(if (selected) C.ink else C.muted, label = "radio")
    Row(
        Modifier.fillMaxWidth().selectable(selected, role = Role.RadioButton, onClick = onClick).heightIn(min = 50.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Box(Modifier.width(18.dp).height(3.dp).graphicsLayer { scaleX = bar; transformOrigin = TransformOrigin(0f, 0.5f) }.background(C.amp))
        Text(title, style = Type.body, color = color)
    }
}

/** Yan yana secenekler; secilinin ustundeki akim cizgisi yenisine kayar. */
@Composable
fun Tabs(names: List<String>, selected: Int, modifier: Modifier = Modifier, role: Role = Role.Tab, onSelect: (Int) -> Unit) {
    BoxWithConstraints(modifier.fillMaxWidth().selectableGroup()) {
        val w = maxWidth / names.size
        Row {
            names.forEachIndexed { i, name ->
                val color by animateColorAsState(if (i == selected) C.ink else C.muted, label = "tab")
                Box(
                    Modifier.weight(1f).heightIn(min = 60.dp).selectable(i == selected, role = role) { onSelect(i) },
                    contentAlignment = Alignment.Center,
                ) { Text(name, style = Type.small.copy(fontWeight = if (i == selected) FontWeight.Bold else FontWeight.Normal), color = color, maxLines = 1) }
            }
        }
        val x by animateDpAsState(w * selected, spring(dampingRatio = 0.82f, stiffness = 380f), label = "marker")
        Box(Modifier.fillMaxWidth().height(1.dp).background(C.line))
        Box(Modifier.offset { IntOffset(x.roundToPx(), 0) }.width(w).height(2.5.dp).background(C.amp))
    }
}
