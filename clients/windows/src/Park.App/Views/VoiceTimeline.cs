using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Native.Bindings;
using Windows.Media.Playback;
using System.Collections.Concurrent;

namespace Park.App.Views;

public sealed class VoiceTimeline
{
    readonly Dictionary<string, double> durations = new();
    readonly Dictionary<string, VoiceCue[]> subtitles = new();
    readonly Dictionary<string, string> choices = new();
    bool joined;
    bool autoplay = true;

    internal void Attach(Panel bar, Panel captionSlot, MediaPlayer player, WorkDetail detail, string id, Action<ChapterInfo, double, bool> jump, CancellationToken ct, bool offline, ChapterKey? bundle)
    {
        var colors = ParkTheme.Current;
        var tracks = (bundle != null ? detail.Chapters ?? [] : detail.EffectiveChapters).ToList();
        var index = tracks.FindIndex(ch => ch.Id == id);
        if (index < 0) return;
        var current = tracks[index];
        var captions = current.Subtitles.ToList();
        if (!offline && captions.Count == 0 && detail.Item.RawJson["voiceSubtitles"]?[id] is System.Text.Json.Nodes.JsonArray map)
            captions.AddRange(map.Select(x => x?.ToString()).OfType<string>().Select(x => (x, x)));
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 4, IsTextSelectionEnabled = true, Foreground = colors.OnSurface };
        var lineFrame = new Border
        {
            Background = colors.ContainerHigh,
            BorderBrush = colors.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 8, 14, 8),
            Visibility = Visibility.Collapsed,
            Child = line,
        };
        line.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            lineFrame.Visibility = string.IsNullOrEmpty(line.Text) ? Visibility.Collapsed : Visibility.Visible);
        var picker = new ComboBox { PlaceholderText = L.Tr("字幕"), MinWidth = 140, MaxWidth = 220, ItemsSource = captions.Select(ch => ch.Name).ToList() };
        var revision = 0;
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            var node = captions[picker.SelectedIndex].Id;
            var version = ++revision;
            choices[id] = node;
            DiscoveryTitles.Shared.Unbind(line);
            line.Text = L.Tr("加载中…");
            try
            {
                if (!subtitles.ContainsKey(node))
                {
                    var cues = offline ? await Task.Run(() =>
                    {
                        using var store = ProgressStore.OpenWindowsDatabase(Park.Core.Configuration.AppPaths.DatabaseFile);
                        return store.OfflineSubtitles(bundle ?? new ChapterKey(detail.Item.Source, detail.Item.Id, id), node);
                    }, ct) : await AppHost.Instance.Sources.NativeOperationAsync(detail.Item.Source,
                        (host, r) => host.VoiceSubtitles(detail.Item.Source, detail.Item.Id, node, r), ct);
                    if (ct.IsCancellationRequested) return;
                    subtitles[node] = cues.OrderBy(ch => ch.StartMs).ToArray();
                }
                if (version == revision) line.Text = subtitles[node].Length == 0 ? L.Tr("暂无字幕") : "";
            }
            catch { if (!ct.IsCancellationRequested && version == revision) line.Text = L.Tr("加载失败"); }
        };
        if (captions.Count > 0)
        {
            bar.Children.Add(picker);
            captionSlot.Children.Add(lineFrame);
            picker.SelectedIndex = Math.Max(0, captions.FindIndex(ch => ch.Id == choices.GetValueOrDefault(id)));
        }
        var merge = new CheckBox { Content = L.Tr("合并曲目时间轴与字幕"), IsChecked = joined, MinWidth = 0 };
        var slider = new SeekSlider { HorizontalAlignment = HorizontalAlignment.Stretch, Minimum = 0, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, L.Tr("整部播放位置"));
        var stamp = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, FontFamily = ParkTheme.MonoFont, FontSize = 12, Foreground = colors.OnSurfaceVariant };
        var cueMenu = new ComboBox { ItemTemplate = TranslatedChoice.Template, PlaceholderText = L.Tr("字幕时间轴"), MaxWidth = 280, Visibility = Visibility.Collapsed };
        var links = new List<(ChapterInfo Track, double Second)>();
        void RefreshCues()
        {
            links.Clear();
            var labels = new List<TranslatedChoice.CueLabel>();
            var elapsed = 0d;
            bool ready = tracks.All(t => durations.ContainsKey(t.Id));
            foreach (var t in tracks)
            {
                links.Add((t, 0)); labels.Add(new(t.Title, "", detail.Item.Source != "local" && bundle == null));
                if (choices.TryGetValue(t.Id, out var selected) && subtitles.TryGetValue(selected, out var lines))
                    foreach (var cue in lines)
                    {
                        var second = cue.StartMs / 1000d;
                        links.Add((t, second));
                        labels.Add(new(cue.Text, PlaybackClock.FormatTime(elapsed + second) + " · ", detail.Item.Source != "local"));
                    }
                if (ready) elapsed += durations[t.Id];
            }
            cueMenu.ItemsSource = labels;
        }
        cueMenu.DropDownOpened += (_, _) => RefreshCues();
        cueMenu.SelectionChanged += (_, _) =>
        {
            if (cueMenu.SelectedIndex < 0) return;
            var link = links[cueMenu.SelectedIndex];
            cueMenu.SelectedIndex = -1;
            jump(link.Track, link.Second, player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
        };
        var timeline = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        if (tracks.Count > 1)
        {
            var advance = new CheckBox { Content = L.Tr("自动连播"), IsChecked = autoplay, MinWidth = 0 };
            advance.Click += (_, _) => autoplay = advance.IsChecked == true;
            bar.Children.Add(advance);
            bar.Children.Add(merge);
            bar.Children.Add(cueMenu);
            timeline.Children.Add(stamp);
            timeline.Children.Add(slider);
            captionSlot.Children.Add(timeline);
        }
        merge.Click += (_, _) => { slider.CancelPreview(); joined = merge.IsChecked == true; };
        slider.Commit = seconds =>
        {
            if (!joined || ct.IsCancellationRequested) return;
            foreach (var track in tracks)
            {
                if (!durations.TryGetValue(track.Id, out var length)) return;
                if (seconds < length || track == tracks[^1]) { jump(track, seconds, player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused); return; }
                seconds -= length;
            }
        };
        var known = tracks.Count(t => durations.ContainsKey(t.Id));
        var prefix = tracks.Take(index).Sum(t => durations.GetValueOrDefault(t.Id));
        var total = tracks.Sum(t => durations.GetValueOrDefault(t.Id));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            if (ct.IsCancellationRequested) return;
            var session = player.PlaybackSession;
            var duration = session.NaturalDuration.TotalSeconds;
            if (duration > 0 && durations.GetValueOrDefault(id) != duration)
            {
                if (!durations.TryGetValue(id, out var old)) known++;
                durations[id] = duration;
                total += duration - old;
            }
            var seconds = session.Position.TotalSeconds;
            var combined = joined && known == tracks.Count;
            if (choices.TryGetValue(id, out var node) && subtitles.TryGetValue(node, out var cues) && cues.Length > 0)
            {
                var now = seconds * 1000;
                int low = 0, high = cues.Length;
                while (low < high)
                {
                    var mid = low + (high - low) / 2;
                    if (cues[mid].StartMs <= now) low = mid + 1;
                    else high = mid;
                }
                var cue = low == 0 ? null : cues[low - 1];
                var text = cue != null && (cue.EndMs == null || cue.EndMs > now) ? cue.Text : "";
                if (detail.Item.Source != "local") DiscoveryTitles.Shared.SetText(line, text);
                else line.Text = text;
            }
            cueMenu.Visibility = joined ? Visibility.Visible : Visibility.Collapsed;
            timeline.Visibility = joined ? Visibility.Visible : Visibility.Collapsed;
            slider.Visibility = combined ? Visibility.Visible : Visibility.Collapsed;
            if (!combined) { stamp.Text = joined ? $"{known} / {tracks.Count}" : ""; return; }
            slider.Sync(prefix + seconds, total);
            stamp.Text = $"{index + 1}/{tracks.Count}  ·  " + PlaybackClock.FormatTime(slider.Value) + " / " + PlaybackClock.FormatTime(slider.Maximum);
        };
        void Ended(MediaPlayer sender, object args) => bar.DispatcherQueue.TryEnqueue(() =>
        {
            if (autoplay && index + 1 < tracks.Count && !ct.IsCancellationRequested) jump(tracks[index + 1], 0, false);
        });
        player.MediaEnded += Ended;
        ct.Register(() => { timer.Stop(); player.MediaEnded -= Ended; });
        timer.Start();
    }

    sealed class MessagesSink : LiveChatOutput
    {
        public readonly ConcurrentQueue<ChatMessage> Queue = new();
        public void Connected() { }
        public void Messages(ChatMessage[] rows)
        {
            foreach (var row in rows)
            {
                Queue.Enqueue(row);
                while (Queue.Count > 100) Queue.TryDequeue(out _);
            }
        }
    }

    internal static void Chat(Panel bar, Border sidebar, WorkItem item, MainWindow window, CancellationToken token, Action<bool> onVisibilityChanged)
    {
        var colors = ParkTheme.Current;
        var toggle = ParkKit.TonalToggleButton(L.Tr("直播弹幕"), "\uE8BD");
        bar.Children.Add(toggle);
        var messages = new System.Collections.ObjectModel.ObservableCollection<ChatMessage>();
        var list = new ListView
        {
            ItemsSource = messages,
            SelectionMode = ListViewSelectionMode.None,
            Header = new TextBlock
            {
                Text = L.Tr("直播弹幕"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = colors.OnSurfaceVariant,
                Margin = new Thickness(0, 0, 0, 8),
            },
        };
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not ChatMessage row) return;
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
            DiscoveryTitles.Shared.SetText(message, row.Text, row.Author.Length == 0 ? "" : row.Author + " · ");
            args.ItemContainer.Content = message;
            args.Handled = true;
        };
        var status = new TextBlock
        {
            FontSize = 12,
            Foreground = colors.Error,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(list);
        Grid.SetRow(status, 1);
        panel.Children.Add(status);
        sidebar.Child = panel;
        CancellationTokenSource? active = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        MessagesSink? sink = null;
        timer.Tick += (_, _) =>
        {
            if (window.IsGated) { toggle.IsChecked = false; return; }
            if (sink == null) return;
            var added = false;
            while (sink.Queue.TryDequeue(out var line))
            {
                messages.Add(line);
                if (messages.Count > 200) messages.RemoveAt(0);
                added = true;
            }
            if (added && messages.Count > 0) list.ScrollIntoView(messages[^1]);
        };
        toggle.Unchecked += (_, _) =>
        {
            active?.Cancel();
            timer.Stop();
            status.Text = "";
            onVisibilityChanged(false);
        };
        toggle.Checked += async (_, _) =>
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            active = session;
            messages.Clear();
            status.Text = "";
            onVisibilityChanged(true);
            var output = sink = new MessagesSink();
            timer.Start();
            var failed = false;
            try
            {
                await AppHost.Instance.Sources.NativeOperationAsync(item.Source, (host, r) =>
                {
                    host.ListenLiveChat(item.Source, item.Id, r, output);
                    return true;
                }, session.Token);
            }
            catch { failed = !session.IsCancellationRequested; }
            if (active == session)
            {
                active = null; timer.Stop();
                if (failed) status.Text = L.Tr("加载失败");
                else toggle.IsChecked = false;
            }
        };
        token.Register(() => timer.Stop());
    }
}
