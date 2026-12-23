package com.xyron.xrnet.ui

import android.content.Intent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.xyron.xrnet.XrState

@Composable
fun LogScreen(modifier: Modifier = Modifier) {
    val lines by XrState.log.collectAsState()
    val ctx = LocalContext.current
    Column(modifier.fillMaxSize()) {
        Box(Modifier.weight(1f).fillMaxWidth()) {
            if (lines.isEmpty()) {
                Text("Henüz kayıt yok. Erişimi açınca ne olduğu burada yazar.", style = Type.body, color = C.muted, modifier = Modifier.padding(top = 4.dp))
            } else {
                val list = rememberLazyListState(lines.lastIndex)
                // En alttaysa yeni satirlari takip et; yukari kaydirdiysa yerini bozma
                LaunchedEffect(lines.last()) {
                    val seen = list.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0
                    if (seen >= lines.lastIndex - 3) list.animateScrollToItem(lines.lastIndex)
                }
                SelectionContainer {
                    LazyColumn(state = list, contentPadding = PaddingValues(bottom = 12.dp)) {
                        items(lines) { Text(it, color = C.ink, fontSize = 13.sp, lineHeight = 19.sp, fontFamily = FontFamily.Monospace, modifier = Modifier.padding(vertical = 2.dp)) }
                    }
                }
            }
        }
        if (lines.isNotEmpty()) {
            Spacer(Modifier.height(14.dp))
            BigButton("Günlüğü paylaş", filled = false) {
                val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, lines.joinToString("\n"))
                ctx.startActivity(Intent.createChooser(send, "Günlüğü paylaş"))
            }
        }
        Spacer(Modifier.height(16.dp))
    }
}
