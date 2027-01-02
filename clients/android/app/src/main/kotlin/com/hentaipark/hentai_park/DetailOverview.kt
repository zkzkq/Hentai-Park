package com.hentaipark.hentai_park

import androidx.compose.animation.animateContentSize
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.onLongClick
import androidx.compose.ui.unit.Constraints
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.platform.LocalConfiguration
import org.json.JSONObject
import uniffi.park_ffi.SourceImages

@Composable
internal fun DetailOverview(item: JSONObject, preview: JSONObject?, site: JSONObject, images: SourceImages?,
    prefs: ReaderPreferences, translating: Boolean, openSite: () -> Unit, origin: CoverOrigin? = null,
    actions: @Composable () -> Unit) {
    val phone = LocalConfiguration.current.smallestScreenWidthDp < 600
    val title=item.optString("title")
    val primary = item.optString("cover")
    val previewUrl = preview?.optString("cover").orEmpty()
    val address = previewUrl.ifBlank { primary }
    val kind=site.optString("type")
    val aspect = item.optDouble("coverAspect", preview?.optDouble("coverAspect") ?: Double.NaN)
        .takeIf { it.isFinite() && it > 0 }?.toFloat() ?: if (kind == "video") 16f / 9f else .7f
    val metadata=buildList {
        item.optInt("pages").takeIf{it>0}?.let { add(prefs.tr("{count} 页", mapOf("count" to it.toString()))) }
        if (kind == "voice") {
            voiceFormLabel(item.optString("voiceMediaForm").ifBlank { preview?.optString("voiceMediaForm") }, prefs)?.let(::add)
            voiceLanguageLabel(item.optString("voiceLanguageStatus").ifBlank { preview?.optString("voiceLanguageStatus") }, prefs)?.let(::add)
        }
        if (!phone) item.optString("workCode").takeIf(String::isNotBlank)?.let(::add)
        for(k in listOf("language","uploaded","size")) (item.opt(k) as? String)?.takeIf(String::isNotBlank)?.let(::add)
    }
    val subtitle = item.optString("subtitle").ifBlank { preview?.optString("subtitle").orEmpty() }.takeIf {
        it.isNotBlank() && it != title
    }
    val editions=item.optJSONArray("editions")?.let { rows ->
        (0 until rows.length()).mapNotNull { i -> when(val value=rows.opt(i)) {
            is String -> value
            is JSONObject -> value.optString("title").ifBlank { value.optString("version") }
            else -> null
        } }.filter(String::isNotBlank)
    }.orEmpty()
    val info: @Composable () -> Unit = {
        Column(verticalArrangement = Arrangement.spacedBy(ParkGap.s)) {
            val name = site.optString("name")
            DetailTitles(title, subtitle, prefs, translating, translating && !site.optBoolean("metadata")) {
                if (name.isNotBlank()) TextButton(
                    onClick = openSite, modifier = Modifier.heightIn(min = 48.dp),
                    contentPadding = PaddingValues(horizontal = 0.dp),
                    colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.onSurfaceVariant),
                ) {
                    SiteMark(site.optString("key"), site, prefs, 18.dp)
                    Spacer(Modifier.width(6.dp))
                    Text(name, Modifier.weight(1f, fill = false), maxLines = 1,
                        overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelLarge)
                    Icon(painterResource(R.drawable.settings_next), null, Modifier.size(18.dp))
                }
            }
            if(editions.isNotEmpty())Text(editions.joinToString(" · "), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if(metadata.isNotEmpty())Text(metadata.joinToString(" · "), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
    val cover: @Composable (Modifier)->Unit = { modifier->
        val frame = modifier.aspectRatio(aspect).clip(MaterialTheme.shapes.small)
        if (address.isBlank()) CoverPlaceholder(kind, null, frame)
        else OnlinePicture(images,address,title,prefs,cover=true,
            sourceBlurred=item.optBoolean("coverBlurred") || preview?.optBoolean("coverBlurred") == true,
            modifier=frame,origin=origin,
            failureContent = if (primary.isBlank() || primary == address) null else ({
                OnlinePicture(images, primary, title, prefs, cover = true,
                    sourceBlurred = item.optBoolean("coverBlurred") || preview?.optBoolean("coverBlurred") == true,
                    modifier = Modifier.fillMaxSize())
            }))
    }
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val available=maxWidth
        val scaledWidth=available/LocalDensity.current.fontScale
        val wide=scaledWidth>=700.dp
        val narrowPortrait = aspect <= 1 && scaledWidth < 300.dp
        val stacked = (!wide && aspect > 1) || scaledWidth < 250.dp
        val hasCover=kind!="novel"
        if(wide && hasCover) {
            Row(horizontalArrangement = Arrangement.spacedBy(24.dp)) {
                val coverWidth = if (aspect > 1) (available * .36f).coerceIn(220.dp, 380.dp)
                    else (available * .22f).coerceIn(160.dp, 216.dp)
                cover(Modifier.width(coverWidth))
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(ParkGap.l)) {
                    info()
                    actions()
                }
            }
        } else Column(verticalArrangement=Arrangement.spacedBy(if(phone) 16.dp else 8.dp)) {
            if(hasCover && !stacked) Row(horizontalArrangement=Arrangement.spacedBy(if(phone) 16.dp else 12.dp)) {
                val coverWidth = available * (if (narrowPortrait) .28f else .32f)
                cover(Modifier.width(coverWidth))
                Column(Modifier.weight(1f)) {
                    info()
                }
            } else {
                if (hasCover) {
                    val portrait = minOf(available * .65f, LocalConfiguration.current.screenHeightDp.dp * .26f * aspect)
                    cover(Modifier.width(if (aspect > 1) available else portrait).align(Alignment.CenterHorizontally))
                }
                info()
            }
            Column(verticalArrangement=Arrangement.spacedBy(if(phone) 12.dp else 8.dp)) { actions() }
        }
    }
}

@Composable
internal fun DetailTitles(
    title: String, subtitle: String?, prefs: ReaderPreferences,
    translating: Boolean = false, translateSubtitle: Boolean = false,
    silentFailure: Boolean = true, source: (@Composable () -> Unit)? = null,
) {
    var showTitle by remember(title, subtitle) { mutableStateOf(false) }
    if (showTitle) {
        AlertDialog(onDismissRequest = { showTitle = false }, confirmButton = {
            TextButton(onClick = { showTitle = false }) { Text(prefs.tr("关闭")) }
        }, text = {
            SelectionContainer {
                Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(ParkGap.s)) {
                    Text(title, style = MaterialTheme.typography.titleMedium)
                    subtitle?.let { Text(it) }
                }
            }
        })
    }
    WithRemoteText(title, translating, prefs, silentFailure = silentFailure) { displayed ->
        WithRemoteText(subtitle.orEmpty(), translateSubtitle, prefs) { secondary ->
            BoxWithConstraints(Modifier.fillMaxWidth()) {
                val typography = MaterialTheme.typography
                val compact = maxWidth / LocalDensity.current.fontScale < 480.dp
                val base = if (compact) typography.titleLarge.copy(lineHeight = 1.3.em) else typography.headlineSmall
                val large = base.copy(fontFamily = FontFamily.Serif, fontWeight = FontWeight.SemiBold)
                val measure = rememberTextMeasurer()
                // Measure the folded version even while expanded, including after a translation or resize.
                fun clips(text: String, style: TextStyle, lines: Int) =
                    measure.measure(text, style, overflow = TextOverflow.Ellipsis, maxLines = lines,
                        constraints = Constraints(maxWidth = constraints.maxWidth)).hasVisualOverflow
                val heading = if (!clips(displayed, large, 2)) large
                    else if (compact) typography.compactWorkTitle
                    else typography.titleLarge.copy(fontFamily = FontFamily.Serif, fontWeight = FontWeight.SemiBold)
                val canExpand = clips(displayed, heading, 4) || (secondary.isNotEmpty() && clips(secondary, typography.bodyMedium, 2))
                var expanded by remember(title, subtitle, canExpand) { mutableStateOf(false) }
                val fullTitle = prefs.tr("完整标题")
                val action = prefs.tr(if (expanded) "收起" else "展开")
                val toggle = { expanded = !expanded }
                val gestures = if (canExpand) Modifier.combinedClickable(
                    onClickLabel = action, onClick = toggle,
                    onLongClickLabel = fullTitle, onLongClick = { showTitle = true },
                ) else Modifier.pointerInput(title, subtitle) {
                    detectTapGestures(onLongPress = { showTitle = true })
                }.semantics { onLongClick(fullTitle) { showTitle = true; true } }
                Column(verticalArrangement = Arrangement.spacedBy(ParkGap.s)) {
                    Column(Modifier.fillMaxWidth().then(gestures).animateContentSize(),
                        verticalArrangement = Arrangement.spacedBy(ParkGap.s)) {
                        Text(displayed, style = heading, maxLines = if (expanded) Int.MAX_VALUE else 4,
                            overflow = TextOverflow.Ellipsis)
                        if (secondary.isNotEmpty()) Text(secondary, style = typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = if (expanded) Int.MAX_VALUE else 2, overflow = TextOverflow.Ellipsis)
                    }
                    if (source != null || canExpand) Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        if (source != null) Box(Modifier.weight(1f)) { source() }
                        if (canExpand) Box(
                            Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)
                                .semantics { contentDescription = fullTitle }
                                .clickable(role = Role.Button, onClickLabel = action, onClick = toggle),
                            contentAlignment = Alignment.Center,
                        ) { Text(action, style = typography.labelLarge, color = MaterialTheme.colorScheme.primary) }
                    }
                }
            }
        }
    }
}

internal class DetailPrimaryAction(
    val label: String,
    val icon: Int? = null,
    val enabled: Boolean = true,
    val onClick: () -> Unit,
)

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun DetailActions(
    primary: DetailPrimaryAction?,
    actions: @Composable () -> Unit,
) {
    BoxWithConstraints(Modifier.widthIn(max = 560.dp).fillMaxWidth()) {
        val density = LocalDensity.current
        val measurer = rememberTextMeasurer()
        val style = MaterialTheme.typography.labelLarge
        fun labelWidth(label: String) = with(density) { measurer.measure(label, style).size.width.toDp() }
        val buttonPadding = 24.dp
        val iconWidth = 18.dp
        val iconGap = 6.dp
        FlowRow(
            Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(ParkGap.s),
            verticalArrangement = Arrangement.spacedBy(ParkGap.s),
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            // The tools wrap together instead of taking the space needed by the primary label.
            if (primary != null) {
                val iconSpace = if (primary.icon == null) 0.dp else iconWidth + iconGap
                val needed = labelWidth(primary.label) + buttonPadding * 2 + iconSpace
                ParkButton(
                    onClick = primary.onClick,
                    enabled = primary.enabled,
                    modifier = Modifier.weight(1f).widthIn(min = maxOf(150.dp, needed)).heightIn(min = 48.dp),
                    contentPadding = PaddingValues(horizontal = buttonPadding, vertical = 8.dp),
                ) {
                    if (primary.icon != null) {
                        Icon(painterResource(primary.icon), null, Modifier.size(iconWidth))
                        Spacer(Modifier.width(iconGap))
                    }
                    Text(primary.label, textAlign = androidx.compose.ui.text.style.TextAlign.Center)
                }
            }
            FlowRow(
                horizontalArrangement = Arrangement.spacedBy(ParkGap.s),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) { actions() }
        }
    }
}
