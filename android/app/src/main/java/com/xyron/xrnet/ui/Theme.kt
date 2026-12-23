package com.xyron.xrnet.ui

import android.provider.Settings
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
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
 * Tek vurgu: hattan gecen akim ([amp]); ana dugme ayni altinin dolgusu ([gold]-[gold2]). Kirmizi ([bad]) sadece kopuk hat ve kayip paket icin.
 * [bg], [field], [ink], [muted], [faint], [amp] res/values/colors.xml ile ayni.
 */
class Palette(
    val bg: Color, val field: Color, val line: Color, val faint: Color, val muted: Color, val ink: Color,
    val amp: Color, val gold: Color, val gold2: Color, val onGold: Color, val bad: Color, val dark: Boolean,
)

val DarkPalette = Palette(
    bg = Color(0xFF100F0D), field = Color(0xFF1C1A17), line = Color(0xFF2C2924), faint = Color(0xFF6A6357),
    muted = Color(0xFFACA596), ink = Color(0xFFF4F0E7), amp = Color(0xFFE6B34C), gold = Color(0xFFE6B34C),
    gold2 = Color(0xFFC98F2B), onGold = Color(0xFF1B1404), bad = Color(0xFFF2836C), dark = true,
)

val LightPalette = Palette(
    bg = Color(0xFFF7F7F5), field = Color(0xFFFFFFFF), line = Color(0xFFDCDAD4), faint = Color(0xFFA29D92),
    muted = Color(0xFF5E594F), ink = Color(0xFF17150F), amp = Color(0xFFA87400), gold = Color(0xFFEAB949),
    gold2 = Color(0xFFD59C2E), onGold = Color(0xFF1B1404), bad = Color(0xFFB5331F), dark = false,
)

private val LocalPalette = staticCompositionLocalOf { DarkPalette }
private val LocalReducedMotion = staticCompositionLocalOf { false }

/** Gecerli tema renkleri. */
val C: Palette
    @Composable @ReadOnlyComposable get() = LocalPalette.current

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
fun XrTheme(palette: Palette, content: @Composable () -> Unit) {
    val ctx = LocalContext.current
    val still = remember { Settings.Global.getFloat(ctx.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f }
    val base = if (palette.dark) darkColorScheme() else lightColorScheme()
    val scheme = base.copy(
        primary = palette.amp, onPrimary = palette.bg, background = palette.bg, onBackground = palette.ink,
        surface = palette.bg, onSurface = palette.ink, onSurfaceVariant = palette.muted, outline = palette.faint,
        surfaceContainerHighest = palette.field, error = palette.bad,
    )
    CompositionLocalProvider(LocalPalette provides palette, LocalReducedMotion provides still) {
        MaterialTheme(colorScheme = scheme, content = content)
    }
}
