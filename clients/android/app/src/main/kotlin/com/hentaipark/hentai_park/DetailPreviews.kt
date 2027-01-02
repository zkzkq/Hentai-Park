package com.hentaipark.hentai_park

import android.graphics.BitmapRegionDecoder
import android.graphics.Rect
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import uniffi.park_ffi.BrowseMethod
import uniffi.park_ffi.SourceImages

@Suppress("DEPRECATION")
internal fun readPreviewBitmap(path: String, thumb: JSONObject?): android.graphics.Bitmap? {
    if (thumb == null || !thumb.has("offsetX") && !thumb.has("offsetY")) return readBitmap(path)
    val x = thumb.optInt("offsetX")
    val y = thumb.optInt("offsetY")
    val width = thumb.optInt("width")
    val height = thumb.optInt("height")
    if (x < 0 || y < 0 || width <= 0 || height <= 0) return null
    val decoder = BitmapRegionDecoder.newInstance(path, false)
    return try {
        if (width > decoder.width - x || height > decoder.height - y) null
        else decoder.decodeRegion(Rect(x, y, x + width, y + height), null)
    } finally {
        decoder.recycle()
    }
}

// 协议允许 URL 字符串和带裁切信息的对象混排。跳过缺图时仍按原数组位置跳页。
internal data class PreviewItem(val image: JSONObject, val index: Int) {
    val identity: String get() = if (!image.isNull("index")) "index:$index"
        else image.getString("url") + ":" + image.optInt("offsetX") + ":" + image.optInt("offsetY")
}

internal fun JSONArray?.previewItems(start: Int = 0): List<PreviewItem> {
    val items = this ?: return emptyList()
    return buildList {
        for (position in 0 until items.length()) {
            val row = when (val value = items.opt(position)) {
                is String -> JSONObject().put("url", value)
                is JSONObject -> value
                else -> continue
            }
            if ((row.opt("url") as? String).isNullOrBlank()) continue
            add(PreviewItem(row, row.optInt("index", start + position)))
        }
    }
}

@Composable
internal fun DetailPreviews(
    source: String,
    id: String,
    detail: JSONObject,
    remote: Boolean,
    images: SourceImages?,
    prefs: ReaderPreferences,
    reader: ManualSiteReader,
    enabled: Boolean,
    open: (Int) -> Unit,
) {
    val context = LocalContext.current
    val initialCount = 8
    val batchSize = 20
    var rows by remember(detail) { mutableStateOf(detail.optJSONArray("thumbnails").previewItems()) }
    var nextIndex by remember(detail) { mutableIntStateOf(detail.optJSONArray("thumbnails")?.length() ?: 0) }
    val total = (detail.opt("thumbnailsTotal") as? Number)?.toInt()
    var remoteMore by remember(detail) { mutableStateOf(remote && (total == null || total > rows.size)) }
    var visibleCount by remember(detail) { mutableIntStateOf(minOf(initialCount, rows.size)) }
    val more = visibleCount < rows.size || remoteMore
    var requested by remember(detail) { mutableIntStateOf(0) }
    var page by remember(detail) { mutableIntStateOf(0) }
    var loading by remember(detail) { mutableStateOf(false) }
    var failure by remember(detail) { mutableStateOf<String?>(null) }
    var columnsMenu by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    LaunchedEffect(detail, requested) {
        if (requested == 0) return@LaunchedEffect
        loading = true
        failure = null
        try {
            val args = JSONArray().put(id).put(page + 1)
            val result = JSONObject(reader.read(context) { s, r -> s.browse(source, BrowseMethod.THUMBNAILS, args.toString(), r) })
            val batch = result.optJSONArray("thumbnails")
            val seen = rows.mapTo(mutableSetOf()) { it.identity }
            val fresh = batch.previewItems(nextIndex).filter { seen.add(it.identity) }
            rows = rows + fresh
            if (fresh.isNotEmpty()) nextIndex += batch?.length() ?: 0
            visibleCount = minOf(rows.size, visibleCount + batchSize)
            page++
            remoteMore = result.optBoolean("hasNext")
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            val message = sourceMessage(e)
            failure = message
            showParkToast(context, prefs.tr("预览加载失败：{value0}", mapOf("value0" to prefs.tr(message))))
        } finally {
            loading = false
        }
    }

    if (rows.isEmpty() && !more) return
    val columns = prefs.previewColumns.takeIf { it in 2..8 }
        ?: if (LocalConfiguration.current.smallestScreenWidthDp >= 600) 5 else 3
    Column(verticalArrangement = Arrangement.spacedBy(ParkGap.s)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Icon(
                painterResource(R.drawable.grid_action),
                contentDescription = null,
                tint = MaterialTheme.colorScheme.primary,
                modifier = Modifier.size(20.dp),
            )
            Spacer(Modifier.width(ParkGap.s))
            Text(prefs.tr("预览"), style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
            Box {
                fun columnLabel(n: Int) = if (n == 0) prefs.tr("自动") else prefs.tr("每行 {count} 个", mapOf("count" to n.toString()))
                ParkMenuChip(columnLabel(columns), false, { columnsMenu = true })
                ParkDropdownMenu(columnsMenu, { columnsMenu = false }) {
                    for (n in listOf(0, 2, 3, 4, 5, 6, 7, 8)) {
                        ParkChoiceMenuItem(
                            label = columnLabel(n),
                            selected = n == prefs.previewColumns,
                        ) {
                            columnsMenu = false
                            scope.launch { prefs.changePreviewColumns(n) }
                        }
                    }
                }
            }
        }
        val shape = RoundedCornerShape(ParkRadii.small)
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            for (start in 0 until visibleCount step columns) {
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    for (position in start until start + columns) {
                        val thumb = if (position < visibleCount) rows[position] else null
                        if (thumb == null) {
                            Spacer(Modifier.weight(1f))
                            continue
                        }
                        val index = thumb.index
                        Column(
                            modifier = Modifier
                                .weight(1f)
                                .clip(shape)
                                .clickable(enabled = enabled && index >= 0) { open(index) },
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .aspectRatio(0.7f)
                                    .clip(shape)
                                    .background(MaterialTheme.colorScheme.surfaceContainerHigh),
                            ) {
                                OnlinePicture(
                                    images = images,
                                    url = thumb.image.getString("url"),
                                    title = "",
                                    prefs = prefs,
                                    cover = true,
                                    modifier = Modifier.fillMaxSize(),
                                    thumb = thumb.image,
                                )
                            }
                            Spacer(Modifier.height(2.dp))
                            Text(
                                text = (index + 1).toString(),
                                style = MaterialTheme.typography.labelSmall.copy(fontFeatureSettings = "tnum"),
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                    }
                }
            }
        }
        if (loading) {
            CircularProgressIndicator(Modifier.align(Alignment.CenterHorizontally).size(20.dp), strokeWidth = 2.dp)
        } else if (more || visibleCount > initialCount) {
            FlowRow(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(ParkGap.s, Alignment.CenterHorizontally),
            ) {
                if (more) ParkSecondaryButton(onClick = {
                    if (visibleCount < rows.size) visibleCount = minOf(rows.size, visibleCount + batchSize)
                    else requested++
                }) {
                    Icon(painterResource(R.drawable.expand_more), null, Modifier.size(18.dp))
                    Spacer(Modifier.width(ParkGap.xs))
                    Text(prefs.tr(if (failure != null) "重试" else "加载更多预览"))
                }
                if (visibleCount > initialCount) TextButton(onClick = {
                    visibleCount = initialCount
                    failure = null
                }) { Text(prefs.tr("收起")) }
            }
        }
    }
}
