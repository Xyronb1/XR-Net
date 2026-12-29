package com.xyron.xrnet.ui

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.xyron.xrnet.R
import com.xyron.xrnet.UpdateState
import com.xyron.xrnet.UpdateStep
import com.xyron.xrnet.Updater
import com.xyron.xrnet.XrState

/** Yeni surum uyarisi, inerken ilerleme, kurulum: uygulamanin yerini kaplar. */
@Composable
fun UpdateScreen(u: UpdateState, modifier: Modifier) {
    val ctx = LocalContext.current
    val info = u.info ?: return
    val busy = u.step == UpdateStep.Downloading || u.step == UpdateStep.Installing
    Column(modifier) {
        Column(Modifier.semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite; heading() }) {
            SwapText(
                when (u.step) {
                    UpdateStep.Downloading -> "İndiriliyor"
                    UpdateStep.Installing -> "Kuruluyor"
                    UpdateStep.Permission -> "İzin gerekiyor"
                    UpdateStep.Confirm -> "Onayını bekliyor"
                    UpdateStep.Failed -> "Güncellenemedi"
                    else -> "Yeni sürüm ${info.version}"
                },
                Type.title, if (u.step == UpdateStep.Failed) C.bad else C.ink,
            )
            Spacer(Modifier.height(6.dp))
            Text(
                when (u.step) {
                    UpdateStep.Downloading -> "%${(u.progress * 100).toInt()}, bitince kendiliğinden kurulacak" +
                        if (u.locked) "" else ". Bu sırada kullanmaya devam edebilirsin"
                    UpdateStep.Installing -> "Uygulama kapanıp yeni sürümüyle dönecek"
                    UpdateStep.Permission -> "Açılan sayfada XR Net'e izin ver, geri dönünce kurulum sürer"
                    UpdateStep.Confirm -> "Telefonun kurulum penceresinde Güncelle'ye dokun"
                    UpdateStep.Failed -> u.error ?: "Tekrar dene"
                    else -> when {
                        u.locked -> "Üç güncellemeyi erteledin, bu zorunlu. Güncellemeden XR Net çalışmaz"
                        u.left > 0 -> "Sende ${XrState.version(ctx)} var. Erteleyebilirsin; bundan sonra ${u.left} güncelleme daha ertelenebilir"
                        else -> "Sende ${XrState.version(ctx)} var. Erteleyebilirsin; bir sonraki güncelleme zorunlu olacak"
                    }
                },
                style = Type.body, color = C.muted,
            )
        }
        Spacer(Modifier.height(28.dp))
        ProgressLine(
            when (u.step) {
                UpdateStep.Downloading -> u.progress
                UpdateStep.Permission, UpdateStep.Installing, UpdateStep.Confirm -> 1f
                else -> 0f
            },
        )
        if (info.notes.isNotEmpty()) {
            Spacer(Modifier.height(28.dp))
            Section("Yenilikler") {
                info.notes.forEachIndexed { i, note ->
                    if (i > 0) Rule()
                    Text(note, style = Type.body, color = C.ink, modifier = Modifier.fillMaxWidth().padding(vertical = 12.dp))
                }
                Rule()
                ActionRow("Sürümün sayfası", "Bütün değişiklikler orada yazar.", "GitHub'da gör") { Updater.openPage(ctx, info) }
            }
        }
        Spacer(Modifier.height(32.dp))
        if (!busy) BigButton(
            when (u.step) {
                UpdateStep.Permission -> "İzin ver"
                UpdateStep.Confirm -> "Kur"
                UpdateStep.Failed -> "Tekrar dene"
                else -> "Güncelle"
            },
            filled = true,
        ) { Updater.install(ctx) }
        if (!u.locked && u.step != UpdateStep.Installing) Box(
            Modifier.fillMaxWidth().padding(top = 8.dp).clip(ButtonShape).clickable(role = Role.Button) { Updater.close() }.heightIn(min = 52.dp),
            contentAlignment = Alignment.Center,
        ) { Text(if (busy) "Geri dön" else "Daha sonra", style = Type.body, color = C.muted) }
    }
}

@Composable
private fun ProgressLine(value: Float) {
    val x by animateFloatAsState(value, tween(200), label = "update")
    Box(Modifier.fillMaxWidth().height(3.dp).background(C.line).semantics { progressBarRangeInfo = ProgressBarRangeInfo(value, 0f..1f) }) {
        Box(Modifier.fillMaxWidth().height(3.dp).graphicsLayer { scaleX = x; transformOrigin = TransformOrigin(0f, 0.5f) }.background(C.amp))
    }
}

/** Sag ustteki "Destek": projenin GitHub sayfasini tarayicida acar. */
@Composable
fun SupportButton() {
    val ctx = LocalContext.current
    Row(
        Modifier.clip(ButtonShape).clickable(role = Role.Button, onClickLabel = "GitHub sayfasını aç") { Updater.openHome(ctx) }
            .heightIn(min = 48.dp).padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(7.dp),
    ) {
        Icon(painterResource(R.drawable.ic_github), contentDescription = null, tint = C.muted, modifier = Modifier.size(16.dp))
        Text("Destek", style = Type.small, color = C.muted)
    }
}

/** Ustteki kucuk dugme: yeni surum varken ve inerken durur, dokununca guncelleme ekrani acilir. */
@Composable
fun UpdateButton(u: UpdateState, modifier: Modifier = Modifier) {
    Box(modifier.clip(ButtonShape).clickable(role = Role.Button) { Updater.open() }.heightIn(min = 48.dp).padding(horizontal = 12.dp), contentAlignment = Alignment.Center) {
        Text(
            when (u.step) {
                UpdateStep.Downloading -> "İniyor %${(u.progress * 100).toInt()}"
                UpdateStep.Installing -> "Kuruluyor"
                UpdateStep.Permission -> "İzin gerekiyor"
                UpdateStep.Confirm -> "Onay bekliyor"
                UpdateStep.Failed -> "Güncellenemedi"
                else -> "Güncelleme var"
            },
            style = Type.small, color = if (u.step == UpdateStep.Failed) C.bad else C.ink,
        )
    }
}
