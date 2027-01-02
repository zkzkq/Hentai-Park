package com.hentaipark.hentai_park

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource

@Composable
internal fun settingsGroupColor(): Color {
    val palette = MaterialTheme.colorScheme
    return if (palette.surface.luminance() < palette.onSurface.luminance()) {
        palette.surfaceContainer
    } else palette.surfaceContainerLowest
}

// The page owns the outer gutter. Only content without ListItem's own insets needs SettingsInset.
@Composable
internal fun SettingsGroup(
    title: String? = null,
    footer: String? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(ParkGap.s)) {
        if (title != null) {
            Text(title, Modifier.semantics { heading() }, style = MaterialTheme.typography.titleSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Surface(Modifier.fillMaxWidth(), shape = MaterialTheme.shapes.medium,
            color = settingsGroupColor(), contentColor = MaterialTheme.colorScheme.onSurface) {
            Column(content = content)
        }
        if (footer != null) {
            Text(footer, style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
internal fun SettingsDivider() {
    HorizontalDivider(Modifier.padding(horizontal = ParkGap.l), thickness = 0.5.dp,
        color = MaterialTheme.colorScheme.outlineVariant)
}

@Composable
internal fun SettingsInset(content: @Composable ColumnScope.() -> Unit) {
    Column(Modifier.fillMaxWidth().padding(horizontal = ParkGap.l, vertical = ParkGap.m),
        verticalArrangement = Arrangement.spacedBy(ParkGap.xs), content = content)
}

@Composable
private fun SettingsIcon(icon: Int) {
    val palette = MaterialTheme.colorScheme
    Box(Modifier.size(36.dp).background(palette.secondaryContainer, MaterialTheme.shapes.small),
        contentAlignment = Alignment.Center) {
        Icon(painterResource(icon), null, Modifier.size(21.dp), tint = palette.onSecondaryContainer)
    }
}

@Composable
internal fun SettingsSwitch(
    title: String,
    checked: Boolean,
    enabled: Boolean = true,
    detail: String? = null,
    icon: Int? = null,
    change: (Boolean) -> Unit,
) {
    val toggle = Modifier.fillMaxWidth().toggleable(checked, enabled = enabled, role = Role.Switch, onValueChange = change)
    @Composable
    fun StandardRow() {
        ListItem(
            leadingContent = icon?.let { { SettingsIcon(it) } },
            headlineContent = { Text(title) },
            supportingContent = detail?.let { { Text(it) } },
            colors = ListItemDefaults.colors(containerColor = Color.Transparent),
            trailingContent = { Switch(checked, onCheckedChange = null, enabled = enabled) },
            modifier = toggle,
        )
    }
    if (detail == null) {
        StandardRow()
        return
    }
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        if (maxWidth >= 400.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)) {
            StandardRow()
        } else {
            // Let the explanation use the space below the switch and icon.
            Column(toggle.padding(horizontal = ParkGap.l, vertical = ParkGap.m),
                verticalArrangement = Arrangement.spacedBy(ParkGap.xs)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(ParkGap.m)) {
                    if (icon != null) SettingsIcon(icon)
                    Text(title, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
                    Switch(checked, onCheckedChange = null, enabled = enabled)
                }
                Text(detail, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

@Composable
internal fun SettingAction(
    title: String,
    subtitle: String? = null,
    enabled: Boolean = true,
    icon: Int? = null,
    selected: Boolean = false,
    open: () -> Unit,
) {
    val palette = MaterialTheme.colorScheme
    ListItem(
        leadingContent = icon?.let { { SettingsIcon(it) } },
        headlineContent = { Text(title) },
        supportingContent = subtitle?.let { { Text(it) } },
        colors = if (selected) {
            ListItemDefaults.colors(
                containerColor = palette.secondaryContainer,
                headlineColor = palette.onSecondaryContainer,
                supportingColor = palette.onSecondaryContainer.copy(alpha = 0.8f),
            )
        } else ListItemDefaults.colors(containerColor = Color.Transparent),
        trailingContent = if (selected) null else ({ SettingChevron() }),
        modifier = Modifier.clickable(enabled = enabled, role = Role.Button, onClick = open),
    )
}

@Composable
internal fun DownloadLimitStepper(label: String, saved: Int, step: (Int) -> Unit) {
    @Composable
    fun Controls() {
        IconButton(enabled = saved > 1, onClick = { step(-1) },
            modifier = Modifier.semantics { contentDescription = "$label −" }) { Text("−") }
        Text(saved.toString(), style = MaterialTheme.typography.titleMedium,
            modifier = Modifier.semantics { stateDescription = "$label · $saved" })
        IconButton(enabled = saved < 8, onClick = { step(1) },
            modifier = Modifier.semantics { contentDescription = "$label +" }) { Text("+") }
    }
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val scale = LocalDensity.current.fontScale.coerceAtLeast(1f)
        if (maxWidth < 340.dp * scale) {
            Column(Modifier.fillMaxWidth()) {
                Text(label, style = MaterialTheme.typography.bodyLarge)
                Row(Modifier.align(Alignment.End), verticalAlignment = Alignment.CenterVertically) { Controls() }
            }
        } else {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(label, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
                Controls()
            }
        }
    }
}
