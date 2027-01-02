using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Library;
using Park.Native;
using Windows.Media.Core;

namespace Park.App.Views;

internal static class RecordingShelf
{
    private sealed record Part(uint Number, string Label);

    internal static Button Entry(MainWindow owner)
    {
        var button = ParkKit.TonalButton(L.Tr("录制分卷"), "\uE714", onClick: () =>
            owner.NavigatePrimary(() => CreatePage(owner)));
        AutomationProperties.SetName(button, L.Tr("录制分卷"));
        return button;
    }

    internal static string Duration(TimeSpan time) => $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";

    private static string Summary(RecordingRow row)
    {
        string stage = row.Unavailable ? "无法读取录制文件" : row.Status switch
        {
            "finished" => "录制已完成",
            "interrupted" => "录制已中断，已保存已有内容",
            "recording" => "正在录制",
            "stopping" => "正在结束录制",
            _ => "录制失败，已保存已有内容"
        };
        return string.Join(" · ", new[]
        {
            L.Tr(stage),
            row.Started,
            row.Source + " / " + row.Work,
            double.IsFinite(row.Seconds) && row.Seconds >= 0 && row.Seconds < TimeSpan.MaxValue.TotalSeconds
                ? Duration(TimeSpan.FromSeconds(row.Seconds)) : "",
            row.Bytes + " B"
        }.Where(v => v.Length > 0));
    }

    private static FrameworkElement CreatePage(MainWindow owner)
    {
        var page = new WorkspacePage();
        var c = ParkTheme.Current;
        var db = AppHost.Instance.Library.Database;
        var positions = new Dictionary<(string Id, uint Part), TimeSpan>();
        var history = AppSettings.Instance.BeginPlaybackHistory();
        string? selected = null;
        uint? lastPart = null;
        bool busy = false;
        CancellationTokenSource? lifetime = null;

        var rows = new ListView { SelectionMode = ListViewSelectionMode.Single };
        DiscoveryTitles.BindList<RecordingRow>(rows, recording => recording.Title);
        var parts = new ListView { DisplayMemberPath = nameof(Part.Label), SelectionMode = ListViewSelectionMode.Single };
        AutomationProperties.SetName(rows, L.Tr("下载与录制"));
        AutomationProperties.SetName(parts, L.Tr("录制分卷"));

        var metadata = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 13,
            Foreground = c.OnSurfaceVariant,
            TextWrapping = TextWrapping.Wrap,
        };
        var message = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            Foreground = c.OnSurfaceVariant,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        message.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            message.Visibility = string.IsNullOrWhiteSpace(message.Text) ? Visibility.Collapsed : Visibility.Visible);
        AutomationProperties.SetLiveSetting(message, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var playBtn = ParkKit.PrimaryButton(L.Tr("播放"), "\uE768");
        var refreshBtn = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        var stopBtn = ParkKit.TonalButton(L.Tr("停止录制"), "\uE71A");
        var deleteBtn = ParkKit.DangerButton(L.Tr("删除录制"), glyph: "\uE74D");
        var headerTools = new FlowWrapPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 6,
            Children = { playBtn, refreshBtn, stopBtn, deleteBtn },
        };

        var leftCard = new Border
        {
            Background = c.Card,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Child = rows,
        };
        var rightStack = new Grid { RowSpacing = 10 };
        rightStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightStack.Children.Add(ParkKit.SerifHeader(L.Tr("录制分卷"), 17));
        Grid.SetRow(metadata, 1);
        rightStack.Children.Add(metadata);
        Grid.SetRow(parts, 2);
        rightStack.Children.Add(parts);
        var rightCard = new Border
        {
            Background = c.Card,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Child = rightStack,
        };

        var split = new Grid { ColumnSpacing = 16, Visibility = Visibility.Collapsed };
        var leftCol = new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) };
        var rightCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        split.ColumnDefinitions.Add(leftCol);
        split.ColumnDefinitions.Add(rightCol);
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        split.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        split.Children.Add(leftCard);
        Grid.SetColumn(rightCard, 1);
        split.Children.Add(rightCard);

        var bodyGrid = new Grid { RowSpacing = 10, Padding = new Thickness(0, 0, 0, 24) };
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        bodyGrid.Children.Add(message);
        Grid.SetRow(split, 1);
        bodyGrid.Children.Add(split);
        var empty = ParkKit.EmptyState("\uE714", L.Tr("暂无录制"), L.Tr("在直播播放器中开始录制后，可在这里查看分卷。"));
        empty.Visibility = Visibility.Collapsed;
        Grid.SetRow(empty, 1);
        bodyGrid.Children.Add(empty);
        split.SizeChanged += (_, e) =>
        {
            var stacked = e.NewSize.Width < 720;
            split.ColumnSpacing = stacked ? 0 : 16;
            split.RowSpacing = stacked ? 12 : 0;
            leftCol.Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(1.4, GridUnitType.Star);
            rightCol.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(rightCard, stacked ? 1 : 0);
            Grid.SetColumn(rightCard, stacked ? 0 : 1);
            rightCard.MaxHeight = stacked ? 260 : double.PositiveInfinity;
        };

        page.SetContentBody(ParkKit.SerifHeader(L.Tr("录制分卷"), 26), headerTools, bodyGrid, maxWidth: 1120);

        void UpdateActions()
        {
            var row = rows.SelectedItem as RecordingRow;
            bool running = row != null && AppHost.Instance.LiveCaptures.IsActive(row.Id);
            playBtn.Visibility = deleteBtn.Visibility = rows.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            stopBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            stopBtn.IsEnabled = running && !busy && row?.Status != "stopping";
            parts.IsEnabled = !running && row?.CanPlay == true;
            playBtn.IsEnabled = !busy && parts.IsEnabled && parts.SelectedItem != null;
            deleteBtn.IsEnabled = !busy && !running && row?.CanDelete == true;
            refreshBtn.IsEnabled = !busy;
        }

        void Rebind()
        {
            var row = rows.SelectedItem as RecordingRow;
            metadata.Text = row == null ? "" : Summary(row);
            var options = (row?.Volumes ?? []).Select(i => new Part(i, $"{L.Tr("录制分卷")} {i + 1L}")).ToArray();
            parts.ItemsSource = options;
            parts.SelectedItem = row?.Id == selected && lastPart.HasValue
                ? options.FirstOrDefault(x => x.Number == lastPart)
                : options.FirstOrDefault();
            UpdateActions();
        }

        async Task ReloadAsync()
        {
            if (busy || lifetime is null) return;
            var ct = lifetime.Token;
            busy = true;
            UpdateActions();
            empty.Visibility = Visibility.Collapsed;
            message.Text = L.Tr("加载中…");
            try
            {
                var updated = await db.RecordingsAsync(ct);
                if (ct.IsCancellationRequested || !page.IsLoaded) return;
                selected = (rows.SelectedItem as RecordingRow)?.Id ?? selected;
                lastPart = (parts.SelectedItem as Part)?.Number ?? lastPart;
                rows.ItemsSource = updated;
                rows.SelectedItem = selected == null ? updated.FirstOrDefault() : updated.FirstOrDefault(r => r.Id == selected);
                if (rows.SelectedItem == null) Rebind();
                message.Text = "";
                split.Visibility = updated.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                empty.Visibility = updated.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch { if (!ct.IsCancellationRequested) message.Text = L.Tr("无法读取录制文件"); }
            finally
            {
                busy = false;
                if (!ct.IsCancellationRequested) UpdateActions();
            }
        }

        void OpenSelectedPlayer()
        {
            if (rows.SelectedItem is not RecordingRow target || parts.SelectedItem is not Part part || !target.CanPlay) return;
            selected = target.Id;
            lastPart = part.Number;
            var key = (target.Id, part.Number);
            var resume = AppSettings.Instance.MaySavePlayback(history) ? positions.GetValueOrDefault(key) : TimeSpan.Zero;
            owner.NavigatePrimary(() => CreatePlayerPage(owner, target, part.Number, resume, pos =>
            {
                if (AppSettings.Instance.MaySavePlayback(history)) positions[key] = pos;
            }), true, page);
        }

        rows.SelectionChanged += (_, _) => Rebind();
        parts.SelectionChanged += (_, _) => UpdateActions();
        parts.DoubleTapped += (_, _) => { if (playBtn.IsEnabled) OpenSelectedPlayer(); };
        playBtn.Click += (_, _) => OpenSelectedPlayer();
        refreshBtn.Click += (_, _) => _ = ReloadAsync();
        stopBtn.Click += async (_, _) =>
        {
            if (rows.SelectedItem is not RecordingRow target || !AppHost.Instance.LiveCaptures.IsActive(target.Id)) return;
            try { await AppHost.Instance.LiveCaptures.StopAsync(target.Id); await ReloadAsync(); }
            catch { message.Text = L.Tr("录制失败，已保存已有内容"); }
        };
        deleteBtn.Click += async (_, _) =>
        {
            if (rows.SelectedItem is not RecordingRow target || !target.CanDelete || AppHost.Instance.LiveCaptures.IsActive(target.Id) ||
                page.XamlRoot is not { } root || lifetime is null) return;
            var confirm = ParkKit.CreateDialog(root, L.Tr("删除录制"),
                target.Title + "\n" + L.Tr("删除这次录制及其全部文件？"),
                primary: L.Tr("删除"), close: L.Tr("取消"));
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || lifetime.IsCancellationRequested) return;
            try
            {
                await db.RemoveRecordingAsync(target, lifetime.Token);
                selected = null;
                lastPart = null;
                await ReloadAsync();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch { message.Text = L.Tr("删除失败，请重试"); }
        };
        page.Loaded += (_, _) => { lifetime = new CancellationTokenSource(); _ = ReloadAsync(); };
        page.Unloaded += (_, _) => { lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null; };
        return page;
    }

    private static FrameworkElement CreatePlayerPage(MainWindow owner, RecordingRow row, uint part, TimeSpan resume, Action<TimeSpan> onPosition)
    {
        var surface = new ReaderSurface { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var backBtn = ParkKit.TonalButton(L.Tr("返回"), "\uE72B", onClick: () => owner.GoBack());
        var title = new TextBlock
        {
            Text = $"{row.Title} · {L.Tr("录制分卷")} {part + 1L}",
            FontFamily = ParkTheme.SansFont,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ParkTheme.Current.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        DiscoveryTitles.Shared.BindText(title);
        var clockText = new TextBlock
        {
            FontFamily = ParkTheme.MonoFont,
            FontSize = 12.5,
            Foreground = ParkTheme.Current.OnSurfaceVariant,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var windowBtn = ParkKit.TonalButton(L.Tr("窗口内全屏"), "\uE922");
        var fullBtn = ParkKit.TonalButton(L.Tr("全屏"), "\uE740");
        surface.RefreshLabels = surface.BindDisplayModes(owner, windowBtn, fullBtn);

        var topBar = new Grid
        {
            Background = ParkTheme.Current.Surface,
            Padding = new Thickness(16, 10, 16, 10),
            ColumnSpacing = 12,
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.Children.Add(backBtn);
        Grid.SetColumn(title, 1);
        topBar.Children.Add(title);
        var rightTools = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, Children = { clockText, surface.FullScreenTranslation(owner), windowBtn, fullBtn } };
        Grid.SetColumn(rightTools, 2);
        topBar.Children.Add(rightTools);
        surface.Children.Add(topBar);

        var video = new MediaPlayerElement
        {
            AreTransportControlsEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            TransportControls = new MediaTransportControls { IsCompact = false },
        };
        var stage = new Grid { Children = { video } };
        var errorText = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        stage.Children.Add(errorText);
        Grid.SetRow(stage, 1);
        surface.Children.Add(stage);

        CancellationTokenSource? lifetime = null;
        VideoPlayback? route = null;
        DesktopAudio? audio = null;
        MediaSource? mediaSrc = null;
        DispatcherTimer? timer = null;
        bool failed = false;

        surface.Loaded += async (_, _) =>
        {
            lifetime = new CancellationTokenSource();
            var ct = lifetime.Token;
            try
            {
                var opened = await VideoPlayback.OpenRecordingAsync(AppPaths.DatabaseFile, row.Id, part, ct);
                if (ct.IsCancellationRequested || !surface.IsLoaded) { opened.Dispose(); return; }
                route = opened;
                audio = new DesktopAudio(video, owner);
                mediaSrc = MediaSource.CreateFromUri(route.Address);
                var queue = surface.DispatcherQueue;
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                timer.Tick += (_, _) =>
                {
                    if (audio is null || failed) return;
                    var s = audio.Player.PlaybackSession;
                    if (s.NaturalDuration.TotalSeconds > 0) clockText.Text = Duration(s.Position) + " / " + Duration(s.NaturalDuration);
                };
                audio.Player.MediaOpened += (_, _) => queue.TryEnqueue(() =>
                {
                    if (ct.IsCancellationRequested || audio is null) return;
                    var s = audio.Player.PlaybackSession;
                    if (s.CanSeek && resume > TimeSpan.Zero && resume < s.NaturalDuration - TimeSpan.FromSeconds(1))
                        s.Position = resume;
                    audio.Play();
                });
                audio.Player.MediaFailed += (_, _) => queue.TryEnqueue(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    failed = true;
                    errorText.Text = L.Tr("无法读取录制文件");
                    errorText.Visibility = Visibility.Visible;
                });
                audio.Player.Source = mediaSrc;
                timer.Start();
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch
            {
                failed = true;
                errorText.Text = L.Tr("无法读取录制文件");
                errorText.Visibility = Visibility.Visible;
            }
        };
        surface.Unloaded += (_, _) =>
        {
            lifetime?.Cancel();
            timer?.Stop();
            if (audio is not null)
            {
                if (!failed) onPosition(audio.Player.PlaybackSession.Position);
                audio.Player.Source = null;
                audio.Dispose();
                audio = null;
            }
            mediaSrc?.Dispose();
            mediaSrc = null;
            route?.Dispose();
            route = null;
            lifetime?.Dispose();
            lifetime = null;
        };
        return surface;
    }
}
