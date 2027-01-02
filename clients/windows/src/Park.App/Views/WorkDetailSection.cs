using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Runtime;

namespace Park.App.Views;

internal static class WorkDetailSection
{
    internal static TextBlock Heading(string title) => new()
    {
        Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
    };

    internal static FluidCardGridPanel Cards(IReadOnlyList<WorkItem> works, SourceManifest? source,
        WorkNavigationCallbacks navigation, DiscoveryTitles titles)
    {
        var aspect = CoverLayoutHelper.ComputeBatchAspect(works, source?.Type, source?.Category);
        var grid = new FluidCardGridPanel { Aspect = aspect, HorizontalSpacing = 10, VerticalSpacing = 14 };
        AppendCards(grid, works, ShortVideoNavigation.ForList(grid, navigation, works), titles);
        return grid;
    }

    private static void AppendCards(FluidCardGridPanel grid, IReadOnlyList<WorkItem> works, WorkNavigationCallbacks navigation, DiscoveryTitles titles)
    {
        foreach (var work in works)
            grid.Children.Add(WorkCardBuilder.CreateCard(work, navigation, width: double.NaN, showSource: false, aspectRatio: grid.Aspect, bindTitle: titles.Bind));
    }

    internal static FrameworkElement Create(WorkDetail detail, SourceManifest? source, bool comments,
        WorkNavigationCallbacks navigation, ReviewSitePage review, Func<string, string, FrameworkElement> contentLink, DiscoveryTitles titles, JsonObject? parent = null)
    {
        var colors = ParkTheme.Current;
        var rows = new StackPanel { Spacing = 12 };
        var actions = new StackPanel { Spacing = 6 };

        void ShowProgress()
        {
            if (actions.Children.FirstOrDefault() is ProgressRing) return;
            // 翻页时保留“加载更多”的高度，避免替换为较小的进度环时页面缩短。
            if (!comments) actions.MinHeight = actions.ActualHeight;
            actions.Children.Clear();
            actions.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        }

        var contents = new StackPanel { Spacing = 8 };
        var sorting = new ComboBox { Header = L.Tr("排序"), Visibility = Visibility.Collapsed };
        int page = 1;
        JsonNode? cursor = null;
        bool loaded = false;
        bool buildingSorts = false;
        string sort = "default";
        var initial = comments ? Enumerable.Empty<string>() : detail.Related.Select(work => work.Id);
        var seen = new HashSet<string>(initial, StringComparer.Ordinal);
        CancellationTokenSource? pending = null;
        bool? interrupted = null;
        var inline = parent?["replies"] as JsonArray;
        bool remote = parent is null || (bool?)parent["repliesAvailable"] == true;
        Button? refreshButton = null;
        if (comments && remote)
        {
            refreshButton = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
            refreshButton.Visibility = Visibility.Collapsed;
            refreshButton.VerticalAlignment = VerticalAlignment.Bottom;
            var toolbar = new FlowWrapPanel { HorizontalSpacing = 12, VerticalSpacing = 6 };
            toolbar.Children.Add(sorting);
            toolbar.Children.Add(refreshButton);
            contents.Children.Add(toolbar);
        }
        contents.Children.Add(rows);
        contents.Children.Add(actions);
        var replyCount = parent?["replyCount"]?.ToString() ?? (remote ? null : inline?.Count.ToString());
        string heading = parent is null ? L.Tr(comments ? "评论" : "相关作品") :
            replyCount is null ? L.Tr("查看回复") :
            L.Tr("查看回复 · {count}", new Dictionary<string, object?> { ["count"] = replyCount });
        var recommendations = comments ? new List<WorkItem>() :
            detail.Related.Where(w => !AppHost.Instance.CurrentBlockEngine.IsBlocked(w)).ToList();
        FrameworkElement panel;
        if (comments)
        {
            var title = new TextBlock
            {
                Text = heading, FontSize = parent is null ? 18 : 14,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            };
            var header = new Grid { ColumnSpacing = 8 };
            if (parent is null)
            {
                header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                header.ColumnDefinitions.Add(new());
                header.Children.Add(new FontIcon { Glyph = "\uE8BD", FontSize = 18, Foreground = colors.Primary, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(title, 1);
            }
            header.Children.Add(title);
            var expander = new Expander
            {
                Header = header, Content = contents, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(parent is null ? 12 : 8), CornerRadius = new CornerRadius(parent is null ? 12 : 6),
            };
            AutomationProperties.SetName(expander, heading);
            panel = expander;
            expander.Expanding += (_, _) =>
            {
                if (interrupted.HasValue) { ResumeInterrupted(); return; }
                if (loaded) return;
                if (inline is not null && rows.Children.Count == 0)
                    foreach (var reply in inline.OfType<JsonObject>())
                        if (reply["id"]?.ToString() is { Length: > 0 } key && seen.Add(key))
                            rows.Children.Add(CommentWithReplies(reply));
                if (remote) _ = Load();
                else loaded = true;
            };
        }
        else
        {
            // 在占位首次测量时就计入加载指示器，避免 Loaded 后再撑高一行。
            ShowProgress();
            panel = new StackPanel { Spacing = 8, Children = { Heading(heading), contents } };
            if (recommendations.Count > 0) rows.Children.Add(Cards(recommendations, source, navigation, titles));
        }
        if (refreshButton != null) refreshButton.Click += (_, _) => _ = Load(true);
        sorting.SelectionChanged += (_, _) =>
        {
            if (buildingSorts || sorting.SelectedItem is not ComboBoxItem { Tag: string next } || next == sort) return;
            pending?.Cancel();
            pending = null;
            interrupted = null;
            sort = next;
            page = 1;
            cursor = null;
            loaded = false;
            seen.Clear();
            rows.Children.Clear();
            _ = Load();
        };
        panel.Unloaded += (_, _) => pending?.Cancel();
        panel.Loaded += (_, _) =>
        {
            if (!comments && !loaded && interrupted is null) _ = Load();
            else ResumeInterrupted();
        };
        return panel;

        void ResumeInterrupted()
        {
            if (interrupted is not bool refresh || pending is not null || !panel.IsLoaded || panel is Expander { IsExpanded: false }) return;
            interrupted = null;
            _ = Load(refresh);
        }

        FrameworkElement CommentWithReplies(JsonObject row)
        {
            var comment = Comment(row, source, contentLink, titles);
            if ((bool?)row["repliesAvailable"] == true || row["replies"] is JsonArray { Count: > 0 })
                comment.Children.Add(Create(detail, source, true, navigation, review, contentLink, titles, row));
            return new Border
            {
                Background = parent is null ? colors.Card : null,
                BorderBrush = parent is null ? colors.OutlineVariant : colors.Outline,
                BorderThickness = parent is null ? new Thickness(1) : new Thickness(2, 0, 0, 0),
                CornerRadius = new CornerRadius(parent is null ? 12 : 0),
                Padding = parent is null ? new Thickness(16, 12, 16, 12) : new Thickness(10, 0, 0, 0),
                Child = comment,
            };
        }

        async Task Load(bool refresh = false)
        {
            if (pending is not null) return;
            using var active = new CancellationTokenSource();
            pending = active;
            var firstRecommendations = !comments && !loaded;
            if (refreshButton != null) refreshButton.IsEnabled = false;
            ShowProgress();
            try
            {
                var requestedPage = refresh ? 1 : page;
                var result = await AppHost.Instance.Sources.ReadDetailSectionAsync(detail, comments, requestedPage, refresh ? null : cursor, active.Token, review, sort, (string?)parent?["id"]);
                active.Token.ThrowIfCancellationRequested();
                var replace = refresh || result.Reset;
                var ids = new HashSet<string>(replace ? Enumerable.Empty<string>() : seen, StringComparer.Ordinal);
                var incoming = new List<WorkItem>();
                var added = new List<UIElement>();
                var fresh = false;
                foreach (var row in result.Items)
                {
                    if (!ids.Add(row["id"]!.ToString())) continue;
                    fresh = true;
                    if (comments) added.Add(CommentWithReplies(row));
                    else
                    {
                        var work = WorkItem.FromJson(detail.Item.Source, row, source?.Type);
                        if (!AppHost.Instance.CurrentBlockEngine.IsBlocked(work)) incoming.Add(work);
                    }
                }
                var more = result.HasNext && (fresh || requestedPage == 1);
                var nextPage = checked(result.Page + 1);
                if (comments)
                {
                    if (replace) rows.Children.Clear();
                    foreach (var row in added) rows.Children.Add(row);
                }
                else
                {
                    if (replace)
                    {
                        rows.Children.Clear();
                        recommendations.Clear();
                    }
                    recommendations.AddRange(incoming);
                    if (rows.Children.FirstOrDefault() is FluidCardGridPanel grid)
                        AppendCards(grid, incoming, ShortVideoNavigation.ForList(grid, navigation, recommendations), titles);
                    else if (recommendations.Count > 0) rows.Children.Add(Cards(recommendations, source, navigation, titles));
                }
                if (result.Sorts is { Count: > 0 } options && parent is null)
                {
                    buildingSorts = true;
                    try
                    {
                        sorting.Items.Clear();
                        foreach (var option in options.OfType<JsonObject>())
                        {
                            if (option["value"]?.ToString() is not { Length: > 0 } value) continue;
                            var label = option["label"]?.ToString() ?? value;
                            sorting.Items.Add(new ComboBoxItem { Tag = value, Content = L.TranslatePlugin(source?.I18n, label) });
                        }
                        sorting.SelectedItem = sorting.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, sort));
                        sorting.Visibility = sorting.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                    finally { buildingSorts = false; }
                }
                seen = ids;
                cursor = result.Cursor;
                page = nextPage;
                loaded = true;
                actions.Children.Clear();
                if (more) actions.Children.Add(ParkKit.TonalButton(L.Tr("加载更多"), onClick: () => _ = Load()));
                else if (rows.Children.Count == 0)
                    actions.Children.Add(new TextBlock { Text = L.Tr(comments ? "暂无评论" : "暂无内容"), TextWrapping = TextWrapping.Wrap, Foreground = colors.OnSurfaceVariant });
                if (refreshButton != null) refreshButton.Visibility = Visibility.Visible;
            }
            catch (Exception) when (active.IsCancellationRequested)
            {
                if (ReferenceEquals(pending, active)) interrupted = refresh;
            }
            catch
            {
                actions.Children.Clear();
                actions.Children.Add(new TextBlock { Text = L.Tr("站点加载失败，请重试"), TextWrapping = TextWrapping.Wrap, Foreground = colors.Error });
                actions.Children.Add(ParkKit.TonalButton(L.Tr("重试"), "\uE72C", onClick: () => _ = Load(refresh)));
            }
            finally
            {
                if (ReferenceEquals(pending, active))
                {
                    actions.MinHeight = 0;
                    if (firstRecommendations && !active.IsCancellationRequested)
                        ScrollAnchoring.PreserveBottomForLayout(panel);
                    pending = null;
                    if (refreshButton != null) refreshButton.IsEnabled = true;
                    ResumeInterrupted();
                }
            }
        }
    }

    private static StackPanel Comment(JsonObject row, SourceManifest? source, Func<string, string, FrameworkElement> contentLink, DiscoveryTitles titles)
    {
        if (row["body"] is not JsonArray body) throw new FormatException();
        var view = new StackPanel { Spacing = 8 };
        var byline = new FlowWrapPanel { HorizontalSpacing = 10, VerticalSpacing = 2 };
        if (row["author"]?["name"]?.ToString() is { Length: > 0 } author)
            byline.Children.Add(new TextBlock { Text = author, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (row["date"]?.ToString() is { Length: > 0 } date)
            byline.Children.Add(new TextBlock { Text = date, FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap });
        if (byline.Children.Count > 0) view.Children.Add(byline);
        const int previewLength = 800;
        var content = new StackPanel { Spacing = 4 };
        view.Children.Add(content);
        if ((bool?)row["spoiler"] == true)
            content.Children.Add(ParkKit.TonalButton(L.Tr("显示剧透评论"), onClick: () => Render(false)));
        else Render(false);
        return view;

        async Task ShowImage(StackPanel frame, Image image, string address)
        {
            await WorkCardBuilder.LoadCoverIntoImageAsync(source, address, image);
            if (image.Source is null)
            {
                frame.Children.Clear();
                frame.Children.Add(contentLink(address, L.Tr("查看图片")));
            }
        }

        void Render(bool expanded)
        {
            content.Children.Clear();
            var remaining = expanded ? int.MaxValue : previewLength;
            foreach (var part in body.OfType<JsonObject>())
            {
                if (remaining <= 0) break;
                var text = (string?)part["text"];
                var address = (string?)part["url"];
                if ((string?)part["type"] == "image" && !string.IsNullOrEmpty(address))
                {
                    var image = new Image { MaxHeight = 460, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
                    var frame = new StackPanel();
                    frame.Children.Add(image);
                    content.Children.Add(frame);
                    _ = ShowImage(frame, image, address);
                }
                else if ((text ?? address) is { Length: > 0 } value)
                {
                    var length = Math.Min(remaining,value.Length);
                    if (length < value.Length && char.IsHighSurrogate(value[length - 1])) length--;
                    var preview = value[..length];
                    if ((string?)part["type"] == "link" && !string.IsNullOrEmpty(address))
                        content.Children.Add(contentLink(address, preview));
                    else
                    {
                        var block = new TextBlock { Text = preview, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                        if (!string.IsNullOrWhiteSpace(text)) titles.BindText(block);
                        content.Children.Add(block);
                    }
                }
                remaining -= text?.Length ?? 0;
            }
            if (body.OfType<JsonObject>().Sum(part => ((string?)part["text"])?.Length ?? 0) > previewLength)
                content.Children.Add(ParkKit.TonalButton(L.Tr(expanded ? "收起" : "展开全文"), onClick: () => Render(!expanded)));
        }
    }
}
