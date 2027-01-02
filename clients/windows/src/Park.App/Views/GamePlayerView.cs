using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using System.Text.Json;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Park.App.Views;

internal static class GamePlayerView
{
    private sealed record Snapshot(string source, string game, string origin, Dictionary<string, string> localStorage);

    internal static FrameworkElement Create(WorkItem work, string digest, MainWindow window)
    {
        var c = ParkTheme.Current;
        var root = new ReaderSurface();
        var backButton = ParkKit.TonalButton(L.Tr("返回"), "\uE72B", onClick: window.GoBack);
        backButton.Visibility = Visibility.Collapsed;
        var windowButton = ParkKit.TonalButton(L.Tr("窗口内全屏"), "\uE922");
        var fullScreen = ParkKit.TonalButton(L.Tr("全屏"), "\uE740");
        void SyncBack() => backButton.Visibility = window.ContentMode != MainWindow.DisplayMode.Normal && window.CanGoBack
            ? Visibility.Visible : Visibility.Collapsed;
        var labelModes = root.BindDisplayModes(window, windowButton, fullScreen, SyncBack);
        root.RefreshLabels = () => { ParkKit.SetTonalButtonLabel(backButton, L.Tr("返回")); labelModes(); };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var frame = new Border { Child = ParkKit.PageLoading() };
        // The web player is a child HWND. Keep controls outside its bounds.
        var bar = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        var dock = new StackPanel { Spacing = 6, Padding = new Thickness(12, 8, 12, 8) };
        dock.Children.Add(bar);
        var scroller = new ScrollViewer
        {
            Content = dock, MaxHeight = 196,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var dockFrame = new Border
        {
            Background = c.ContainerHigh,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = scroller,
        };
        Grid.SetRow(dockFrame, 1);
        root.Children.Add(frame);
        root.Children.Add(dockFrame);
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        root.Unloaded += (_, _) => lifetime.Cancel();
        root.Loaded += async (_, _) =>
        {
            Action? clearControls = null;
            try
            {
                using var game = await AppHost.Instance.Sources.NativeOperationAsync(work.Source,
                    (host, request) => host.OnlineGame(work.Source, work.Id, request), token);
                token.ThrowIfCancellationRequested();
                bool active = true;
                var storageId = game.StorageId();
                await WebVideoView.ShowIsolatedAsync(window, frame, work.Source, digest, token, game.Url(),
                    (url, _) => game.AllowsDocument(url), game.AllowsResource, game, web =>
                {
                    clearControls?.Invoke();
                    bar.Children.Clear();
                    var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = c.OnSurfaceVariant };
                    AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
                    status.Visibility = Visibility.Collapsed;
                    status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
                        status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
                    dock.Children.Add(status);
                    var keys = new List<Button>();
                    var arrows = new FlowWrapPanel
                    {
                        HorizontalSpacing = 4, VerticalSpacing = 4,
                        FlowDirection = FlowDirection.LeftToRight, Visibility = Visibility.Collapsed,
                    };
                    var title = new TextBlock
                    {
                        Text = work.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = c.OnSurface, VerticalAlignment = VerticalAlignment.Center, MaxLines = 1, Margin = new Thickness(6, 0, 0, 0),
                    };
                    DiscoveryTitles.Shared.BindText(title);
                    ToolTipService.SetToolTip(title, work.Title);
                    void ArrangeDock()
                    {
                        if (bar.ActualWidth <= 0) return;
                        title.MaxWidth = Math.Max(0, bar.ActualWidth - 420);
                    }
                    void ResizeDock(object sender, SizeChangedEventArgs args) => ArrangeDock();
                    bar.SizeChanged += ResizeDock;
                    ArrangeDock();
                    var saving = false;
                    var pressed = new HashSet<string>();
                    var releases = new List<Action>();
                    void ReleaseKeys() { foreach (var release in releases) release(); }
                    void Activation(object sender, WindowActivatedEventArgs e)
                    {
                        if (e.WindowActivationState == WindowActivationState.Deactivated) ReleaseKeys();
                    }
                    static void Label(Control control, string label)
                    {
                        ToolTipService.SetToolTip(control, label);
                        AutomationProperties.SetName(control, label);
                    }
                    window.Activated += Activation;
                    clearControls = () =>
                    {
                        window.Activated -= Activation;
                        if (fullScreen.Parent is Panel modes) modes.Children.Clear();
                        ReleaseKeys();
                        bar.SizeChanged -= ResizeDock;
                        dock.Children.Remove(status);
                    };
                    var document = web.Source;
                    bool Current() => active && !token.IsCancellationRequested && !window.IsGated && bar.IsLoaded &&
                        web.Source == document && game.AllowsDocument(web.Source);
                    foreach (var (name, key) in new[]
                    {
                        ("Enter", "Enter"), ("Esc", "Escape"), ("Ctrl", "Control"),
                        ("←", "ArrowLeft"), ("↑", "ArrowUp"), ("↓", "ArrowDown"), ("→", "ArrowRight"),
                        ("Z", "z"), ("X", "x"),
                    })
                    {
                        var button = new Button
                        {
                            Style = ParkTheme.SharedStyle("ParkTonalButtonStyle"),
                            Content = new TextBlock
                            {
                                Text = name, FontSize = name.Length > 1 ? 12.5 : 14, FontFamily = ParkTheme.MonoFont,
                                FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis,
                            },
                            MinWidth = 40, MinHeight = 34, Padding = new Thickness(8, 4, 8, 4),
                            Visibility = Visibility.Collapsed,
                        };
                        var label = key switch
                        {
                            "ArrowLeft" => L.Tr("左"), "ArrowRight" => L.Tr("右"),
                            "ArrowUp" => L.Tr("上"), "ArrowDown" => L.Tr("下"), _ => name,
                        };
                        Label(button, label);
                        async void Send(bool down)
                        {
                            try
                            {
                                if (down ? saving || !Current() || !pressed.Add(key) : !pressed.Remove(key)) return;
                                if (!active || token.IsCancellationRequested || web.Source != document || !game.AllowsDocument(web.Source)) return;
                                var ctrl = pressed.Contains("Control") ? "true" : "false";
                                var code = key == "Control" ? "ControlLeft" : key.Length == 1 ? "Key" + key.ToUpperInvariant() : key;
                                await web.ExecuteScriptAsync($"(document.activeElement||document.body).dispatchEvent(new KeyboardEvent('{(down ? "keydown" : "keyup")}',{{key:'{key}',code:'{code}',ctrlKey:{ctrl},bubbles:true,cancelable:true}}))");
                            }
                            catch { status.Text = L.Tr("操作失败，请重试"); }
                        }
                        button.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase.IsPressedProperty, (_, _) => Send(button.IsPressed));
                        // Automation and Enter can invoke a button without a pressed-state transition.
                        button.ClickMode = ClickMode.Press;
                        button.Click += (_, _) =>
                        {
                            if (button.IsPressed || pressed.Contains(key)) return;
                            Send(true);
                            Send(false);
                        };
                        releases.Add(() => Send(false));
                        if (key.StartsWith("Arrow", StringComparison.Ordinal)) arrows.Children.Add(button);
                        keys.Add(button);
                    }
                    var toggle = ParkKit.TonalToggleButton(L.Tr("显示虚拟按键"), "\uE765");
                    Label(toggle, L.Tr("显示虚拟按键"));
                    void ShowKeys(bool show)
                    {
                        if (!show) ReleaseKeys();
                        var text = L.Tr(show ? "隐藏虚拟按键" : "显示虚拟按键");
                        Label(toggle, text);
                        if (toggle.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } tb)
                            tb.Text = text;
                        title.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
                        arrows.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                        foreach (var button in keys)
                            button.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    }
                    toggle.Checked += (_, _) => ShowKeys(true);
                    toggle.Unchecked += (_, _) => ShowKeys(false);
                    async Task Save(bool import)
                    {
                        if (saving || !Current()) return;
                        saving = true;
                        ReleaseKeys();
                        bar.IsHitTestVisible = false;
                        try
                        {
                            string origin = new Uri(web.Source).GetLeftPart(UriPartial.Authority);
                            var expected = JsonSerializer.Serialize(origin);
                            if (!import)
                            {
                                var raw = await web.ExecuteScriptAsync($"location.origin==={expected}?Object.fromEntries(Object.entries(localStorage)):null");
                                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(raw) ?? throw new InvalidDataException();
                                var save = new Snapshot(work.Source, storageId, origin, data);
                                var payload = JsonSerializer.SerializeToUtf8Bytes(save);
                                if (payload.Length > 12 * 1024 * 1024 || !Current()) throw new InvalidDataException();
                                var picker = new FileSavePicker { SuggestedFileName = "save" };
                                picker.FileTypeChoices.Add(L.Tr("游戏存档"), [".json"]);
                                InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(window));
                                var file = await picker.PickSaveFileAsync();
                                if (file == null || !Current()) return;
                                await File.WriteAllBytesAsync(file.Path, payload, token);
                                status.Text = L.Tr("已导出游戏存档");
                            }
                            else
                            {
                                var picker = new FileOpenPicker();
                                picker.FileTypeFilter.Add(".json");
                                InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(window));
                                var file = await picker.PickSingleFileAsync();
                                if (file == null || !Current()) return;
                                if (new FileInfo(file.Path).Length > 12 * 1024 * 1024) throw new InvalidDataException();
                                var save = JsonSerializer.Deserialize<Snapshot>(await File.ReadAllTextAsync(file.Path, token));
                                if (!Current() || save == null || save.source != work.Source || save.game != storageId ||
                                    save.origin != origin || save.localStorage == null || save.localStorage.Values.Any(v => v == null)) throw new InvalidDataException();
                                var previous = await web.ExecuteScriptAsync("JSON.stringify(Object.entries(localStorage))");
                                if (!Current() || previous == "null") return;
                                var confirm = ParkKit.CreateDialog(root.XamlRoot, L.Tr("导入游戏存档"),
                                    new TextBlock { Text = file.Name, TextWrapping = TextWrapping.Wrap },
                                    primary: L.Tr("导入"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                                frame.Visibility = Visibility.Collapsed;
                                var decision = await confirm.ShowAsync();
                                frame.Visibility = Visibility.Visible;
                                if (decision != ContentDialogResult.Primary || !Current()) return;
                                var input = JsonSerializer.Serialize(JsonSerializer.Serialize(save.localStorage));
                                var ok = await web.ExecuteScriptAsync("(()=>{if(location.origin!==" + expected + ")return false;const old=Object.entries(localStorage);if(JSON.stringify(old)!==" + previous + ")return false;function put(a){localStorage.clear();for(const [k,v] of a)localStorage.setItem(k,v)}try{put(Object.entries(JSON.parse(" + input + ")));return true}catch{put(old);return false}})()");
                                if (!Current() || ok != "true") throw new InvalidDataException();
                                web.Reload();
                            }
                        }
                        catch { status.Text = L.Tr("游戏存档操作失败"); }
                        finally
                        {
                            saving = false;
                            bar.IsHitTestVisible = true;
                            frame.Visibility = Visibility.Visible;
                        }
                    }
                    var saves = new MenuFlyout();
                    var exportSave = new MenuFlyoutItem { Text = L.Tr("导出游戏存档（仅 localStorage）") };
                    var importSave = new MenuFlyoutItem { Text = L.Tr("导入游戏存档（仅 localStorage）") };
                    exportSave.Click += async (_, _) => await Save(false);
                    importSave.Click += async (_, _) => await Save(true);
                    saves.Items.Add(exportSave);
                    saves.Items.Add(importSave);
                    var manage = ParkKit.DropDownButton(L.Tr("游戏存档"), saves, "\uE74E");
                    SyncBack();
                    bar.Children.Add(ParkKit.ToolGroup(6, backButton, root.FullScreenTranslation(window), windowButton, fullScreen));
                    bar.Children.Add(ParkKit.ToolGroup(6, manage, toggle));
                    bar.Children.Add(title);
                    foreach (var button in keys)
                    {
                        if (button == arrows.Children[0]) bar.Children.Add(arrows);
                        else if (!arrows.Children.Contains(button)) bar.Children.Add(button);
                    }
                });
                active = false;
                bar.Children.Clear();
            }
            catch { if (!token.IsCancellationRequested) frame.Child = ParkKit.EmptyState("\uE783", L.Tr("游戏加载失败"), work.Title); }
            finally { clearControls?.Invoke(); }
        };
        return root;
    }
}
