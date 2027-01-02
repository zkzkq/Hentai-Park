package com.hentaipark.hentai_park

import android.os.Handler
import android.os.SystemClock
import android.webkit.WebView
import androidx.webkit.CookieManagerCompat
import androidx.webkit.WebViewFeature
import org.json.JSONObject
import org.json.JSONTokener

internal fun verificationHost(url: String): String? = runCatching {
    val uri = java.net.URI(url)
    if (!uri.scheme.equals("https", true) || uri.rawUserInfo != null || uri.port !in listOf(-1, 443)) return null
    uri.host?.lowercase()
}.getOrNull()

internal fun hasRequiredConfirmationCookies(view: WebView, url: String, conf: JSONObject): Boolean {
    val required = conf.optJSONArray("requiredCookies") ?: return false
    if (required.length() == 0) return false
    if (!WebViewFeature.isFeatureSupported(WebViewFeature.GET_COOKIE_INFO)) return false
    val cookieManager = view.sourceCookieManager()
    val present = CookieManagerCompat.getCookieInfo(cookieManager, url)
        .mapNotNull { line ->
            val pair = line.substringBefore(';')
            val name = pair.substringBefore('=').trim()
            val value = pair.substringAfter('=', "").trim()
            name.takeIf { it.isNotEmpty() && value.isNotEmpty() }
        }.toSet()
    return (0 until required.length()).all { idx ->
        val name = required.optString(idx)
        name.isNotEmpty() && name in present
    }
}

internal fun confirmationStateReady(view: WebView, url: String, conf: JSONObject): Boolean =
    (conf.optJSONArray("requiredCookies")?.length() ?: 0) == 0 || hasRequiredConfirmationCookies(view, url, conf)

internal fun runDeclarativeConfirmation(
    view: WebView,
    targetUrl: String,
    conf: JSONObject,
    handler: Handler,
    isCancelled: () -> Boolean,
    timeoutMs: Long = 15_000L,
    documentGeneration: () -> Long? = { 0L },
    clock: () -> Long = { SystemClock.elapsedRealtime() },
    onDone: (Boolean) -> Unit,
) {
    val targetHost = verificationHost(targetUrl) ?: return onDone(false)
    val deadline = clock() + timeoutMs
    var submittedGeneration: Long? = null
    var submissions = 0
    val birthForm = conf.optJSONObject("auto")?.optJSONObject("birthDate") != null
    val maxSubmissions = if (birthForm) 1 else 4
    var submittedAction: String? = null
    var returned = false
    var stableUrl: String? = null
    var stableSince = 0L

    val script = uniffi.park_ffi.documentConfirmationScript()
    val ready = uniffi.park_ffi.documentReadyScript()
    val rule = JSONObject.quote(conf.toString())
    val address = JSONObject.quote(targetUrl)

    var finished = false
    val timeout = object : Runnable {
        override fun run() {
            if (!finished) {
                if (isCancelled() || clock() >= deadline) {
                    finished = true
                    onDone(false)
                } else {
                    val remaining = (deadline - clock()).coerceAtLeast(100L)
                    handler.postDelayed(this, remaining)
                }
            }
        }
    }
    fun finish(success: Boolean) {
        if (finished) return
        finished = true
        handler.removeCallbacks(timeout)
        onDone(success)
    }
    fun expired() = finished || isCancelled() || clock() >= deadline

    fun step() {
        if (expired()) return finish(false)
        val generation = documentGeneration()
        val url = view.url
        if (generation == null || url == null) {
            stableUrl = null
            handler.postDelayed(::step, 250)
            return
        }
        if (verificationHost(url) != targetHost) return finish(false)
        val alreadySubmitted = submittedGeneration == generation || submissions >= maxSubmissions
        val check = """(() => {
            const conf = JSON.parse($rule);
            const inspect = $script;
            const action = conf.auto?.birthDate && !$alreadySubmitted
                ? inspect(conf, $address, false, 'action') : null;
            if (action && !action.startsWith('ACTION:') && !action.startsWith('READY:')) return action;
            const state = inspect(conf, $address, $alreadySubmitted);
            if (state === 'SUBMITTED' && action) return state + ':' + action.slice(7);
            if (state.startsWith('READY:') && !($ready)({gate:conf.selector,ready:conf.readySelector})) return 'WAITING';
            return state;
        })()"""
        var evalCompleted = false
        val evalWatchdog = Runnable {
            if (!evalCompleted && !expired()) {
                evalCompleted = true
                stableUrl = null
                submittedGeneration = generation
                if (birthForm) submissions = maxSubmissions
                handler.postDelayed(::step, 250L)
            }
        }
        handler.postDelayed(evalWatchdog, 5000L)
        view.evaluateJavascript(check) { raw ->
            if (evalCompleted) return@evaluateJavascript
            evalCompleted = true
            handler.removeCallbacks(evalWatchdog)
            if (expired()) return@evaluateJavascript finish(false)
            val state = raw?.let { runCatching { JSONTokener(it).nextValue() as? String }.getOrNull() }
            // A navigation can start before the submit callback is delivered.
            // Never replay an action on the same document generation, while still
            // allowing a distinct next-stage document generation (up to maxSubmissions).
            val changed = generation != documentGeneration() || view.url != url
            val submitted = state == "SUBMITTED" || state?.startsWith("SUBMITTED:") == true
            if (submitted) {
                submittedGeneration = generation
                submissions++
                submittedAction = state.substringAfter("SUBMITTED:", "").takeIf { verificationHost(it) == targetHost }
            } else if (state == null || state == "null" || changed) {
                submittedGeneration = generation
                if (birthForm) submissions = maxSubmissions
            } else if (state == "RECEIPT") {
                // 只接受本次同源表单的回执。回原地址验证，不读取回执里的跳转目标。
                if (returned || submittedAction != url || generation == submittedGeneration) return@evaluateJavascript finish(false)
                returned = true
                stableUrl = null
                view.loadUrl(targetUrl)
                handler.postDelayed(::step, 250L)
                return@evaluateJavascript
            }
            if (!changed && state?.startsWith("READY:") == true &&
                confirmationStateReady(view, targetUrl, conf)) {
                val marker = "$generation:$url:$state"
                if (stableUrl != marker) {
                    stableUrl = marker
                    stableSince = clock()
                }
                if (clock() - stableSince >= 500) {
                    finish(!expired())
                    return@evaluateJavascript
                }
            } else {
                stableUrl = null
            }
            // The next document can briefly have no gate and no ready content.
            handler.postDelayed(::step, if (submitted) 350L else 250L)
        }
    }
    handler.postDelayed(timeout, timeoutMs)
    step()
}
