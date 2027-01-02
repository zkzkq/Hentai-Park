package com.hentaipark.hentai_park

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.clickable
import androidx.compose.ui.Alignment
import androidx.compose.ui.res.painterResource
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.*
import org.json.JSONArray
import org.json.JSONObject

private val checkLabels = mapOf(
    "feed" to "首页", "ranking" to "排行榜", "search" to "搜索", "filters" to "筛选",
    "detail" to "详情", "cover" to "封面", "comments" to "评论", "page2" to "第二页",
    "comic" to "漫画", "novel" to "小说", "article" to "图文", "game" to "游戏",
    "media" to "媒体", "offers" to "游戏资源", "card" to "角色卡", "magnets" to "磁链",
    "subscription" to "订阅", "reverse" to "图片反搜"
)

private val statusLabels = mapOf(
    "speed" to "响应测速", "entry" to "当前首选域名", "OK" to "检查通过",
    "SKIPPED" to "未执行", "RESOLVED" to "仅解析地址", "UPLOAD_REQUIRED" to "需要手动上传",
    "account" to "站点账号",
    "NO_CREDENTIALS" to "未配置登录凭证，已跳过检查",
    "INVALID_CREDENTIALS" to "登录凭证无效或已过期，请重新登录",
    "AUTH_UNVERIFIED" to "无法确认登录状态，请先登录后重试",
    "LOGIN_REQUIRED" to "需要登录",
    "NO_SAMPLE" to "无可用样本", "ERROR" to "连通性检查失败", "CONFIG" to "站点配置无效",
)

internal fun endpointRows(spec: JSONObject, value: String): List<JSONObject> {
    val rows = spec.optJSONArray("endpoints").objects().associateBy { it.getString("key") }
    return (value.split(',') + rows.keys).distinct().mapNotNull { rows[it] }
}

@Composable
internal fun EndpointOrder(spec: JSONObject, value: String, prefs: ReaderPreferences, enabled: Boolean, save: (String) -> Unit) {
    val initial = remember(value, spec) { endpointRows(spec, value) }
    var order by remember(initial) { mutableStateOf(initial) }
    val colors = MaterialTheme.colorScheme
    Column(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(prefs.tr("访问域名"), Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
            TextButton({ order = endpointRows(spec, ""); save("") }, enabled = enabled && (value.isNotEmpty() || order != initial)) {
                Text(prefs.tr("恢复默认"))
            }
        }
        order.forEachIndexed { i, endpoint ->
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("${i + 1}", Modifier.width(28.dp), color = if (i == 0) colors.primary else colors.onSurfaceVariant)
                Text(endpoint.getString("origin").removePrefix("https://"), Modifier.weight(1f),
                    style = if (i == 0) MaterialTheme.typography.titleSmall else MaterialTheme.typography.bodyMedium)
                @Composable fun arrow(to: Int, icon: Int, label: String) {
                    IconButton(onClick = {
                        order = order.toMutableList().apply { add(to, removeAt(i)) }
                    }, enabled = enabled && to in order.indices) {
                        Icon(painterResource(icon), prefs.tr(label) + " " + endpoint.getString("origin").removePrefix("https://"), Modifier.size(20.dp))
                    }
                }
                arrow(i - 1, R.drawable.arrow_up, "上移")
                arrow(i + 1, R.drawable.arrow_down, "下移")
            }
        }
        if (order != initial) {
            Button({ save(order.joinToString(",") { it.getString("key") }) },
                Modifier.align(Alignment.End), enabled = enabled) { Text(prefs.tr("保存")) }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun SiteDiagnostics(keys: List<String>, prefs: ReaderPreferences,
    manifest: JSONObject? = null, apply: ((String)->Unit)? = null,
    names: Map<String, String> = emptyMap(), dismiss: ()->Unit) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val colors = MaterialTheme.colorScheme
    val type = MaterialTheme.typography
    var job by remember { mutableStateOf<Job?>(null) }
    var progress by remember { mutableStateOf("") }
    var reports by remember { mutableStateOf(emptyList<JSONObject>()) }
    var expanded by remember { mutableStateOf<String?>(null) }
    var recommendation by remember { mutableStateOf<String?>(null) }
    fun close() { job?.cancel(); dismiss() }
    fun start(targets: List<String>) {
        if (job != null) return
        val options = JSONObject().put("all", true).put("speed", true).put("pages", true).put("full", true)
        progress = "0/${targets.size}"
        reports = emptyList()
        job = scope.launch {
            try {
                val raw = sourceCall(context, { done, total -> progress = "$done/$total" }) { service, request ->
                    service.diagnoseSites(targets, options.toString(), request)
                }
                ensureActive()
                reports = JSONArray(raw).objects()
                expanded = reports.singleOrNull()?.optString("source")
                progress = if (reports.isEmpty()) prefs.tr("未检测") else prefs.tr("已完成") + " · " + reports.size
            } catch(e: CancellationException) { throw e }
            catch(e: Exception) { progress = sourceMessage(e) }
            finally { job = null }
        }
    }
    LaunchedEffect(Unit) { start(keys) }
    fun localized(key: String) = (checkLabels[key] ?: statusLabels[key])?.let { prefs.tr(it) } ?: key
    val failed = reports.filter { it.optBoolean("failed") }.map { it.getString("source") }
    ModalBottomSheet(onDismissRequest = ::close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.fillMaxWidth().padding(horizontal = 24.dp).padding(bottom = 20.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(prefs.tr("站点诊断"), style = type.titleLarge)
                    Text(if (job == null) progress else prefs.tr("正在检查") + " · " + progress, style = type.bodyMedium, color = colors.onSurfaceVariant)
                }
                TextButton(::close) { Text(prefs.tr(if (job == null) "关闭" else "取消")) }
            }
            Spacer(Modifier.height(12.dp))
            if (job != null) {
                LinearProgressIndicator(Modifier.fillMaxWidth())
                Spacer(Modifier.height(12.dp))
                Text(prefs.tr("检查所有域名的响应时间和页面连通性"), style = type.bodyMedium)
                Text(prefs.tr("仅解析地址不代表已播放。检查不会自动上传图片。"),
                    Modifier.padding(vertical = 8.dp), style = type.bodySmall, color = colors.onSurfaceVariant)
            }
            LazyColumn(Modifier.weight(1f, fill = false)) {
                items(reports, key = { it.getString("source") }) { report ->
                    val key = report.getString("source")
                    val routes = report.optJSONArray("routes").objects()
                    val steps = routes.flatMap { it.optJSONArray("steps").objects() }
                    val issue = steps.firstOrNull { it.optString("name") == "account" || it.optString("code") == "INVALID_CREDENTIALS" }
                    val summary = when {
                        issue != null -> localized(issue.optString("code"))
                        routes.isEmpty() -> localized("ERROR")
                        !report.optBoolean("failed") -> localized("OK")
                        steps.any { it.optString("code") == "OK" } -> prefs.tr("部分可用")
                        else -> localized(steps.firstOrNull()?.optString("code") ?: "ERROR")
                    }
                    val details = steps.any { it.optString("name") != "account" }
                    HorizontalDivider()
                    Row(Modifier.fillMaxWidth().clickable(enabled = details) {
                        expanded = if (expanded == key) null else key
                    }.padding(vertical = 14.dp), verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text(names[key] ?: manifest?.optString("name") ?: key, style = type.titleMedium)
                            Text(summary, style = type.bodyMedium,
                                color = if (report.optBoolean("failed")) colors.error else colors.onSurfaceVariant)
                        }
                        if (details) Icon(painterResource(if (expanded == key) R.drawable.expand_less else R.drawable.expand_more),
                            prefs.tr("详情"))
                    }
                    if (details && expanded == key) {
                        routes.forEach { route ->
                            Text(route.optString("origin", route.optString("key")).removePrefix("https://"),
                                Modifier.padding(vertical = 8.dp), style = type.titleSmall, color = colors.primary)
                            for (step in route.optJSONArray("steps").objects()) {
                                Row(Modifier.fillMaxWidth().padding(vertical = 5.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                    Text(localized(step.optString("name")), Modifier.weight(1f), style = type.bodyMedium)
                                    val time = if (step.has("ms")) " · ${step.optInt("ms")} ms" else ""
                                    Text(localized(step.optString("code")) + time, Modifier.weight(2f, false),
                                        style = type.bodyMedium, color = colors.onSurfaceVariant)
                                }
                            }
                        }
                        if (steps.any { it.optString("code") == "RESOLVED" || it.optString("code") == "UPLOAD_REQUIRED" }) {
                            Text(prefs.tr("仅解析地址不代表已播放。检查不会自动上传图片。"),
                                Modifier.padding(vertical = 8.dp), style = type.bodySmall, color = colors.onSurfaceVariant)
                        }
                        if (apply != null && !report.isNull("order")) {
                            TextButton({ recommendation = report.getString("order") }) { Text(prefs.tr("按结果排序")) }
                        }
                    }
                }
            }
            if (job == null) FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (failed.isNotEmpty()) Button({ start(failed) }) { Text(prefs.tr("复查失败站点") + " · " + failed.size) }
                if (failed.size != keys.size) FilledTonalButton({ start(keys) }) { Text(prefs.tr("重新检查")) }
            }
        }
    }
    recommendation?.let { value->
        AlertDialog(onDismissRequest={recommendation=null},title={Text(prefs.tr("按结果排序"))},
            text={Text(value.split(',').mapNotNull { id->manifest?.optJSONObject("network")?.optJSONArray("endpoints").objects()
                .find { it.optString("key")==id }?.optString("origin") }.joinToString("\n"))},
            confirmButton={TextButton({apply?.invoke(value);close()}){Text(prefs.tr("保存"))}},
            dismissButton={TextButton({recommendation=null}){Text(prefs.tr("取消"))}})
    }
}
