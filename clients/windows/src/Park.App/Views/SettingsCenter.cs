using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using VirtualKey = Windows.System.VirtualKey;

namespace Park.App.Views;

public static partial class LibraryAndSettingsViews
{
    public static FrameworkElement CreateSettingsView(MainWindow hostWindow) => new SettingsCenter(hostWindow);

    // A pane owns its editors and scroll position for the life of this settings tab.
    private sealed class SettingsPane(NavigationViewItem group, string title, Action<StackPanel> build)
    {
        public NavigationViewItem Group { get; } = group;
        public string Title { get; } = title;
        public NavigationViewItem Item { get; } = MenuItem(title);
        public StackPanel Body { get; } = new() { Spacing = 20, MaxWidth = 760, Padding = new Thickness(20, 16, 20, 40) };
        public ScrollViewer? View { get; private set; }

        public ScrollViewer Create()
        {
            if (View != null) return View;
            build(Body);
            View = new ScrollViewer
            {
                Content = Body,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            View.SizeChanged += (_, args) => Body.Width = Math.Min(Body.MaxWidth, args.NewSize.Width);
            return View;
        }

        public static NavigationViewItem MenuItem(string label, string? groupIcon = null)
        {
            // Native nesting aligns an iconless child with its parent's text.
            // Indent the caption while preserving the full row as a hit target.
            var item = new NavigationViewItem
            {
                SelectsOnInvoked = groupIcon == null,
                Icon = groupIcon == null ? null : new FontIcon { Glyph = groupIcon, FontSize = 16 },
                Content = new TextBlock
                {
                    Text = label,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = ParkTheme.SansFont,
                    FontWeight = groupIcon == null ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(groupIcon == null ? 20 : 0, 0, 0, 0),
                },
            };
            AutomationProperties.SetName(item, label);
            return item;
        }
    }

    private sealed class SettingsCenter : WorkspacePage
    {
        private const double MenuWidth = 248;
        private readonly NavigationView nav = new()
        {
            IsSettingsVisible = false,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsPaneToggleButtonVisible = false,
            IsTitleBarAutoPaddingEnabled = false,
            OpenPaneLength = MenuWidth,
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
        };
        private readonly SplitView split = new()
        {
            DisplayMode = SplitViewDisplayMode.Inline, IsPaneOpen = true, OpenPaneLength = MenuWidth,
            PaneBackground = ParkTheme.Current.Workspace,
            LightDismissOverlayMode = LightDismissOverlayMode.On,
        };
        private readonly TextBlock heading = ParkKit.SerifHeader("", 20);
        private readonly Border editor = new();
        private readonly TextBox search = new()
        {
            PlaceholderText = L.Tr("搜索设置"), IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
            MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        private readonly ListView results = new()
        {
            IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
            MaxWidth = 760, Padding = new Thickness(16), Visibility = Visibility.Collapsed,
        };
        private readonly TextBlock empty = new()
        {
            Text = L.Tr("没有结果"), Margin = new Thickness(20), Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        private readonly List<SettingsPane> panes = [];
        private bool composing, queued;
        private string query = "";

        public SettingsCenter(MainWindow window)
        {
            var browsing = Group(L.Tr("界面与浏览"), "\uE790");
            Add(browsing, L.Tr("外观"), BuildAppearanceSettings);
            Add(browsing, L.Tr("搜索与翻译"), BuildTranslationSettings);
            Add(browsing, L.Tr("内容过滤"), body => BuildBlockSettings(body, window));

            var media = Group(L.Tr("阅读与播放"), "\uE768");
            Add(media, L.Tr("阅读"), BuildReadingSettings);
            Add(media, L.Tr("播放设置"), body => { BuildVideoSettings(body); BuildVoiceSettings(body); });

            var library = Group(L.Tr("书库"), "\uE8F1");
            Add(library, L.Tr("书架与下载"), body => { BuildShelfSettings(body); BuildLibraryUpdateSettings(body); });
            Add(library, L.Tr("订阅与通知"), body => BuildSubscriptionsSettings(body, window));

            var services = Group(L.Tr("站点与服务"), "\uE774");
            Add(services, L.Tr("网络"), BuildNetworkSettings);
            Add(services, L.Tr("AI 服务设置"), BuildModelSettings);

            var data = Group(L.Tr("应用与数据"), "\uE713");
            Add(data, L.Tr("隐私与安全"), body => BuildPrivacySettings(body, window));
            Add(data, L.Tr("存储"), body => body.Children.Add(StorageSettings.Create()));
            Add(data, L.Tr("备份"), body => BuildBackupSettings(body, window));
            Add(data, L.Tr("关于"), body => BuildAboutSettings(body, window));

            var menu = ParkKit.CompactIconButton("\uE700", L.Tr("目录"), () => split.IsPaneOpen = !split.IsPaneOpen);
            var title = ParkKit.SerifHeader(L.Tr("设置"));
            var trail = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
            for (var i = 0; i < 3; i++) trail.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            trail.ColumnDefinitions.Add(new());
            trail.Children.Add(menu);
            trail.Children.Add(title);
            trail.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant,
                MirroredWhenRightToLeft = true });
            heading.VerticalAlignment = VerticalAlignment.Center;
            trail.Children.Add(heading);
            for (var i = 0; i < trail.Children.Count; i++) SetColumn((FrameworkElement)trail.Children[i], i);
            AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Polite);
            AutomationProperties.SetName(search, search.PlaceholderText);
            AutomationProperties.SetName(results, search.PlaceholderText);
            AutomationProperties.SetLiveSetting(empty, AutomationLiveSetting.Polite);
            Tag = new MainWindow.LocalSearchPage(() => search.Focus(FocusState.Keyboard));

            // Keep the menu at its full width during transitions, including when an overlay is closing.
            split.Pane = new Border
            {
                BorderBrush = ParkTheme.Current.OutlineVariant,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = nav,
            };
            split.Content = new Grid { Children = { editor, results, empty } };
            SetContentBody(trail, search, new Grid { Children = { split } });
            SizeChanged += (_, args) =>
            {
                var wide = args.NewSize.Width >= 800;
                var mode = wide ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay;
                if (split.DisplayMode != mode)
                {
                    split.DisplayMode = mode;
                    split.IsPaneOpen = wide;
                }
                menu.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                search.MinWidth = Math.Min(292, Math.Max(0, args.NewSize.Width - 32));
            };
            nav.Expanding += (_, args) =>
            {
                foreach (var group in nav.MenuItems.OfType<NavigationViewItem>())
                    if (group != args.ExpandingItemContainer) group.IsExpanded = false;
            };
            nav.ItemInvoked += (_, args) =>
            {
                // Selecting the current destination again also leaves search.
                if (args.InvokedItemContainer?.Tag is SettingsPane pane && pane.View == editor.Child)
                    Show(pane);
            };
            nav.SelectionChanged += (_, args) =>
            {
                if (args.SelectedItem is NavigationViewItem { Tag: SettingsPane pane } && (pane.View == null || pane.View != editor.Child))
                    Show(pane);
            };
            results.ItemClick += (_, args) =>
            {
                if (args.ClickedItem is FrameworkElement { Tag: Match match }) OpenMatch(match);
            };
            search.TextCompositionStarted += (_, _) => composing = true;
            search.TextCompositionEnded += (_, _) => { composing = false; Search(); };
            search.TextChanged += (_, _) => Search();
            search.KeyDown += (_, args) =>
            {
                if (composing || query.Length == 0) return;
                if (args.Key == VirtualKey.Escape) search.Text = "";
                else if (args.Key == VirtualKey.Enter && results.Items.FirstOrDefault() is FrameworkElement { Tag: Match match })
                    OpenMatch(match);
                else if (args.Key == VirtualKey.Down && results.Items.Count > 0)
                    results.Focus(FocusState.Keyboard);
                else return;
                args.Handled = true;
            };
            Loaded += (_, _) => Search();
            Show(panes[0]);
        }

        private NavigationViewItem Group(string title, string glyph)
        {
            var group = SettingsPane.MenuItem(title, glyph);
            nav.MenuItems.Add(group);
            return group;
        }

        private void Add(NavigationViewItem group, string title, Action<StackPanel> build)
        {
            var pane = new SettingsPane(group, title, build);
            panes.Add(pane);
            pane.Item.Tag = pane;
            group.MenuItems.Add(pane.Item);
        }

        private void Show(SettingsPane pane)
        {
            search.Text = "";
            if (nav.SelectedItem is NavigationViewItem { Tag: SettingsPane previous } && previous.Group != pane.Group)
                nav.SelectedItem = null;
            pane.Group.IsExpanded = true;
            var view = pane.Create();
            if (editor.Child != view) editor.Child = view;
            nav.SelectedItem = pane.Item;
            heading.Text = pane.Title;
            if (split.DisplayMode == SplitViewDisplayMode.Overlay) split.IsPaneOpen = false;
        }

        private sealed record Match(SettingsPane Pane, FrameworkElement Target, string Caption, string Path);

        private static IEnumerable<Match> Matches(SettingsPane pane, string term)
        {
            bool Has(string? value) => value?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;
            var group = AutomationProperties.GetName(pane.Group);
            if (Has(pane.Title) || Has(group))
                yield return new(pane, pane.Body, pane.Title, group);

            foreach (var card in pane.Body.Children.OfType<FrameworkElement>())
            {
                if (card.Tag is SettingsIndex index)
                {
                    // Prefer the individual control when the footer repeats its label.
                    var titleMatch = Has(index.Title) && pane.Title != index.Title;
                    if (titleMatch || (Has(index.Footer) && !index.Rows.Any(entry => Has(entry.Caption))))
                        yield return new(pane, card, index.Title, pane.Title);
                    var path = pane.Title == index.Title ? pane.Title : $"{pane.Title}  ›  {index.Title}";
                    foreach (var (row, caption) in index.Rows)
                    {
                        if (!Has(caption)) continue;
                        var labels = caption.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                        // Expose the matched field inside static reader panels, never editor values.
                        var label = row.Child is Expander ? labels.FirstOrDefault(Has) : labels.FirstOrDefault();
                        if (string.IsNullOrWhiteSpace(label) || label == index.Title) continue;
                        yield return new(pane, row, label, path);
                    }
                }
                else if (card is Expander { Header: string header } expander &&
                         (Has(header) || Has(AutomationProperties.GetHelpText(expander))))
                    yield return new(pane, card, header, pane.Title);
            }
        }

        private static Grid ResultRow(Match match)
        {
            var row = new Grid { Tag = match, ColumnSpacing = 12, Margin = new Thickness(4, 8, 4, 8) };
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = match.Caption, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = match.Path, TextWrapping = TextWrapping.Wrap, FontSize = 12,
                        Foreground = ParkTheme.Current.OnSurfaceVariant },
                },
            });
            var arrow = new FontIcon { Glyph = "\uE76C", FontSize = 12, MirroredWhenRightToLeft = true,
                Foreground = ParkTheme.Current.OnSurfaceVariant };
            SetColumn(arrow, 1);
            row.Children.Add(arrow);
            AutomationProperties.SetName(row, $"{match.Caption} · {match.Path}");
            return row;
        }

        private void Search()
        {
            if (composing || !IsLoaded) return;
            var term = search.Text.Trim();
            if (term == query) return;
            // Read localized captions one pane at a time, without mounting inactive forms.
            if (term.Length > 0 && panes.FirstOrDefault(p => p.View == null) is { } pending)
            {
                if (!queued) queued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    queued = false;
                    if (!IsLoaded || composing || search.Text.Trim().Length == 0) return;
                    pending.Create();
                    Search();
                });
                return;
            }

            query = term;
            results.Items.Clear();
            var searching = term.Length > 0;
            if (searching)
            {
                heading.Text = search.PlaceholderText;
                var matches = panes.SelectMany(p => Matches(p, term))
                    .OrderBy(m => m.Caption.Equals(term, StringComparison.CurrentCultureIgnoreCase) ? 0
                        : m.Caption.Contains(term, StringComparison.CurrentCultureIgnoreCase) ? 1 : 2);
                foreach (var match in matches) results.Items.Add(ResultRow(match));
            }
            else if (nav.SelectedItem is NavigationViewItem { Tag: SettingsPane current })
                heading.Text = current.Title;
            editor.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = searching && results.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            results.Visibility = results.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (results.Items.Count > 0) results.ScrollIntoView(results.Items[0]);
        }

        private void OpenMatch(Match match)
        {
            Show(match.Pane);
            var target = match.Target;
            var expander = target as Expander ?? (target as Border)?.Child as Expander;
            if (expander != null) expander.IsExpanded = true;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!target.IsLoaded || query.Length > 0 || editor.Child != match.Pane.View) return;
                target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            });
        }
    }
}
