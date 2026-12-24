package com.xyron.xrnet.ui

import android.provider.Settings
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.DeviceFontFamilyName
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp

/**
 * Siyah ustune beyaz. Kirmizi ([bad]) sadece kopuk hat, kayip paket ve hata icin. Hattin kendisi gri kalir
 * ([wire] akim varken, [idle] yokken) ki ustunden gecen beyaz nokta gorunsun.
 * [bg], [ink], [muted], [faint] res/values/colors.xml ile ayni.
 */
class Palette {
    val bg = Color(0xFF000000)
    val field = Color(0xFF121212)
    val line = Color(0xFF2E2E2E)
    val faint = Color(0xFF6E6E6E)
    val muted = Color(0xFFAAAAAA)
    val ink = Color(0xFFFFFFFF)
    val amp = Color(0xFFFFFFFF)
    val onAmp = Color(0xFF000000)
    val wire = Color(0xFF8C8C8C)
    val idle = Color(0xFF4A4A4A)
    val bad = Color(0xFFF2836C)
}

private val LocalReducedMotion = staticCompositionLocalOf { false }

/** Tema renkleri. */
val C = Palette()

/** Kullanici sistemde animasyonlari kapatti mi; o zaman her sey aninda son haline gecer. */
val reducedMotion: Boolean
    @Composable @ReadOnlyComposable get() = LocalReducedMotion.current

/** Telefonun kendi dar yazi tipi: durum, sayilar ve dugmeler. Govde metni normal genislikte kalir. */
private val Narrow = FontFamily(
    Font(DeviceFontFamilyName("sans-serif-condensed"), FontWeight.Normal),
    Font(DeviceFontFamilyName("sans-serif-condensed"), FontWeight.Medium),
    Font(DeviceFontFamilyName("sans-serif-condensed"), FontWeight.Bold),
)

object Type {
    val title = TextStyle(fontFamily = Narrow, fontSize = 46.sp, lineHeight = 48.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.8).sp)
    val number = TextStyle(fontFamily = Narrow, fontSize = 34.sp, lineHeight = 38.sp, fontWeight = FontWeight.Medium, fontFeatureSettings = "tnum")
    val action = TextStyle(fontFamily = Narrow, fontSize = 20.sp, lineHeight = 24.sp, fontWeight = FontWeight.Bold)
    val heading = TextStyle(fontSize = 15.sp, lineHeight = 20.sp, fontWeight = FontWeight.Bold)
    val body = TextStyle(fontSize = 16.sp, lineHeight = 22.sp)
    val small = TextStyle(fontSize = 14.sp, lineHeight = 19.sp)
}

@Composable
fun XrTheme(content: @Composable () -> Unit) {
    val ctx = LocalContext.current
    val still = remember { Settings.Global.getFloat(ctx.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f }
    val scheme = darkColorScheme(
        primary = C.amp, onPrimary = C.onAmp, background = C.bg, onBackground = C.ink,
        surface = C.bg, onSurface = C.ink, onSurfaceVariant = C.muted, outline = C.faint,
        surfaceContainerHighest = C.field, error = C.bad,
    )
    CompositionLocalProvider(LocalReducedMotion provides still) {
        MaterialTheme(colorScheme = scheme, content = content)
    }
}
