// 公开读取遇到可信挑战时，将显示原站的临时 WebView2 覆盖在当前窗口内。
// 失败按钮绑定原查询和站点会话。用户确认后检查主文档并同步本站 Cookie，再恢复一次读取。
// 离开原页面、站点失效、应用锁和关闭窗口都会撤销当前交互，页面不持有插件运行时。
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Park.App.Interop;
// 获取站点注册信息、会话仓库及共享 WebView2 环境。
using Park.App.Services;
// 将验证限定在触发它的窗口并响应应用锁。
using Park.App.Shell;
// 复用桌面按钮样式和工作区主题。
using Park.App.Theme;
// 应用入口未确认成年时，不能打开或提交访问确认页面。
using Park.Core.Configuration;
// 使用当前界面语言显示状态和操作。
using Park.Core.Localization;
// 只消费宿主确认过的站点读取错误。
using Park.Core.Models;
// 解析站点声明的访问门及就绪条件，不执行自动点击。
using Park.Engine.Access;
// 执行公网地址校验并保留本站 Cookie 的路径、域和有效期。
using Park.Engine.Network;

namespace Park.App.Views;

internal static class VerificationView
{
    // 未获准恢复的错误继续使用调用页面原有的重试按钮。
    internal static Button? Action(Exception? failure, Func<SiteVerification?, Task> retry)
    {
        if (failure is not SourceError { Verification: { } verification }) return null;
        var button = ParkKit.PrimaryButton(L.Tr("去验证"));
        var verifiedHome = false;
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled || !button.IsLoaded || MainWindow.OwnerOf(button) is not {} window ||
                window.HasVerification || window.IsGated) return;
            var current = AppHost.Instance.Sources.GetSource(verification.Source);
            if (current == null || !verification.CanOpen(current.Key, current.ScriptSha256, current.Enabled, AppSettings.Instance.AdultConfirmed))
            {
                ParkKit.SetTonalButtonLabel(button, L.Tr("无法打开原站，请稍后重试"));
                return;
            }
            button.IsEnabled = false;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(verification.Session);
            void Leave(object sender, RoutedEventArgs e) => lifetime.Cancel();
            button.Unloaded += Leave;
            try
            {
                if (verifiedHome)
                {
                    await retry(null);
                    return;
                }
                if (!await OpenAsync(window, verification, lifetime) || lifetime.IsCancellationRequested ||
                    !button.IsLoaded || window.IsGated) return;
                if (verification.CanResume) await retry(verification);
                else
                {
                    verifiedHome = true;
                    ParkKit.SetTonalButtonLabel(button, L.Tr("重试"));
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            finally
            {
                button.Unloaded -= Leave;
                button.IsEnabled = true;
            }
        };
        return button;
    }

    // 验证页与原按钮共用取消范围。只有页面检查与分区写入都完成才返回 true。
    internal static Task<bool> OpenAsync(MainWindow window, SiteVerification verification, CancellationTokenSource lifetime) =>
        ShowPageAsync(window, verification, lifetime, browseOnly: false);

    // 榜单链接沿用同源无痕窗口。只读取本站分区，不提交验证结果或回写浏览产生的 Cookie。
    internal static async Task BrowseAsync(MainWindow window, string key, string script, Uri page, CancellationToken ct)
    {
        var app = AppHost.Instance;
        if (window.IsGated || window.HasVerification || !AppSettings.Instance.AdultConfirmed ||
            app.Sources.GetSource(key) is not { Enabled: true } source || source.ScriptSha256 != script ||
            !PublicAddressValidator.HostInDomains(page.IdnHost, source.Manifest.Domains)) return;
        var session = app.Cookies.Session(key);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, session);
        var document = new SiteVerification(key, "browse", page, "GET", page, null, false, session, script);
        await ShowPageAsync(window, document, lifetime, browseOnly: true);
    }

    private static async Task<bool> ShowPageAsync(MainWindow window, SiteVerification verification,
        CancellationTokenSource lifetime, bool browseOnly)
    {
        var app = AppHost.Instance;
        var source = app.Sources.GetSource(verification.Source);
        if (window.Content is not Grid root || source is not { Enabled: true }) return false;
        var token = lifetime.Token;
        var page = verification.Page;
        var panel = new Grid { Background = ParkTheme.Current.Workspace, Padding = new Thickness(24, 14, 24, 18), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        var heading = new TextBlock
        {
            Text = source.Manifest.Name + " · " + page.IdnHost,
            FontFamily = ParkTheme.SansFont,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ParkTheme.Current.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var notice = new TextBlock
        {
            Text = L.Tr("正在加载"),
            FontFamily = ParkTheme.SansFont,
            FontSize = 12.5,
            Foreground = ParkTheme.Current.OnSurfaceVariant,
            TextWrapping = TextWrapping.Wrap,
        };
        notice.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            notice.Visibility = string.IsNullOrWhiteSpace(notice.Text) ? Visibility.Collapsed : Visibility.Visible);
        var finish = ParkKit.PrimaryButton(verification.CanResume ? L.Tr("完成并重试") : L.Tr("完成"));
        finish.IsEnabled = false;
        var cancel = ParkKit.TonalButton(L.Tr(browseOnly ? "关闭" : "取消"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (!browseOnly) buttons.Children.Add(finish);
        buttons.Children.Add(cancel);
        var bar = new Grid { ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        bar.Children.Add(heading);
        bar.Children.Add(buttons);
        panel.Children.Add(bar);
        Grid.SetRow(notice, 1);
        panel.Children.Add(notice);
        var viewport = new Grid();
        Grid.SetRow(viewport, 2);
        panel.Children.Add(viewport);
        Grid.SetRow(panel, 1);
        root.Children.Add(panel);
        cancel.Focus(FocusState.Programmatic);

        WebViewHost? host = null;
        CoreWebView2Controller? controller = null;
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Stop()
        {
            // 原生窗口和 XAML 分别隐藏，避免锁屏时仍在等待异步清理的面板遮挡解锁页。
            panel.Visibility = Visibility.Collapsed;
            host?.Hide();
            lifetime.Cancel();
        }
        void CheckSource()
        {
            if (!window.DispatcherQueue.HasThreadAccess)
            {
                window.DispatcherQueue.TryEnqueue(CheckSource);
                return;
            }
            if (completed.Task.IsCompleted) return;
            if (window.IsGated || app.Sources.GetSource(source.Key) != source ||
                !verification.CanOpen(source.Key, source.ScriptSha256, source.Enabled, AppSettings.Instance.AdultConfirmed)) Stop();
        }
        void Layout(object? sender, object e)
        {
            if (host == null || controller == null || token.IsCancellationRequested) return;
            if (window.IsGated || viewport.XamlRoot == null || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0)
            {
                host.Hide();
                return;
            }
            var rect = viewport.TransformToVisual(root).TransformBounds(
                new Windows.Foundation.Rect(0, 0, viewport.ActualWidth, viewport.ActualHeight));
            var scale = viewport.XamlRoot.RasterizationScale;
            int Pixels(double value) => (int)Math.Round(value * scale);
            host.Show(controller, new(Pixels(rect.X), Pixels(rect.Y), Pixels(rect.Width), Pixels(rect.Height)));
        }
        cancel.Click += (_, _) => Stop();
        window.StopVerification += Stop;
        app.Sources.SourcesChanged += CheckSource;
        using var registration = token.Register(() => completed.TrySetCanceled(token));
        try
        {
            var manifest = await app.Sources.ReadPluginManifestAsync(source, token);
            CheckSource();
            token.ThrowIfCancellationRequested();
            if (!verification.Allows(page.AbsoluteUri, false) || !PublicAddressValidator.HostInDomains(page.IdnHost, manifest.Domains))
                throw new InvalidOperationException();
            var gate = AccessChallengeEngine.ParseConfirmation(manifest.RawManifest["network"] as JsonObject);
            if (verification.DeclaredGate && gate == null) throw new InvalidOperationException();
            // 主页面已限定为站点同源域名。与目录请求一致，允许系统代理返回专用 Fake IP 段。
            await PublicAddressValidator.ResolveValidatedAddressesAsync(page.IdnHost, allowFakeIp: true, token);
            var env = await app.JsEngine.EnsureEnvironmentAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
            token.ThrowIfCancellationRequested();
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "verify_" + Guid.NewGuid().ToString("N");
            options.IsInPrivateModeEnabled = true;
            host = new WebViewHost(window);
            controller = await PrivateBrowser.CreateAsync(env, host.Handle, options, token);
            controller.IsVisible = false;
            token.ThrowIfCancellationRequested();
            var web = controller.CoreWebView2;
            if (!web.Profile.IsInPrivateModeEnabled || web.Profile.ProfileName != options.ProfileName)
                throw new InvalidOperationException();

            web.Settings.IsWebMessageEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.IsGeneralAutofillEnabled = false;
            web.Settings.IsPasswordAutosaveEnabled = false;
            if (verification.UserAgent is { Length: > 0 } ua) web.Settings.UserAgent = ua;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            web.FrameNavigationStarting += (_, e) => e.Cancel = e.Uri != "about:blank" && !verification.Allows(e.Uri, true);
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            // 验证服务只能作为子资源出现，不能成为顶层页面或获得原站请求头。
            Task<System.Net.IPAddress[]>? challengeHost = null;
            web.WebResourceRequested += async (_, e) =>
            {
                var address = e.Request.Uri;
                if (verification.Allows(address, false)) return;
                using var deferred = e.GetDeferral();
                if (verification.Allows(address, true))
                {
                    try
                    {
                        challengeHost ??= PublicAddressValidator.ResolveValidatedAddressesAsync(new Uri(address).IdnHost, allowFakeIp: true, token);
                        await challengeHost;
                        if (!token.IsCancellationRequested) return;
                    }
                    catch (Exception) { if (!token.IsCancellationRequested) notice.Text = L.Tr("无法打开原站"); }
                }
                if (!token.IsCancellationRequested) e.Response = env.CreateWebResourceResponse(Stream.Null, 403, "Forbidden", "");
            };

            var initial = app.Cookies.VerificationCookies(source.Key, page, manifest.Domains);
            var manager = web.CookieManager;
            var browserCookies = await BrowserCookieSession.StartAsync(manager, initial, token);
            // 只有当前主文档可以放行。部分挑战会返回 200，必须同时检查响应头与页面。
            ulong navigation = 0;
            Uri? document = null;
            bool challenged = false;
            bool ready = false, checking = false, saving = false;
            web.NavigationStarting += (_, e) =>
            {
                e.Cancel = saving || !verification.Allows(e.Uri, false);
                if (e.Cancel) return;
                navigation = e.NavigationId;
                document = new Uri(e.Uri);
                challenged = false;
                ready = finish.IsEnabled = false;
                notice.Text = L.Tr("正在加载");
            };
            web.WebResourceResponseReceived += (_, e) =>
            {
                // 同址重定向的响应可能晚于下一次 NavigationStarting 到达。
                // 跳转响应不是最终文档，不能让它的挑战标记锁住已加载的新页面。
                if (token.IsCancellationRequested || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var url) ||
                    e.Response.StatusCode is 301 or 302 or 303 or 307 or 308 ||
                    url != document || !e.Response.Headers.Contains("cf-mitigated") ||
                    !string.Equals(e.Response.Headers.GetHeader("cf-mitigated"), "challenge", StringComparison.OrdinalIgnoreCase)) return;
                challenged = true;
                ready = finish.IsEnabled = false;
                notice.Text = L.Tr("站点验证暂未完成");
            };
            web.NavigationCompleted += (_, e) =>
            {
                if (e.NavigationId != navigation || token.IsCancellationRequested) return;
                ready = !challenged && e.IsSuccess && e.HttpStatusCode is >= 200 and < 300 && verification.Allows(web.Source, false);
                finish.IsEnabled = ready && !checking && !saving;
                notice.Text = browseOnly ? (e.IsSuccess ? "" : L.Tr("无法打开原站"))
                    : ready ? L.Tr("请在原站完成验证后再重试") : L.Tr("站点验证暂未完成");
            };
            finish.Click += async (_, _) =>
            {
                if (browseOnly || !ready || checking || saving || token.IsCancellationRequested || window.IsGated) return;
                checking = true;
                finish.IsEnabled = false;
                try
                {
                    bool Current() => !window.IsGated && ready && verification.Allows(web.Source, false);
                    if (!await AccessChallengeEngine.IsStablePageAsync(web, gate, manifest.Domains, Current, token))
                    {
                        if (ready) notice.Text = L.Tr("站点验证暂未完成");
                        return;
                    }
                    var current = navigation;
                    var address = web.Source;
                    saving = true;
                    var after = await browserCookies.SnapshotAsync(token);
                    CheckSource();
                    token.ThrowIfCancellationRequested();
                    if (!Current() || current != navigation || address != web.Source) return;
                    await app.Cookies.CompleteVerificationAsync(source.Key, page, manifest.Domains, initial, after, token);
                    DiscoveryFeed.InvalidateSource(source.Key);
                    completed.TrySetResult(true);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception) { notice.Text = L.Tr("保存失败，请重试"); }
                finally
                {
                    checking = false;
                    saving = false;
                    finish.IsEnabled = ready && !completed.Task.IsCompleted;
                }
            };
            Layout(null, EventArgs.Empty);
            viewport.LayoutUpdated += Layout;
            web.Navigate(page.AbsoluteUri);
            return await completed.Task;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception)
        {
            if (token.IsCancellationRequested) return false;
            notice.Text = L.Tr("无法打开原站");
            finish.IsEnabled = false;
            return await completed.Task;
        }
        finally
        {
            window.StopVerification -= Stop;
            app.Sources.SourcesChanged -= CheckSource;
            viewport.LayoutUpdated -= Layout;
            controller?.Close();
            host?.Dispose();
            root.Children.Remove(panel);
        }
    }
}
