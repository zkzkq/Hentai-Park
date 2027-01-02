using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Theme;
using Park.App.Shell;
using Park.App.Services;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Engine.Sources;

namespace Park.App.Views;

public static partial class LibraryAndSettingsViews
{
    private sealed class SiteFilters
    {
        private readonly TextBox search = new() { PlaceholderText = L.Tr("搜索站点"), VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox category = new() { MinWidth = 140, MaxWidth = 240, VerticalAlignment = VerticalAlignment.Center };
        public Grid Bar { get; } = new() { ColumnSpacing = 8 };
        public bool Active => category.SelectedIndex > 0 || !string.IsNullOrWhiteSpace(search.Text);
        public event Action? Changed;

        public void FocusSearch() => search.Focus(FocusState.Keyboard);

        public SiteFilters()
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, search.PlaceholderText);
            Bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Bar.Children.Add(search);
            Grid.SetColumn(category, 1);
            Bar.Children.Add(category);
            search.TextChanged += (_, _) => Changed?.Invoke();
            category.SelectionChanged += (_, _) => { if (!updating) Changed?.Invoke(); };
        }

        private bool updating;
        private string[] ids = [];
        public void Categories(IEnumerable<string?> categories)
        {
            var next = categories.Select(id => string.IsNullOrWhiteSpace(id) ? "other" : id)
                .Distinct().OrderBy(id => L.DomainDisplayName(id)).ToArray();
            if (category.ItemsSource != null && ids.SequenceEqual(next)) return;
            var previous = category.SelectedIndex > 0 ? ids[category.SelectedIndex - 1] : "";
            updating = true;
            ids = next;
            category.ItemsSource = new[] { L.Tr("全部分类") }.Concat(ids.Select(id => L.DomainDisplayName(id))).ToArray();
            category.SelectedIndex = Array.IndexOf(ids, previous) + 1;
            updating = false;
        }

        public bool Matches(string key, string name, string? domain, string? description)
        {
            if (string.IsNullOrWhiteSpace(domain)) domain = "other";
            if (category.SelectedIndex > 0 && ids[category.SelectedIndex - 1] != domain) return false;
            var q = search.Text.Trim();
            return q.Length == 0 || new[] { key, name, domain, L.DomainDisplayName(domain), description }
                .Any(value => value?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);
        }

        public bool Matches(InstalledSourceRecord site) =>
            Matches(site.Key, site.Manifest.Name, site.Manifest.Category, site.Manifest.Description);
    }

    private static FrameworkElement RepositoryActions(TextBlock status, Action refresh, SiteFilters filters, Button batch, FrameworkElement? lifecycleOwner = null)
    {
        var manager = AppHost.Instance.Sources;
        var tools = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        var lifetime = new CancellationTokenSource();
        var updates = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = ParkTheme.Current.Primary, Visibility = Visibility.Collapsed };
        updates.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            updates.Visibility = string.IsNullOrEmpty(updates.Text) ? Visibility.Collapsed : Visibility.Visible);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        var scanning = false;
        var scannedOnce = false;
        async Task CountUpdates()
        {
            if (scanning || lifetime.IsCancellationRequested) return;
            scanning = true;
            var token = lifetime.Token;
            var count = 0;
            try
            {
                foreach (var url in manager.RepositoryUrls)
                {
                    if (token.IsCancellationRequested) return;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    try
                    {
                        var rows = await manager.CheckRepositoryAsync(url, timeout.Token);
                        count += rows.Count(row => manager.IsRegistered(row.Key));
                    }
                    catch (Exception) { continue; }
                }
                if (!token.IsCancellationRequested)
                {
                    scannedOnce = true;
                    updates.Text = count > 0 ? L.Tr("更新全部") + $" ({count})" : "";
                }
            }
            finally { scanning = false; }
        }
        timer.Tick += async (_, _) => await CountUpdates();
        async void Activate()
        {
            if (lifetime.IsCancellationRequested) lifetime = new CancellationTokenSource();
            timer.Start();
            if (!scannedOnce) await CountUpdates();
        }
        void Deactivate()
        {
            timer.Stop();
            lifetime.Cancel();
        }
        tools.Loaded += (_, _) => { if (lifecycleOwner is null || SectionLifecycle.IsActive(lifecycleOwner)) Activate(); };
        tools.Unloaded += (_, _) => Deactivate();
        if (lifecycleOwner is not null)
        {
            SectionLifecycle.OnActivated(lifecycleOwner, Activate);
            SectionLifecycle.OnDeactivated(lifecycleOwner, Deactivate);
        }
        var add = ParkKit.PrimaryButton(L.Tr("添加站点"), "\uE710");
        var menu = new MenuFlyout();
        var check = ParkKit.DropDownButton(L.Tr("检查更新"), menu, "\uE895");
        tools.Children.Add(add);
        tools.Children.Add(check);
        tools.Children.Add(batch);
        var pausedList = new StackPanel { Spacing = 4 };
        tools.Children.Add(pausedList);
        void RefreshPaused()
        {
            pausedList.Children.Clear();
            var paused = manager.PausedPlugins;
            foreach (var item in paused)
                pausedList.Children.Add(new TextBlock { Text = $"{item.Name} · {L.Tr("已暂停使用")} · {PluginReason(item.Restriction!)}",
                    TextWrapping = TextWrapping.Wrap });
            if (paused.Any(item => item.Restriction?.Kind == "minimum"))
            {
                var upgrade = ParkKit.TonalButton(L.Tr("检查软件更新"));
                upgrade.Click += async (_, _) => {
                    if (MainWindow.OwnerOf(tools) is { } owner) await CheckSoftware(owner, tools, false);
                };
                pausedList.Children.Add(upgrade);
            }
            pausedList.Visibility = paused.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        RefreshPaused();
        async Task RunAction(Func<Task> run)
        {
            if (!tools.IsLoaded || !add.IsEnabled) return;
            add.IsEnabled = check.IsEnabled = batch.IsEnabled = false;
            status.Visibility = Visibility.Collapsed;
            try { await run(); }
            catch (OperationCanceledException) { }
            catch { ShowStatus("加载失败"); }
            finally
            {
                add.IsEnabled = check.IsEnabled = batch.IsEnabled = true;
                if (tools.IsLoaded) { RefreshPaused(); refresh(); }
            }
        }
        void UpdateAction(string label, string glyph, Func<Task> run)
        {
            var item = new MenuFlyoutItem { Text = L.Tr(label), Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) => await RunAction(run);
            menu.Items.Add(item);
        }
        void ShowStatus(string key)
        {
            status.Text = L.Tr(key);
            status.Visibility = Visibility.Visible;
        }
        async Task<bool> Confirm(string title, UIElement body, string action)
        {
            var dialog = ParkKit.CreateDialog(tools.XamlRoot, L.Tr(title), body,
                primary: L.Tr(action), close: L.Tr("取消"));
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        async Task Browse(Uri? newIndex)
        {
            var entries = new List<RepositoryItem>();
            var failures = false;
            IReadOnlyList<Uri> urls = newIndex == null ? manager.RepositoryUrls : [newIndex];
            foreach (var url in urls)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    var candidates = await manager.CheckRepositoryAsync(url, timeout.Token, includeRestricted: true);
                    entries.AddRange(candidates.Where(item => newIndex != null || manager.IsRegistered(item.Key)));
                }
                catch when (!lifetime.IsCancellationRequested) { failures = true; }
            }
            lifetime.Token.ThrowIfCancellationRequested();
            if (entries.Count == 0)
            {
                ShowStatus(failures ? "加载失败" : "站点已是最新版本");
                return;
            }
            var items = new StackPanel { Spacing = 4 };
            var rows = new List<(RepositoryItem Item, CheckBox Check, bool Default)>();
            var filter = new SiteFilters();
            filter.Categories(entries.Select(item => item.Category));
            var all = new CheckBox { Content = L.Tr("全选"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = ParkTheme.Current.OnSurfaceVariant };
            var only = ParkKit.TonalButton(L.Tr("仅选当前结果"));
            var empty = new TextBlock { Text = L.Tr("没有找到"), Foreground = ParkTheme.Current.OnSurfaceVariant };
            var content = new StackPanel { Spacing = 8 };
            if (newIndex != null) content.Children.Add(new TextBlock {
                Text = L.Tr("新站点默认全选，安装后启用。"), TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5, Foreground = ParkTheme.Current.OnSurfaceVariant
            });
            content.Children.Add(filter.Bar);
            content.Children.Add(new FlowWrapPanel { HorizontalSpacing = 12, VerticalSpacing = 6, Children = { all, count, only } });
            content.Children.Add(empty);
            content.Children.Add(new ScrollViewer { MaxHeight = 360, Content = items });
            var dialog = ParkKit.CreateDialog(tools.XamlRoot,
                L.Tr(newIndex == null ? "第三方站点更新" : "选择要安装的站点"),
                content,
                primary: L.Tr(newIndex == null ? "更新全部" : "安装"),
                secondary: entries.Any(item => item.Restriction?.Kind == "minimum") ? L.Tr("检查软件更新") : null,
                close: L.Tr("取消"));
            static string TypeLabel(string? type) => type switch
            {
                "video" => L.Tr("视频"),
                "comic" => L.Tr("漫画"),
                "novel" => L.Tr("小说"),
                "voice" => L.Tr("音频"),
                "game" => L.Tr("游戏"),
                "tavern" => L.Tr("酒馆"),
                "article" => L.Tr("文章"),
                _ => type ?? ""
            };
            foreach (var item in entries)
            {
                var box = new StackPanel { Spacing = 2, Padding = new Thickness(0, 4, 0, 4) };
                box.Children.Add(new TextBlock { Text = $"{item.Name} · {item.Key}", TextWrapping = TextWrapping.Wrap });
                var meta = string.Join(" · ", new[]
                {
                    string.IsNullOrWhiteSpace(item.Category) ? null : L.DomainDisplayName(item.Category),
                    string.IsNullOrWhiteSpace(item.Version) ? null : $"v{item.Version}",
                    string.IsNullOrWhiteSpace(item.Type) ? null : TypeLabel(item.Type),
                    item.RepositoryUrl.Host
                }.Where(part => !string.IsNullOrWhiteSpace(part)));
                box.Children.Add(new TextBlock
                {
                    Text = meta,
                    FontSize = 12,
                    Foreground = ParkTheme.Current.OnSurfaceVariant,
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(item.Description))
                {
                    box.Children.Add(new TextBlock
                    {
                        Text = item.Description,
                        FontSize = 12,
                        Foreground = ParkTheme.Current.OnSurfaceVariant,
                        TextWrapping = TextWrapping.Wrap,
                        MaxLines = 2,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                var initial = item.Restriction == null && (newIndex == null || !manager.IsRegistered(item.Key));
                if (item.Restriction is { } reason) box.Children.Add(new TextBlock { Text = PluginReason(reason), TextWrapping = TextWrapping.Wrap });
                else if (!initial) box.Children.Add(new TextBlock { Text = L.Tr("已安装") });
                var check = new CheckBox { Content = box, IsEnabled = item.Restriction == null, IsChecked = initial, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                check.Click += (_, _) => Sync();
                rows.Add((item, check, initial));
                items.Children.Add(check);
            }
            void Sync()
            {
                var n = rows.Count(r => r.Check.IsChecked == true);
                var defaults = rows.Where(r => r.Default).ToArray();
                dialog.IsPrimaryButtonEnabled = n > 0;
                count.Text = L.Tr("已选 {count}").Replace("{count}", n.ToString());
                all.IsEnabled = defaults.Length > 0 || n > 0;
                all.IsChecked = defaults.Length == 0 ? n > 0 : defaults.All(r => r.Check.IsChecked == true);
            }
            void ApplyFilter()
            {
                foreach (var (item, check, _) in rows)
                    check.Visibility = filter.Matches(item.Key, item.Name, item.Category, item.Description)
                        ? Visibility.Visible : Visibility.Collapsed;
                empty.Visibility = rows.Any(r => r.Check.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
                only.Visibility = filter.Active ? Visibility.Visible : Visibility.Collapsed;
                only.IsEnabled = rows.Any(r => r.Default && r.Check.Visibility == Visibility.Visible);
            }
            filter.Changed += ApplyFilter;
            all.Click += (_, _) => {
                foreach (var (_, check, initial) in rows)
                    if (initial || all.IsChecked != true) check.IsChecked = all.IsChecked;
                Sync();
            };
            only.Click += (_, _) => {
                foreach (var (_, check, initial) in rows)
                    check.IsChecked = initial && check.Visibility == Visibility.Visible;
                Sync();
            };
            ApplyFilter();
            Sync();
            var action = await dialog.ShowAsync();
            if (action == ContentDialogResult.Secondary && MainWindow.OwnerOf(tools) is { } window)
                await CheckSoftware(window, tools, false);
            if (action != ContentDialogResult.Primary) return;
            var selected = rows.Where(r => r.Item.Restriction == null && r.Check.IsChecked == true).Select(r => r.Item).ToList();
            var incompatible = new List<string>();
            foreach (var item in selected)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try { await manager.InstallAsync(item, timeout.Token); }
                catch (PluginVersionException error) { incompatible.Add(item.Name + " · " + PluginReason(error.Reason)); }
                catch when (!lifetime.IsCancellationRequested) { failures = true; }
            }
            if (failures) ShowStatus("部分站点更新失败");
            if (incompatible.Count > 0 && !lifetime.IsCancellationRequested)
            {
                status.Text = string.Join("\n", incompatible);
                status.Visibility = Visibility.Visible;
            }
            if (selected.Count > 0) await CountUpdates();
        }
        add.Click += async (_, _) => await RunAction(async () =>
        {
            var address = new TextBox { PlaceholderText = "https://…/index.json" };
            if (await Confirm("添加站点", address, "确定"))
                await Browse(new Uri(address.Text.Trim(), UriKind.Absolute));
        });
        UpdateAction("检查官方插件更新", "\uE72C", () => ReviewOfficialUpdates(tools, false, lifetime.Token, ShowStatus));
        UpdateAction("第三方站点更新", "\uE895", () => Browse(null));
        batch.Click += async (_, _) => await RunAction(async () =>
        {
            var available = manager.AllSources.Where(filters.Matches).ToList();
            if (available.Count == 0) { ShowStatus("没有找到"); return; }
            var list = new ListView { MaxHeight = 320, SelectionMode = ListViewSelectionMode.Multiple };
            foreach (var site in available) list.Items.Add($"{site.Manifest.Name} ({site.Key})");
            var operation = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var label in new[] { "启用", "停用", "置顶", "置底", "选择分类", "卸载" })
                operation.Items.Add(L.Tr(label));
            operation.SelectedIndex = 0;
            var domains = AppSettings.Instance.DomainOrder.ToArray();
            var picker = new ComboBox {
                ItemsSource = new[] { L.Tr("使用站点默认") }.Concat(domains.Select(x => L.DomainDisplayName(x))).ToArray(),
                SelectedIndex = 0, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var all = new CheckBox { Content = L.Tr("全选"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = ParkTheme.Current.OnSurfaceVariant };
            var selection = new FlowWrapPanel { HorizontalSpacing = 12, VerticalSpacing = 6, Children = { all, count } };
            var content = new StackPanel { Spacing = 8, Children = { operation, picker, selection, list } };
            var confirm = ParkKit.CreateDialog(tools.XamlRoot, L.Tr("批量操作"), content,
                primary: L.Tr("确定"), close: L.Tr("取消"));
            confirm.IsPrimaryButtonEnabled = false;
            string? Override() => picker.SelectedIndex > 0 ? domains[picker.SelectedIndex - 1] : null;
            HashSet<string> Targets() => list.SelectedItems.Select(row => available[list.Items.IndexOf(row)])
                .Where(site => operation.SelectedIndex switch {
                    0 => !site.Enabled, 1 => site.Enabled, 4 => picker.SelectedIndex >= 0 && site.CategoryOverride != Override(),
                    5 => !site.IsBuiltIn, _ => true
                }).Select(site => site.Key).ToHashSet(StringComparer.Ordinal);
            List<string> Reordered(HashSet<string> keys) => manager.ManualOrder
                .OrderBy(s => keys.Contains(s.Key) == (operation.SelectedIndex == 3)).Select(s => s.Key).ToList();
            void UpdateSelection()
            {
                picker.Visibility = operation.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
                var n = list.SelectedItems.Count;
                all.IsChecked = n == 0 ? false : n == available.Count ? true : null;
                count.Text = $"{n} / {available.Count}";
                var targets = Targets();
                confirm.IsPrimaryButtonEnabled = targets.Count > 0 && (operation.SelectedIndex is not (2 or 3) ||
                    !Reordered(targets).SequenceEqual(manager.ManualOrder.Select(site => site.Key)));
                confirm.PrimaryButtonText = confirm.IsPrimaryButtonEnabled ? $"{L.Tr("确定")} ({targets.Count})" : L.Tr("确定");
            }
            all.Click += (_, _) => {
                if (list.SelectedItems.Count < available.Count) list.SelectAll();
                else list.SelectedItems.Clear();
                UpdateSelection();
            };
            list.SelectionChanged += (_, _) => UpdateSelection();
            picker.SelectionChanged += (_, _) => UpdateSelection();
            operation.SelectionChanged += (_, _) => UpdateSelection();
            UpdateSelection();
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            var keys = Targets();
            if (keys.Count == 0) return;
            switch (operation.SelectedIndex)
            {
                case 0:
                case 1:
                    foreach (var key in keys) await manager.SetSourceEnabledAsync(key, operation.SelectedIndex == 0);
                    break;
                case 2:
                case 3:
                    await manager.SaveOrderAsync(Reordered(keys));
                    break;
                case 4 when picker.SelectedIndex >= 0:
                    foreach (var key in keys) await manager.SetCategoryAsync(key, Override());
                    break;
                case 5:
                    var uninstall = available.Where(s => !s.IsBuiltIn && keys.Contains(s.Key)).ToList();
                    if (uninstall.Count == 0) { ShowStatus("第三方站点"); break; }
                    var names = new ListView { MaxHeight=320, ItemsSource=uninstall.Select(s => s.Manifest.Name).ToList() };
                    if (await Confirm("卸载所选第三方站点？", names, "卸载"))
                        foreach (var site in uninstall) await manager.UninstallAsync(site.Key);
                    break;
            }
        });
        tools.Children.Add(updates);
        return tools;
    }
}
