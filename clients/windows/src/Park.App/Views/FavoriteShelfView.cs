using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Park.Native.Bindings;

namespace Park.App.Views;

internal sealed class FavoriteShelfView(bool showHistory = false, HistoryDomainScope? historyScope = null)
{
    private enum HistoryFocus { None, Selection, Filter, Previous, Next }
    private bool history = showHistory;
    private readonly Stack<HistoryEntry> historyPages = new();
    private string historyKeyword = "";
    private string? historySource;
    private string keyword = "";
    private string? category;
    private int revision;
    private static AppSettings Settings => AppSettings.Instance;

    internal FrameworkElement Create(WorkNavigationCallbacks navigation, MainWindow window)
    {
        var page = new WorkspacePage();
        var layout = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 0, 36) };
        var scroll = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stage = new Grid();
        stage.RowDefinitions.Add(new() { Height = GridLength.Auto });
        stage.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var c = ParkTheme.Current;
        var selectionBar = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        var selectionSurface = new Border
        {
            Background = c.Card,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 10),
            Child = selectionBar,
            Visibility = Visibility.Collapsed,
        };
        var selectionHost = new ScrollViewer
        {
            Content = selectionSurface, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        stage.SizeChanged += (_, _) => selectionHost.MaxHeight = Math.Max(72, stage.ActualHeight * 0.45);
        stage.Children.Add(selectionHost);
        Grid.SetRow(scroll, 1);
        stage.Children.Add(scroll);
        Action? updateSelection = null;
        var inlineSearch = new TextBox
        {
            PlaceholderText = history ? L.Tr("搜索历史") : L.Tr("搜索书架"),
            MinWidth = 210,
            MaxWidth = 320,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(inlineSearch, inlineSearch.PlaceholderText);
        var inlineCategory = new ComboBox { MinWidth = 132, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(inlineCategory, L.Tr("分类"));
        var inlineSort = new ComboBox { MinWidth = 124, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(inlineSort, L.Tr("排序"));
        var sortGroup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var direction = ParkKit.CompactIconButton("\uE74A", L.Tr("升序"));
        sortGroup.Children.Add(inlineSort);
        sortGroup.Children.Add(direction);
        var inlineSource = new ComboBox { MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(inlineSource, L.Tr("站点"));
        var inlineUnread = new CheckBox { Content = L.Tr("有未读"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        var inlineDownloaded = new CheckBox { Content = L.Tr("已下载"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        bool syncingInline = false;
        bool composing = false;
        var sortKeys = new[] { "added", "title", "read", "updated" };
        var sortTitles = new[] { "添加时间", "标题", "最近阅读", "最近更新" };
        foreach (var title in sortTitles) inlineSort.Items.Add(L.Tr(title));
        var filterStrip = new FlowWrapPanel
        {
            HorizontalSpacing = 8, VerticalSpacing = 8, Visibility = Visibility.Collapsed,
            Children = { inlineSearch, inlineSource, inlineCategory, sortGroup, inlineUnread, inlineDownloaded },
        };
        // Keep the search box in the visual tree across async result updates.
        void ShowFilters(bool hasSources = false)
        {
            inlineSource.Visibility = history && hasSources ? Visibility.Visible : Visibility.Collapsed;
            inlineCategory.Visibility = sortGroup.Visibility = inlineUnread.Visibility = inlineDownloaded.Visibility =
                history ? Visibility.Collapsed : Visibility.Visible;
            filterStrip.Visibility = Visibility.Visible;
        }
        Button ViewSwitch(bool grid, Action<bool> setGrid)
        {
            var button = ParkKit.TonalButton(L.Tr(grid ? "列表" : "网格"), grid ? "\uE8FD" : "\uF0E2",
                onClick: () => { setGrid(!grid); _ = Refresh(); });
            var label = L.Tr(grid ? "切换为列表" : "切换为网格");
            ToolTipService.SetToolTip(button, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
            return button;
        }

        var toolbar = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        var footerBar = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var status = new TextBlock { FontFamily = ParkTheme.SansFont, TextWrapping = TextWrapping.Wrap, Foreground = c.OnSurfaceVariant };
        status.Visibility = Visibility.Collapsed;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var body = new StackPanel { Spacing = 12 };
        var reviewHost = new Grid();
        var recentHost = new Grid();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var historySelection = new Dictionary<string, HistoryEntry>(StringComparer.Ordinal);
        var targets = new List<WorkItem>();
        var selecting = false;
        var editing = false;
        IReadOnlyList<string> shelfSources = [];
        var library = AppHost.Instance.Library;

        var tabs = new FlowWrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4, VerticalAlignment = VerticalAlignment.Center };

        var headerTools = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var translations = DiscoveryTitles.Shared;
        var manageCatsBtn = ParkKit.TonalButton(L.Tr("管理分类"), "\uE8EC");
        var playlistsBtn = ParkKit.TonalButton(L.Tr("播放列表"), "\uE8FD", onClick: () => window.NavigatePrimary(() => AuthorPlaylistViews.Shelf(window), true, page));
        var siteFavsBtn = ParkKit.TonalButton(L.Tr("原站收藏"), "\uE774", onClick: () => window.NavigatePrimary(() => SiteShelf(navigation), true, page));
        var hasSiteFavs = AppHost.Instance.Sources.AllSources.Any(site => site.Enabled &&
            site.Manifest.RawManifest["capabilities"]?["favorites"]?.GetValue<bool>() == true);
        siteFavsBtn.Visibility = hasSiteFavs ? Visibility.Visible : Visibility.Collapsed;
        var shortcuts = ParkKit.TonalButton(L.Tr("更多"), "\uE712");
        var destinations = new MenuFlyout();
        var categories = new MenuFlyoutItem { Text = L.Tr("管理分类") };
        destinations.Items.Add(categories);
        destinations.Items.Add(new MenuFlyoutSeparator());
        void Destination(string title, Func<FrameworkElement> create)
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += (_, _) => window.NavigatePrimary(create, true, page);
            destinations.Items.Add(item);
        }
        Destination(L.Tr("角色卡与世界书"), () => TavernCatalogView.Create(window));
        Destination(L.Tr("播放列表"), () => AuthorPlaylistViews.Shelf(window));
        if (hasSiteFavs) Destination(L.Tr("原站收藏"), () => SiteShelf(navigation));
        shortcuts.Flyout = destinations;
        headerTools.Children.Add(manageCatsBtn);
        headerTools.Children.Add(playlistsBtn);
        headerTools.Children.Add(siteFavsBtn);
        headerTools.Children.Add(shortcuts);
        shortcuts.Visibility = Visibility.Collapsed;

        async Task ManageCategoriesAsync()
        {
            if (editing) return;
            editing = true;
            try { await CategoryManagerDialog.ShowAsync(layout.XamlRoot, library); await Refresh(); }
            catch { status.Text = L.Tr("加载失败"); }
            finally { editing = false; }
        }
        categories.Click += async (_, _) => await ManageCategoriesAsync();
        manageCatsBtn.Click += async (_, _) => await ManageCategoriesAsync();

        void SyncHeaderOverflow(double width)
        {
            var compact = width > 0 && width < 760 * CoverLayoutHelper.TextScaleFactor();
            var showFavActions = !history && !selecting;
            manageCatsBtn.Visibility = playlistsBtn.Visibility = showFavActions && !compact ? Visibility.Visible : Visibility.Collapsed;
            siteFavsBtn.Visibility = showFavActions && hasSiteFavs && !compact ? Visibility.Visible : Visibility.Collapsed;
            shortcuts.Visibility = showFavActions && compact ? Visibility.Visible : Visibility.Collapsed;
        }
        page.SizeChanged += (_, e) => SyncHeaderOverflow(e.NewSize.Width);

        layout.Children.Add(filterStrip);
        layout.Children.Add(toolbar);
        layout.Children.Add(status);
        layout.Children.Add(recentHost);
        layout.Children.Add(reviewHost);
        layout.Children.Add(body);
        layout.Children.Add(footerBar);

        page.SetContentBody(tabs, headerTools, stage, wheelBody: () => scroll);
        filterStrip.SizeChanged += (_, e) => inlineSearch.MinWidth = Math.Min(210, e.NewSize.Width);
        bool compositionHistory = history;
        void ApplyQuery()
        {
            if (syncingInline || editing || composing || !SectionLifecycle.IsActive(page)) return;
            var text = inlineSearch.Text.Trim();
            if (history)
            {
                if (historyKeyword == text) return;
                historyKeyword = text;
                historyPages.Clear();
                historySelection.Clear();
                _ = Refresh();
            }
            else
            {
                if (keyword == text) return;
                keyword = text;
                _ = Refresh();
            }
        }
        inlineSearch.TextCompositionStarted += (_, _) =>
        {
            composing = true;
            compositionHistory = history;
        };
        inlineSearch.TextCompositionEnded += (_, _) =>
        {
            composing = false;
            if (history == compositionHistory) ApplyQuery();
            else inlineSearch.Text = history ? historyKeyword : keyword;
        };
        inlineSearch.TextChanged += (_, _) => ApplyQuery();
        inlineCategory.SelectionChanged += (_, _) =>
        {
            if (syncingInline || editing || history) return;
            var next = inlineCategory.SelectedIndex <= 0 ? null : inlineCategory.SelectedItem as string;
            if (category == next) return;
            category = next;
            _ = Refresh();
        };
        direction.Click += (_, _) =>
        {
            Settings.LibrarySortAsc = !Settings.LibrarySortAsc;
            _ = Refresh();
        };
        inlineSort.SelectionChanged += (_, _) =>
        {
            if (syncingInline || editing || history || inlineSort.SelectedIndex < 0) return;
            var next = sortKeys[inlineSort.SelectedIndex];
            if (Settings.LibrarySort == next) return;
            Settings.LibrarySort = next;
            _ = Refresh();
        };
        inlineSource.SelectionChanged += (_, _) =>
        {
            if (syncingInline || editing || !history) return;
            var next = (inlineSource.SelectedItem as ComboBoxItem)?.Tag as string;
            if (historySource == next) return;
            historySource = next;
            historyPages.Clear();
            historySelection.Clear();
            _ = Refresh();
        };
        inlineUnread.Click += (_, _) =>
        {
            if (syncingInline || editing || history) return;
            Settings.LibraryFilterUnread = inlineUnread.IsChecked == true;
            _ = Refresh();
        };
        inlineDownloaded.Click += (_, _) =>
        {
            if (syncingInline || editing || history) return;
            Settings.LibraryFilterDownloaded = inlineDownloaded.IsChecked == true;
            _ = Refresh();
        };

        page.KeyDown += (_, e) =>
        {
            if (selecting && !editing && e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                EndSelection();
            }
        };
        page.Tag = new MainWindow.LocalSearchPage(
            () => inlineSearch.Focus(FocusState.Keyboard),
            () => !selecting && !editing && filterStrip.Visibility == Visibility.Visible);
        long lastLibraryVersion = -1;
        long lastDownloadsVersion = -1;
        string? lastStateKey = null;
        bool active = false;
        string CurrentStateKey() => $"{history}|{Settings.LibraryGrid}|{Settings.HistoryGrid}|{Settings.LibrarySort}|{Settings.LibrarySortAsc}|{Settings.LibraryFilterUnread}|{Settings.LibraryFilterDownloaded}|{Settings.LibraryFilterKind}|{Settings.GridColumns}|{Settings.BadgeUnread}|{Settings.BadgeDownloaded}|{Settings.BadgeSource}|{Settings.Incognito}|{string.Join(',', Settings.LibraryFilterSources)}";
        void OnLibraryChanged(LibraryCollection collection)
        {
            if (editing || selecting || !active) return;
            if ((history && collection == LibraryCollection.History) || (!history && collection != LibraryCollection.History))
                page.DispatcherQueue.TryEnqueue(() => { if (active && page.IsLoaded && !editing && !selecting) _ = Refresh(); });
        }
        void Activate()
        {
            if (active || !page.IsLoaded) return;
            active = true;
            library.CollectionChanged += OnLibraryChanged;
            var libVer = library.Version;
            var dlVer = AppHost.Instance.Downloads.Version;
            var stateKey = CurrentStateKey();
            if (lastLibraryVersion != libVer || lastDownloadsVersion != dlVer || lastStateKey != stateKey)
            {
                lastLibraryVersion = libVer;
                lastDownloadsVersion = dlVer;
                lastStateKey = stateKey;
                _ = Refresh();
            }
        }
        void Deactivate()
        {
            if (!active) return;
            active = false;
            library.CollectionChanged -= OnLibraryChanged;
        }
        page.Loaded += (_, _) => { if (SectionLifecycle.IsActive(page)) Activate(); };
        page.Unloaded += (_, _) => Deactivate();
        SectionLifecycle.OnActivated(page, Activate);
        SectionLifecycle.OnDeactivated(page, Deactivate);
        return page;

        async Task CheckUpdates()
        {
            if (editing) return;
            editing = true;
            var requestedCategory = category;
            var host = AppHost.Instance;
            using var pending = new CancellationTokenSource();
            void Leave(object sender, RoutedEventArgs args) => pending.Cancel();
            layout.Unloaded += Leave;
            try
            {
                long? id = requestedCategory is null ? null :
                    (await library.GetCategoriesAsync(pending.Token)).Single(group => group.Name == requestedCategory).Id;
                status.Text = L.Tr("正在检查书库更新");
                Task<bool> Review(SiteVerification url, CancellationToken ct) => SiteReview.ShowAsync(reviewHost, window, url, ct);
                var result = await host.LibraryUpdates.CheckAsync(id, Review, pending.Token);
                if (result == null) { status.Text = L.Tr("正在检查书库更新"); return; }
                var (updated, chapters, failures) = result.Value;
                if (category != requestedCategory || history || pending.IsCancellationRequested) return;
                await Refresh();
                if (category != requestedCategory || history || pending.IsCancellationRequested) return;
                string failed = failures == 0 ? "" : L.Tr("（{value0} 部检查失败）", new Dictionary<string, object?> { ["value0"] = failures });
                status.Text = chapters == 0 ? L.Tr("没有新章节{value0}", new Dictionary<string, object?> { ["value0"] = failed }) :
                    L.Tr("{value0} 部作品有 {value1} 个新章节", new Dictionary<string, object?> { ["value0"] = updated, ["value1"] = chapters }) +
                        (failed.Length > 0 ? " " + failed : "");
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch { status.Text = L.Tr("加载失败"); }
            finally
            {
                layout.Unloaded -= Leave;
                editing = false;
            }
        }

        void EndSelection()
        {
            selected.Clear();
            historySelection.Clear();
            selecting = false;
            _ = Refresh(history ? HistoryFocus.Selection : HistoryFocus.None);
        }

        async Task Refresh(HistoryFocus focus = HistoryFocus.None)
        {
            var current = ++revision;
            lastLibraryVersion = library.Version;
            lastDownloadsVersion = AppHost.Instance.Downloads.Version;
            lastStateKey = CurrentStateKey();
            updateSelection = null;
            selectionBar.Children.Clear();
            selectionSurface.Visibility = Visibility.Collapsed;
            SyncHeaderOverflow(page.ActualWidth);
            if (!history && !selecting && recentHost.Children.Count == 0)
                recentHost.Children.Add(window.RecentFavoritesPanel(() => { if (!editing) _ = Refresh(); }, manageCatsBtn));
            recentHost.Visibility = history || selecting ? Visibility.Collapsed : Visibility.Visible;
            reviewHost.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
            if (selecting) filterStrip.Visibility = Visibility.Collapsed;
            footerBar.Children.Clear();
            status.Text = "";
            tabs.Children.Clear();
            Button ShelfTab(bool isHistory, string title) =>
                ParkKit.TabButton(L.Tr(title), selected: history == isHistory, onClick: () =>
                {
                    filterStrip.Visibility = Visibility.Collapsed;
                    history = isHistory;
                    syncingInline = true;
                    try { inlineSearch.Text = history ? historyKeyword : keyword; }
                    finally { syncingInline = false; }
                    inlineSearch.PlaceholderText = history ? L.Tr("搜索历史") : L.Tr("搜索书架");
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(inlineSearch, inlineSearch.PlaceholderText);
                    historyPages.Clear();
                    historySelection.Clear();
                    selected.Clear();
                    selecting = false;
                    _ = Refresh();
                });
            tabs.Children.Add(ShelfTab(false, "收藏"));
            var historyTab = ShelfTab(true, "历史");
            tabs.Children.Add(historyTab);
            var updatesBtn = ParkKit.TonalButton(L.Tr("书库更新"), "\uE787", onClick: () =>
                FavoriteUpdatesView.Open(window, category));
            updatesBtn.Background = c.Transparent;
            tabs.Children.Add(updatesBtn);
            try
            {
                if (history)
                {
                    const int pageSize = 40;
                    historyPages.TryPeek(out var before);
                    var previousFocus = page.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
                    var historySources = await library.GetHistorySourcesAsync(scope: historyScope);
                    var items = await library.GetHistoryAsync(pageSize + 1, before: before, source: historySource, keyword: historyKeyword, scope: historyScope);
                    var hasFilter = historySource is not null || historyKeyword.Length > 0 || historyScope is not null;
                    if (current != revision) return;
                    // A user who moved away during the read owns the new focus.
                    var restore = focus != HistoryFocus.None && page.IsLoaded &&
                        Equals(previousFocus, FocusManager.GetFocusedElement(page.XamlRoot));
                    Control? filter = null;
                    Button? selection = null, previous = null, next = null;
                    var checks = new Dictionary<CheckBox, string>();
                    toolbar.Children.Clear();
                    if (!selecting && (items.Count > 0 || hasFilter || before is not null))
                    {
                        syncingInline = true;
                        try
                        {
                            if (!composing && inlineSearch.Text.Trim() != historyKeyword) inlineSearch.Text = historyKeyword;
                            inlineSource.Items.Clear();
                            inlineSource.Items.Add(new ComboBoxItem { Content = L.Tr("全部") });
                            inlineSource.SelectedIndex = 0;
                            // A source can disappear from the library while its filter is still active.
                            var choices = historySource != null && !historySources.Contains(historySource)
                                ? historySources.Append(historySource) : historySources;
                            foreach (var src in choices)
                            {
                                var item = new ComboBoxItem { Tag = src, Content = AppHost.Instance.Sources.GetSource(src)?.Manifest.Name ?? src };
                                inlineSource.Items.Add(item);
                                if (src == historySource) inlineSource.SelectedItem = item;
                            }
                        }
                        finally { syncingInline = false; }
                        ShowFilters(inlineSource.Items.Count > 1);
                        filter = inlineSearch;
                        toolbar.Children.Add(ParkKit.TonalButton(L.Tr("筛选"), "\uE71C", onClick: () => _ = FilterHistory()));
                    }
                    else filterStrip.Visibility = Visibility.Collapsed;
                    if (!selecting && (historySource is not null || historyKeyword.Length > 0))
                    {
                        toolbar.Children.Add(ParkKit.QuietButton(L.Tr("清除筛选"), async () =>
                        {
                            if (editing || current != revision) return;
                            historyKeyword = "";
                            historySource = null;
                            historyPages.Clear();
                            historySelection.Clear();
                            await Refresh(HistoryFocus.Filter);
                        }));
                    }
                    if (selecting) status.Text = string.Join(" · ", new[] {
                        historySource is null ? null : AppHost.Instance.Sources.GetSource(historySource)?.Manifest.Name ?? historySource,
                        historyKeyword
                    }.Where(value => !string.IsNullOrEmpty(value)));
                    body.Children.Clear();
                    if (items.Count == 0)
                    {
                        body.Children.Add(hasFilter || before is not null
                            ? ParkKit.EmptyState("\uE81C", L.Tr("没有符合条件的作品"), L.Tr("调整搜索或筛选条件试试"))
                            : ParkKit.EmptyState("\uE81C", L.Tr("尚无浏览历史")));
                    }
                    var pageItems = items.Take(pageSize).ToList();
                    var visible = pageItems.Select(entry => entry.Item.Uid).ToHashSet(StringComparer.Ordinal);
                    foreach (var id in historySelection.Keys.Where(key => !visible.Contains(key)).ToArray()) historySelection.Remove(id);
                    if (selecting)
                    {
                        selection = BeginBar(() => historySelection.Count, pageItems.Count, () =>
                        {
                            if (historySelection.Count == pageItems.Count) historySelection.Clear();
                            else foreach (var entry in pageItems) historySelection[entry.Item.Uid] = entry;
                            foreach (var (check, uid) in checks)
                                check.IsChecked = historySelection.ContainsKey(uid);
                            updateSelection?.Invoke();
                        }, [("删除", () => _ = RemoveSelectedHistory())]);
                    }
                    else if (items.Count > 0)
                    {
                        toolbar.Children.Add(ViewSwitch(Settings.HistoryGrid, grid => Settings.HistoryGrid = grid));
                        selection = ParkKit.TonalButton(L.Tr("批量选择"), "\uE762", onClick: () => { selecting = true; _ = Refresh(HistoryFocus.Selection); });
                        toolbar.Children.Add(selection);
                        if (historyKeyword.Length == 0)
                            toolbar.Children.Add(ParkKit.DangerButton(L.Tr("清空历史"), () => _ = ClearHistoryScope(), "\uE74D"));
                    }
                    if (pageItems.Count > 0)
                    {
                        var historyGridMode = Settings.HistoryGrid;
                        var historyCardWidth = historyGridMode ? ComputeCardWidth(scroll, Settings.GridColumns) : 186;
                        var historyRepeater = new ItemsRepeater
                        {
                            Layout = historyGridMode
                                ? new UniformGridLayout { MinItemWidth = historyCardWidth, MinColumnSpacing = 12, MinRowSpacing = 16 }
                                : new StackLayout { Spacing = 12 },
                            ItemTemplate = ParkKit.StretchBorderTemplate,
                            ItemsSource = pageItems,
                        };
                        var rowActions = ShortVideoNavigation.ForList(historyRepeater, navigation, pageItems.Select(entry => entry.Item));
                        historyRepeater.ElementPrepared += (_, args) =>
                        {
                            var host = (Border)args.Element;
                            var entry = pageItems[args.Index];
                            var work = entry.Item;
                            if (selecting)
                            {
                                host.Tag = null;
                                var card = !historyGridMode
                                    ? WorkCardBuilder.CreateListRow(work, rowActions, bindTitle: translations.Bind)
                                    : WorkCardBuilder.CreateCard(work, rowActions, historyCardWidth, bindTitle: translations.Bind, aspectRatio: 0.7, reserveSelection: true);
                                host.Child = Selectable(card, work, historySelection.ContainsKey(work.Uid), value =>
                                {
                                    if (value) historySelection[work.Uid] = entry;
                                    else historySelection.Remove(work.Uid);
                                }, checks);
                            }
                            else if (historyGridMode)
                            {
                                if (host.Tag is not RecycledWorkCard card)
                                {
                                    card = new RecycledWorkCard();
                                    host.Tag = card;
                                    host.Child = card.Root;
                                }
                                card.Bind(work, rowActions, width: double.NaN, titles: translations, aspectRatio: 0.7);
                            }
                            else
                            {
                                if (host.Tag is not RecycledWorkListRow row)
                                {
                                    row = new RecycledWorkListRow();
                                    host.Tag = row;
                                    host.Child = row.Root;
                                }
                                row.Bind(work, rowActions, titles: translations);
                            }
                        };
                        historyRepeater.ElementClearing += (_, args) =>
                        {
                            var host = (Border)args.Element;
                            if (host.Tag is RecycledWorkCard card) card.Clear();
                            else if (host.Tag is RecycledWorkListRow row) row.Clear();
                            else host.Child = null;
                        };
                        body.Children.Add(historyRepeater);
                    }
                    if (before is not null)
                        footerBar.Children.Add(previous = ParkKit.TonalButton(L.Tr("上一页"), "\uE76B", onClick: () =>
                        {
                            if (editing || current != revision) return;
                            historyPages.Pop();
                            _ = Refresh(HistoryFocus.Previous);
                        }));
                    if (items.Count > pageSize)
                        footerBar.Children.Add(next = ParkKit.TonalButton(L.Tr("下一页"), "\uE76C", onClick: () =>
                        {
                            if (editing || current != revision) return;
                            historyPages.Push(items[pageSize - 1]);
                            _ = Refresh(HistoryFocus.Next);
                        }));
                    if (restore)
                    {
                        var preferred = focus switch
                        {
                            HistoryFocus.Selection => selection,
                            HistoryFocus.Previous => previous ?? next,
                            HistoryFocus.Next => next ?? previous,
                            _ => filter
                        };
                        var target = preferred ?? filter ?? historyTab;
                        var beforeFocus = FocusManager.GetFocusedElement(page.XamlRoot);
                        void RestoreFocus()
                        {
                            if (current == revision && target.IsEnabled && page.IsLoaded &&
                                Equals(beforeFocus, FocusManager.GetFocusedElement(page.XamlRoot)))
                                target.Focus(FocusState.Keyboard);
                        }
                        void RestoreOnce(object sender, RoutedEventArgs args)
                        {
                            target.Loaded -= RestoreOnce;
                            RestoreFocus();
                        }
                        if (target.IsLoaded) RestoreFocus();
                        else target.Loaded += RestoreOnce;
                    }
                    return;
                }
                var entries = await library.GetFavoritesAsync();
                var stats = await library.FavoriteCardStatsAsync();
                if (current != revision) return;
                JsonNode? Info(FavoriteWorkEntry entry) => stats[entry.Item.Uid];
                var chosenSources = Settings.LibraryFilterSources.ToHashSet(StringComparer.Ordinal);
                shelfSources = entries.Select(e => e.Item.Source).Concat(chosenSources).Distinct(StringComparer.Ordinal).Order().ToArray();
                var completed = AppHost.Instance.Downloads.Snapshot()
                    .Where(d => d.Status == DownloadStatus.Completed).Select(d => d.Work.Uid).ToHashSet(StringComparer.Ordinal);
                bool Downloaded(WorkItem work) => completed.Contains(work.Uid) || (bool?)stats[work.Uid]?["downloaded"] == true;
                var matches = entries.Where(entry =>
                    (category is null || entry.Categories.Contains(category)) &&
                    (keyword.Length == 0 || entry.Item.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                        || entry.Item.Subtitle.Contains(keyword, StringComparison.OrdinalIgnoreCase)) &&
                    (chosenSources.Count == 0 || chosenSources.Contains(entry.Item.Source)) &&
                    (Settings.LibraryFilterKind == "all" || entry.Item.MediaKind == Settings.LibraryFilterKind) &&
                    (!Settings.LibraryFilterUnread || ((long?)Info(entry)?["unread"] ?? 0) > 0) &&
                    (!Settings.LibraryFilterDownloaded || Downloaded(entry.Item)));
                var sorted = Settings.LibrarySort switch
                {
                    "title" => Settings.LibrarySortAsc ? matches.OrderBy(e => e.Item.Title, StringComparer.CurrentCultureIgnoreCase)
                        : matches.OrderByDescending(e => e.Item.Title, StringComparer.CurrentCultureIgnoreCase),
                    _ => Settings.LibrarySortAsc ? matches.OrderBy(e => SortValue(e, Info(e))) : matches.OrderByDescending(e => SortValue(e, Info(e)))
                };
                targets = sorted.ThenBy(e => e.Item.Title, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(e => e.Item.Uid, StringComparer.Ordinal).Select(e => e.Item).ToList();
                selected.IntersectWith(targets.Select(w => w.Uid));
                var visibleChecks = new Dictionary<CheckBox, string>();
                body.Children.Clear();
                toolbar.Children.Clear();
                if (selecting)
                {
                    BeginBar(() => selected.Count, targets.Count, () =>
                    {
                        if (selected.Count == targets.Count) selected.Clear();
                        else selected.UnionWith(targets.Select(item => item.Uid));
                        foreach (var (check, uid) in visibleChecks.ToArray())
                            check.IsChecked = selected.Contains(uid);
                        updateSelection?.Invoke();
                    }, [("分类", () => _ = Edit(0)), ("标为已读", () => _ = Edit(1)),
                        ("迁移到其他站点", () => _ = Edit(3)), ("取消收藏", () => _ = Edit(2))]);
                    if (Settings.Incognito) status.Text = L.Tr("无痕模式下无法更改已读状态");
                }
                else
                {
                    if (entries.Count == 0)
                    {
                        filterStrip.Visibility = Visibility.Collapsed;
                        var discover = ParkKit.PrimaryButton(L.Tr("发现"), onClick: () => window.OpenDiscoverDomain(null));
                        body.Children.Add(ParkKit.EmptyState("\uE8F1", L.Tr("还没有收藏"),
                            L.Tr("在作品详情页点“收藏”，作品就会出现在这里"), discover));
                        return;
                    }
                    var favGroups = await library.GetCategoriesAsync();
                    if (current != revision) return;
                    syncingInline = true;
                    try
                    {
                        if (!composing && inlineSearch.Text.Trim() != keyword) inlineSearch.Text = keyword;
                        inlineCategory.Items.Clear();
                        inlineCategory.Items.Add(L.Tr("全部分类"));
                        foreach (var g in favGroups) inlineCategory.Items.Add(g.Name);
                        inlineCategory.SelectedIndex = Math.Max(0, favGroups.ToList().FindIndex(g => g.Name == category) + 1);
                        inlineSort.SelectedIndex = Math.Max(0, Array.IndexOf(sortKeys, Settings.LibrarySort));
                        inlineUnread.IsChecked = Settings.LibraryFilterUnread;
                        inlineDownloaded.IsChecked = Settings.LibraryFilterDownloaded;
                    }
                    finally { syncingInline = false; }
                    ShowFilters();
                    ParkKit.SetCompactIconSelection(direction, false, Settings.LibrarySortAsc ? "\uE74A" : "\uE74B");
                    var sortLabel = L.Tr(Settings.LibrarySortAsc ? "升序" : "降序");
                    ToolTipService.SetToolTip(direction, sortLabel);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(direction, sortLabel);

                    var activeFilters = chosenSources.Count + (Settings.LibraryFilterKind == "all" ? 0 : 1)
                        + (keyword.Length > 0 ? 1 : 0) + (category != null ? 1 : 0)
                        + (Settings.LibraryFilterUnread ? 1 : 0) + (Settings.LibraryFilterDownloaded ? 1 : 0);
                    var caption = L.Tr("筛选与排序") + (activeFilters == 0 ? "" : $" ({activeFilters})");
                    toolbar.Children.Add(ParkKit.TonalButton(caption, "\uE71C", activeFilters > 0, () => _ = Filter()));
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr(category is null ? "检查全部更新" : "检查当前分类的更新"), "\uE72C", onClick: () => _ = CheckUpdates()));
                    toolbar.Children.Add(ParkKit.TonalButton(L.Tr("批量选择"), "\uE762", onClick: () => { selecting = true; _ = Refresh(); }));
                    var viewTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
                    viewTools.Children.Add(ViewSwitch(Settings.LibraryGrid, grid => Settings.LibraryGrid = grid));
                    var preferences = ParkKit.CompactIconButton("\uE713", L.Tr("视图设置"));
                    preferences.Click += async (_, _) => await ViewSettings();
                    viewTools.Children.Add(preferences);
                    toolbar.Children.Add(viewTools);
                }
                var grid = Settings.LibraryGrid;
                var cardWidth = grid ? ComputeCardWidth(scroll, Settings.GridColumns) : 186;
                string SummaryFor(WorkItem work)
                {
                    var labels = new List<string>(2);
                    var unreadCount = (long?)stats[work.Uid]?["unread"] ?? 0;
                    if (Settings.BadgeUnread && unreadCount > 0 && (bool?)stats[work.Uid]?["oneShot"] != true)
                        labels.Add($"{L.Tr("未读数")} {unreadCount}");
                    if (Settings.BadgeDownloaded && Downloaded(work)) labels.Add(L.Tr("已下载"));
                    return string.Join(" · ", labels);
                }
                if (targets.Count > 0)
                {
                    var items = targets;
                    var repeater = new ItemsRepeater
                    {
                        Layout = grid
                            ? new UniformGridLayout { MinItemWidth = cardWidth, MinColumnSpacing = 12, MinRowSpacing = 12 }
                            : new StackLayout { Spacing = 12 },
                        ItemTemplate = ParkKit.StretchBorderTemplate,
                        ItemsSource = items
                    };
                    var rowActions = ShortVideoNavigation.ForList(repeater, navigation, items);
                    repeater.ElementPrepared += (_, args) =>
                    {
                        var host = (Border)args.Element;
                        var work = items[args.Index];
                        var summary = SummaryFor(work);
                        if (selecting)
                        {
                            host.Tag = null;
                            var card = !grid
                                ? WorkCardBuilder.CreateListRow(work, rowActions, Settings.BadgeSource, summary, bindTitle: translations.Bind)
                                : WorkCardBuilder.CreateCard(work, rowActions, cardWidth, Settings.BadgeSource, summary, bindTitle: translations.Bind, aspectRatio: 0.7, reserveSelection: true);
                            host.Child = Selectable(card, work, selected.Contains(work.Uid), value =>
                            {
                                if (value) selected.Add(work.Uid);
                                else selected.Remove(work.Uid);
                            }, visibleChecks);
                        }
                        else if (grid)
                        {
                            if (host.Tag is not RecycledWorkCard card)
                            {
                                card = new RecycledWorkCard();
                                host.Tag = card;
                                host.Child = card.Root;
                            }
                            card.Bind(work, rowActions, width: double.NaN, showSource: Settings.BadgeSource,
                                shelfStatus: summary, titles: translations, aspectRatio: 0.7);
                        }
                        else
                        {
                            if (host.Tag is not RecycledWorkListRow row)
                            {
                                row = new RecycledWorkListRow();
                                host.Tag = row;
                                host.Child = row.Root;
                            }
                            row.Bind(work, rowActions, showSource: Settings.BadgeSource, shelfStatus: summary, titles: translations);
                        }
                    };
                    repeater.ElementClearing += (_, args) =>
                    {
                        var host = (Border)args.Element;
                        if (host.Tag is RecycledWorkCard card) card.Clear();
                        else if (host.Tag is RecycledWorkListRow row) row.Clear();
                        else host.Child = null;
                    };
                    body.Children.Add(repeater);
                }
                if (targets.Count == 0) body.Children.Add(ParkKit.EmptyState("\uE8F1", L.Tr("没有符合条件的作品"), L.Tr("调整搜索或筛选条件试试")));
            }
            catch
            {
                if (current != revision) return;
                body.Children.Clear();
                filterStrip.Visibility = Visibility.Collapsed;
                status.Text = L.Tr("加载失败");
                toolbar.Children.Clear();
                toolbar.Children.Add(ParkKit.TonalButton(L.Tr("重试"), onClick: () => _ = Refresh()));
            }
        }

        Button BeginBar(Func<int> count, int total, Action toggleAll, (string Title, Action Run)[] commands)
        {
            selectionSurface.Visibility = Visibility.Visible;
            var counter = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = ParkTheme.SansFont,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ParkTheme.Current.OnSurface,
                Margin = new Thickness(4, 0, 8, 0),
            };
            var cancel = ParkKit.TonalButton(L.Tr("取消选择"), "\uE711", onClick: EndSelection);
            var all = ParkKit.TonalButton(L.Tr("全选"), "\uE762", onClick: toggleAll);
            selectionBar.Children.Add(cancel);
            selectionBar.Children.Add(counter);
            selectionBar.Children.Add(all);
            var buttons = commands.Select(command => command.Title is "删除" or "取消收藏"
                ? ParkKit.DangerButton(L.Tr(command.Title), command.Run, "\uE74D")
                : ParkKit.TonalButton(L.Tr(command.Title), onClick: command.Run)).ToArray();
            foreach (var button in buttons) selectionBar.Children.Add(button);
            updateSelection = () =>
            {
                var n = count();
                counter.Text = L.Tr("已选 {count}").Replace("{count}", n.ToString());
                ParkKit.SetTonalButtonLabel(all, L.Tr(n > 0 && n == total ? "取消全选" : "全选"));
                all.IsEnabled = total > 0 && !editing;
                cancel.IsEnabled = !editing;
                for (int i = 0; i < buttons.Length; i++)
                    buttons[i].IsEnabled = !editing && n > 0 && (commands[i].Title != "标为已读" || !Settings.Incognito);
            };
            updateSelection();
            return all;
        }

        FrameworkElement Selectable(Button card, WorkItem work, bool initial, Action<bool> toggle, Dictionary<CheckBox, string>? visible = null)
        {
            // Keep the real card, its badges and title binding. Only the checkbox receives input in selection mode.
            card.IsHitTestVisible = false;
            card.IsTabStop = false;
            card.ContextFlyout = null;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(card, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var name = HistoryRemovalDialog.Label(work);
            var statusText = Microsoft.UI.Xaml.Automation.AutomationProperties.GetHelpText(card);
            if (!string.IsNullOrEmpty(statusText)) name += " · " + statusText;
            var check = new CheckBox
            {
                IsChecked = initial,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Width = 20,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (visible != null)
            {
                check.Loaded += (_, _) =>
                {
                    visible[check] = work.Uid;
                    check.IsChecked = history ? historySelection.ContainsKey(work.Uid) : selected.Contains(work.Uid);
                };
                check.Unloaded += (_, _) => visible.Remove(check);
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, name);
            ToolTipService.SetToolTip(check, name);
            var border = new Border {
                BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(12),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            var indicator = new Border {
                Width = 32, Height = 32,
                Background = ParkTheme.Current.Surface, CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6), Child = check
            };
            border.Tapped += (_, e) => {
                if (editing) return;
                check.IsChecked = check.IsChecked != true;
                check.Focus(FocusState.Pointer);
                e.Handled = true;
            };
            void Sync()
            {
                var value = check.IsChecked == true;
                border.BorderBrush = value ? ParkTheme.Current.Primary : null;
                toggle(value);
                updateSelection?.Invoke();
            }
            border.BorderBrush = initial ? ParkTheme.Current.Primary : null;
            check.Checked += (_, _) => Sync();
            check.Unchecked += (_, _) => Sync();
            var wrapper = new Grid { Children = { card, border, indicator } };
            if (!double.IsNaN(card.Width) && card.Width > 0)
            {
                wrapper.Width = card.Width;
                card.Width = double.NaN;
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            return wrapper;
        }

        void EnableToolbar(bool enabled)
        {
            void EnableControls(Panel panel)
            {
                foreach (var child in panel.Children)
                {
                    if (child is Control control) control.IsEnabled = enabled;
                    else if (child is Panel group) EnableControls(group);
                }
            }
            EnableControls(toolbar);
            body.IsHitTestVisible = enabled;
            EnableControls(tabs);
            updateSelection?.Invoke();
        }

        async Task ReviewChangedHistory(int snapshot)
        {
            if (snapshot != revision || !layout.IsLoaded) return;
            selected.Clear();
            historySelection.Clear();
            historyPages.Clear();
            selecting = false;
            await Refresh(HistoryFocus.Selection);
            if (revision == snapshot + 1 && layout.IsLoaded && history)
                status.Text = string.Join("\n", new[] { status.Text, L.Tr("历史记录已变化，本次未删除。请核对后重试。") }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        async Task RemoveSelectedHistory()
        {
            if (editing || historySelection.Count == 0) return;
            editing = true;
            var entries = historySelection.Values.ToArray();
            var current = revision;
            try
            {
                if (!await HistoryRemovalDialog.ConfirmAsync(layout.XamlRoot, entries) || current != revision || !layout.IsLoaded) return;
                EnableToolbar(false);
                await library.RemoveHistoryAsync(entries);
                historyPages.Clear();
                EndSelection();
            }
            catch (StorageException.Conflict) { await ReviewChangedHistory(current); }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; EnableToolbar(true); }
        }

        async Task ClearHistoryScope()
        {
            if (editing || historyKeyword.Length > 0) return;
            editing = true;
            var current = revision;
            try
            {
                var positions = await library.GetHistoryScopePositionsAsync(historySource, historyScope);
                if (current != revision || !layout.IsLoaded) return;
                if (positions.Length == 0)
                {
                    status.Text = L.Tr("没有结果");
                    return;
                }
                var domains = historyScope is null ? L.Tr("全部分类") : string.Join(" · ", historyScope.Categories.Select(L.DomainDisplayName));
                var label = historySource is null ? domains : domains + " · " + (AppHost.Instance.Sources.GetSource(historySource)?.Manifest.Name ?? historySource);
                var message = L.Tr("仅清空“{scope}”的浏览与阅读位置记录，章节已读状态保留。", new Dictionary<string, object?> { ["scope"] = label });
                var content = new TextBlock {
                    Text = $"{message} ({positions.Length})",
                    TextWrapping = TextWrapping.Wrap
                };
                if (await Dialog("清空历史记录？", content, "清空") != ContentDialogResult.Primary || current != revision) return;
                await library.RemoveHistoryAsync(positions);
                historyPages.Clear();
                await Refresh(HistoryFocus.Filter);
            }
            catch (StorageException.Conflict) { await ReviewChangedHistory(current); }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; }
        }

        // Use the same column edges as the dialog's primary and close buttons.
        static Panel FilterRow(params FrameworkElement[] controls) => ParkKit.Fields(8, controls);

        async Task<ContentDialogResult> FilterDialog(string title, StackPanel fields, Action clear)
        {
            fields.Padding = new Thickness(0, 2, 0, 4);
            var reset = ParkKit.QuietButton(L.Tr("清除筛选"), clear);
            reset.Padding = new Thickness(0, 4, 0, 4);
            // ContentDialog sizes the title to its content. Give it the form's usable width instead.
            var heading = new Grid { ColumnSpacing = 12, Width = fields.MinWidth };
            fields.SizeChanged += (_, e) => heading.Width = e.NewSize.Width;
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = ParkKit.SerifHeader(L.Tr(title), 20);
            label.VerticalAlignment = VerticalAlignment.Center;
            heading.Children.Add(label);
            Grid.SetColumn(reset, 1);
            heading.Children.Add(reset);
            var dialog = ParkKit.CreateDialog(layout.XamlRoot, L.Tr(title),
                new ScrollViewer { Content = fields, HorizontalContentAlignment = HorizontalAlignment.Stretch },
                primary: L.Tr("应用筛选"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
            dialog.Title = heading;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dialog, label.Text);
            return await dialog.ShowAsync();
        }

        async Task FilterHistory()
        {
            if (editing || selecting || !history) return;
            editing = true;
            try
            {
                var current = revision;
                var fields = ParkKit.Form(layout.XamlRoot);
                var search = new TextBox { Header = L.Tr("搜索"), Text = historyKeyword };
                var sites = new ComboBox { Header = L.Tr("站点"), HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var item in inlineSource.Items.OfType<ComboBoxItem>())
                    sites.Items.Add(new ComboBoxItem { Content = item.Content, Tag = item.Tag });
                sites.SelectedIndex = inlineSource.SelectedIndex;
                fields.Children.Add(search);
                fields.Children.Add(sites);
                var result = await FilterDialog("筛选", fields, () =>
                {
                    search.Text = "";
                    sites.SelectedIndex = 0;
                });
                if (result != ContentDialogResult.Primary ||
                    !layout.IsLoaded || current != revision) return;
                historyKeyword = search.Text.Trim();
                historySource = (sites.SelectedItem as ComboBoxItem)?.Tag as string;
                historySelection.Clear();
                historyPages.Clear();
                await Refresh(HistoryFocus.Filter);
            }
            catch { status.Text = L.Tr("加载失败"); }
            finally { editing = false; }
        }

        async Task Filter()
        {
            if (editing) return;
            editing = true;
            EnableToolbar(false);
            try
            {
                var fields = ParkKit.Form(layout.XamlRoot);
                var search = new TextBox { Header = L.Tr("搜索"), Text = keyword };
                var group = new ComboBox { Header = L.Tr("分类") };
                foreach (var item in inlineCategory.Items) group.Items.Add(item);
                group.SelectedIndex = inlineCategory.SelectedIndex;
                var sort = new ComboBox { Header = L.Tr("排序") };
                foreach (var title in sortTitles) sort.Items.Add(L.Tr(title));
                sort.SelectedIndex = inlineSort.SelectedIndex;
                var order = new ComboBox { Header = L.Tr("排序方向"), Items = { L.Tr("升序"), L.Tr("降序") } };
                order.SelectedIndex = Settings.LibrarySortAsc ? 0 : 1;
                var unread = new CheckBox { Content = L.Tr("有未读"), IsChecked = Settings.LibraryFilterUnread, MinWidth = 0 };
                var downloaded = new CheckBox { Content = L.Tr("已下载"), IsChecked = Settings.LibraryFilterDownloaded, MinWidth = 0 };
                var kinds = new[] { "all", "comic", "video", "voice", "novel", "game", "article" };
                var media = new ComboBox { Header = L.Tr("媒体类型"), HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var label in new[] { "全部", "漫画", "视频", "音声", "小说", "游戏", "文章" }) media.Items.Add(L.Tr(label));
                media.SelectedIndex = Math.Max(0, Array.IndexOf(kinds, Settings.LibraryFilterKind));
                fields.Children.Add(search);
                fields.Children.Add(FilterRow(group, media));
                fields.Children.Add(FilterRow(unread, downloaded));

                var selectedSources = Settings.LibraryFilterSources.ToHashSet(StringComparer.Ordinal);
                var sources = new List<CheckBox>();
                foreach (var key in shelfSources)
                {
                    var name = AppHost.Instance.Sources.GetSource(key)?.Manifest.Name ?? key;
                    var check = new CheckBox
                    {
                        Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap },
                        Tag = key, IsChecked = selectedSources.Contains(key), MinWidth = 0,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, name);
                    sources.Add(check);
                }
                var choices = new StackPanel { Spacing = 4, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
                foreach (var pair in sources.Chunk(2)) choices.Children.Add(FilterRow(pair));
                choices.KeyDown += (_, e) =>
                {
                    if (e.Key != Windows.System.VirtualKey.A || !Microsoft.UI.Input.InputKeyboardSource
                        .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                    foreach (var check in sources) check.IsChecked = true;
                    e.Handled = true;
                };
                var siteList = new ScrollViewer { Content = choices, MaxHeight = 180, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(siteList, L.Tr("站点"));
                fields.Children.Add(new StackPanel
                {
                    Spacing = 4, Children = { new TextBlock { Text = L.Tr("站点") }, siteList },
                });
                fields.Children.Add(ParkKit.Divider());
                fields.Children.Add(FilterRow(sort, order));
                var result = await FilterDialog("筛选与排序", fields, () =>
                {
                    search.Text = "";
                    group.SelectedIndex = media.SelectedIndex = 0;
                    unread.IsChecked = downloaded.IsChecked = false;
                    foreach (var check in sources) check.IsChecked = false;
                });
                if (result != ContentDialogResult.Primary || !layout.IsLoaded ||
                    sort.SelectedIndex < 0 || order.SelectedIndex < 0 || media.SelectedIndex < 0) return;
                keyword = search.Text.Trim();
                category = group.SelectedIndex > 0 ? group.SelectedItem as string : null;
                Settings.LibrarySort = sortKeys[sort.SelectedIndex];
                Settings.LibrarySortAsc = order.SelectedIndex == 0;
                Settings.LibraryFilterUnread = unread.IsChecked == true;
                Settings.LibraryFilterDownloaded = downloaded.IsChecked == true;
                Settings.LibraryFilterKind = kinds[media.SelectedIndex];
                Settings.LibraryFilterSources = sources.Where(check => check.IsChecked == true).Select(check => (string)check.Tag).ToArray();
                await Settings.FlushAsync();
                await Refresh();
            }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; EnableToolbar(true); }
        }

        async Task ViewSettings()
        {
            if (editing) return;
            editing = true;
            EnableToolbar(false);
            try
            {
                var fields = ParkKit.Form(layout.XamlRoot);
                var columns = new ComboBox { Header = L.Tr("每行封面数"), HorizontalAlignment = HorizontalAlignment.Stretch };
                columns.Items.Add(L.Tr("自动"));
                for (int count = 1; count <= 10; count++) columns.Items.Add(count.ToString());
                columns.SelectedIndex = Settings.GridColumns;
                fields.Children.Add(columns);
                var badgeUnread = new CheckBox { Content = L.Tr("显示未读章节数"), IsChecked = Settings.BadgeUnread };
                var badgeDownloaded = new CheckBox { Content = L.Tr("显示已下载标记"), IsChecked = Settings.BadgeDownloaded };
                ToolTipService.SetToolTip(badgeDownloaded, L.Tr("只下载了部分章节的作品也会显示此标记。"));
                var badgeSource = new CheckBox { Content = L.Tr("显示来源站点"), IsChecked = Settings.BadgeSource };
                foreach (var field in new[] { badgeUnread, badgeDownloaded, badgeSource }) fields.Children.Add(field);
                if (await Dialog("视图设置", fields, "保存") != ContentDialogResult.Primary) return;
                Settings.GridColumns = columns.SelectedIndex;
                Settings.BadgeUnread = badgeUnread.IsChecked == true;
                Settings.BadgeDownloaded = badgeDownloaded.IsChecked == true;
                Settings.BadgeSource = badgeSource.IsChecked == true;
                await Settings.FlushAsync();
                await Refresh();
            }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; EnableToolbar(true); }
        }

        async Task Edit(int operation)
        {
            var works = targets.Where(w => selected.Contains(w.Uid)).ToList();
            if (editing || operation < 0 || works.Count == 0) return;
            if (operation == 1 && Settings.Incognito) { status.Text = L.Tr("无痕模式下无法更改已读状态"); return; }
            editing = true;
            EnableToolbar(false);
            try
            {
                if (operation == 3)
                {
                    string message = "";
                    foreach (var from in works)
                    {
                        var outcome = await Migrate(from);
                        if (outcome is null) { message = status.Text; break; }
                        selected.Remove(from.Uid);
                        message = outcome;
                    }
                    selecting = selected.Count > 0;
                    await Refresh();
                    status.Text = message;
                    return;
                }
                FavoriteEdit action;
                if (operation == 0)
                {
                    var groups = await library.GetCategoriesAsync();
                    var group = new ComboBox { Header = L.Tr("分类"), ItemsSource = groups.Select(g => g.Name).ToList() };
                    var name = new TextBox { Header = L.Tr("新建分类") };
                    var fields = new StackPanel { Spacing = 8, Children = { group, name } };
                    var dialog = ParkKit.CreateDialog(layout.XamlRoot, L.Tr("分类"), fields,
                        primary: L.Tr("保存"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                    dialog.IsPrimaryButtonEnabled = false;
                    void Validate() => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text) || group.SelectedIndex >= 0;
                    name.TextChanged += (_, _) => Validate();
                    group.SelectionChanged += (_, _) => Validate();
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                    if (!string.IsNullOrWhiteSpace(name.Text))
                    {
                        var newName = name.Text.Trim();
                        await library.CreateCategoryAsync(newName);
                        action = new FavoriteEdit.AddCategory((await library.GetCategoriesAsync()).Single(g => g.Name == newName).Id);
                    }
                    else if (group.SelectedIndex >= 0) action = new FavoriteEdit.AddCategory(groups[group.SelectedIndex].Id);
                    else return;
                }
                else if (operation == 1) action = new FavoriteEdit.MarkRead();
                else
                {
                    var question = L.Tr("取消收藏 {value0} 部作品？").Replace("{value0}", works.Count.ToString());
                    if (await Dialog("取消收藏", new TextBlock { Text = question }, "取消收藏") != ContentDialogResult.Primary) return;
                    action = new FavoriteEdit.Remove();
                }
                await library.EditFavoritesAsync(works, action);
                selected.Clear();
                selecting = false;
                await Refresh();
            }
            catch (InvalidOperationException error) when (error.Message == "incognito_read_state")
            { status.Text = L.Tr("无痕模式下无法更改已读状态"); }
            catch { status.Text = L.Tr("保存失败，请重试"); }
            finally { editing = false; EnableToolbar(true); }
        }

        async Task<string?> Migrate(WorkItem from)
        {
            var sources = AppHost.Instance.Sources;
            var sites = sources.AllSources.Where(s => s.Enabled && s.Key != from.Source && s.Manifest.Type == from.MediaKind
                && s.Manifest.Capabilities.Search && s.Manifest.Capabilities.Detail).ToList();
            if (sites.Count == 0) { status.Text = L.Tr("没有结果"); return null; }
            var site = new ComboBox { Header = L.Tr("站点"), ItemsSource = sites.Select(s => s.Manifest.Name).ToArray(), SelectedIndex = 0 };
            var query = new TextBox { Header = L.Tr("搜索"), Text = from.Title };
            var fields = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = from.Title }, site, query } };
            if (await Dialog("迁移到其他站点", fields, "搜索") != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(query.Text)) return null;
            var destination = sites[site.SelectedIndex];
            using var pending = new CancellationTokenSource();
            void Leave(object sender, RoutedEventArgs args) => pending.Cancel();
            layout.Unloaded += Leave;
            try
            {
                Task<bool> Review(SiteVerification url, CancellationToken token) => SiteReview.ShowAsync(reviewHost, window, url, token);
                var results = new List<WorkItem>();
                WorkPage page;
                int number = 1;
                string? cursor = null;
                WorkItem target;
                while (true)
                {
                    page = await sources.SearchSourceAsync(destination.Key, query.Text.Trim(), number, cursor, ct: pending.Token, review: Review);
                    pending.Token.ThrowIfCancellationRequested();
                    results.AddRange(page.Items);
                    if (results.Count == 0 && !page.HasNext) { status.Text = L.Tr("没有结果"); return null; }
                    var choices = new ListView { MaxHeight = 320, ItemsSource = results.Select(w => w.Title).ToArray() };
                    var dialog = ParkKit.CreateDialog(layout.XamlRoot, destination.Manifest.Name, choices,
                        primary: L.Tr("下一步"), secondary: page.HasNext ? L.Tr("加载更多") : null, close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                    dialog.IsPrimaryButtonEnabled = false;
                    choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0;
                    var choice = await dialog.ShowAsync();
                    if (choice == ContentDialogResult.None) return null;
                    if (choice == ContentDialogResult.Primary) { target = results[choices.SelectedIndex]; break; }
                    number++;
                    cursor = page.Cursor;
                }
                var detail = await sources.FetchDetailAsync(destination.Key, target.Id, target, pending.Token, Review);
                pending.Token.ThrowIfCancellationRequested();
                if (detail.Item.Id != target.Id) throw new InvalidDataException();
                var categories = new CheckBox { Content = L.Tr("复制分类"), IsChecked = true };
                var copyProgress = !Settings.Incognito && from.MediaKind != "game";
                var progress = new CheckBox { Content = L.Tr("复制已读章节"), IsChecked = copyProgress, IsEnabled = copyProgress };
                var options = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = from.Title + " → " + detail.Item.Title }, categories, progress } };
                var confirm = ParkKit.CreateDialog(layout.XamlRoot, L.Tr("迁移到其他站点"), options,
                    primary: L.Tr("迁移"), secondary: L.Tr("复制"), close: L.Tr("取消"));
                var answer = await confirm.ShowAsync();
                if (answer == ContentDialogResult.None) return null;
                bool remove = answer == ContentDialogResult.Primary;
                var removed = await library.MigrateFavoriteAsync(from, detail, destination.Manifest.Category, categories.IsChecked == true,
                    progress.IsChecked == true && !Settings.Incognito, remove, pending.Token);
                return L.Tr(removed ? "已迁移到新的站点" : remove ? "已复制到新的站点；未匹配的进度保留在原收藏中" : "已复制到新的站点");
            }
            finally { layout.Unloaded -= Leave; }
        }

        async Task<ContentDialogResult> Dialog(string title, FrameworkElement content, string confirm) =>
            await ParkKit.CreateDialog(layout.XamlRoot, L.Tr(title), new ScrollViewer { Content = content },
                primary: L.Tr(confirm), close: L.Tr("取消"),
                defaultButton: confirm is "清空" or "删除" or "取消收藏" ? ContentDialogButton.Close : ContentDialogButton.Primary).ShowAsync();
    }

    private static FrameworkElement SiteShelf(WorkNavigationCallbacks navigation)
    {
        var manager = AppHost.Instance.Sources;
        var sources = manager.AllSources.Where(site => site.Enabled &&
            site.Manifest.RawManifest["capabilities"]?["favorites"]?.GetValue<bool>() == true).ToArray();
        var page = new WorkspacePage();
        var root = new StackPanel { Padding = new Thickness(0, 0, 0, 36), Spacing = 12 };
        var scroll = new ScrollViewer { Content = root };
        var site = new ComboBox { ItemsSource = sources.Select(s => s.Manifest.Name).ToList(), PlaceholderText = L.Tr("选择站点"), SelectedIndex = -1, MinWidth = 160 };
        var folder = new ComboBox { Visibility = Visibility.Collapsed, MinWidth = 140 };
        var search = new TextBox { PlaceholderText = L.Tr("搜索已加载的收藏"), MinWidth = 220 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(site, site.PlaceholderText);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(folder, L.Tr("选择原站收藏夹"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, search.PlaceholderText);
        page.Tag = new MainWindow.LocalSearchPage(() => search.Focus(FocusState.Keyboard), () => site.SelectedIndex >= 0);
        var prompt = ParkKit.EmptyState("\uE774", L.Tr("选择站点以查看原站收藏"));
        prompt.Padding = new Thickness(0, 32, 0, 0);
        var tools = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var status = new TextBlock { FontFamily = ParkTheme.SansFont, Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => status.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        var cards = new FluidCardGridPanel
        {
            Aspect = 0.7,
            HorizontalSpacing = 12,
            VerticalSpacing = 16,
            FixedColumns = Settings.GridColumns > 0 ? Settings.GridColumns : null,
        };
        var list = new StackPanel { Spacing = 8 };
        var more = ParkKit.TonalButton(L.Tr("加载更多"), "\uE74B");
        more.Visibility = Visibility.Collapsed;
        more.HorizontalAlignment = HorizontalAlignment.Center;
        var login = ParkKit.PrimaryButton(L.Tr("去登录"));
        login.Visibility = Visibility.Collapsed;
        login.Click += async (_, _) =>
        {
            if (page.XamlRoot is { } xaml && site.SelectedIndex >= 0)
                await SiteAccountDialog.ShowAsync(xaml, sources[site.SelectedIndex]);
        };
        search.Visibility = Visibility.Collapsed;
        var works = new List<WorkItem>();
        var folders = new List<(string Id, string Name)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int pageNum = 0;
        string? cursor = null;
        bool resetting = false;
        CancellationTokenSource? pending = null;
        void Render()
        {
            cards.Children.Clear();
            list.Children.Clear();
            cards.FixedColumns = Settings.GridColumns > 0 ? Settings.GridColumns : null;
            cards.Visibility = Settings.LibraryGrid ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = Settings.LibraryGrid ? Visibility.Collapsed : Visibility.Visible;
            var displayed = works.Where(row => row.Title.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)
                && !AppHost.Instance.CurrentBlockEngine.IsBlocked(row)).ToList();
            var siteActions = ShortVideoNavigation.ForList(scroll, navigation, displayed);
            foreach (var item in displayed)
            {
                if (Settings.LibraryGrid) cards.Children.Add(WorkCardBuilder.CreateCard(item, siteActions, width: double.NaN, aspectRatio: 0.7));
                else list.Children.Add(WorkCardBuilder.CreateListRow(item, siteActions));
            }
            status.Text = cards.Children.Count + list.Children.Count == 0 ? L.Tr("暂无内容") : "";
        }
        async Task Load(bool resetSite, bool append = false)
        {
            if (site.SelectedIndex < 0) return;
            pending?.Cancel();
            login.Visibility = Visibility.Collapsed;
            using var request = new CancellationTokenSource();
            pending = request;
            var ct = request.Token;
            more.IsEnabled = false;
            more.Visibility = Visibility.Collapsed;
            if (!append) { works.Clear(); seen.Clear(); pageNum = 0; cursor = null; Render(); }
            status.Text = L.Tr("正在加载");
            try
            {
                var key = sources[site.SelectedIndex].Key;
                if (resetSite)
                {
                    folder.Visibility = Visibility.Collapsed;
                    var previous = folder.SelectedIndex > 0 ? folders[folder.SelectedIndex - 1].Id : null;
                    var groups = await manager.SiteFoldersAsync(key, ct);
                    ct.ThrowIfCancellationRequested();
                    resetting = true;
                    folders = groups;
                    folder.ItemsSource = new[] { L.Tr("全部收藏") }.Concat(groups.Select(x => x.Name)).ToList();
                    folder.SelectedIndex = previous == null ? 0 : groups.ToList().FindIndex(g => g.Id == previous) + 1;
                    folder.Visibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    resetting = false;
                }
                var group = folder.SelectedIndex > 0 ? folders[folder.SelectedIndex - 1].Id : null;
                var result = await manager.SiteFavoritesAsync(key, group, pageNum + 1, cursor, ct);
                ct.ThrowIfCancellationRequested();
                pageNum++;
                works.AddRange(result.Items.Where(row => seen.Add(row.Uid)));
                Render();
                if (result.HasNext && (result.Cursor == null || result.Cursor != cursor)) more.Visibility = Visibility.Visible;
                cursor = result.Cursor;
                ParkKit.SetTonalButtonLabel(more, L.Tr("加载更多"));
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch (Exception error)
            {
                bool needsLogin = error is SourceError { Code: "LOGIN_REQUIRED" or "AUTH" } or SourceError { Status: 401 };
                status.Text = L.Tr(needsLogin ? "登录后可使用原站收藏" : "操作失败，请重试");
                login.Visibility = needsLogin ? Visibility.Visible : Visibility.Collapsed;
                ParkKit.SetTonalButtonLabel(more, L.Tr("重试"));
                more.Visibility = Visibility.Visible;
            }
            finally { if (pending == request) { more.IsEnabled = true; pending = null; } }
        }
        var refresh = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C", onClick: () => _ = Load(true));
        refresh.Visibility = Visibility.Collapsed;
        Button layoutBtn = null!;
        layoutBtn = ParkKit.TonalButton(L.Tr(Settings.LibraryGrid ? "列表" : "网格"),
            Settings.LibraryGrid ? "\uE8FD" : "\uF0E2", onClick: () =>
        {
            Settings.LibraryGrid = !Settings.LibraryGrid;
            ParkKit.SetTonalButtonLabel(layoutBtn, L.Tr(Settings.LibraryGrid ? "列表" : "网格"));
            ParkKit.SetButtonGlyph(layoutBtn, Settings.LibraryGrid ? "\uE8FD" : "\uF0E2");
            Render();
        });
        layoutBtn.Visibility = Visibility.Collapsed;
        site.SelectionChanged += (_, _) =>
        {
            if (site.SelectedIndex < 0) return;
            prompt.Visibility = Visibility.Collapsed;
            tools.HorizontalAlignment = HorizontalAlignment.Stretch;
            layoutBtn.Visibility = refresh.Visibility = search.Visibility = Visibility.Visible;
            resetting = true;
            folder.SelectedIndex = -1;
            resetting = false;
            search.Text = "";
            _ = Load(true);
        };
        folder.SelectionChanged += (_, _) => { if (!resetting) _ = Load(false); };
        search.TextChanged += (_, _) => { if (pending == null) Render(); };
        more.Click += (_, _) => _ = Load(folder.Visibility != Visibility.Visible && pageNum == 0, pageNum > 0);
        tools.Children.Add(site);
        tools.Children.Add(folder);
        tools.Children.Add(search);
        tools.Children.Add(layoutBtn);
        tools.Children.Add(refresh);
        tools.Children.Add(login);
        root.Children.Add(prompt);
        root.Children.Add(tools);
        root.Children.Add(cards);
        root.Children.Add(list);
        root.Children.Add(status);
        root.Children.Add(more);
        page.SetScrollingBody(ParkKit.SerifHeader(L.Tr("原站收藏"), 26), null, scroll);
        void Changed(string key) => page.DispatcherQueue.TryEnqueue(() =>
        {
            if (page.IsLoaded && site.SelectedIndex >= 0 && sources[site.SelectedIndex].Key == key) _ = Load(true);
        });
        page.Loaded += (_, _) =>
        {
            manager.AccountChanged += Changed;
            if (site.SelectedIndex >= 0) _ = Load(true);
        };
        page.Unloaded += (_, _) => { manager.AccountChanged -= Changed; pending?.Cancel(); };
        return page;
    }

    private static double ComputeCardWidth(ScrollViewer scroll, int columns)
    {
        var viewport = scroll.ActualWidth > 100 ? scroll.ActualWidth - 48 : 960;
        var count = columns > 0 ? columns : CoverLayoutHelper.ComputeGridColumns(viewport, 0.7);
        const double gap = 12;
        return Math.Max(148, Math.Floor((viewport - Math.Max(0, count - 1) * gap) / count));
    }

    private static long SortValue(FavoriteWorkEntry work, JsonNode? stats) =>
        Settings.LibrarySort switch { "updated" => (long?)stats?["updated"] ?? 0, "read" => work.LastRead, _ => work.FavoritedAt ?? 0 };
}
