using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Park.Native.Bindings;

namespace Park.App.Views;

internal static class CategoryManagerDialog
{
    internal static Task EditDownloadAsync(XamlRoot root, LibraryStore library, DownloadTaskItem task) =>
        EditAsync(root, library, task.Work, (added, removed) => library.EditDownloadCategoriesAsync(task, added, removed));

    internal static Task EditFavoriteAsync(XamlRoot root, LibraryStore library, WorkItem work) =>
        EditAsync(root, library, work, (added, removed) => library.EditFavoriteCategoriesAsync(work, added, removed));

    private static async Task EditAsync(XamlRoot root, LibraryStore library, WorkItem work, Func<long[], long[], Task> save)
    {
        var groups = await library.WorkCategoriesAsync(work);
        var colors = ParkTheme.Current;
        var rows = new StackPanel { Spacing = 8 };
        rows.Children.Add(new TextBlock { Text = work.Title, TextWrapping = TextWrapping.Wrap, Foreground = colors.OnSurfaceVariant });
        if (groups.Length == 0) rows.Children.Add(new TextBlock { Text = L.Tr("还没有分类"), Foreground = colors.OnSurfaceVariant });
        var checks = groups.Select(group => new CheckBox { Content = group.Name, IsChecked = group.Selected, Tag = group, MinWidth = 0 }).ToArray();
        foreach (var check in checks) rows.Children.Add(check);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = colors.Error, Visibility = Visibility.Collapsed };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        rows.Children.Add(status);
        var dialog = ParkKit.CreateDialog(root, L.Tr("分类"), new ScrollViewer { MaxHeight = 360, Content = rows },
            primary: L.Tr("确定"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
        dialog.IsPrimaryButtonEnabled = groups.Length > 0;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var pending = args.GetDeferral();
            foreach (var check in checks) check.IsEnabled = false;
            try
            {
                var added = checks.Where(c => c.IsChecked == true && !((LibraryCategory)c.Tag).Selected).Select(c => ((LibraryCategory)c.Tag).Id).ToArray();
                var removed = checks.Where(c => c.IsChecked != true && ((LibraryCategory)c.Tag).Selected).Select(c => ((LibraryCategory)c.Tag).Id).ToArray();
                if (added.Length + removed.Length > 0) await save(added, removed);
            }
            catch { args.Cancel = true; status.Text = L.Tr("操作失败，请重试"); }
            finally
            {
                foreach (var check in checks) check.IsEnabled = true;
                pending.Complete();
            }
        };
        await dialog.ShowAsync();
    }

    internal static async Task ShowAsync(XamlRoot root, LibraryStore library)
    {
        var colors = ParkTheme.Current;
        long? selectedId = null;
        string? message = null;
        while (true)
        {
            var groups = (await library.GetCategoriesAsync()).ToList();
            var items = new System.Collections.ObjectModel.ObservableCollection<CategoryEntry>(groups);
            var list = new ListView
            {
                MaxHeight = 280,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                DisplayMemberPath = nameof(CategoryEntry.Name),
                ItemsSource = items,
                CanReorderItems = true,
                AllowDrop = true,
            };
            list.SelectedItem = items.FirstOrDefault(group => group.Id == selectedId);
            var actions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
            var fields = ParkKit.Form(root, 420);
            var empty = new TextBlock
            {
                Text = L.Tr("还没有分类"),
                Foreground = colors.OnSurfaceVariant,
                Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed,
            };
            list.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            fields.Children.Add(empty);
            fields.Children.Add(list);
            fields.Children.Add(actions);
            var status = new TextBlock
            {
                Text = message == null ? "" : L.Tr(message),
                TextWrapping = TextWrapping.Wrap,
                Foreground = colors.Error,
                Visibility = message == null ? Visibility.Collapsed : Visibility.Visible,
            };
            status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
                status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
            fields.Children.Add(status);
            var dialog = ParkKit.CreateDialog(root, L.Tr("管理分类"), fields, close: L.Tr("完成"));
            string? command = null;
            var buttonUpdates = new List<Action>();
            bool reordering = false;
            void UpdateButtons()
            {
                foreach (var update in buttonUpdates) update();
            }
            async Task SaveOrderInPlaceAsync(long[] order, long? keepSelectedId)
            {
                if (reordering) return;
                reordering = true;
                try
                {
                    await library.ReorderCategoriesAsync(order);
                    selectedId = keepSelectedId;
                    status.Text = "";
                }
                catch
                {
                    status.Text = L.Tr("保存失败，请重试");
                }
                finally
                {
                    reordering = false;
                    UpdateButtons();
                }
            }
            items.CollectionChanged += (_, args) =>
            {
                if (reordering || args.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add ||
                    groups.Count != items.Count || groups.SequenceEqual(items)) return;
                var keep = (list.SelectedItem as CategoryEntry)?.Id;
                groups = items.ToList();
                _ = SaveOrderInPlaceAsync(groups.Select(group => group.Id).ToArray(), keep);
            };
            foreach (var (label, glyph, danger) in new[]
            {
                ("新建分类", "\uE710", false),
                ("重命名", "\uE8AC", false),
                ("删除", "\uE74D", true),
                ("上移", "\uE74A", false),
                ("下移", "\uE74B", false),
            })
            {
                var button = danger
                    ? ParkKit.DangerButton(L.Tr(label), glyph: glyph)
                    : ParkKit.TonalButton(L.Tr(label), glyph);
                void Update()
                {
                    button.Visibility = items.Count > 0 || label == "新建分类" ? Visibility.Visible : Visibility.Collapsed;
                    button.IsEnabled = label switch
                    {
                        "新建分类" => true,
                        "上移" => list.SelectedIndex > 0,
                        "下移" => list.SelectedIndex >= 0 && list.SelectedIndex + 1 < items.Count,
                        _ => list.SelectedIndex >= 0
                    };
                }
                buttonUpdates.Add(Update);
                Update();
                list.SelectionChanged += (_, _) => Update();
                button.Click += async (_, _) =>
                {
                    if (label is "上移" or "下移")
                    {
                        var index = list.SelectedIndex;
                        var other = index + (label == "上移" ? -1 : 1);
                        if (index < 0 || other < 0 || other >= items.Count || reordering) return;
                        var moved = items[index];
                        reordering = true;
                        try
                        {
                            items.Move(index, other);
                            groups = items.ToList();
                            list.SelectedIndex = other;
                            list.ScrollIntoView(moved);
                            await library.ReorderCategoriesAsync(groups.Select(group => group.Id).ToArray());
                            status.Text = "";
                        }
                        catch
                        {
                            status.Text = L.Tr("保存失败，请重试");
                        }
                        finally
                        {
                            reordering = false;
                            UpdateButtons();
                        }
                        return;
                    }
                    command = label;
                    dialog.Hide();
                };
                actions.Children.Add(button);
            }
            var open = true;
            var read = 0;
            async Task Reload()
            {
                var revision = ++read;
                try
                {
                    var fresh = await library.GetCategoriesAsync();
                    if (!open || revision != read || groups.SequenceEqual(fresh)) return;
                    var chosen = (list.SelectedItem as CategoryEntry)?.Id;
                    reordering = true;
                    try
                    {
                        groups = fresh.ToList();
                        items.Clear();
                        foreach (var entry in groups) items.Add(entry);
                        list.SelectedItem = items.FirstOrDefault(group => group.Id == chosen);
                    }
                    finally { reordering = false; }
                    list.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                    empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    UpdateButtons();
                }
                catch { if (open && revision == read) status.Text = L.Tr("加载失败"); }
            }
            void Changed(LibraryCollection collection)
            {
                if (collection == LibraryCollection.Categories) list.DispatcherQueue.TryEnqueue(() => { if (open) _ = Reload(); });
            }
            library.CollectionChanged += Changed;
            dialog.Opened += (_, _) => _ = Reload();
            try { await dialog.ShowAsync(); }
            finally { open = false; library.CollectionChanged -= Changed; }
            if (command == null) return;
            var selected = list.SelectedItem as CategoryEntry;
            selectedId = selected?.Id;
            message = null;
            try
            {
                if (command is "新建分类" or "重命名")
                {
                    var create = command == "新建分类";
                    var input = new TextBox { Text = create ? "" : selected!.Name };
                    var prompt = ParkKit.CreateDialog(root, L.Tr(create ? command : "重命名分类"), input,
                        primary: L.Tr("确定"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                    prompt.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
                    if (await prompt.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
                        await library.NameCategoryAsync(create ? null : selectedId, input.Text);
                }
                else if (command == "删除")
                {
                    var confirm = ParkKit.CreateDialog(root,
                        L.Tr("删除分类「{value0}」？").Replace("{value0}", selected!.Name),
                        new TextBlock { Text = L.Tr("分类中的作品不会被取消收藏；不再属于任何分类的作品会出现在\"默认\"中。"), TextWrapping = TextWrapping.Wrap },
                        primary: L.Tr("删除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                    if (await confirm.ShowAsync() == ContentDialogResult.Primary) await library.RemoveCategoryAsync(selected.Id);
                }
            }
            catch (StorageException.Conflict) when (command is "新建分类" or "重命名") { message = "分类名称为空或已存在"; }
            catch { message = "保存失败，请重试"; }
        }
    }
}
