using Park.Core.Configuration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Park.App.Services;
using Park.App.Shell;
using Park.Core.Localization;
using Park.Core.Models;

namespace Park.App.Views;

internal static class ChapterDirectory
{
    internal static async Task ChooseAsync(MainWindow window, WorkDetail detail, bool download, bool descending, Func<Task> refresh)
    {
        var colors = ParkTheme.Current;
        var allChapters = (descending ? detail.EffectiveChapters.Reverse() : detail.EffectiveChapters).ToArray();
        var searchBox = new TextBox { PlaceholderText = L.Tr("搜索"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(searchBox, L.Tr("搜索"));
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Multiple,
            IsMultiSelectCheckBoxEnabled = true,
            ItemsSource = allChapters,
            MinHeight = 96,
            MaxHeight = 320
        };
        if (detail.Item.Source != "local" && detail.Item.MediaKind != "bundle")
            DiscoveryTitles.BindList<ChapterInfo>(list, chapter => chapter.Title);
        else list.DisplayMemberPath = nameof(ChapterInfo.Title);
        if (detail.EffectiveChapters.Count == 1) list.SelectedIndex = 0;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = colors.Error, Visibility = Visibility.Collapsed };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        var countText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5,
            Foreground = colors.OnSurfaceVariant, FlowDirection = FlowDirection.LeftToRight,
        };
        var selectAll = new CheckBox { Content = L.Tr("全选"), MinWidth = 0 };
        selectAll.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == list.Items.Count) list.SelectedItems.Clear();
            else list.SelectAll();
        };
        // Match the inset of WinUI's multi-select ListViewItemPresenter.
        var toolRow = new Grid { Padding = new Thickness(14, 4, 14, 4), ColumnSpacing = 8 };
        toolRow.ColumnDefinitions.Add(new ColumnDefinition());
        toolRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolRow.Children.Add(selectAll);
        Grid.SetColumn(countText, 1);
        toolRow.Children.Add(countText);
        var action = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var key in new[] { "标为已读", "标为未读", "之前的章节标为已读" }) action.Items.Add(L.Tr(key));
        action.SelectedIndex = 0;
        var body = ParkKit.Form(window.Content.XamlRoot);
        body.Padding = new Thickness(0, 2, 0, 4);
        if (allChapters.Length > 8) body.Children.Add(searchBox);
        body.Children.Add(new Border
        {
            BorderBrush = colors.OutlineVariant, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Child = new StackPanel
            {
                Children = { toolRow, new Border { Height = 1, Background = colors.OutlineVariant }, list },
            },
        });
        if (!download) body.Children.Add(action);
        var linePicker = new ComboBox
        {
            Header = L.Tr("选择下载线路"), HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        Park.Native.Bindings.VideoLines? grant = null;
        Park.Native.Bindings.HostVideoLine[] options = [];
        void ResetLines()
        {
            grant?.Dispose();
            grant = null;
            linePicker.Visibility = Visibility.Collapsed;
        }
        body.Children.Add(linePicker);
        body.Children.Add(status);
        var dialog = ParkKit.CreateDialog(window.Content.XamlRoot, L.Tr("管理章节"), body,
            primary: L.Tr(download ? "开始下载" : "确定"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
        AutomationProperties.SetName(list, L.Tr("管理章节"));
        bool busy = false;
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        if (detail.EffectiveChapters.Count == 1) selectedIds.Add(allChapters[0].Id);
        void UpdateSelection()
        {
            bool earlier = !download && action.SelectedIndex == 2;
            var blocked = !download && AppSettings.Instance.Incognito;
            if (blocked) status.Text = L.Tr("无痕模式下无法更改已读状态");
            var selectedCount = list.SelectedItems.Count;
            dialog.IsPrimaryButtonEnabled = !busy && !blocked && selectedCount > 0 &&
                (!earlier || selectedCount == 1 && ((ChapterInfo)list.SelectedItems[0]).Id != detail.EffectiveChapters[0].Id);
            var total = list.Items.Count;
            selectAll.IsEnabled = !busy && total > 0;
            selectAll.IsChecked = selectedCount == 0 ? false : selectedCount == total ? true : null;
            ToolTipService.SetToolTip(selectAll, L.Tr(selectAll.IsChecked == true ? "取消全选" : "全选"));
            countText.Text = $"{selectedCount} / {total}";
        }
        bool filtering = false;
        searchBox.TextChanged += (_, _) =>
        {
            var term = searchBox.Text.Trim();
            filtering = true;
            try
            {
                var visible = term.Length == 0
                    ? allChapters
                    : allChapters.Where(ch => ch.Title.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
                list.ItemsSource = visible;
                foreach (var ch in visible)
                    if (selectedIds.Contains(ch.Id)) list.SelectedItems.Add(ch);
            }
            finally { filtering = false; }
            ResetLines();
            UpdateSelection();
        };
        list.SelectionChanged += (_, args) =>
        {
            if (!filtering)
            {
                foreach (var removed in args.RemovedItems.OfType<ChapterInfo>()) selectedIds.Remove(removed.Id);
                foreach (var added in args.AddedItems.OfType<ChapterInfo>()) selectedIds.Add(added.Id);
            }
            ResetLines();
            UpdateSelection();
        };
        action.SelectionChanged += (_, _) => UpdateSelection();
        dialog.Closing += (_, args) => { if (busy) args.Cancel = true; };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var pending = args.GetDeferral();
            busy = true; list.IsEnabled = action.IsEnabled = false; UpdateSelection();
            try
            {
                var ids = list.SelectedItems.Cast<ChapterInfo>().Select(ch => ch.Id).ToHashSet(StringComparer.Ordinal);
                var chosen = detail.EffectiveChapters.Where(ch => ids.Contains(ch.Id)).ToList();
                if (download)
                {
                    if (detail.Item.MediaKind == "video" && chosen.Count > 0)
                    {
                        if (grant == null)
                        {
                            grant = await AppHost.Instance.Sources.DownloadLinesAsync(detail.Item, chosen[0], CancellationToken.None);
                            options = grant.HostOptions();
                            if (options.Length == 0) throw new InvalidDataException();
                            linePicker.ItemsSource = options.Select(line => line.Label).ToArray();
                            linePicker.SelectedIndex = Math.Max(0, Array.FindIndex(options, line => line.Preferred));
                            if (options.Length > 1)
                            {
                                status.Text = "";
                                linePicker.Visibility = Visibility.Visible;
                                args.Cancel = true;
                                return;
                            }
                        }
                        await AppHost.Instance.Downloads.EnqueueNativeAsync(detail.Item, chosen, grant, options[linePicker.SelectedIndex].Indices[0]);
                    }
                    else if (detail.Item.MediaKind == "novel")
                        await AppHost.Instance.Downloads.EnqueueNativeAsync(detail.Item,chosen);
                    else foreach (var ch in chosen)
                    {
                        await AppHost.Instance.Downloads.EnqueueAsync(detail.Item, ch.Id, ch.Title);
                        list.SelectedItems.Remove(ch);
                    }
                }
                else
                {
                    if (action.SelectedIndex == 2) chosen = detail.EffectiveChapters.TakeWhile(ch => !ids.Contains(ch.Id)).ToList();
                    await AppHost.Instance.Library.MarkChaptersReadAsync(detail.Item, chosen, action.SelectedIndex != 1);
                }
                await refresh();
            }
            catch (Exception)
            {
                args.Cancel = true;
                ResetLines();
                status.Text = L.Tr(!download && AppSettings.Instance.Incognito ? "无痕模式下无法更改已读状态" : "操作失败，请重试");
            }
            finally
            {
                busy = false; list.IsEnabled = action.IsEnabled = true; UpdateSelection(); pending.Complete();
            }
        };
        UpdateSelection();
        try { await dialog.ShowAsync(); }
        finally { ResetLines(); }
    }
}
