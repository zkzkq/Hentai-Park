package com.hentaipark.hentai_park

import org.json.JSONObject
import android.widget.Toast
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.*
import uniffi.park_ffi.*

internal enum class WorkDownloadTrigger { Text, Tool, Sheet, Icon, FilledIcon }

@Composable
internal fun WorkDownload(
    store: ProgressStore, book: DownloadBook, episodes: List<OfflineChapter>, prefs: ReaderPreferences,
    selectedOnly: Boolean = false, buttonLabel: String = "下载", iconOnly: Boolean = false,
    triggerStyle: WorkDownloadTrigger = if (iconOnly) WorkDownloadTrigger.FilledIcon else WorkDownloadTrigger.Text,
    iconTint: Color? = null,
    onQueued: () -> Unit = {}
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var choosing by remember { mutableStateOf(false) }
    var selected by remember { mutableStateOf(emptySet<String>()) }
    var requested by remember { mutableStateOf(emptyList<OfflineChapter>()) }
    var lines by remember { mutableStateOf<VideoLines?>(null) }
    var options by remember { mutableStateOf(emptyList<VideoLine>()) }
    var busy by remember { mutableStateOf(false) }
    var failure by remember { mutableStateOf<String?>(null) }
    var attempt by remember { mutableIntStateOf(0) }
    fun save(chapters: List<OfflineChapter>, grant: VideoLines? = null, index: UInt? = null) {
        if (busy) return
        busy = true
        failure = null
        scope.launch {
            try {
                withContext(NonCancellable) {
                    withContext(Dispatchers.IO) {
                        store.enqueueDownload(book, chapters, downloadDirectory(context, prefs.downloadDirectory), grant, index)
                    }
                    DownloadChanges.notifyQueued()
                }
                Toast.makeText(context, prefs.tr("已加入下载队列"), Toast.LENGTH_SHORT).show()
                requested = emptyList()
                choosing = false
                onQueued()
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) {
                failure = "保存失败，请重试"
                if (!choosing && requested.isEmpty()) {
                    Toast.makeText(context, prefs.tr("保存失败，请重试"), Toast.LENGTH_SHORT).show()
                }
            }
            finally { busy = false }
        }
    }
    fun choose(chapters: List<OfflineChapter>) {
        failure = null
        if (book.media == "video") { choosing = false; requested = chapters }
        else save(chapters)
    }
    val activate: () -> Unit = {
        if (selectedOnly || episodes.size == 1) choose(episodes)
        else { selected = emptySet(); failure = null; choosing = true }
    }
    when (triggerStyle) {
        WorkDownloadTrigger.FilledIcon -> DetailIconButton(enabled = !busy, onClick = activate) {
            Icon(painterResource(R.drawable.nav_downloads), prefs.tr(buttonLabel))
        }
        WorkDownloadTrigger.Icon -> IconButton(enabled = !busy, onClick = activate) {
            Icon(
                painterResource(R.drawable.nav_downloads),
                prefs.tr(buttonLabel),
                tint = iconTint ?: LocalContentColor.current,
            )
        }
        WorkDownloadTrigger.Tool -> ParkTool(prefs.tr(buttonLabel), R.drawable.nav_downloads, enabled = !busy, onClick = activate)
        WorkDownloadTrigger.Sheet -> ParkSheetAction(
            label = prefs.tr(buttonLabel),
            icon = R.drawable.settings_video,
            enabled = !busy,
            onClick = activate,
        )
        WorkDownloadTrigger.Text -> TextButton(enabled = !busy, onClick = activate) { Text(prefs.tr(buttonLabel)) }
    }
    if (choosing) {
        AlertDialog(onDismissRequest = { if (!busy) choosing = false },
            title = { Text(prefs.tr("选择要下载的章节（{count}）", mapOf("count" to selected.size.toString()))) },
            text = { Column {
                TextButton(enabled = !busy, onClick = {
                    selected = if (selected.size == episodes.size) emptySet() else episodes.map { it.id }.toSet()
                }) { Text(prefs.tr(if (selected.size == episodes.size) "取消全选" else "全选")) }
                LazyColumn(Modifier.heightIn(max = 340.dp)) {
                    items(episodes, key = { it.id }) { chapter ->
                        val checked = chapter.id in selected
                        Row(Modifier.fillMaxWidth().toggleable(checked, enabled = !busy, role = Role.Checkbox) {
                            selected = if (it) selected + chapter.id else selected - chapter.id
                        }, verticalAlignment = Alignment.CenterVertically) {
                            Checkbox(checked = checked, onCheckedChange = null)
                            Text(chapter.title)
                        }
                    }
                }
                failure?.let { Text(prefs.tr(it)) }
            } },
            confirmButton = { TextButton(enabled = !busy && selected.isNotEmpty(), onClick = {
                choose(episodes.filter { it.id in selected })
            }) { Text(prefs.tr("确定")) } },
            dismissButton = { TextButton(enabled = !busy, onClick = { choosing = false }) { Text(prefs.tr("取消")) } })
    }
    if (requested.isNotEmpty()) {
        LaunchedEffect(requested.first().id, attempt) {
            var handle: VideoLines? = null
            try {
                failure = null
                val chapter = requested.first()
                val choices = sourceCall(context) { service, request ->
                    service.videoLines(book.source, book.work, chapter.id, request).also { handle = it }.options()
                }
                lines = handle
                options = choices
                if (choices.isEmpty()) failure = "此影片暂无可用播放地址"
                awaitCancellation()
            } catch (e: CancellationException) { throw e }
            catch (e: Exception) { failure = sourceMessage(e) }
            finally { lines = null; options = emptyList(); handle?.close() }
        }
        AlertDialog(onDismissRequest = { if (!busy) requested = emptyList() },
            title = { Text(prefs.tr("选择下载线路")) },
            text = { LazyColumn {
                if (lines == null && failure == null) item { InlineLoading() }
                items(options.size) { index ->
                    TextButton(enabled = !busy, onClick = { save(requested, lines, index.toUInt()) }) {
                        Text(options[index].label)
                    }
                }
                failure?.let { message -> item {
                    Text(prefs.tr(message))
                    if (options.isEmpty()) TextButton(onClick = { attempt++ }) { Text(prefs.tr("重试")) }
                } }
            } },
            confirmButton = { TextButton(enabled = !busy, onClick = { requested = emptyList() }) { Text(prefs.tr("取消")) } })
    }
}


@Composable
internal fun DetailDownload(
    store: ProgressStore,
    book: DownloadBook,
    episodes: List<OfflineChapter>,
    prefs: ReaderPreferences,
    filled: Boolean = true,
    tint: Color? = null,
) {
    val context = LocalContext.current
    var revision by remember { mutableIntStateOf(0) }
    var confirm by remember { mutableStateOf<Long?>(null) }
    var busy by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val state by produceState<Result<DetailDownloadTask?>?>(null, book.source, book.work, revision, DownloadChanges.revision) {
        value = try { Result.success(withContext(Dispatchers.IO) { store.detailDownloadTask(book.source, book.work) }) }
        catch (e: StorageException) { Result.failure(e) }
    }
    val task = state?.getOrNull()
    val triggerStyle = if (filled) WorkDownloadTrigger.FilledIcon else WorkDownloadTrigger.Icon
    when {
        state == null -> Box(Modifier.size(48.dp), contentAlignment = Alignment.Center) {
            CircularProgressIndicator(
                modifier = Modifier.size(20.dp),
                strokeWidth = 2.dp,
                color = tint ?: MaterialTheme.colorScheme.primary,
            )
        }
        state?.isFailure == true -> {
            val retryAction: () -> Unit = {
                Toast.makeText(context, prefs.tr("下载记录恢复失败，请前往下载页处理"), Toast.LENGTH_SHORT).show()
                revision++
            }
            if (filled) DetailIconButton(onClick = retryAction) {
                Icon(painterResource(R.drawable.refresh_action), prefs.tr("重试"), tint = MaterialTheme.colorScheme.error)
            } else IconButton(onClick = retryAction) {
                Icon(painterResource(R.drawable.refresh_action), prefs.tr("重试"), tint = tint ?: MaterialTheme.colorScheme.error)
            }
        }
        task == null -> WorkDownload(store, book, episodes, prefs, triggerStyle = triggerStyle, iconTint = tint)
        else -> {
            val iconRes = if (task.completed) R.drawable.download_done else R.drawable.download_selected
            val iconLabel = prefs.tr("移除下载项")
            if (filled) DetailIconButton(enabled = !busy, active = true, onClick = { confirm = task.createdAt }) {
                Icon(painterResource(iconRes), iconLabel)
            } else IconButton(enabled = !busy, onClick = { confirm = task.createdAt }) {
                Icon(painterResource(iconRes), iconLabel, tint = tint ?: MaterialTheme.colorScheme.primary)
            }
        }
    }
    confirm?.let { identity ->
        AlertDialog(onDismissRequest={confirm=null},title={Text(prefs.tr("移除下载项"))},
            text={Text(prefs.tr("从下载列表移除「{title}」并删除已下载内容？",mapOf("title" to book.title)))},
            dismissButton={TextButton(onClick={confirm=null}){Text(prefs.tr("取消"))}},
            confirmButton={TextButton(onClick={
                confirm=null; busy=true
                scope.launch {
                    try {
                        withContext(Dispatchers.IO) { store.deleteConfirmedDownload(book.source,book.work,identity) }
                        DownloadChanges.notifyQueued()
                    } catch (_: StorageException) {
                        Toast.makeText(context, prefs.tr("删除失败，请重试"), Toast.LENGTH_SHORT).show()
                    }
                    finally { busy=false; revision++ }
                }
            }) { Text(prefs.tr("删除"), color = MaterialTheme.colorScheme.error) }})
    }
}


@Composable
internal fun BundleDownload(
    store: ProgressStore,
    prefs: ReaderPreferences,
    book: DownloadBook,
    node: JSONObject? = null,
    scope: JSONObject? = null,
    tint: Color? = null,
    filled: Boolean = false,
) {
    val context = LocalContext.current
    val jobs = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var revision by remember { mutableIntStateOf(0) }
    var confirm by remember { mutableStateOf<Long?>(null) }

    val taskState by produceState<DetailDownloadTask?>(null, book.source, book.work, node, revision, DownloadChanges.revision) {
        value = if (node != null) null else runCatching {
            withContext(Dispatchers.IO) { store.detailDownloadTask(book.source, book.work) }
        }.getOrNull()
    }

    val iconRes = when {
        taskState?.completed == true -> R.drawable.download_done
        taskState != null -> R.drawable.download_selected
        else -> R.drawable.nav_downloads
    }
    val label = prefs.tr(if (taskState != null) "移除下载项" else "下载")
    val onClick: () -> Unit = {
        val activeTask = taskState
        if (activeTask != null) {
            confirm = activeTask.createdAt
        } else {
            busy = true
            jobs.launch {
                try {
                    withContext(NonCancellable + Dispatchers.IO) {
                        store.enqueueAttachmentBundle(book, node?.toString(), scope?.toString(), downloadDirectory(context, prefs.downloadDirectory))
                        DownloadChanges.notifyQueued()
                    }
                    Toast.makeText(context, prefs.tr("已加入下载队列"), Toast.LENGTH_SHORT).show()
                    revision++
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    Toast.makeText(context, prefs.tr("下载失败"), Toast.LENGTH_SHORT).show()
                } finally {
                    busy = false
                }
            }
        }
    }

    if (filled) {
        DetailIconButton(enabled = !busy, active = taskState != null, onClick = onClick) {
            Icon(painterResource(iconRes), label)
        }
    } else {
        val iconTint = tint ?: if (taskState != null) MaterialTheme.colorScheme.primary else LocalContentColor.current
        IconButton(enabled = !busy, onClick = onClick) {
            Icon(painterResource(iconRes), label, tint = iconTint)
        }
    }

    confirm?.let { identity ->
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = { Text(prefs.tr("移除下载项")) },
            text = { Text(prefs.tr("从下载列表移除「{title}」并删除已下载内容？", mapOf("title" to book.title))) },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text(prefs.tr("取消")) } },
            confirmButton = {
                TextButton(onClick = {
                    confirm = null
                    busy = true
                    jobs.launch {
                        try {
                            withContext(Dispatchers.IO) { store.deleteConfirmedDownload(book.source, book.work, identity) }
                            DownloadChanges.notifyQueued()
                        } catch (_: StorageException) {
                            Toast.makeText(context, prefs.tr("删除失败，请重试"), Toast.LENGTH_SHORT).show()
                        } finally {
                            busy = false
                            revision++
                        }
                    }
                }) { Text(prefs.tr("删除"), color = MaterialTheme.colorScheme.error) }
            },
        )
    }
}
