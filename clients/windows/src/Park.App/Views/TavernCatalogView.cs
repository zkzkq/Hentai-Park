using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Library;
using Park.Native.Bindings;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Park.App.Views;

internal static class TavernCatalogView
{
    public static FrameworkElement Create(MainWindow window, string? sessionId = null)
    {
        var colors = ParkTheme.Current;
        var db = AppHost.Instance.Library.Database;
        var page = new WorkspacePage();

        var importMenu = new MenuFlyout();
        var bookItem = new MenuFlyoutItem { Text = L.Tr("JSON 世界书"), Icon = new FontIcon { Glyph = "\uE736" } };
        var cardItem = new MenuFlyoutItem { Text = L.Tr("PNG 或 JSON 角色卡"), Icon = new FontIcon { Glyph = "\uE77B" } };
        var sessionItem = new MenuFlyoutItem { Text = L.Tr("会话") + " / " + L.Tr("备份"), Icon = new FontIcon { Glyph = "\uE8BD" } };
        importMenu.Items.Add(bookItem);
        importMenu.Items.Add(cardItem);
        importMenu.Items.Add(sessionItem);

        var headerActions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var upload = ParkKit.DropDownButton(L.Tr("导入"), importMenu, "\uE8E5");
        var fresh = ParkKit.PrimaryButton(L.Tr("新建") + " " + L.Tr("世界书"), "\uE710");
        var refresh = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        headerActions.Children.Add(refresh);
        headerActions.Children.Add(upload);
        headerActions.Children.Add(fresh);

        var body = new Grid { RowSpacing = 12 };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var search = new TextBox
        {
            PlaceholderText = L.Tr("搜索"),
            MinWidth = 220,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, L.Tr("搜索"));
        ToolTipService.SetToolTip(search, L.Tr("搜索") + " (Ctrl+F)");
        page.Tag = new MainWindow.LocalSearchPage(() => search.Focus(FocusState.Keyboard));

        var sort = new ComboBox
        {
            Header = L.Tr("排序"),
            ItemsSource = new[] { L.Tr("最近更新"), L.Tr("名称") },
            SelectedIndex = 0,
            MinWidth = 148,
        };
        var branches = new CheckBox
        {
            Content = L.Tr("分支会话"),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        var filterRow = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterRow.Children.Add(search);
        Grid.SetColumn(sort, 1); filterRow.Children.Add(sort);
        Grid.SetColumn(branches, 2); filterRow.Children.Add(branches);
        body.Children.Add(filterRow);

        var actionBar = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        var view = ParkKit.TonalButton(L.Tr("查看世界书"), "\uE8A5");
        var edit = ParkKit.TonalButton(L.Tr("编辑世界书"), "\uE70F");
        var pin = ParkKit.TonalButton(L.Tr("置顶"), "\uE718");
        var versions = ParkKit.TonalButton(L.Tr("文本版本历史"), "\uE81C");
        var remove = ParkKit.DangerButton(L.Tr("删除"), glyph: "\uE74D");
        view.IsEnabled = edit.IsEnabled = pin.IsEnabled = versions.IsEnabled = remove.IsEnabled = false;
        actionBar.Children.Add(view);
        actionBar.Children.Add(edit);
        actionBar.Children.Add(pin);
        actionBar.Children.Add(versions);
        actionBar.Children.Add(remove);

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Foreground = colors.OnSurfaceVariant,
            Visibility = Visibility.Collapsed,
        };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        var controlsStack = new StackPanel { Spacing = 8, Children = { actionBar, status } };
        Grid.SetRow(controlsStack, 1);
        body.Children.Add(controlsStack);

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            Padding = new Thickness(0, 0, 0, 24),
        };
        var importAction = ParkKit.PrimaryButton(L.Tr("导入"), "\uE8E5");
        importAction.Flyout = importMenu;
        var emptyState = ParkKit.EmptyState("\uE8BD", L.Tr("还没有保存角色卡或世界书"), action: importAction);
        emptyState.Visibility = Visibility.Collapsed;
        var listHost = new Grid { Children = { list, emptyState } };
        Grid.SetRow(listHost, 2);
        body.Children.Add(listHost);

        CancellationTokenSource? lifetime = null;
        TavernEntry[] entries = [];
        bool busy = false;

        void Update()
        {
            list.IsEnabled = search.IsEnabled = sort.IsEnabled = branches.IsEnabled = !busy;
            var selected = list.SelectedItem as TavernCatalogRow;
            filterRow.Visibility = entries.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            upload.Visibility = entries.Length == 0 && !busy ? Visibility.Collapsed : Visibility.Visible;
            emptyState.Visibility = entries.Length == 0 && !busy ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = entries.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            actionBar.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
            edit.Visibility = selected?.Kind == "lorebook" ? Visibility.Visible : Visibility.Collapsed;
            pin.Visibility = remove.Visibility = versions.Visibility =
                selected is null || selected.Kind == "session" ? Visibility.Collapsed : Visibility.Visible;
            view.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
            fresh.IsEnabled = !busy;
            edit.IsEnabled = !busy && selected?.Kind == "lorebook";
            pin.IsEnabled = remove.IsEnabled = versions.IsEnabled = !busy && selected is not null && selected.Kind != "session";
            view.IsEnabled = !busy && selected?.Kind is "lorebook" or "session" or "character";
            ParkKit.SetTonalButtonLabel(view, L.Tr(selected?.Kind switch { "session" => "会话", "character" => "角色卡", _ => "查看世界书" }));
            ParkKit.SetButtonGlyph(view, selected?.Kind switch { "session" => "\uE8BD", "character" => "\uE77B", _ => "\uE736" });
            ParkKit.SetTonalButtonLabel(pin, L.Tr(selected?.Pinned == true ? "取消置顶" : "置顶"));
        }

        void Filter(string? id = null)
        {
            var keep = id ?? (list.SelectedItem as TavernCatalogRow)?.Id;
            var q = search.Text.Trim();
            var visible = TavernCatalogRows.Build(entries, q, sort.SelectedIndex == 1, branches.IsChecked == true);
            list.ItemsSource = visible;
            list.SelectedItem = visible.FirstOrDefault(e => e.Id == keep);
            Update();
        }

        async Task Act(Func<CancellationToken, Task<string?>> change, string failure = "加载失败", string? conflict = null)
        {
            if (busy || lifetime is null) return;
            var ct = lifetime.Token;
            busy = true; upload.IsEnabled = refresh.IsEnabled = false; Update(); status.Text = "";
            try
            {
                var id = await change(ct);
                ct.ThrowIfCancellationRequested();
                entries = await db.TavernCatalogAsync(ct);
                ct.ThrowIfCancellationRequested();
                Filter(id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (StorageException.Conflict) when (conflict != null) { status.Foreground = colors.Error; status.Text = L.Tr(conflict); }
            catch { status.Foreground = colors.Error; status.Text = L.Tr(failure); }
            finally { busy = false; upload.IsEnabled = refresh.IsEnabled = true; Update(); }
        }

        async Task OpenItemAsync(TavernCatalogRow selected)
        {
            if (selected.Kind == "character")
            {
                await Act(async ct => { await TavernCharacterView.ShowAsync(db, selected.Id, selected.Title, window, page.XamlRoot, ct); return selected.Id; });
                return;
            }
            if (selected.Kind == "session")
            {
                TavernSessionView.Open(window, db, selected.Id, selected.Title);
                return;
            }
            await Act(async ct =>
            {
                var lines = await db.TavernBookAsync(selected.Id, ct);
                ct.ThrowIfCancellationRequested();
                var panel = new StackPanel { Spacing = 8 };
                var rows = new ListView { ItemsSource = lines, DisplayMemberPath = nameof(TavernBookLine.Label), MaxHeight = 200 };
                var detailText = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
                rows.SelectionChanged += (_, _) => detailText.Text = (rows.SelectedItem as TavernBookLine)?.Text ?? "";
                if (lines.Length > 0) rows.SelectedIndex = 0; else detailText.Text = L.Tr("没有世界书词条");
                panel.Children.Add(rows);
                panel.Children.Add(new ScrollViewer { Content = detailText, MaxHeight = 240 });
                if (lines.Length > 0) panel.Children.Add(TavernLorePreviewView.Create(db, selected.Id, ct));
                var dialog = ParkKit.CreateDialog(page.XamlRoot, selected.Title,
                    new ScrollViewer { Content = panel, MaxHeight = 520 }, close: L.Tr("完成"));
                await dialog.ShowAsync();
                return selected.Id;
            });
        }

        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not TavernCatalogRow item) return;
            var entry = item.Entry;
            var glyph = entry.Kind switch
            {
                "character" => "\uE77B",
                "lorebook" => "\uE736",
                _ => "\uE8BD",
            };
            var type = L.Tr(entry.Kind switch
            {
                "character" => "角色卡",
                "lorebook" => "世界书",
                _ => entry.ParentId == null ? "会话" : "分支会话",
            });
            var parts = new List<string> { type };
            if (entry.Kind == "session")
            {
                parts.Add(L.Tr("{count} 条消息", new Dictionary<string, object?> { ["count"] = entry.MessageCount }));
                if (entry.HasDraft) parts.Add(L.Tr("草稿"));
                parts.Add("#" + entry.Id[..Math.Min(8, entry.Id.Length)]);
            }
            if (entry.UpdatedMs is >= 0 and <= 253402300799999)
                parts.Add(DateTimeOffset.FromUnixTimeMilliseconds(entry.UpdatedMs).ToLocalTime().ToString("g"));
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(4, 8, 4, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var iconBadge = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(8),
                Background = colors.ContainerHigh, VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = item.Pinned ? colors.Primary : colors.OnSurfaceVariant },
            };
            row.Children.Add(iconBadge);
            var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = (item.Pinned ? "📌 " : "") + item.Label,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            textStack.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", parts),
                FontSize = 12,
                Foreground = colors.OnSurfaceVariant,
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrWhiteSpace(entry.Preview))
                textStack.Children.Add(new TextBlock
                {
                    Text = entry.Preview, FontSize = 12.5,
                    Foreground = colors.OnSurfaceVariant, MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            Grid.SetColumn(textStack, 1);
            row.Children.Add(textStack);
            var container = args.ItemContainer;
            container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            container.ContentTemplate = null;
            container.Content = row;
            container.ContextRequested -= OnContextRequested;
            container.ContextRequested += OnContextRequested;
            void OnContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
            {
                list.SelectedItem = item;
                var menu = new MenuFlyout();
                var openItem = new MenuFlyoutItem { Text = L.Tr(item.Kind switch { "session" => "会话", "character" => "角色卡", _ => "查看世界书" }) };
                openItem.Click += async (_, _) => await OpenItemAsync(item);
                menu.Items.Add(openItem);
                if (item.Kind == "lorebook")
                {
                    var editItem = new MenuFlyoutItem { Text = L.Tr("编辑世界书") };
                    editItem.Click += async (_, _) => await Act(async ct => (await TavernLoreEditorView.Show(db, item.Id, window, page.XamlRoot, ct)) ?? item.Id, "保存失败，请重试");
                    menu.Items.Add(editItem);
                }
                if (item.Kind != "session")
                {
                    var pinItem = new MenuFlyoutItem { Text = L.Tr(item.Pinned ? "取消置顶" : "置顶") };
                    pinItem.Click += async (_, _) => await Act(async ct => { await db.PinTavernAsync(item.Id, !item.Pinned, ct); return item.Id; }, "保存失败");
                    menu.Items.Add(pinItem);
                    var delItem = new MenuFlyoutItem { Text = L.Tr("删除"), Foreground = colors.Error };
                    delItem.Click += async (_, _) =>
                    {
                        var dlg = ParkKit.CreateDialog(page.XamlRoot, L.Tr("删除已保存的资源？"),
                            new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap },
                            primary: L.Tr("删除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
                            await Act(async ct => { await db.DeleteTavernAsync(item.Id, ct); return null; }, "删除失败，请重试", "请先删除使用此资源的会话");
                    };
                    menu.Items.Add(delItem);
                }
                e.Handled = true;
                var opts = new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions();
                if (e.TryGetPosition(container, out var pt)) opts.Position = pt;
                menu.ShowAt(container, opts);
            }
            args.Handled = true;
        };

        list.DoubleTapped += async (_, _) =>
        {
            if (list.SelectedItem is TavernCatalogRow selected && !busy)
                await OpenItemAsync(selected);
        };
        list.SelectionChanged += (_, _) => Update();
        search.TextChanged += (_, _) => Filter();
        sort.SelectionChanged += (_, _) => Filter();
        branches.Click += (_, _) => Filter();

        versions.Click += async (_, _) =>
        {
            if (list.SelectedItem is not TavernCatalogRow e || e.Kind == "session") return;
            await Act(async ct =>
            {
                var revisions = await db.TavernVersionsAsync(e.Id, ct);
                ct.ThrowIfCancellationRequested();
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Text = L.Tr("没有找到") };
                var dates = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = revisions.Select(r => DateTimeOffset.FromUnixTimeMilliseconds(r.SavedAt).ToLocalTime().ToString("G")).ToArray() };
                dates.SelectionChanged += (_, _) => { if (dates.SelectedIndex >= 0) text.Text = revisions[dates.SelectedIndex].Content; };
                if (revisions.Length > 0) dates.SelectedIndex = 0;
                else dates.Visibility = Visibility.Collapsed;
                var pane = new StackPanel { Spacing = 8, Children = { dates, new ScrollViewer { MaxHeight = 380, Content = text } } };
                await ParkKit.CreateDialog(page.XamlRoot, L.Tr("文本版本历史"), pane, close: L.Tr("完成")).ShowAsync();
                return e.Id;
            });
        };
        remove.Click += async (_, _) =>
        {
            if (list.SelectedItem is not TavernCatalogRow e || e.Kind == "session") return;
            await Act(async ct =>
            {
                var dlg = ParkKit.CreateDialog(page.XamlRoot, L.Tr("删除已保存的资源？"),
                    new TextBlock { Text = e.Title, TextWrapping = TextWrapping.Wrap },
                    primary: L.Tr("删除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return e.Id;
                ct.ThrowIfCancellationRequested();
                await db.DeleteTavernAsync(e.Id, ct);
                return null;
            }, "删除失败，请重试", "请先删除使用此资源的会话");
        };
        view.Click += async (_, _) =>
        {
            if (list.SelectedItem is TavernCatalogRow selected) await OpenItemAsync(selected);
        };
        fresh.Click += async (_, _) => await Act(ct => TavernLoreEditorView.Show(db, null, window, page.XamlRoot, ct), "保存失败，请重试");
        edit.Click += async (_, _) => { if (list.SelectedItem is TavernCatalogRow { Kind: "lorebook" } book) await Act(async ct => (await TavernLoreEditorView.Show(db, book.Id, window, page.XamlRoot, ct)) ?? book.Id, "保存失败，请重试"); };
        refresh.Click += async (_, _) => await Act(_ => Task.FromResult<string?>(null));
        pin.Click += async (_, _) => { if (list.SelectedItem is TavernCatalogRow e && e.Kind != "session") await Act(async ct => { await db.PinTavernAsync(e.Id, !e.Pinned, ct); return e.Id; }, "保存失败"); };

        async Task Import(string kind) => await Act(async ct =>
        {
            var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(".json");
            if (kind == "character") picker.FileTypeFilter.Add(".png");
            InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(window));
            var file = await picker.PickSingleFileAsync(); ct.ThrowIfCancellationRequested(); if (file is null) return null;
            using var input = await file.OpenStreamForReadAsync();
            if (kind == "lorebook") return await db.ImportTavernBookAsync(input, ct);
            if (kind == "character") return await db.ImportTavernCardAsync(input, ct);
            await db.ImportTavernFileAsync(input, ct); return null;
        }, "导入失败，请检查文件格式");
        bookItem.Click += async (_, _) => await Import("lorebook");
        cardItem.Click += async (_, _) => await Import("character");
        sessionItem.Click += async (_, _) => await Import("session");

        void OpenRequestedSession()
        {
            if (sessionId is not { } id || busy || !window.OwnsActivePage(page)) return;
            var found = entries.FirstOrDefault(x => x.Id == id && x.Kind == "session");
            sessionId = null;
            if (found == null) { status.Foreground = colors.Error; status.Text = L.Tr("没有找到"); return; }
            TavernSessionView.Open(window, db, id, found.Title);
        }

        page.SetContentBody(ParkKit.SerifHeader(L.Tr("角色卡与世界书"), 26), headerActions, body, maxWidth: 1120);
        page.Loaded += async (_, _) =>
        {
            lifetime = new CancellationTokenSource();
            window.ActiveTabChanged += OpenRequestedSession;
            await Act(_ => Task.FromResult(sessionId));
            OpenRequestedSession();
        };
        page.Unloaded += (_, _) =>
        {
            window.ActiveTabChanged -= OpenRequestedSession;
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
        };
        return page;
    }
}
