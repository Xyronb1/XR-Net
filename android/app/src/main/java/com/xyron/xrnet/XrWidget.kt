package com.xyron.xrnet

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.widget.RemoteViews

/** Ana ekran widget'i: durumu gosterir, dokununca acar/kapatir. */
class XrWidget : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
        XrState.init(context)
        manager.updateAppWidget(ids, views(context))
    }

    companion object {
        private fun component(ctx: Context) = ComponentName(ctx, XrWidget::class.java)

        /** Cihazda ana ekran destegi yoksa (TV, bazi kiosk'lar) yonetici null olabilir. */
        private fun manager(ctx: Context): AppWidgetManager? = AppWidgetManager.getInstance(ctx)

        fun refresh(ctx: Context) {
            try { if (placed(ctx)) manager(ctx)?.updateAppWidget(component(ctx), views(ctx)) } catch (_: Exception) {}
        }

        fun placed(ctx: Context): Boolean = try {
            manager(ctx)?.getAppWidgetIds(component(ctx))?.isNotEmpty() == true
        } catch (_: Exception) {
            false
        }

        /** Android 8+: sistemin "ana ekrana ekle" penceresini acar; desteklenmiyorsa false. */
        fun requestPin(ctx: Context): Boolean = try {
            Build.VERSION.SDK_INT >= 26 && manager(ctx)?.let { it.isRequestPinAppWidgetSupported && it.requestPinAppWidget(component(ctx), null, null) } == true
        } catch (_: Exception) {
            false
        }

        private fun views(ctx: Context): RemoteViews {
            val s = XrState.state.value
            val text = when {
                s.phase == Phase.On -> "Açık"
                s.active && s.phase == Phase.Error -> "İnternet yok"
                s.engaged -> "Bağlanıyor"
                else -> "Kapalı"
            }
            val tap = PendingIntent.getActivity(
                ctx, 20, Intent(ctx, ToggleActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION),
                PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0),
            )
            return RemoteViews(ctx.packageName, R.layout.widget).apply {
                setImageViewResource(R.id.widget_mark, if (s.phase == Phase.On) R.drawable.ic_switch_on else R.drawable.ic_switch_off)
                setTextViewText(R.id.widget_state, text)
                setContentDescription(R.id.widget, "XR Net, $text. ${if (s.engaged) "Kapatmak" else "Açmak"} için dokun")
                setOnClickPendingIntent(R.id.widget, tap)
            }
        }
    }
}
