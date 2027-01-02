package com.hentaipark.hentai_park

import android.content.pm.ActivityInfo
import android.graphics.Color
import android.os.Build
import android.view.Window
import androidx.activity.compose.LocalActivity
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalConfiguration
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat

@Composable
internal fun VideoWindowMode(mode: VideoDisplay, rotate: Boolean = true) {
    if (mode == VideoDisplay.Inline) return
    val activity = LocalActivity.current ?: return
    val landscape = mode == VideoDisplay.Landscape
    FullscreenBars(activity.window, landscape)
    if (rotate) WindowOrientation(
        if (landscape) ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        else ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
    )
}

@Composable
internal fun WindowOrientation(requested: Int) {
    val activity = LocalActivity.current ?: return
    val multiWindow = remember(activity, LocalConfiguration.current) { activity.isInMultiWindowMode }
    if (multiWindow) return
    // Keep the original orientation across portrait/landscape switches.
    DisposableEffect(activity) {
        val before = activity.requestedOrientation
        onDispose { if (activity.requestedOrientation != before) activity.requestedOrientation = before }
    }
    DisposableEffect(activity, requested) {
        if (activity.requestedOrientation != requested) activity.requestedOrientation = requested
        onDispose {}
    }
}

@Composable
internal fun ReaderWindowOrientation(preference: String) {
    WindowOrientation(when (preference) {
        "portrait" -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
        "landscape" -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        else -> ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
    })
}

@Composable
internal fun ReaderSystemBars(visible: Boolean, light: Boolean? = null) {
    val window = LocalActivity.current?.window ?: return
    val bars = remember(window) { WindowCompat.getInsetsController(window, window.decorView) }
    val types = WindowInsetsCompat.Type.systemBars()
    val behavior = remember(window) { bars.systemBarsBehavior }
    // Reapplying the reader palette or regaining focus must not briefly reveal the bars.
    DisposableEffect(window) {
        val lightStatus = bars.isAppearanceLightStatusBars
        val lightNav = bars.isAppearanceLightNavigationBars
        onDispose {
            bars.systemBarsBehavior = behavior
            if (light != null) {
                bars.isAppearanceLightStatusBars = lightStatus
                bars.isAppearanceLightNavigationBars = lightNav
            }
            bars.show(types)
        }
    }
    DisposableEffect(window, visible, light, LocalWindowFocusCount.current) {
        if (light != null) {
            bars.isAppearanceLightStatusBars = light
            bars.isAppearanceLightNavigationBars = light
        }
        if (visible) {
            bars.systemBarsBehavior = behavior
            bars.show(types)
        } else {
            bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            bars.hide(types)
        }
        onDispose {}
    }
}

@Suppress("DEPRECATION")
@Composable
internal fun FullscreenBars(window: Window, landscape: Boolean) {
    val bars = remember(window) { WindowCompat.getInsetsController(window, window.decorView) }
    val status = WindowInsetsCompat.Type.statusBars()
    val nav = WindowInsetsCompat.Type.navigationBars()
    // Focus and rotation may require reapplying the mode. Restore only on actual exit.
    DisposableEffect(window) {
        val insets = ViewCompat.getRootWindowInsets(window.decorView)
        val statusVisible = insets?.isVisible(status) != false
        val navVisible = insets?.isVisible(nav) != false
        val behavior = bars.systemBarsBehavior
        val light = bars.isAppearanceLightNavigationBars
        val contrast = Build.VERSION.SDK_INT >= 29 && window.isNavigationBarContrastEnforced
        val color = if (Build.VERSION.SDK_INT < 35) window.navigationBarColor else null
        onDispose {
            bars.systemBarsBehavior = behavior
            bars.isAppearanceLightNavigationBars = light
            if (Build.VERSION.SDK_INT >= 29) window.isNavigationBarContrastEnforced = contrast
            if (color != null) window.navigationBarColor = color
            if (statusVisible) bars.show(status) else bars.hide(status)
            if (navVisible) bars.show(nav) else bars.hide(nav)
        }
    }
    DisposableEffect(window, landscape, LocalWindowFocusCount.current) {
        bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        bars.isAppearanceLightNavigationBars = false
        if (landscape) {
            bars.hide(status or nav)
        } else {
            if (Build.VERSION.SDK_INT >= 29) window.isNavigationBarContrastEnforced = false
            if (Build.VERSION.SDK_INT < 35) window.navigationBarColor = Color.BLACK
            bars.hide(status)
            bars.show(nav)
        }
        onDispose {}
    }
}
