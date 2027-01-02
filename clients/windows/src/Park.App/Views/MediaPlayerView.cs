using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Windows.Media.Core;
using Windows.Storage.Streams;
using Windows.System;

namespace Park.App.Views;

internal static class MediaPlayerView
{
    private sealed class PlaybackVolumeSlider : Slider
    {
        // WinUI's Slider normally changes Value before the parent sees the wheel.
        protected override void OnPointerWheelChanged(PointerRoutedEventArgs e) => e.Handled = true;
    }

    internal static int ResumePosition(ChapterProgressSnapshot? progress) =>
        progress is null || progress.Duration > 0 && progress.Position >= progress.Duration - 1 ? 0 : progress.Position;

    // Only the playlist owns embedded replacement. A tab route must not retain
    // controls from the previous episode or the previous player's event handlers.
    internal static void Open(MainWindow window, WorkDetail detail, ChapterInfo episode, double position,
        bool offline = false, bool replace = false, AppSettings.PlaybackHistoryScope? scope = null,
        Action<FrameworkElement>? embedded = null, VoiceTimeline? timeline = null,
        (double Volume, bool Muted, double Rate)? preferences = null, bool clean = false, bool startPaused = false, ShortVideoQueue? workQueue = null,
        ShortVideoPreview? preview = null, bool autoplay = true, Park.Native.Bindings.ChapterKey? bundle = null, Action<string>? articleChanged = null)
    {
        FrameworkElement Create() => CreateMediaPlayerView(detail, episode.Id, episode.Title,
            position, window, offline, scope, embedded, timeline, preferences, clean, startPaused, workQueue, preview, autoplay, bundle, articleChanged);
        if (embedded is null) window.NavigatePrimary(Create, recordHistory: !replace);
        else { embedded(Create()); articleChanged?.Invoke(episode.Id); }
    }

    public static FrameworkElement CreateMediaPlayerView(
        WorkDetail detail,
        string episodeId,
        string episodeTitle,
        double startPositionSec,
        MainWindow hostWindow, bool offline = false, AppSettings.PlaybackHistoryScope? queueScope = null,
        Action<FrameworkElement>? replaceEpisode = null, VoiceTimeline? timeline=null,
        (double Volume, bool Muted, double Rate)? previousPlayback = null, bool videoOnly = false, bool startPaused = false, ShortVideoQueue? workQueue = null,
        ShortVideoPreview? preview = null, bool autoplay = true, Park.Native.Bindings.ChapterKey? bundle = null, Action<string>? articleChanged = null)
    {
        var playerWindow = hostWindow.AppWindow;
        var voice = bundle != null || detail.Item.MediaKind == "voice";
        if (voice) timeline ??= new();
        var c = ParkTheme.Current;
        var rootGrid = new ReaderSurface { ColumnSpacing = 18, Padding = new Thickness(20, 14, 20, 20), IsTabStop = true };
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });

        var stageCol = new Grid { RowSpacing = 12 };
        stageCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        stageCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stageCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var source = AppHost.Instance.Sources.GetSource(detail.Item.Source);
        var liveSource = offline ? null : source;
        var domain = source?.Manifest.Category ?? detail.Item.RawJson["contentDomain"]?.ToString();
        var articleVideos = detail.Item.MediaKind == "article" && detail.Chapters?.Count > 0;
        // Drama keeps an episode directory within each work. Clips use the work list itself.
        var clips = workQueue is { IsDrama: false } ? workQueue : null;
        var isShort = workQueue != null || articleVideos || domain is "shortvideo" or "aiDrama";
        var vertical = !voice && (workQueue != null || domain is "shortvideo" or "aiDrama");
        if (vertical && AppSettings.Instance.VerticalPlaybackMode == "ask")
            return VerticalPlayback.Prompt(() => CreateMediaPlayerView(detail, episodeId, episodeTitle,
                startPositionSec, hostWindow, offline, queueScope, replaceEpisode, timeline, previousPlayback,
                videoOnly, startPaused, workQueue, preview, autoplay, bundle, articleChanged));
        var immersive = vertical && AppSettings.Instance.VerticalPlaybackMode == "immersive";
        var isLive = liveSource?.Manifest.Category == "live" && liveSource.Manifest.Capabilities.Videos;
        var chapters = bundle != null || articleVideos ? detail.Chapters ?? [] : detail.EffectiveChapters;
        var episodeKind = chapters.FirstOrDefault(chapter => chapter.Id == episodeId)?.Kind;
        var isAudio = voice && episodeKind != "video";
        if (isAudio) stageCol.RowDefinitions[0].Height = GridLength.Auto;
        var playerElement = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            IsHitTestVisible = false,
            AutoPlay = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var audio = new DesktopAudio(playerElement, hostWindow);
        audio.CanPlay = () => hostWindow.OwnsActivePage(rootGrid) ||
            isAudio && AppSettings.Instance.VoiceBackgroundPlayback;
        var opened = false;
        Park.Native.VideoPlayback? playback = null;
        Park.Native.VideoPlayback.Route? pendingRoute = null;
        var changingLine = false;
        var choosingLine = false;
        var changingRecording = false;
        var historyScope = queueScope ?? AppSettings.Instance.BeginPlaybackHistory();
        var checkpoint = new PlaybackCheckpoint(
            (position, duration) => AppHost.Instance.Library.RecordPlaybackPositionAsync(
                detail.Item, episodeId, episodeTitle, position, duration, false, historyScope: historyScope, bundle: bundle),
            () => hostWindow.ShowToast(L.Tr("保存失败，请重试"), severity: InfoBarSeverity.Error));
        if (previousPlayback is { } prefs)
        {
            audio.Player.Volume = prefs.Volume;
            audio.Player.IsMuted = prefs.Muted;
        }
        double savedPlaybackRate = 1.0;
        uint? speedPointer = null;
        (double, bool, double) CapturePlayback() => (audio.Player.Volume, audio.Player.IsMuted,
            speedPointer == null ? audio.Player.PlaybackSession.PlaybackRate : savedPlaybackRate);
        Grid? portraitLayer = null;
        var playerSurface = new Grid
        {
            RequestedTheme = isAudio ? ElementTheme.Default : ElementTheme.Dark,
            Background = isAudio ? c.Card : new SolidColorBrush(Microsoft.UI.Colors.Black),
        };
        playerSurface.Children.Add(playerElement);
        Action<double>? layoutAudio = null;
        if (isAudio)
        {
            // Audio controls can gain a second row. Reserve their measured height
            // instead of covering the artwork with a fixed bottom inset.
            playerSurface.RowDefinitions.Add(new RowDefinition());
            playerSurface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRowSpan(playerElement, 2);
            var audioInfo = new Grid { Background = c.Card, ColumnSpacing = 18, Padding = new Thickness(20, 8, 20, 4) };
            audioInfo.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            audioInfo.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            audioInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            audioInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var artwork = new Grid
            {
                Width = 84, Height = 84, CornerRadius = new CornerRadius(8),
                Background = c.ContainerHigh, VerticalAlignment = VerticalAlignment.Center,
            };
            var fallback = new FontIcon { Glyph = "\uE8D6", FontSize = 36, Foreground = c.Primary };
            artwork.Children.Add(fallback);
            var hasCover = !offline && !string.IsNullOrEmpty(detail.Item.Cover);
            if (hasCover && detail.Item.Cover is { Length: > 0 } url)
            {
                var cover = new Image { Stretch = Stretch.UniformToFill };
                artwork.Children.Add(cover);
                WorkCardBuilder.BindCover(liveSource?.Manifest, url, cover, fallback, detail.Item.CoverBlurred, 480);
            }
            var titles = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var track = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(episodeTitle) ? detail.Item.Title : episodeTitle,
                FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = c.OnSurface,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2,
            };
            var album = new TextBlock
            {
                Text = detail.Item.Title, Foreground = c.OnSurfaceVariant,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
            };
            if (detail.Item.Source != "local" && bundle == null)
            {
                DiscoveryTitles.Shared.BindText(track);
                if (track.Text != album.Text) DiscoveryTitles.Shared.BindText(album);
            }
            titles.Children.Add(track);
            if (track.Text != album.Text) titles.Children.Add(album);
            layoutAudio = height =>
            {
                var stacked = height >= 400;
                Grid.SetColumn(titles, stacked ? 0 : 1);
                Grid.SetRow(titles, stacked ? 1 : 0);
                Grid.SetColumnSpan(titles, stacked ? 2 : 1);
                Grid.SetColumnSpan(artwork, stacked ? 2 : 1);
                artwork.Width = artwork.Height = stacked ? Math.Min(height - 242, hasCover ? 244 : 144)
                    : Math.Clamp(height - 156, 48, 84);
                fallback.FontSize = stacked ? 56 : 36;
                audioInfo.Padding = stacked ? new Thickness(32, 16, 32, 4) : new Thickness(20, 8, 20, 4);
                audioInfo.RowSpacing = stacked ? 16 : 0;
                track.FontSize = stacked ? 22 : 17;
                track.TextAlignment = album.TextAlignment = stacked ? TextAlignment.Center : TextAlignment.Start;
            };
            ToolTipService.SetToolTip(titles, episodeTitle == detail.Item.Title ? episodeTitle : $"{detail.Item.Title}\n{episodeTitle}");
            Grid.SetColumn(titles, 1);
            audioInfo.Children.Add(artwork);
            audioInfo.Children.Add(titles);
            playerSurface.Children.Add(audioInfo);
        }
        var playerScrim = new Border
        {
            Height = 156,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(142, 0, 0, 0), Offset = .58 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(235, 0, 0, 0), Offset = 1 },
                },
            },
        };
        if (!isAudio) playerSurface.Children.Add(playerScrim);
        var overlay = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Spacing = 4,
            Padding = new Thickness(16, 0, 16, 12),
            IsHitTestVisible = true,
        };
        var positionRow = new Grid { ColumnSpacing = 10 };
        positionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        positionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        positionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        positionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        positionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        positionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var lineLabel = new TextBlock { MaxWidth = 108, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 14, FontWeight = FontWeights.SemiBold };
        var lineButton = new DropDownButton
        {
            Content = lineLabel, Padding = new Thickness(10, 4, 8, 4), MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed
        };
        var seekSlider = new SeekSlider { Minimum = 0, Maximum = 1, StepFrequency = 1, MinHeight = 32, IsEnabled = false,
            Visibility = isLive ? Visibility.Collapsed : Visibility.Visible };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(seekSlider, L.Tr("播放位置"));
        var timeLabel = new TextBlock
        {
            Text = isLive ? L.Tr("直播") : "0:00",
            FlowDirection = FlowDirection.LeftToRight,
            FontFamily = ParkTheme.MonoFont,
            FontSize = 13,
            Foreground = isAudio ? c.OnSurfaceVariant : new SolidColorBrush(Microsoft.UI.Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(seekSlider, 0);
        Grid.SetColumn(timeLabel, isLive ? 0 : 1);
        positionRow.Children.Add(seekSlider);
        positionRow.Children.Add(timeLabel);
        Grid.SetColumn(lineButton, 2);
        positionRow.Children.Add(lineButton);
        static double NaturalWidth(UIElement element)
        {
            if (element.Visibility != Visibility.Visible) return 0;
            element.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return element.DesiredSize.Width;
        }
        (bool stack, bool separate)? positionLayout = null;
        void LayoutPosition()
        {
            var width = positionRow.ActualWidth;
            if (width <= 0) return;
            lineLabel.MaxWidth = width < 320 ? 66 : 108;
            var line = NaturalWidth(lineButton);
            var time = NaturalWidth(timeLabel);
            var required = time + (line > 0 ? line + positionRow.ColumnSpacing : 0);
            var narrow = !isLive && width - time - line - 2 * positionRow.ColumnSpacing < 120;
            var separate = line > 0 && width < required;
            if (positionLayout == (narrow, separate)) return;
            positionLayout = (narrow, separate);
            Grid.SetColumnSpan(seekSlider, narrow ? 3 : 1);
            Grid.SetRow(timeLabel, narrow ? 1 : 0);
            Grid.SetColumn(timeLabel, narrow || isLive ? 0 : 1);
            Grid.SetColumnSpan(timeLabel, separate ? 3 : narrow || isLive ? 2 : 1);
            Grid.SetRow(lineButton, (narrow ? 1 : 0) + (separate ? 1 : 0));
            Grid.SetColumn(lineButton, separate ? 0 : 2);
            Grid.SetColumnSpan(lineButton, separate ? 3 : 1);
            timeLabel.TextWrapping = separate || narrow ? TextWrapping.Wrap : TextWrapping.NoWrap;
        }
        bool positionPending = false;
        void QueuePosition()
        {
            if (positionPending) return;
            positionPending = positionRow.DispatcherQueue.TryEnqueue(() =>
            {
                positionPending = false;
                if (positionRow.IsLoaded) LayoutPosition();
            });
        }
        positionRow.Loaded += (_, _) => QueuePosition();
        positionRow.SizeChanged += (_, _) => QueuePosition();
        timeLabel.SizeChanged += (_, _) => QueuePosition();
        lineButton.SizeChanged += (_, _) => QueuePosition();
        overlay.Children.Add(positionRow);
        var actionRow = new Grid { ColumnSpacing = 4 };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = isAudio ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var leading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        var transport = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 6 };
        var secondary = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(transport, 1);
        Grid.SetColumn(secondary, 2);
        actionRow.Children.Add(leading);
        actionRow.Children.Add(transport);
        actionRow.Children.Add(secondary);
        static void NameControl(FrameworkElement control, string label)
        {
            ToolTipService.SetToolTip(control, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, label);
        }
        Button MediaIconButton(string glyph, string label, Action? action = null)
        {
            var button = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 19 },
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Width = 40, Height = 40,
            };
            NameControl(button, label);
            if (action != null) button.Click += (_, _) => action();
            return button;
        }
        // Keep the picture in the tree while an error or verification prompt is visible.
        // The prompt's own buttons still take precedence over navigation gestures.
        var prompt = new Border { HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        void TogglePlayback()
        {
            if (prompt.Child != null || changingLine && !opened) return;
            if (audio.Player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
            {
                audio.Player.Pause();
                SavePosition();
            }
            else audio.Play();
        }
        var adjustment = new AdjustmentHint();
        string VolumeLabel(int percent) =>
            L.Tr("音量 {percent}%", new Dictionary<string, object?> { ["percent"] = percent });
        void ShowVolume()
        {
            var player = audio.Player;
            adjustment.Show(player.IsMuted ? L.Tr("静音") : VolumeLabel((int)Math.Round(player.Volume * 100)));
        }
        void ToggleMute()
        {
            if (audio.Player.Volume == 0)
            {
                audio.Player.Volume = .5;
                audio.Player.IsMuted = false;
            }
            else audio.Player.IsMuted = !audio.Player.IsMuted;
            ShowVolume();
        }
        var playButton = MediaIconButton("\uE768", L.Tr("播放"), TogglePlayback);
        var windowButton = MediaIconButton("\uE922", L.Tr("窗口内全屏"));
        var fullButton = MediaIconButton("\uE740", L.Tr("全屏"));
        var backButton = MediaIconButton("\uE72B", L.Tr("返回"), hostWindow.GoBack);
        backButton.HorizontalAlignment = HorizontalAlignment.Left;
        backButton.VerticalAlignment = VerticalAlignment.Top;
        backButton.Margin = new Thickness(12);
        backButton.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(144, 0, 0, 0));
        backButton.Visibility = Visibility.Collapsed;
        backButton.RequestedTheme = ElementTheme.Dark;
        if (!isAudio) leading.Children.Add(playButton);

        // Keep the same focusable button across window changes. In compact layouts
        // it opens a single panel containing the mute command and a percentage slider.
        var compactVolumeLayout = false;
        var muteButton = MediaIconButton("\uE767", L.Tr("静音"), () => { if (!compactVolumeLayout) ToggleMute(); });
        leading.Children.Add(muteButton);
        var syncingVolume = false;
        Slider VolumeSlider(double width)
        {
            var slider = new PlaybackVolumeSlider
            {
                Minimum = 0, Maximum = 100, StepFrequency = 5, SmallChange = 5, LargeChange = 10,
                MinWidth = 0, Width = width, VerticalAlignment = VerticalAlignment.Center,
                FlowDirection = FlowDirection.LeftToRight,
            };
            NameControl(slider, L.Tr("音量"));
            slider.ValueChanged += (_, args) =>
            {
                if (syncingVolume) return;
                audio.Player.IsMuted = false;
                audio.Player.Volume = args.NewValue / 100;
                ShowVolume();
            };
            return slider;
        }
        var volumeSlider = VolumeSlider(110);
        leading.Children.Add(volumeSlider);
        var compactVolume = VolumeSlider(164);
        var compactMute = ParkKit.TonalButton(L.Tr("静音"));
        compactMute.HorizontalAlignment = HorizontalAlignment.Stretch;
        compactMute.Click += (_, _) => ToggleMute();
        var volumeFlyout = new Flyout
        {
            Content = new StackPanel { Spacing = 8, Children = { compactVolume, compactMute } },
        };
        var choosingVolume = false;
        volumeFlyout.Opening += (_, _) => choosingVolume = true;
        volumeFlyout.Closed += (_, _) =>
        {
            choosingVolume = false;
            ShowControls();
        };
        (int Percent, bool Muted, bool Compact)? lastVolume = null;
        void SyncVolume()
        {
            var muted = audio.Player.IsMuted || audio.Player.Volume == 0;
            var percent = muted ? 0 : (int)Math.Round(audio.Player.Volume * 100);
            if (lastVolume == (percent, muted, compactVolumeLayout)) return;
            lastVolume = (percent, muted, compactVolumeLayout);
            syncingVolume = true;
            compactVolume.Value = volumeSlider.Value = percent;
            syncingVolume = false;
            var label = VolumeLabel(percent);
            var command = L.Tr(muted ? "取消静音" : "静音");
            compactVolume.Header = label;
            ParkKit.SetTonalButtonLabel(compactMute, command);
            ((FontIcon)muteButton.Content).Glyph = muted ? "\uE74F" : "\uE767";
            NameControl(muteButton, compactVolumeLayout ? label : command);
        }
        SyncVolume();
        var skipButtons = new List<Button>(2);
        if (isAudio)
        {
            playButton.ClearValue(Control.BackgroundProperty);
            playButton.Style = ParkTheme.SharedStyle("ParkPrimaryButtonStyle");
            playButton.Width = playButton.Height = 48;
            playButton.MinWidth = 48;
            playButton.MinHeight = 48;
            playButton.CornerRadius = new CornerRadius(24);
            playButton.Padding = new Thickness(0);
            string SkipLabel(string key) => L.Tr(key, new Dictionary<string, object?> { ["seconds"] = 15 });
            foreach (var step in new[] { -15, 15 })
            {
                var label = SkipLabel(step < 0 ? "快退 {seconds} 秒" : "快进 {seconds} 秒");
                var skip = MediaIconButton("", label, () => Skip(step));
                skip.Content = new TextBlock
                {
                    Text = step < 0 ? "−15" : "+15",
                    FontSize = 14,
                    FlowDirection = FlowDirection.LeftToRight,
                };
                skip.IsEnabled = false;
                skipButtons.Add(skip);
                transport.Children.Add(skip);
                if (step < 0) transport.Children.Add(playButton);
            }
        }
        long lastInput = Environment.TickCount64;
        TextBlock? speedLabel = null;
        double displayedRate = 0;
        bool choosingRate = false, choosingMore = false;
        Button? speedButton = null;
        if (!isLive)
        {
            var speed = MediaIconButton("", L.Tr("播放速度"));
            speedButton = speed;
            speed.MinWidth = 52;
            speed.Width = double.NaN;
            speedLabel = new TextBlock
            {
                Text = "1×",
                FlowDirection = FlowDirection.LeftToRight,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = 14,
            };
            speed.Content = speedLabel;
            var rates = new MenuFlyout();
            rates.Opening += (_, _) => choosingRate = true;
            rates.Closed += (_, _) =>
            {
                choosingRate = false;
                ShowControls();
            };
            foreach (var rate in new[] { .5, .75, 1, 1.25, 1.5, 1.75, 2 })
            {
                var option = new RadioMenuFlyoutItem { Text = $"{rate:0.##}×" };
                option.Click += (_, _) => audio.Player.PlaybackSession.PlaybackRate = rate;
                rates.Opening += (_, _) => option.IsChecked = Math.Abs(audio.Player.PlaybackSession.PlaybackRate - rate) < .01;
                rates.Items.Add(option);
            }
            speed.Flyout = rates;
            secondary.Children.Add(speed);
        }
        actionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        actionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        playerSurface.SizeChanged += (_, e) =>
        {
            var inset = e.NewSize.Width < 300 ? 6 : 16;
            overlay.Padding = new Thickness(inset, 0, inset, 12);
        };
        overlay.Children.Add(actionRow);
        playerSurface.Children.Add(prompt);
        if (isAudio) Grid.SetRow(overlay, 1);
        playerSurface.Children.Add(overlay);
        playerSurface.Children.Add(adjustment);
        var videoFrame = new Border
        {
            Background = isAudio ? c.Card : new SolidColorBrush(Microsoft.UI.Colors.Black),
            BorderThickness = new Thickness(isAudio ? 1 : 0), BorderBrush = c.OutlineVariant,
            CornerRadius = new CornerRadius(12),
            Height = isAudio ? 300 : double.NaN,
            VerticalAlignment = isAudio ? VerticalAlignment.Top : VerticalAlignment.Stretch,
            Child = playerSurface,
        };
        stageCol.Children.Add(videoFrame);
        if (!isAudio) stageCol.Children.Add(backButton);

        seekSlider.Commit = value =>
        {
            if (!isLive && seekSlider.IsEnabled && audio.Player.PlaybackSession.CanSeek)
            {
                audio.Player.PlaybackSession.Position = TimeSpan.FromSeconds(value);
                SavePosition(target: value);
            }
        };
        var pictureClick = rootGrid.DispatcherQueue.CreateTimer();
        pictureClick.Interval = TimeSpan.FromMilliseconds(NativeWindowHelper.GetDoubleClickTime());
        pictureClick.IsRepeating = false;
        pictureClick.Tick += (_, _) =>
        {
            if (rootGrid.IsLoaded && hostWindow.OwnsActivePage(rootGrid) && OnPicture(playerSurface))
                TogglePlayback();
        };
        rootGrid.Unloaded += (_, _) => pictureClick.Stop();
        rootGrid.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => pictureClick.Stop()), true);
        bool pointerOverControls = false;
        void UpdateBackButton()
        {
            backButton.Visibility = hostWindow.ContentMode != MainWindow.DisplayMode.Normal && hostWindow.CanGoBack
                ? overlay.Visibility : Visibility.Collapsed;
        }
        void ShowControls()
        {
            lastInput = Environment.TickCount64;
            playerScrim.Visibility = overlay.Visibility = Visibility.Visible;
            UpdateBackButton();
        }
        overlay.PointerEntered += (_, _) => { pointerOverControls = true; ShowControls(); };
        overlay.PointerExited += (_, _) => pointerOverControls = false;
        backButton.PointerEntered += (_, _) => { pointerOverControls = true; ShowControls(); };
        backButton.PointerExited += (_, _) => pointerOverControls = false;
        overlay.GotFocus += (_, _) => ShowControls();
        playerSurface.PointerMoved += (_, _) => ShowControls();
        playerSurface.Tapped += (_, e) =>
        {
            ShowControls();
            if (!isAudio && prompt.Child == null && e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && OnPicture(e.OriginalSource))
                pictureClick.Start();
        };
        bool? wasPlaying = null;
        var playbackUiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        playbackUiTimer.Tick += (_, _) =>
        {
            if (!playerSurface.IsLoaded || playerElement.MediaPlayer == null) return;
            var session = audio.Player.PlaybackSession;
            var playing = session.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
            if (playing) SavePosition(periodic: true);
            else if (wasPlaying == true && session.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused) SavePosition();
            if (playing != wasPlaying)
            {
                wasPlaying = playing;
                ((FontIcon)playButton.Content).Glyph = playing ? "\uE769" : "\uE768";
                NameControl(playButton, L.Tr(playing ? "暂停" : "播放"));
                ShowControls();
            }
            if (!isLive)
            {
                var total = session.NaturalDuration.TotalSeconds;
                if (speedLabel != null && Math.Abs(displayedRate - session.PlaybackRate) > .001)
                {
                    displayedRate = session.PlaybackRate;
                    speedLabel.Text = $"{displayedRate:0.##}×";
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(speedLabel, speedLabel.Text);
                }
                seekSlider.IsEnabled = opened && session.CanSeek && total > 0;
                if (!seekSlider.IsEnabled) seekSlider.CancelPreview();
                foreach (var skip in skipButtons) skip.IsEnabled = seekSlider.IsEnabled;
                seekSlider.Sync(session.Position.TotalSeconds, total);
                var elapsed = PlaybackClock.FormatTime(seekSlider.Previewing ? seekSlider.Value : session.Position.TotalSeconds);
                timeLabel.Text = total > 0 ? $"{elapsed} / {PlaybackClock.FormatTime(total)}" : elapsed;
            }
            SyncVolume();
            if (!isAudio && playing && prompt.Child == null && !choosingMore && !choosingRate && !choosingVolume && !choosingLine && !changingLine && !pointerOverControls && !seekSlider.Previewing &&
                Environment.TickCount64 - lastInput > 2800 &&
                FocusManager.GetFocusedElement(rootGrid.XamlRoot) is not Control { FocusState: FocusState.Keyboard })
                backButton.Visibility = playerScrim.Visibility = overlay.Visibility = Visibility.Collapsed;
        };
        rootGrid.Loaded += (_, _) => playbackUiTimer.Start();
        rootGrid.Unloaded += (_, _) => playbackUiTimer.Stop();

        var controlsBar = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        var playingTitle = ParkKit.SerifHeader(clips != null ? detail.Item.Title : $"{detail.Item.Title} · {episodeTitle}", 18);
        if (detail.Item.Source != "local" && bundle == null) DiscoveryTitles.Shared.BindText(playingTitle);
        playingTitle.VerticalAlignment = VerticalAlignment.Center;
        playingTitle.Margin = new Thickness(0, 0, 12, 0);
        playingTitle.MaxLines = 2;
        playingTitle.TextWrapping = TextWrapping.Wrap;
        ToolTipService.SetToolTip(playingTitle, playingTitle.Text);
        playingTitle.TextTrimming = TextTrimming.CharacterEllipsis;

        var pipBtn = MediaIconButton("\uEE49", L.Tr("置顶画中画"), () => hostWindow.TogglePlayerOverlay(videoFrame));
        void SetPrompt(UIElement? content)
        {
            if (content != null) hostWindow.ExitPlayerOverlay(videoFrame);
            prompt.Child = content;
            pipBtn.IsEnabled = playButton.IsEnabled = content == null;
            if (content != null) pictureClick.Stop();
            ShowControls();
        }
        var theater = false;
        var episodes = clips != null ? clips.Items.Select(row => new ChapterInfo(row.Id, row.Title)).ToList()
            : detail.Item.MediaKind == "article" && clips == null && detail.Chapters == null
            ? new List<ChapterInfo> { new(episodeId, episodeTitle) }
            : chapters.ToList();
        // Native list virtualization keeps long queues cheap and keyboard navigable.
        var epSidebar = new ListView
        {
            ItemsSource = episodes,
            SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true,
            CornerRadius = new CornerRadius(10), Background = c.Card, Padding = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (detail.Item.Source != "local" && bundle == null)
            DiscoveryTitles.BindList<ChapterInfo>(epSidebar, item => item.Title);
        else epSidebar.DisplayMemberPath = nameof(ChapterInfo.Title);
        var clean = isShort && videoOnly;
        var captionSlot = new StackPanel { Spacing = 6 };
        bool liveChatOpen = false;
        Border? liveChatSidebar = null;
        var theaterBtn = MediaIconButton("\uE7F4", L.Tr("剧场宽屏"));
        var cleanBtn = ParkKit.TonalButton(L.Tr(clean ? "带信息" : "仅视频"));
        cleanBtn.VerticalAlignment = VerticalAlignment.Center;
        cleanBtn.Click += (_, _) =>
        {
            clean = !clean;
            ParkKit.SetTonalButtonLabel(cleanBtn, L.Tr(clean ? "带信息" : "仅视频"));
            ArrangeEpisodes();
        };
        theaterBtn.Click += (_, _) =>
        {
            theater = !theater;
            ArrangeEpisodes();
        };
        controlsBar.Children.Add(playingTitle);
        if (immersive) secondary.Children.Add(cleanBtn);
        else if (isShort) controlsBar.Children.Add(cleanBtn);
        if (!isAudio)
        {
            secondary.Children.Add(pipBtn);
            secondary.Children.Add(theaterBtn);
            secondary.Children.Add(rootGrid.FullScreenTranslation(hostWindow));
            secondary.Children.Add(windowButton);
            secondary.Children.Add(fullButton);
        }
        var more = MediaIconButton("\uE712", L.Tr("更多"));
        var overflow = new StackPanel { Spacing = 4, RequestedTheme = isAudio ? ElementTheme.Default : ElementTheme.Dark };
        var moreMenu = new Flyout { Content = overflow };
        more.Flyout = moreMenu;
        moreMenu.Opening += (_, _) => choosingMore = true;
        moreMenu.Closed += (_, _) => { choosingMore = false; ShowControls(); };
        var actions = secondary.Children.ToArray();
        more.Visibility = Visibility.Collapsed;
        secondary.Children.Add(more);
        void LabelOverflow()
        {
            var rateOnly = speedButton != null && more.Flyout == speedButton.Flyout;
            ParkKit.SetButtonGlyph(more, rateOnly ? "\uEC4A" : "\uE712");
            NameControl(more, L.Tr(rateOnly ? "播放速度" : "更多"));
        }
        static double GroupWidth(IEnumerable<UIElement> children, double gap)
        {
            double size = 0;
            foreach (var child in children)
                if (NaturalWidth(child) is > 0 and var width) size += width + (size > 0 ? gap : 0);
            return size;
        }
        void ArrangeActions()
        {
            var width = actionRow.ActualWidth;
            if (width <= 0) return;
            var left = GroupWidth(leading.Children.Where(child => child != volumeSlider), leading.Spacing);
            var middle = GroupWidth(transport.Children, transport.Spacing);
            var right = GroupWidth(actions, secondary.Spacing);
            var room = width - middle - 2 * actionRow.ColumnSpacing;
            var stack = isAudio ? room < 2 * Math.Max(left, right) : room < left + right;
            var available = (isAudio ? room / 2 : room - right) - left - leading.Spacing;
            var moved = new List<UIElement>();
            if (!isAudio && stack && right > width)
            {
                foreach (var candidate in new Button?[] { theaterBtn, pipBtn, speedButton, cleanBtn })
                {
                    if (candidate?.Visibility != Visibility.Visible || !actions.Contains(candidate)) continue;
                    moved.Add(candidate);
                    if (GroupWidth(actions.Except(moved), secondary.Spacing) + 40 + secondary.Spacing <= width) break;
                }
                // Only the wider text rate button saves space when replaced by a single icon.
                if (moved.Count == 1 && moved[0] != speedButton) moved.Clear();
            }
            if (!overflow.Children.SequenceEqual(moved))
            {
                if (choosingMore) moreMenu.Hide();
                if (choosingRate) speedButton?.Flyout?.Hide();
                foreach (var child in moved)
                    if (secondary.Children.Contains(child)) secondary.Children.Remove(child);
                overflow.Children.Clear();
                foreach (var child in moved) overflow.Children.Add(child);
                int index = 0;
                foreach (var child in actions.Except(moved))
                {
                    if (!secondary.Children.Contains(child)) secondary.Children.Insert(index, child);
                    index++;
                }
                more.Flyout = moved.Count == 1 ? speedButton!.Flyout : moreMenu;
                LabelOverflow();
                more.Visibility = moved.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            var compact = available < 56;
            compactVolumeLayout = compact;
            if (!compact && choosingVolume) volumeFlyout.Hide();
            muteButton.Flyout = compact ? volumeFlyout : null;
            if (compact && volumeSlider.FocusState == FocusState.Keyboard) muteButton.Focus(FocusState.Keyboard);
            volumeSlider.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            volumeSlider.Width = Math.Clamp(available, 56, 110);
            Grid.SetRow(leading, stack && isAudio ? 1 : 0);
            Grid.SetColumnSpan(leading, stack && !isAudio ? 3 : 1);
            Grid.SetColumn(transport, stack ? 0 : 1);
            Grid.SetColumnSpan(transport, stack ? 3 : 1);
            transport.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(secondary, stack ? 1 : 0);
            Grid.SetColumn(secondary, stack && !isAudio ? 0 : 2);
            Grid.SetColumnSpan(secondary, stack && !isAudio ? 3 : 1);
            SyncVolume();
        }
        bool arranging = false;
        void QueueArrangement()
        {
            if (arranging) return;
            arranging = actionRow.DispatcherQueue.TryEnqueue(() =>
            {
                arranging = false;
                if (actionRow.IsLoaded) ArrangeActions();
            });
        }
        actionRow.Loaded += (_, _) => QueueArrangement();
        actionRow.SizeChanged += (_, _) => QueueArrangement();
        foreach (var action in actions)
        {
            action.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => QueueArrangement());
            if (action is FrameworkElement item) item.SizeChanged += (_, _) => QueueArrangement();
        }
        Grid.SetRow(captionSlot, 1);
        stageCol.Children.Add(captionSlot);
        Grid.SetRow(controlsBar, 2);
        stageCol.Children.Add(controlsBar);
        rootGrid.Children.Add(stageCol);

        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var workIndex = workQueue?.Items.FindIndex(item => item.Uid == detail.Item.Uid) ?? -1;
        var currentId = clips == null ? episodeId : detail.Item.Id;
        var episodeIndex = episodes.FindIndex(item => item.Id == currentId);
        var switching = false;
        var upcoming = new Dictionary<int, ShortVideoPreview>();
        bool HasNext() => episodeIndex + 1 < episodes.Count || clips?.HasMore == true;
        bool CanAdvance() => !hostWindow.IsGated && hostWindow.IsActiveWindow && (clips?.AutoPlay ?? autoplay);
        async Task SelectEpisode(int index, bool auto = false, bool changeDrama = false, int direction = 0)
        {
            bool Active() => !token.IsCancellationRequested && hostWindow.OwnsActivePage(rootGrid)
                && (!auto || CanAdvance());
            var queue = changeDrama ? workQueue : clips;
            if (switching || index < 0 || index == (changeDrama ? workIndex : episodeIndex) || !Active()) return;
            if (queue == null && index >= episodes.Count) return;
            switching = true;
            try
            {
                var target = queue == null ? detail : await queue.AtAsync(index, token, direction);
                if (target == null || !Active()) return;
                if (queue != null) index = queue.Items.FindIndex(row => row.Uid == target.Item.Uid);
                var library = AppHost.Instance.Library;
                var progress = await library.GetChapterProgressAsync(target.Item.Source, target.Item.Id, token);
                var selected = queue == null ? episodes[index] : target.EffectiveChapters[0];
                if (changeDrama)
                {
                    var history = await library.GetWorkHistoryAsync(target.Item, token);
                    var resume = PlaybackResolver.Resolve(target, history, progress);
                    selected = target.EffectiveChapters.First(chapter => chapter.Id == resume.ChapterId);
                }
                if (!Active() || direction != 0 && queue != null &&
                    AppHost.Instance.CurrentBlockEngine.IsBlocked(target)) return;
                var saved = progress.GetValueOrDefault(selected.Id);
                var position = auto ? 0 : ResumePosition(saved);
                var paused = !auto && (opened ? audio.Player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused
                    : changingLine && startPaused);
                Open(hostWindow, target, selected, position, offline, true, historyScope, replaceEpisode, timeline,
                    CapturePlayback(), clean, startPaused: paused, workQueue: workQueue,
                    preview: changeDrama ? null : upcoming.GetValueOrDefault(index),
                    autoplay: autoplay, bundle: bundle, articleChanged: articleChanged);
            }
            catch (OperationCanceledException) when (!Active()) { }
            catch (Exception error)
            {
                Park.Core.Diagnostics.AppLog.Instance.Error(error, action: "videos");
                if (Active()) hostWindow.ShowToast(L.Tr("加载失败"), severity: InfoBarSeverity.Error);
            }
            finally { switching = false; }
        }
        if (clips != null)
        {
            var advance = new CheckBox { Content = L.Tr("自动连播"), IsChecked = clips.AutoPlay, MinWidth = 0 };
            audio.Player.IsLoopingEnabled = !clips.AutoPlay;
            advance.Click += (_, _) =>
            {
                clips.AutoPlay = advance.IsChecked == true;
                audio.Player.IsLoopingEnabled = !clips.AutoPlay;
            };
            controlsBar.Children.Add(advance);
            if (!immersive) controlsBar.Children.Add(ParkKit.TonalButton(L.Tr("详情"), onClick: () => hostWindow.OpenQueuedWork(detail.Item, clips)));
        }
        else if (!voice && !isLive && episodes.Count > 1)
        {
            var advance = new CheckBox { Content = L.Tr("自动连播"), IsChecked = autoplay, MinWidth = 0 };
            if (articleVideos) audio.Player.IsLoopingEnabled = !autoplay;
            advance.Click += (_, _) => {
                autoplay = advance.IsChecked == true;
                if (articleVideos) audio.Player.IsLoopingEnabled = !autoplay;
            };
            controlsBar.Children.Add(advance);
        }
        if (workQueue != null && workIndex >= 0)
        {
            if (workIndex > 0)
                controlsBar.Children.Add(ParkKit.TonalButton(L.Tr("上一条"), "\uE70E", onClick: () => MoveShort(-1)));
            if (workIndex + 1 < workQueue.Items.Count || workQueue.HasMore)
                controlsBar.Children.Add(ParkKit.TonalButton(L.Tr("下一条"), "\uE70D", onClick: () => MoveShort(1)));
        }
        if (immersive)
        {
            portraitLayer = VerticalPlayback.Layer(hostWindow, detail, episodeTitle, offline, source?.Manifest,
                workQueue?.IsDrama == true || domain == "aiDrama", episodes, episodeIndex, index => SelectEpisode(index),
                clips?.AutoPlay ?? autoplay, value =>
                {
                    if (clips != null) { clips.AutoPlay = value; audio.Player.IsLoopingEnabled = !value; }
                    else autoplay = value;
                });
            playerSurface.Children.Insert(playerSurface.Children.IndexOf(overlay), portraitLayer);
        }
        void LabelEpisodes()
        {
            var label = L.Tr(clips != null ? "播放列表" : voice ? "当前曲目" : "选集");
            epSidebar.Header = new TextBlock
            {
                Text = label, FontWeight = FontWeights.SemiBold, Foreground = c.OnSurfaceVariant,
                Margin = new Thickness(12, 8, 12, 6),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(epSidebar, label);
        }
        LabelEpisodes();
        epSidebar.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not ChapterInfo item) return;
            var current = item.Id == currentId;
            var row = args.ItemContainer;
            row.Background = current ? c.SecondaryContainer : null;
            row.Foreground = current ? c.OnSecondaryContainer : c.OnSurface;
            row.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            ToolTipService.SetToolTip(row, item.Title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, current ? L.Tr("正在播放") + " " + item.Title : item.Title);
        };
        epSidebar.ItemClick += async (_, args) =>
        {
            if (args.ClickedItem is ChapterInfo chapter) await SelectEpisode(episodes.IndexOf(chapter));
        };
        epSidebar.Loaded += (_, _) =>
        {
            if (episodeIndex >= 0) epSidebar.ScrollIntoView(episodes[episodeIndex]);
        };
        if (!voice && !isLive && episodeIndex >= 0 && HasNext())
            audio.Player.MediaEnded += (_, _) => rootGrid.DispatcherQueue.TryEnqueue(() => _ = SelectEpisode(episodeIndex + 1, auto: true, direction: 1));
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = isAudio ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void ArrangeEpisodes()
        {
            var slot = Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(rootGrid);
            var available = slot.Height > 0 ? slot.Height : rootGrid.ActualHeight;
            var narrow = (slot.Width > 0 ? slot.Width : rootGrid.ActualWidth) < 840;
            var full = !isAudio && hostWindow.ContentMode != MainWindow.DisplayMode.Normal;
            UpdateBackButton();
            var compact = playerWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay;
            windowButton.Visibility = fullButton.Visibility = compact || isAudio ? Visibility.Collapsed : Visibility.Visible;
            if (portraitLayer != null) portraitLayer.Visibility = clean || compact ? Visibility.Collapsed : Visibility.Visible;
            controlsBar.Visibility = captionSlot.Visibility = full || immersive ? Visibility.Collapsed : Visibility.Visible;
            rootGrid.Padding = full ? new Thickness(0) : new Thickness(20, 14, 20, 20);
            videoFrame.CornerRadius = new CornerRadius(full ? 0 : 12);
            stageCol.RowSpacing = full ? 0 : 12;
            var showChatSidebar = isLive && liveChatOpen && liveChatSidebar != null && !full && !clean;
            var hideEpisodes = immersive || full || clean || theater || isLive || episodes.Count < 2;
            var showSide = showChatSidebar || !hideEpisodes;
            playingTitle.Visibility = clean || isAudio ? Visibility.Collapsed : Visibility.Visible;
            theaterBtn.Visibility = immersive || compact || full || clean || isAudio || isLive || episodes.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
            pipBtn.Visibility = compact || full || clean || isAudio ? Visibility.Collapsed : Visibility.Visible;
            rootGrid.ColumnSpacing = narrow || !showSide ? 0 : 18;
            // Deriving an absolute column from ActualWidth feeds pixel rounding
            // back into the next measure pass at fractional display scales.
            var audioSplit = !narrow && showSide && isAudio;
            rootGrid.ColumnDefinitions[0].Width = new GridLength(audioSplit ? 3 : 1, GridUnitType.Star);
            rootGrid.ColumnDefinitions[1].MaxWidth = audioSplit ? 480 : double.PositiveInfinity;
            rootGrid.ColumnDefinitions[1].Width = audioSplit ? new GridLength(2, GridUnitType.Star)
                : new GridLength(narrow || !showSide ? 0 : showChatSidebar ? 320 : 280);
            if (liveChatSidebar != null)
            {
                Grid.SetRow(liveChatSidebar, narrow ? 1 : 0);
                Grid.SetColumn(liveChatSidebar, narrow ? 0 : 1);
                liveChatSidebar.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0);
                liveChatSidebar.MaxHeight = narrow ? available * .32 : Math.Max(0, available - 34);
                liveChatSidebar.Visibility = showChatSidebar ? Visibility.Visible : Visibility.Collapsed;
            }
            Grid.SetRow(epSidebar, narrow ? 1 : 0);
            Grid.SetColumn(epSidebar, narrow ? 0 : 1);
            if (isAudio)
            {
                // Let the episode list scroll inside the remaining height.
                var queueBelow = narrow && !hideEpisodes;
                rootGrid.RowDefinitions[0].Height = queueBelow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
                rootGrid.RowDefinitions[1].Height = queueBelow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
                videoFrame.Height = (!narrow || hideEpisodes) && available >= 620
                    ? Math.Clamp(available - 208, 400, 536)
                    : Math.Clamp(available * .38, 218, 296);
                layoutAudio?.Invoke(videoFrame.Height);
            }
            epSidebar.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0);
            epSidebar.MaxHeight = narrow && !isAudio ? available * .32 : double.PositiveInfinity;
            epSidebar.Visibility = hideEpisodes ? Visibility.Collapsed : Visibility.Visible;
        }
        rootGrid.SizeChanged += (_, _) => ArrangeEpisodes();
        playerSurface.Loaded += (_, _) => ArrangeEpisodes();
        rootGrid.Loaded += (_, _) => playerWindow.Changed += OnWindowChanged;
        void OnWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
        {
            if (args.DidPresenterChange && rootGrid.IsLoaded) ArrangeEpisodes();
        }
        rootGrid.Unloaded += (_, _) => playerWindow.Changed -= OnWindowChanged;
        var labelFullScreen = isAudio ? null : rootGrid.BindDisplayModes(hostWindow, windowButton, fullButton, () =>
        {
            ShowControls();
            ArrangeEpisodes();
        });
        rootGrid.RefreshLabels = () =>
        {
            lastVolume = null;
            SyncVolume();
            labelFullScreen?.Invoke();
            NameControl(backButton, L.Tr("返回"));
            NameControl(volumeSlider, L.Tr("音量"));
            NameControl(compactVolume, L.Tr("音量"));
            ParkKit.SetTonalButtonLabel(cleanBtn, L.Tr(clean ? "带信息" : "仅视频"));
            NameControl(pipBtn, L.Tr("置顶画中画"));
            NameControl(theaterBtn, L.Tr("剧场宽屏"));
            if (speedButton != null) NameControl(speedButton, L.Tr("播放速度"));
            LabelOverflow();
            RefreshLine();
            LabelEpisodes();
        };
        Grid.SetColumn(epSidebar, 1);
        rootGrid.Children.Add(epSidebar);

        void Skip(double seconds)
        {
            var session = audio.Player.PlaybackSession;
            if (!opened || isLive || !session.CanSeek || session.NaturalDuration <= TimeSpan.Zero) return;
            var target = Math.Clamp(session.Position.TotalSeconds + seconds, 0, session.NaturalDuration.TotalSeconds);
            session.Position = TimeSpan.FromSeconds(target);
            adjustment.Show($"{PlaybackClock.FormatTime(target)} / {PlaybackClock.FormatTime(session.NaturalDuration.TotalSeconds)}");
            SavePosition(target: target);
        }
        void MoveShort(int direction)
        {
            if (episodeIndex < 0 || !OnPicture(playerSurface) || seekSlider.Previewing || speedPointer != null ||
                choosingMore || choosingRate || choosingVolume || choosingLine) return;
            pictureClick.Stop();
            if (workQueue is { IsDrama: true } && workIndex >= 0)
                _ = SelectEpisode(workIndex + direction, changeDrama: true, direction: direction);
            else
                _ = SelectEpisode(episodeIndex + direction, direction: direction);
        }
        rootGrid.PreviewKeyDown += (_, e) =>
        {
            if (videoFrame.Child != playerSurface || hostWindow.HasVerification || !ReaderSurface.AcceptsShortcut(hostWindow, e)) return;
            var mp = audio.Player;
            pictureClick.Stop();
            ShowControls();
            bool first = !e.KeyStatus.WasKeyDown;
            if (prompt.Child != null && e.Key is not (VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.F)) return;
            switch (e.Key)
            {
                case VirtualKey.Left or VirtualKey.Right:
                    Skip(e.Key == VirtualKey.Right ? 10 : -10);
                    break;
                case VirtualKey.Space or VirtualKey.K:
                    if (!first) break;
                    TogglePlayback();
                    break;
                case VirtualKey.Up or VirtualKey.Down:
                    mp.IsMuted = false;
                    mp.Volume = Math.Clamp(mp.Volume + (e.Key == VirtualKey.Up ? .05 : -.05), 0, 1);
                    ShowVolume();
                    break;
                case VirtualKey.M:
                    if (first) ToggleMute();
                    break;
                case VirtualKey.PageUp or VirtualKey.PageDown when isShort && episodeIndex >= 0:
                    if (first) MoveShort(e.Key == VirtualKey.PageDown ? 1 : -1);
                    break;
                case VirtualKey.T when !isAudio && !isLive && episodes.Count > 1:
                    if (first) { theater = !theater; ArrangeEpisodes(); }
                    break;
                case VirtualKey.F when !isAudio:
                    if (first) hostWindow.ToggleContentMode(rootGrid, MainWindow.DisplayMode.FullScreen);
                    break;
                default: return;
            }
            e.Handled = true;
        };

        bool OnPicture(object source)
        {
            if (videoFrame.Child != playerSurface || !hostWindow.IsActiveWindow || hostWindow.HasVerification || !hostWindow.OwnsActivePage(rootGrid)) return false;
            for (var node = source as DependencyObject; node != null && node != videoFrame; node = VisualTreeHelper.GetParent(node))
                if (node == overlay || node == portraitLayer || node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or Slider or ComboBox or TextBox) return false;
            return true;
        }
        if (isShort)
        {
            videoFrame.PointerWheelChanged += (_, e) =>
            {
                if (e.KeyModifiers != VirtualKeyModifiers.None || !OnPicture(e.OriginalSource)) return;
                var properties = e.GetCurrentPoint(videoFrame).Properties;
                if (properties.IsHorizontalMouseWheel || properties.MouseWheelDelta == 0) return;
                e.Handled = true;
                var direction = hostWindow.ShortVideoWheel.Step(properties.MouseWheelDelta, Environment.TickCount64);
                if (direction != 0) MoveShort(direction);
            };
            VerticalSwipe.Attach(videoFrame, playerSurface, OnPicture, MoveShort);
        }
        videoFrame.DoubleTapped += (_, e) =>
        {
            pictureClick.Stop();
            if (!OnPicture(e.OriginalSource) || videoFrame.ActualWidth <= 0) return;
            if (e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
            {
                if (!isAudio) hostWindow.ToggleContentMode(rootGrid, MainWindow.DisplayMode.FullScreen);
                e.Handled = true;
                return;
            }
            var x = e.GetPosition(videoFrame).X / videoFrame.ActualWidth;
            if (x < .2 || x > .8) Skip((x < .2 ? -1 : 1) * AppSettings.Instance.VideoDoubleTapSeekSeconds);
            else TogglePlayback();
            e.Handled = true;
        };
        void EndTemporarySpeed()
        {
            if (speedPointer is null) return;
            speedPointer = null;
            adjustment.Hold(null);
            if (playerElement.MediaPlayer is { } mp) mp.PlaybackSession.PlaybackRate = savedPlaybackRate;
            videoFrame.ReleasePointerCaptures();
        }
        videoFrame.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (opened && !isLive && prompt.Child == null && OnPicture(e.OriginalSource) && speedPointer is null && e.GetCurrentPoint(videoFrame).Properties.IsRightButtonPressed &&
                playerElement.MediaPlayer is { } mp && mp.PlaybackSession.PlaybackState==Windows.Media.Playback.MediaPlaybackState.Playing &&
                videoFrame.CapturePointer(e.Pointer))
            {
                speedPointer = e.Pointer.PointerId;
                savedPlaybackRate = mp.PlaybackSession.PlaybackRate;
                mp.PlaybackSession.PlaybackRate = AppSettings.Instance.VideoLongPressSpeed;
                adjustment.Hold($"{mp.PlaybackSession.PlaybackRate:0.##}×");
                e.Handled = true;
            }
        }),true);
        void EndPointer(object sender, PointerRoutedEventArgs args)
        {
            if (args.Pointer.PointerId == speedPointer) EndTemporarySpeed();
        }
        videoFrame.AddHandler(UIElement.PointerReleasedEvent,new PointerEventHandler(EndPointer),true);
        videoFrame.PointerCaptureLost += EndPointer;
        videoFrame.PointerCanceled += EndPointer;

        if(timeline!=null){
            void Jump(ChapterInfo chapter,double pos,bool paused){
                if (!hostWindow.OwnsActivePage(rootGrid) || token.IsCancellationRequested) return;
                if(chapter.Id==episodeId){
                    if (audio.Player.PlaybackSession.CanSeek)
                    {
                        audio.Player.PlaybackSession.Position = TimeSpan.FromSeconds(pos);
                        SavePosition(target: pos);
                    }
                    return;
                }
                switching = true;
                try { Open(hostWindow, detail, chapter, pos, offline, true, queueScope, replaceEpisode, timeline, CapturePlayback(), startPaused: paused, bundle: bundle); }
                catch (Exception error)
                {
                    Park.Core.Diagnostics.AppLog.Instance.Error(error, action: "videos");
                    if (hostWindow.OwnsActivePage(rootGrid) && !hostWindow.IsGated)
                        hostWindow.ShowToast($"{L.Tr("加载失败")} · {chapter.Title}", severity: InfoBarSeverity.Error);
                }
                finally { switching = false; }
            }
            timeline.Attach(controlsBar, captionSlot, audio.Player, detail, episodeId, Jump, token, offline, bundle);
        }
        if (!isLive && detail.Item.MediaKind == "video" &&
            liveSource?.Manifest.RawManifest["capabilities"]?["danmaku"]?.GetValue<bool>() == true)
        {
            var clip = new RectangleGeometry();
            var canvas = new Canvas { IsHitTestVisible = false, Clip = clip };
            canvas.SizeChanged += (_, e) => clip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            playerSurface.Children.Insert(1, canvas);
            var motion = new Windows.UI.ViewManagement.UISettings();
            var lanes = new HashSet<int>();
            var toggle = ParkKit.TonalToggleButton(L.Tr("弹幕"), "\uE8BD");
            controlsBar.Children.Add(toggle);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            var lines = new List<(double Time, int Lane, string Text)>();
            var labels = new List<TextBlock>();
            CancellationTokenSource? current = null;
            void Stop()
            {
                timer.Stop();
                current?.Cancel();
                current?.Dispose();
                current = null;
                lines.Clear();
                canvas.Children.Clear();
                labels.Clear();
            }
            timer.Tick += (_, _) =>
            {
                var session = audio.Player.PlaybackSession;
                if (!hostWindow.IsActiveWindow || hostWindow.IsGated || !hostWindow.OwnsActivePage(rootGrid) ||
                    session.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Playing)
                {
                    timer.Stop();
                    return;
                }
                var now = session.Position.TotalSeconds;
                var width = canvas.ActualWidth;
                lanes.Clear();
                var animate = motion.AnimationsEnabled && AppSettings.Instance.ReaderAnimate;
                int lo = 0, hi = lines.Count;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (lines[mid].Time <= now - 6) lo = mid + 1; else hi = mid;
                }
                int shown = 0;
                int end = lo;
                while (end < lines.Count && lines[end].Time <= now) end++;
                for (int i = end - 1; i >= lo; i--)
                {
                    var row = lines[i];
                    if (row.Lane < 0 || 40 + row.Lane * 28 > canvas.ActualHeight - 90 ||
                        (!animate && !lanes.Add(row.Lane))) continue;
                    if (shown == labels.Count)
                    {
                        var label = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
                        labels.Add(label);
                        canvas.Children.Add(label);
                    }
                    var text = labels[shown++];
                    text.Visibility = Visibility.Visible;
                    DiscoveryTitles.Shared.SetText(text, row.Text);
                    Canvas.SetTop(text, 12 + 28 * row.Lane);
                    Canvas.SetLeft(text, animate ? width - (width + text.ActualWidth) * (now - row.Time) / 6 : 12);
                }
                for (; shown < labels.Count; shown++)
                {
                    if (labels[shown].Visibility == Visibility.Collapsed) continue;
                    DiscoveryTitles.Shared.Unbind(labels[shown]);
                    labels[shown].Visibility = Visibility.Collapsed;
                }
            };
            playbackUiTimer.Tick += (_, _) =>
            {
                if (timer.IsEnabled || !canvas.IsLoaded || lines.Count == 0 || !hostWindow.IsActiveWindow ||
                    hostWindow.IsGated || !hostWindow.OwnsActivePage(rootGrid) ||
                    audio.Player.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Playing) return;
                timer.Interval = TimeSpan.FromMilliseconds(motion.AnimationsEnabled && AppSettings.Instance.ReaderAnimate ? 33 : 250);
                timer.Start();
            };
            toggle.Click += async (_, _) =>
            {
                Stop();
                if (toggle.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } tb)
                    tb.Text = L.Tr("弹幕");
                if (toggle.IsChecked != true || token.IsCancellationRequested) return;
                current = CancellationTokenSource.CreateLinkedTokenSource(token);
                var ct = current.Token;
                try
                {
                    var rows = await AppHost.Instance.Sources.TimedMessagesAsync(detail.Item.Source, detail.Item.Id, episodeId, ct);
                    if (ct.IsCancellationRequested) return;
                    lines = rows;
                }
                catch (Exception) when (ct.IsCancellationRequested) { }
                catch (Exception)
                {
                    toggle.IsChecked = false;
                    if (toggle.Content is StackPanel sp2 && sp2.Children.OfType<TextBlock>().FirstOrDefault() is { } tb2)
                        tb2.Text = L.Tr("重试弹幕");
                }
            };
            canvas.Unloaded += (_, _) => { Stop(); toggle.IsChecked = false; };
        }
        if (isLive && liveSource?.Manifest.RawManifest["capabilities"]?["liveChat"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true)
        {
            liveChatSidebar = new Border
            {
                Background = c.Card,
                BorderBrush = c.OutlineVariant,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12),
                Visibility = Visibility.Collapsed,
            };
            Grid.SetColumn(liveChatSidebar, 1);
            rootGrid.Children.Add(liveChatSidebar);
            VoiceTimeline.Chat(controlsBar, liveChatSidebar, detail.Item, hostWindow, token, active =>
            {
                liveChatOpen = active;
                ArrangeEpisodes();
            });
        }
        if(isLive){
            var manager=AppHost.Instance.LiveCaptures;var button=ParkKit.TonalButton(L.Tr("开始录制"));var note=new TextBlock{VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
            controlsBar.Children.Add(button);controlsBar.Children.Add(note);
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};string? startedHere=null;
            void Refresh(){
                var mine=manager.FindRoom(detail.Item.Source,detail.Item.Id)!=null;
                if(startedHere!=null&&!mine&&manager.Failed(startedHere))note.Text=L.Tr("录制失败，已保存已有内容");
                ParkKit.SetTonalButtonLabel(button,L.Tr(mine?"停止录制":"开始录制"));button.IsEnabled=!changingRecording&&(mine||!changingLine&&opened&&playback?.OffersRecording==true);
            }
            timer.Tick+=(_,_)=>Refresh();rootGrid.Loaded+=(_,_)=>{Refresh();timer.Start();};rootGrid.Unloaded+=(_,_)=>timer.Stop();
            button.Click+=async(_,_)=>{
                if(changingRecording||token.IsCancellationRequested)return;
                changingRecording=true;Refresh();RefreshLine();
                try{
                    var job=manager.FindRoom(detail.Item.Source,detail.Item.Id);
                    if(job!=null){if(await manager.StopAsync(job))note.Text=L.Tr("录制已完成");}
                    else if(!changingLine && opened && playback is {} selected){
                        var line = selected.Choices[selected.Current.Choice];
                        startedHere=await manager.StartAsync(detail.Item.Source,detail.Item.Id,
                            ct=>selected.HasUnusedCaptureGrant?selected.CreateCaptureAsync(AppPaths.DatabaseFile,detail.Item.Title,AppSettings.Instance.DownloadDirectory,ct):
                                AppHost.Instance.Sources.RenewLiveCaptureAsync(detail.Item,line,AppSettings.Instance.DownloadDirectory,ct),token);
                        if(!token.IsCancellationRequested)note.Text=L.Tr("已开始录制，可在下载页管理");
                    }
                }catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch{if(!token.IsCancellationRequested)note.Text=L.Tr("录制失败，已保存已有内容");}
                finally{changingRecording=false;if(!token.IsCancellationRequested){Refresh();RefreshLine();}}
            };
        }
        static void Release(IDisposable route) =>
            Park.Core.Lifecycle.PendingDisposals.Instance.Add(Task.Run(route.Dispose));

        void RefreshLine()
        {
            if (playback is not { Choices.Length: > 1 } active)
            {
                choosingLine = false;
                lineButton.Visibility = Visibility.Collapsed;
                lineButton.Flyout = null;
            }
            else
            {
                var label = active.Choices[active.Current.Choice].Label;
                lineLabel.Text = label;
                NameControl(lineButton, L.Tr(isAudio ? "播放线路" : "线路与清晰度") + " · " + label);
                lineButton.IsEnabled = opened && !changingLine && !changingRecording;
                lineButton.Visibility = Visibility.Visible;
            }
            QueuePosition();
        }

        void BindLines(Park.Native.VideoPlayback active)
        {
            RefreshLine();
            if (active.Choices.Length < 2) return;
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                if (token.IsCancellationRequested || active != playback) return;
                choosingLine = true;
                for (int i = 0; i < menu.Items.Count; i++)
                    ((RadioMenuFlyoutItem)menu.Items[i]).IsChecked = i == active.Current.Choice;
            };
            menu.Closed += (_, _) => { choosingLine = false; ShowControls(); };
            for (int i = 0; i < active.Choices.Length; i++)
            {
                int choice = i;
                var option = new RadioMenuFlyoutItem { Text = active.Choices[i].Label };
                option.Click += async (_, _) => await SwitchLine(active, choice);
                menu.Items.Add(option);
            }
            lineButton.Flyout = menu;
        }

        void LineFailed()
        {
            if (hostWindow.OwnsActivePage(rootGrid))
                hostWindow.ShowToast(L.Tr("切换线路失败，已保留原线路"), severity: InfoBarSeverity.Warning);
        }

        async Task SwitchLine(Park.Native.VideoPlayback active, int choice)
        {
            bool Available() => !token.IsCancellationRequested && playback == active && opened &&
                !switching && hostWindow.OwnsActivePage(rootGrid);
            if (!Available() || changingLine || changingRecording || choice == active.Current.Choice) return;
            changingLine = true;
            RefreshLine();
            pictureClick.Stop();
            try
            {
                var next = await active.PrepareAsync(choice, token);
                if (!Available())
                {
                    Release(next);
                    return;
                }
                pendingRoute = next;
                // Snapshot at handoff, after any buffering, pause or seek during preparation.
                EndTemporarySpeed();
                seekSlider.CancelPreview();
                var session = audio.Player.PlaybackSession;
                startPaused = session.PlaybackState is not (Windows.Media.Playback.MediaPlaybackState.Playing
                    or Windows.Media.Playback.MediaPlaybackState.Buffering);
                previousPlayback = CapturePlayback();
                startPositionSec = isLive ? 0 : session.Position.TotalSeconds;
                SavePosition();
                var source = MediaSource.CreateFromUri(next.Address);
                opened = false;
                audio.Player.Source = source;
            }
            catch (Exception) when (token.IsCancellationRequested || playback != active) { }
            catch (Exception error)
            {
                Park.Core.Diagnostics.AppLog.Instance.Error(error, site: detail.Item.Source, action: "videos");
                if (pendingRoute is { } failed)
                {
                    pendingRoute = null;
                    Release(failed);
                    opened = true;
                }
                LineFailed();
            }
            finally
            {
                if (pendingRoute == null && !token.IsCancellationRequested && playback == active)
                {
                    changingLine = false;
                    RefreshLine();
                }
            }
        }

        void Opened(Windows.Media.Playback.MediaPlayer sender, object args) => rootGrid.DispatcherQueue.TryEnqueue(() =>
        {
            if (token.IsCancellationRequested || playback == null || sender.Source == null || opened) return;
            var resumingLine = changingLine;
            if (pendingRoute is { } ready)
            {
                pendingRoute = null;
                Release(playback.Commit(ready));
            }
            else if (changingLine) LineFailed();
            changingLine = false;
            opened = true;
            RefreshLine();
            if (!isLive && previousPlayback is { Rate: > 0 } prior)
                sender.PlaybackSession.PlaybackRate = prior.Rate;
            var duration = sender.PlaybackSession.NaturalDuration.TotalSeconds;
            if (!isLive && startPositionSec > 0 && sender.PlaybackSession.CanSeek &&
                (resumingLine || !(duration > 0 && startPositionSec >= duration - 1)))
                sender.PlaybackSession.Position = TimeSpan.FromSeconds(duration > 0 ? Math.Min(startPositionSec, duration) : startPositionSec);
            if (!startPaused && hostWindow.OwnsActivePage(rootGrid))
            {
                audio.Play();
                if (!resumingLine && isShort && !articleVideos && liveSource?.Manifest.Capabilities.Videos == true &&
                    episodeIndex >= 0 && AppSettings.Instance.MaySavePlayback(historyScope))
                    _ = PrepareNeighbors();
            }

            async Task PrepareNeighbors()
            {
                // Resolve serially. Never open another media element or register speculative history.
                foreach (var delta in new[] { 1, 2, -1 })
                {
                    if (token.IsCancellationRequested || !hostWindow.OwnsActivePage(rootGrid) || hostWindow.IsGated ||
                        !AppSettings.Instance.MaySavePlayback(historyScope)) return;
                    int index = episodeIndex + delta;
                    if (index < 0 || index >= episodes.Count || delta > AppSettings.Instance.ShortVideoAhead ||
                        -delta > AppSettings.Instance.ShortVideoBehind || upcoming.ContainsKey(index)) continue;
                    var target = clips == null ? detail : ShortVideoQueue.Detail(clips.Items[index]);
                    var chapter = clips == null ? episodes[index] : target.EffectiveChapters[0];
                    var route = new ShortVideoPreview();
                    upcoming[index] = route;
                    await route.PrepareAsync(target.Item, chapter.Id, token);
                }
            }
        });
        // Claim a matching preview before navigation unloads the previous page.
        var prepared = preview?.Take(detail.Item, episodeId);
        audio.Player.MediaOpened += Opened;
        var retryingOpen = false;
        void Failed(Windows.Media.Playback.MediaPlayer sender, Windows.Media.Playback.MediaPlayerFailedEventArgs args)
        {
            rootGrid.DispatcherQueue.TryEnqueue(async () =>
            {
                if (token.IsCancellationRequested || playback == null || prompt.Child != null || retryingOpen) return;
                // The native route can be valid even when Windows cannot decode it.
                // Never retry an already playing stream or a failed rollback here.
                var active = playback;
                if (!opened && (!changingLine || pendingRoute != null) &&
                    active.NextAfterFailure(pendingRoute ?? active.Current, changingLine, token) is { } retry)
                {
                    retryingOpen = true;
                    try
                    {
                        var next = await retry;
                        if (token.IsCancellationRequested || active != playback)
                        {
                            Release(next);
                            return;
                        }
                        if (pendingRoute != null) Release(pendingRoute);
                        pendingRoute = next;
                        sender.Source = MediaSource.CreateFromUri(next.Address);
                        return;
                    }
                    catch (Exception) when (token.IsCancellationRequested) { return; }
                    catch (Exception error)
                    {
                        Park.Core.Diagnostics.AppLog.Instance.Error(error, site: detail.Item.Source, action: "videos");
                    }
                    finally { retryingOpen = false; }
                }
                if (changingLine && pendingRoute is { } failed)
                {
                    pendingRoute = null;
                    Release(failed);
                    // One rollback only. If the old stream also expired, show the usual retry.
                    try
                    {
                        sender.Source = MediaSource.CreateFromUri(playback.Address);
                        return;
                    }
                    catch (Exception error)
                    {
                        Park.Core.Diagnostics.AppLog.Instance.Error(error, site: detail.Item.Source, action: "videos");
                    }
                }
                if (pendingRoute != null)
                {
                    Release(pendingRoute);
                    pendingRoute = null;
                }
                changingLine = false;
                EndTemporarySpeed();
                seekSlider.CancelPreview();
                var elapsed = sender.PlaybackSession.Position.TotalSeconds;
                if (opened && !isLive && elapsed > 0)
                {
                    startPositionSec = elapsed;
                    SavePosition();
                }
                opened = false;
                sender.Source = null;
                var failedSession = playback;
                playback = null;
                RefreshLine();
                Release(failedSession);
                ShowFailure();
            });
        }
        audio.Player.MediaFailed += Failed;
        void SavePosition(bool periodic = false, double? target = null)
        {
            if (isLive || !opened || playerElement.MediaPlayer is not { } mp ||
                !AppSettings.Instance.MaySavePlayback(historyScope)) return;
            var session = mp.PlaybackSession;
            checkpoint.Sample((int)(target ?? session.Position.TotalSeconds),
                (int)session.NaturalDuration.TotalSeconds, periodic);
        }
        void PlaybackWindowActivity(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) return;
            EndTemporarySpeed();
            seekSlider.CancelPreview();
            SavePosition();
        }
        void PlaybackTabChanged()
        {
            if (hostWindow.OwnsActivePage(rootGrid)) return;
            if (changingLine && !opened) startPaused = true;
            seekSlider.CancelPreview();
            EndTemporarySpeed();
            if (!isAudio || !AppSettings.Instance.VoiceBackgroundPlayback)
            {
                if (audio.Active) DesktopAudio.Pause();
                else audio.Player.Pause();
            }
            SavePosition();
        }
        rootGrid.Loaded += (_, _) =>
        {
            hostWindow.Activated += PlaybackWindowActivity;
            hostWindow.ActiveTabChanged += PlaybackTabChanged;
        };
        rootGrid.Unloaded += (_, _) =>
        {
            hostWindow.ExitPlayerOverlay(videoFrame);
            cancellation.Cancel();
            hostWindow.Activated -= PlaybackWindowActivity;
            hostWindow.ActiveTabChanged -= PlaybackTabChanged;
            audio.Player.MediaOpened -= Opened;
            audio.Player.MediaFailed -= Failed;
            lineButton.Flyout = null;
            if (pendingRoute != null)
            {
                Release(pendingRoute);
                pendingRoute = null;
            }
            EndTemporarySpeed();
            SavePosition();
            if (bundle == null && isAudio && opened && audio.Active && playback != null &&
                !switching && !hostWindow.IsGated && AppSettings.Instance.VoiceBackgroundPlayback &&
                audio.Player.PlaybackSession.PlaybackState is Windows.Media.Playback.MediaPlaybackState.Playing
                    or Windows.Media.Playback.MediaPlaybackState.Buffering)
            {
                audio.CanPlay = null;
                hostWindow.VoiceBar.Adopt(audio, playback, detail.Item, episodeId, episodeTitle, historyScope);
                playback = null;
                return;
            }
            audio.Dispose();
            // Revoking a native playback session can wait for outstanding network work.
            if (playback is { } old)
            {
                playback = null;
                Park.Core.Lifecycle.PendingDisposals.Instance.Add(Task.Run(old.Dispose));
            }
        };

        Task StartPlayer(SiteVerification? resume = null) => Task.Run(async () =>
        {
            try
            {
                Park.Native.VideoPlayback session;
                if (Interlocked.Exchange(ref prepared, null) is { } ready)
                    session = ready;
                else if (bundle != null)
                    session = await Park.Native.VideoPlayback.OpenBundleAsync(AppPaths.DatabaseFile, bundle, episodeId, token);
                else if (offline)
                    session = await Park.Native.VideoPlayback.OpenOfflineAsync(AppPaths.DatabaseFile,
                        new Park.Native.Bindings.ChapterKey(detail.Item.Source, detail.Item.Id, episodeId), token);
                else
                {
                    var sources = AppHost.Instance.Sources;
                    var key = detail.Item.Source;
                    var script = sources.GetSource(key)?.ScriptSha256 ?? throw new InvalidOperationException();
                    var result = await sources.OpenPlayerAsync(key, detail.Item.Id, episodeId, token, resume);
                    if (result.Web is { } web)
                    {
                        if (!rootGrid.DispatcherQueue.TryEnqueue(async () =>
                        {
                            if (token.IsCancellationRequested) { web.Dispose(); return; }
                            if (hostWindow.OwnsActivePage(rootGrid))
                            {
                                hostWindow.ExitPlayerOverlay(videoFrame);
                                await WebVideoView.ShowAsync(hostWindow, videoFrame, web, key, script, token);
                                if (token.IsCancellationRequested) return;
                                videoFrame.Child = playerSurface;
                            }
                            else web.Dispose();
                            var retry = ParkKit.PrimaryButton(L.Tr("重试"));
                            retry.HorizontalAlignment = HorizontalAlignment.Center;
                            retry.VerticalAlignment = VerticalAlignment.Center;
                            retry.Click += (_, _) =>
                            {
                                if (token.IsCancellationRequested || hostWindow.IsGated) return;
                                SetPrompt(null);
                                _ = StartPlayer();
                            };
                            SetPrompt(retry);
                        })) web.Dispose();
                        return;
                    }
                    session = result.Native!;
                }
                if (!rootGrid.DispatcherQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested)
                    {
                        Park.Core.Lifecycle.PendingDisposals.Instance.Add(Task.Run(session.Dispose));
                        return;
                    }
                    playback = session;
                    BindLines(session);
                    audio.Player.Source = MediaSource.CreateFromUri(session.Address);
                    if (hostWindow.OwnsActivePage(rootGrid)) rootGrid.Focus(FocusState.Programmatic);
                })) session.Dispose();
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Park.Core.Diagnostics.AppLog.Instance.Error(ex, site: detail.Item.Source, action: "videos");
                rootGrid.DispatcherQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested) return;
                    if (VerificationView.Action(ex, verified =>
                    {
                        SetPrompt(null);
                        return StartPlayer(verified);
                    }) is { } verify)
                    {
                        verify.HorizontalAlignment = HorizontalAlignment.Center;
                        verify.VerticalAlignment = VerticalAlignment.Center;
                        SetPrompt(verify);
                    }
                    else ShowFailure();
                });
            }
        });

        void ShowFailure()
        {
            var retry = ParkKit.PrimaryButton(L.Tr("重试"), "\uE72C", () =>
            {
                if (token.IsCancellationRequested || hostWindow.IsGated) return;
                SetPrompt(null);
                _ = StartPlayer();
            });
            var failure = new StackPanel
            {
                Spacing = 12, Padding = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            failure.Children.Add(new TextBlock
            {
                Text = L.Tr(offline ? "离线文件不可用，请检查存储位置后重试" : "加载失败"),
                Foreground = isAudio ? c.OnSurface : new SolidColorBrush(Microsoft.UI.Colors.White),
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            });
            retry.HorizontalAlignment = HorizontalAlignment.Center;
            failure.Children.Add(retry);
            SetPrompt(failure);
        }

        _ = StartPlayer();
        return rootGrid;
    }
}
