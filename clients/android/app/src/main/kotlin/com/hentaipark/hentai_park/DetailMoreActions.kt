package com.hentaipark.hentai_park

import android.content.ActivityNotFoundException
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.widget.Toast
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import org.json.JSONObject

private val titleGroup = Regex("""[\[(【（{「『〔][^\[(【（{「『〔\])】）}」』〕]*[\])】）}」』〕]""")
private val wordSpace = Regex("""\s+""")

private fun titleQuery(title: String): String {
    var text = title
    repeat(4) { text = titleGroup.replace(text, " ") }
    return wordSpace.replace(text, " ").trim().ifEmpty { title.trim() }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun DetailMoreActions(
    source: String,
    id: String,
    item: JSONObject,
    prefs: ReaderPreferences,
    interactionLabel: String?,
    search: (String) -> Unit,
    migrate: (() -> Unit)? = null,
    editCategories: (() -> Unit)? = null,
    translateAction: (() -> Unit)? = null,
    visibilityToggle: Pair<Boolean, () -> Unit>? = null,
    article: Boolean = false,
) {
    val context = LocalContext.current
    val title = item.optString("title").ifBlank { id }
    val url = item.optString("url")
    val uri = webAddress(url)?.takeIf { !article || it.scheme == "https" }
    var menu by rememberSaveable(source, id) { mutableStateOf(false) }
    var interactions by rememberSaveable(source, id) { mutableStateOf(false) }
    fun notice(key: String) { Toast.makeText(context, prefs.tr(key), Toast.LENGTH_SHORT).show() }
    fun launch(intent: Intent) {
        try { context.startActivity(intent) }
        catch (_: ActivityNotFoundException) { notice("操作失败，请重试") }
        catch (_: SecurityException) { notice("操作失败，请重试") }
    }
    fun copy(text: String) {
        context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("", text))
        notice("已复制")
    }
    val icon: @Composable () -> Unit = { Icon(painterResource(R.drawable.more_action), prefs.tr("更多")) }
    if (article) IconButton(onClick = { menu = true }) { icon() }
    else DetailIconButton(onClick = { menu = true }, content = icon)
    if (interactions) SiteInteractionDialog(source, id, prefs, title) { interactions = false }
    if (menu) AdaptiveSheet(
        onDismiss = { menu = false },
        prefs = prefs,
    ) {
        Column(Modifier.verticalScroll(rememberScrollState()).navigationBarsPadding()) {
            Text(
                text = title,
                modifier = Modifier.padding(horizontal = ParkGap.page, vertical = ParkGap.xs),
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            var hasSection = false

            if (translateAction != null || visibilityToggle != null) {
                ParkSheetSection(prefs.tr("显示"), showDivider = hasSection)
                hasSection = true
                if (translateAction != null) {
                    ParkSheetAction(prefs.tr("内容翻译"), R.drawable.translate_action) {
                        menu = false; translateAction()
                    }
                }
                if (visibilityToggle != null) {
                    val (revealed, toggle) = visibilityToggle
                    ParkSheetAction(
                        prefs.tr(if (revealed) "隐藏已屏蔽内容" else "显示已屏蔽内容"),
                        if (revealed) R.drawable.visibility_off else R.drawable.visibility,
                    ) { menu = false; toggle() }
                }
            }

            if (interactionLabel != null || editCategories != null || migrate != null) {
                ParkSheetSection(prefs.tr("收藏"), showDivider = hasSection)
                hasSection = true
                if (interactionLabel != null) {
                    ParkSheetAction(interactionLabel, R.drawable.thumb_up_action) {
                        menu = false; interactions = true
                    }
                }
                if (editCategories != null) {
                    ParkSheetAction(prefs.tr("设置分类"), R.drawable.category_action) {
                        menu = false; editCategories()
                    }
                }
                if (migrate != null) {
                    ParkSheetAction(
                        prefs.tr("迁移到其他站点"),
                        R.drawable.migrate_action,
                        description = prefs.tr("保留分类与已读进度"),
                    ) { menu = false; migrate() }
                }
            }

            ParkSheetSection(prefs.tr("原站"), showDivider = hasSection)
            hasSection = true
            if (uri != null) {
                ParkSheetAction(prefs.tr(if (article) "打开原站" else "在浏览器中打开"), R.drawable.open_external) {
                    menu = false; launch(Intent(Intent.ACTION_VIEW, uri))
                }
                ParkSheetAction(prefs.tr("分享链接"), R.drawable.share_action) {
                    menu = false
                    val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, "$title\n$url")
                    launch(Intent.createChooser(send, null))
                }
            }
            ParkSheetAction(prefs.tr("在所有站点搜索标题"), R.drawable.search_action) {
                menu = false; search(titleQuery(title))
            }

            ParkSheetSection(prefs.tr("复制"), showDivider = true)
            ParkSheetAction(prefs.tr("复制标题"), R.drawable.copy_action) { menu = false; copy(title) }
            val workCode = item.optString("workCode").takeIf { it.isNotBlank() && it != id }
            if (workCode != null) {
                ParkSheetAction("${prefs.tr("复制番号")} · $workCode", R.drawable.copy_action) { menu = false; copy(workCode) }
            }
            ParkSheetAction(prefs.tr("复制编号  {id}", mapOf("id" to id)), R.drawable.copy_action) { menu = false; copy(id) }

            DetailBlockActions(prefs, source, id, item) { menu = false }
            Spacer(Modifier.height(ParkGap.s))
        }
    }
}

@Composable
internal fun DetailIconButton(
    enabled: Boolean = true,
    active: Boolean = false,
    destructive: Boolean = false,
    onClick: () -> Unit,
    content: @Composable () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    FilledTonalIconButton(
        onClick = onClick, modifier = Modifier.size(48.dp), enabled = enabled, shape = MaterialTheme.shapes.small,
        colors = IconButtonDefaults.filledTonalIconButtonColors(
            containerColor = when {
                destructive && active -> colors.errorContainer
                active -> colors.secondaryContainer
                else -> colors.controlFill
            },
            contentColor = when {
                destructive && active -> colors.onErrorContainer
                active -> colors.onSecondaryContainer
                else -> colors.onSurface
            },
        ),
        content = content,
    )
}
