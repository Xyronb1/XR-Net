package com.xyron.xrnet.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp

/** Telefonun kendi ayar sayfasina gondermeden once ne yapilacagini anlatir; o sayfada bizim yazimiz gorunmez. */
data class Guide(val title: String, val how: String, val open: () -> Unit, val later: () -> Unit)

@Composable
fun GuideScreen(g: Guide, modifier: Modifier) {
    Column(modifier) {
        Column(Modifier.semantics(mergeDescendants = true) { heading() }) {
            Text(g.title, style = Type.title, color = C.ink)
            Spacer(Modifier.height(6.dp))
            Text("Bu ayar kapalıyken telefonun, son uygulamaları temizleyince XR Net'i de kapatabilir.", style = Type.body, color = C.muted)
        }
        Spacer(Modifier.height(28.dp))
        Section("Yapılacak") { Text(g.how, style = Type.body, color = C.ink, modifier = Modifier.fillMaxWidth().padding(vertical = 12.dp)) }
        Spacer(Modifier.height(32.dp))
        BigButton("Ayarı aç", filled = true, onClick = g.open)
        Box(
            Modifier.fillMaxWidth().padding(top = 8.dp).clip(ButtonShape).clickable(role = Role.Button, onClick = g.later).heightIn(min = 52.dp),
            contentAlignment = Alignment.Center,
        ) { Text("Daha sonra", style = Type.body, color = C.muted) }
    }
}
