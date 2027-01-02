using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Park.Native.Bindings;

namespace Park.App.Views;

internal static class FavoriteUpdatesView
{
    private sealed record Row(ChapterKey Key, string Title, string Label, string Mark, string Date);

    internal static void Open(MainWindow window, string? category) =>
        window.NavigatePrimary(() => Create(window, category));

    private static FrameworkElement Create(MainWindow window, string? initial)
    {
        var app = AppHost.Instance;
        var library = app.Library;
        var page = new WorkspacePage();
        var grid = new Grid { RowSpacing = 12, Padding = new Thickness(0, 0, 0, 24) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var header = new StackPanel { Spacing = 8 };
        var choices = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        var categories = new ComboBox { Header = L.Tr("分类"), MinWidth = 148 };
        var refresh = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        var open = ParkKit.PrimaryButton(L.Tr("打开"), "\uE8A7");
        var download = ParkKit.TonalButton(L.Tr("下载"), "\uE896");
        refresh.VerticalAlignment = open.VerticalAlignment = download.VerticalAlignment = VerticalAlignment.Bottom;
        foreach (var action in new UIElement[] { categories, refresh, open, download }) choices.Children.Add(action);
        header.Children.Add(choices);
        var status = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            Foreground = ParkTheme.Current.OnSurfaceVariant,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        header.Children.Add(status);
        grid.Children.Add(header);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple };
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not Row row) return;
            args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            args.ItemContainer.ContentTemplate = null;
            var label = new TextBlock
            {
                Text = row.Mark + row.Label,
                FontFamily = ParkTheme.SansFont,
                Foreground = row.Mark.Length > 0 ? ParkTheme.Current.OnSurfaceVariant : ParkTheme.Current.OnSurface,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 6),
            };
            DiscoveryTitles.Shared.SetText(label, row.Label, row.Mark);
            args.ItemContainer.Content = new StackPanel
            {
                Children = { label, new TextBlock { Text = row.Date, FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant } },
            };
            args.Handled = true;
        };
        Grid.SetRow(list, 1);
        grid.Children.Add(list);
        var empty = ParkKit.EmptyState("\uE895", L.Tr("暂无更新"));
        empty.Visibility = Visibility.Collapsed;
        Grid.SetRow(empty, 1);
        grid.Children.Add(empty);
        page.SetContentBody(ParkKit.SerifHeader(L.Tr("书库更新"), 26), null, grid, maxWidth: 1080);
        CancellationTokenSource? lifetime = null;
        bool busy = false;
        void Update()
        {
            categories.IsEnabled = refresh.IsEnabled = list.IsEnabled = !busy;
            open.Visibility = download.Visibility = list.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            open.IsEnabled = !busy && list.SelectedItems.Count == 1;
            download.IsEnabled = !busy && list.SelectedItems.Count > 0;
        }
        async Task Run(Func<CancellationToken, Task> operation)
        {
            if (busy || lifetime == null) return;
            var token = lifetime.Token;
            busy = true;
            Update();
            status.Text = "";
            try { await operation(token); }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch { status.Text = L.Tr("操作失败，请重试"); }
            finally { busy = false; Update(); }
        }

        async Task Refresh(CancellationToken token)
        {
            empty.Visibility = Visibility.Collapsed;
            if (categories.Items.Count == 0)
            {
                var all = await library.GetCategoriesAsync(token);
                token.ThrowIfCancellationRequested();
                categories.Items.Add(new ComboBoxItem { Content = L.Tr("全部") });
                int index = 0;
                foreach (var group in all)
                {
                    categories.Items.Add(new ComboBoxItem { Content = group.Name, Tag = group.Id });
                    if (group.Name == initial) index = categories.Items.Count - 1;
                }
                categories.SelectedIndex = index;
            }
            var entries = await library.FavoriteUpdatesAsync((categories.SelectedItem as ComboBoxItem)?.Tag as long?, token);
            token.ThrowIfCancellationRequested();
            list.ItemsSource = entries.OfType<JsonObject>().Select(row =>
            {
                var key = new ChapterKey(row["source"]!.ToString(), row["id"]!.ToString(), row["chapter"]!.ToString());
                string title = row["label"]!.ToString();
                var when = DateTimeOffset.FromUnixTimeMilliseconds(row["fetched"]!.GetValue<long>()).ToLocalTime().ToString("g");
                var read = (bool?)row["read"] == true ? "✓ " : "";
                return new Row(key, title, $"{title} · {row["title"]}", read, when);
            }).ToArray();
            list.Visibility = entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        async Task OpenRowAsync(Row row, CancellationToken token)
        {
            var key = row.Key;
            var work = await library.StoredWorkAsync(key.Source, key.WorkId, token);
            var progress = await library.GetChapterProgressAsync(key.Source, key.WorkId, token);
            if (!window.OwnsActivePage(page) || token.IsCancellationRequested) return;
            var chapters = ChapterInfo.ReadDirectory(work.RawJson) ?? [new ChapterInfo(key.ChapterId, row.Title)];
            var detail = new WorkDetail(work, "", "", [], chapters, "", [], [], [], []);
            if (!detail.HasChapterConsumption) { window.OpenWork(work); return; }
            var saved = progress.GetValueOrDefault(key.ChapterId);
            WorkDestination.OpenConsumptionView(detail, key.ChapterId, row.Title,
                saved?.LastPage ?? 0, saved?.Position ?? 0, window);
        }
        categories.SelectionChanged += (_, _) => _ = Run(Refresh);
        refresh.Click += (_, _) => _ = Run(Refresh);
        list.SelectionChanged += (_, _) => Update();
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItems.SingleOrDefault() is Row row) _ = Run(token => OpenRowAsync(row, token));
        };
        open.Click += (_, _) => _ = Run(async token =>
        {
            if (list.SelectedItems.SingleOrDefault() is Row row) await OpenRowAsync(row, token);
        });
        download.Click += (_, _) => _ = Run(async token =>
        {
            var keys = list.SelectedItems.OfType<Row>().Select(row => row.Key).ToArray();
            var types = app.Sources.AllSources.Where(s => s.Enabled).ToDictionary(s => s.Key, s => s.Manifest.Type);
            var works = new List<(WorkItem Work, string[] Chapters)>();
            foreach (var group in keys.GroupBy(k => (k.Source, k.WorkId)))
            {
                if (!types.ContainsKey(group.Key.Source)) throw new InvalidDataException();
                var work = await library.StoredWorkAsync(group.Key.Source, group.Key.WorkId, token);
                works.Add((work, group.Select(k => k.ChapterId).ToArray()));
            }
            token.ThrowIfCancellationRequested();
            // Once committed, finish adopting every selected task even if this page is unloaded.
            await library.QueueUpdatesAsync(keys, types, CancellationToken.None);
            foreach (var (work, chapters) in works)
                await app.Downloads.AdoptFavoriteChaptersAsync(work, chapters, types[work.Source]);
            status.Text = L.Tr("已加入下载队列");
        });
        page.Loaded += (_, _) => { lifetime = new CancellationTokenSource(); _ = Run(Refresh); };
        page.Unloaded += (_, _) => { lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null; };
        return page;
    }
}
