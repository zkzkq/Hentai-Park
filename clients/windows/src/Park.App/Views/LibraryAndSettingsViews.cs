using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core;
using Park.Core.Configuration;
using Park.Core.Diagnostics;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Sources;
using Park.Engine.Network;
using Park.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Park.App.Views;

public static partial class LibraryAndSettingsViews
{
    public static FrameworkElement CreateDownloadsView(MainWindow hostWindow, WorkNavigationCallbacks callbacks)
    {
        var c = ParkTheme.Current;
        var page = new WorkspacePage();
        var stack = new StackPanel { Spacing = 10, Padding = new Thickness(24, 4, 24, 10) };
        page.SizeChanged += (_, args) =>
        {
            var inset = args.NewSize.Width < 720 ? 16 : 24;
            stack.Padding = new Thickness(inset, 4, inset, 10);
        };

        var headerActions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        void OpenFolder()
        {
            Directory.CreateDirectory(AppSettings.Instance.DownloadDirectory);
            _ = Launcher.LaunchFolderPathAsync(AppSettings.Instance.DownloadDirectory);
        }
        var folderBtn = ParkKit.TonalButton(L.Tr("打开下载文件夹"), "\uE838", onClick: OpenFolder);

        var manager = AppHost.Instance.Downloads;
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var tools = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        var mediaFilter = new ComboBox { Header = L.Tr("媒体类型"), MinWidth = 136 };
        mediaFilter.Items.Add(new ComboBoxItem { Content = L.Tr("全部") });
        foreach (var (kind, label) in new[] { ("comic", "漫画"), ("video", "视频"), ("voice", "音声"), ("novel", "小说"),
                     ("tavern", "酒馆"), ("game", "游戏"), ("article", "吃瓜"), ("mixed", "混合"), ("unknown", "未知") })
            mediaFilter.Items.Add(new ComboBoxItem { Content = L.Tr(label), Tag = kind });
        mediaFilter.SelectedItem = mediaFilter.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, hostWindow.DownloadMediaFilter));
        tools.Children.Add(mediaFilter);
        var statusFilter = new ComboBox { Header = L.Tr("下载状态"), MinWidth = 136 };
        statusFilter.Items.Add(new ComboBoxItem { Content = L.Tr("全部") });
        foreach (var state in Enum.GetValues<DownloadStatus>())
            statusFilter.Items.Add(new ComboBoxItem { Content = StateLabel(state), Tag = state });
        statusFilter.SelectedItem = statusFilter.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, hostWindow.DownloadFilter));
        tools.Children.Add(statusFilter);
        var categoriesBtn = ParkKit.TonalButton(L.Tr("分类"), "\uE8EC");
        categoriesBtn.IsEnabled = false;
        categoriesBtn.Visibility = Visibility.Collapsed;
        var removeSelected = ParkKit.DangerButton(L.Tr("删除下载"), glyph: "\uE74D");
        removeSelected.IsEnabled = false;
        removeSelected.Visibility = Visibility.Collapsed;
        stack.Children.Add(tools);
        var queueControls = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = c.OnSurfaceVariant, Visibility = Visibility.Collapsed };
        feedback.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            feedback.Visibility = string.IsNullOrEmpty(feedback.Text) ? Visibility.Collapsed : Visibility.Visible);
        DownloadStatus? StateFilter() => (statusFilter.SelectedItem as ComboBoxItem)?.Tag as DownloadStatus?;
        string? KindFilter() => (mediaFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        bool Matches(WorkItem work, DownloadStatus status, bool stored = false)
        {
            var kind = KindFilter();
            return (StateFilter() is not { } state || state == status) &&
                (kind is null || kind == work.MediaKind ||
                    stored && work.MediaKind == "bundle" && work.RawJson["mediaKind"]?.ToString() == kind);
        }

        var pauseBtn = ParkKit.TonalButton(L.Tr("全部暂停"), "\uE769");
        var resumeBtn = ParkKit.TonalButton(L.Tr("全部继续"), "\uE768");
        pauseBtn.Visibility = resumeBtn.Visibility = Visibility.Collapsed;
        async Task BatchTransfer(bool resume)
        {
            bool Eligible(DownloadStatus status) => resume
                ? status is DownloadStatus.Paused or DownloadStatus.Failed
                : status is DownloadStatus.Queued or DownloadStatus.Running;
            var selecting = selected.Count > 0;
            var tasks = manager.Snapshot().Where(task => Matches(task.Work, task.Status) &&
                (!selecting || selected.Contains(task.Uid)) && Eligible(task.Status)).ToList();
            var movies = selecting ? [] : manager.StoredMovies
                .Where(movie => movie.Next != null && Matches(movie.Work, movie.Status, true) && Eligible(movie.Status))
                .Select(movie => movie.Work).ToList();
            foreach (var task in tasks)
            {
                if (!Eligible(task.Status)) continue;
                if (resume) manager.ResumeTask(task.Uid);
                else manager.Pause(task.Uid);
            }
            foreach (var work in movies)
            {
                try { await manager.SetNativeQueuedAsync(work, resume); }
                catch { feedback.Text = L.Tr("操作失败，请重试"); }
            }
        }
        pauseBtn.Click += async (_, _) => await BatchTransfer(false);
        resumeBtn.Click += async (_, _) => await BatchTransfer(true);
        void SyncTransferButtons()
        {
            var selecting = selected.Count > 0;
            var scoped = selecting || StateFilter() != null || KindFilter() != null;
            var snapshot = manager.Snapshot();
            foreach (var (resume, button) in new[] { (false, pauseBtn), (true, resumeBtn) })
            {
                bool Eligible(DownloadStatus status) => resume
                    ? status is DownloadStatus.Paused or DownloadStatus.Failed
                    : status is DownloadStatus.Queued or DownloadStatus.Running;
                var taskCount = snapshot.Count(task => Matches(task.Work, task.Status) &&
                    (!selecting || selected.Contains(task.Uid)) && Eligible(task.Status));
                var movieCount = selecting ? 0 : manager.StoredMovies.Count(movie =>
                    movie.Next != null && Matches(movie.Work, movie.Status, true) && Eligible(movie.Status));
                var count = taskCount + movieCount;
                var label = scoped ? (resume ? "继续" : "暂停") : (resume ? "全部继续" : "全部暂停");
                ParkKit.SetTonalButtonLabel(button, $"{L.Tr(label)} · {count}");
                button.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        var transferMenu = new MenuFlyout();
        var transfer = ParkKit.DropDownButton(L.Tr("更多"), transferMenu, "\uE712");
        transfer.Visibility = Visibility.Collapsed;
        var limitsMenu = new MenuFlyout();
        var limitsButton = ParkKit.DropDownButton(L.Tr("同时下载上限"), limitsMenu, "\uE713");
        var limits = new MenuFlyoutSubItem { Text = L.Tr("同时下载上限") };
        foreach (var flyout in new[] { limitsMenu, transferMenu })
        {
            var items = flyout == limitsMenu ? limitsMenu.Items : limits.Items;
            foreach (var (label, read, save) in DownloadLimits(AppSettings.Instance))
            {
                var group = new MenuFlyoutSubItem { Text = L.Tr(label) };
                foreach (var value in Enumerable.Range(1, 8))
                {
                    var option = new RadioMenuFlyoutItem { Text = value.ToString(), GroupName = label };
                    flyout.Opening += (_, _) => option.IsChecked = read() == value;
                    option.Click += (_, _) => save(value);
                    group.Items.Add(option);
                }
                items.Add(group);
            }
        }
        transferMenu.Items.Add(limits);
        queueControls.Children.Add(categoriesBtn);
        queueControls.Children.Add(removeSelected);
        var export = ComicExportControls.Shelf(manager, hostWindow);
        queueControls.Children.Add(export);
        queueControls.Children.Add(RecordingShelf.Entry(hostWindow));
        queueControls.Children.Add(FolderShelf.Entry(hostWindow));
        stack.Children.Add(queueControls);
        stack.Children.Add(feedback);
        var importHeaderBtn = ParkKit.TonalButton(L.Tr("导入本地漫画"), "\uE710");
        var importButton = ParkKit.PrimaryButton(L.Tr("导入本地漫画"), "\uE710");
        var countLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        AutomationProperties.SetLiveSetting(countLabel, AutomationLiveSetting.Polite);
        var clear = ParkKit.TonalButton(L.Tr("取消选择"), "\uE711");
        countLabel.Visibility = clear.Visibility = Visibility.Collapsed;
        headerActions.Children.Add(countLabel);
        headerActions.Children.Add(clear);
        headerActions.Children.Add(pauseBtn);
        headerActions.Children.Add(resumeBtn);
        var removeBatch = ParkKit.DangerButton(L.Tr("删除下载"), glyph: "\uE74D");
        removeBatch.Visibility = Visibility.Collapsed;
        headerActions.Children.Add(removeBatch);
        headerActions.Children.Add(importHeaderBtn);
        headerActions.Children.Add(folderBtn);
        headerActions.Children.Add(limitsButton);
        headerActions.Children.Add(transfer);
        importButton.Click += async (_, _) => await ImportAsync();
        importHeaderBtn.Click += async (_, _) => await ImportAsync();
        var emptyDownloads = ParkKit.EmptyState("\uE896", L.Tr("没有下载任务"), action: importButton);
        var resetFilters = ParkKit.TonalButton(L.Tr("清除筛选"), onClick: () =>
        {
            mediaFilter.SelectedIndex = 0;
            statusFilter.SelectedIndex = 0;
        });
        var filteredDownloads = ParkKit.EmptyState("\uE896", L.Tr("没有结果"), action: resetFilters);
        async Task ImportAsync()
        {
            if (!importHeaderBtn.IsEnabled) return;
            importButton.IsEnabled = importHeaderBtn.IsEnabled = false;
            try
            {
                var picker = new FileOpenPicker();
                InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(hostWindow));
                picker.FileTypeFilter.Add(".cbz");
                picker.FileTypeFilter.Add(".zip");
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;
                await manager.ImportComicAsync(file.Path, L.Tr("全本"));
                feedback.Text = L.Tr("已导入");
            }
            catch { feedback.Text = L.Tr("导入失败，请检查文件格式"); }
            finally { importButton.IsEnabled = importHeaderBtn.IsEnabled = true; }
        }
        var listHost = new StackPanel { Spacing = 12 };
        stack.Children.Add(listHost);
        var games = new GameDownloadRows(hostWindow);
        stack.Children.Add(games);
        FrameworkElement? empty = null;
        games.VisibilityChanged += () =>
        {
            if (empty is null) return;
            empty.Visibility = games.HasRows ? Visibility.Collapsed : Visibility.Visible;
            if (empty == emptyDownloads)
                importHeaderBtn.Visibility = selected.Count <= 1 && games.HasRows ? Visibility.Visible : Visibility.Collapsed;
        };
        bool showingDialog = false;
        DownloadList list = null!;
        int focusIndex = -1;
        int? restoreAfterReload = null;
        void FocusTask(int index)
        {
            if (list.Items.Count == 0) { limitsButton.Focus(FocusState.Keyboard); return; }
            var row = Math.Clamp(index, 0, list.Items.Count - 1);
            if (list.ContainerFromIndex(row) is not ListViewItem)
            {
                list.ScrollIntoView(list.Items[row]);
                list.UpdateLayout();
            }
            (list.ContainerFromIndex(row) as ListViewItem)?.Focus(FocusState.Keyboard);
        }
        clear.Click += (_, _) =>
        {
            var index = focusIndex;
            list.SelectedItems.Clear();
            FocusTask(index);
        };
        MenuFlyoutItem Extra(string title, Action? execute = null)
        {
            var entry = new MenuFlyoutItem { Text = title, Visibility = Visibility.Collapsed };
            if (execute != null) entry.Click += (_, _) => execute();
            transferMenu.Items.Insert(transferMenu.Items.Count - 1, entry);
            return entry;
        }
        var pauseEntry = Extra("", () => _ = BatchTransfer(false));
        var resumeEntry = Extra("", () => _ = BatchTransfer(true));
        var importEntry = Extra(L.Tr("导入本地漫画"), () => _ = ImportAsync());
        var folderEntry = Extra(L.Tr("打开下载文件夹"), OpenFolder);
        var transferCommands = new[] { (pauseBtn, pauseEntry), (resumeBtn, resumeEntry) };
        page.SizeChanged += (_, e) =>
        {
            if (selected.Count > 1 && e.NewSize.Width != e.PreviousSize.Width) ArrangeSelectionButtons();
        };
        void SyncSelectionButtons()
        {
            bool choosing = selected.Count > 1;
            removeSelected.IsEnabled = categoriesBtn.IsEnabled = !showingDialog && selected.Count == 1;
            removeSelected.Visibility = categoriesBtn.Visibility = selected.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
            removeBatch.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
            removeBatch.IsEnabled = !showingDialog && choosing;
            SyncTransferButtons();
            countLabel.Visibility = clear.Visibility = transfer.Visibility = importEntry.Visibility = folderEntry.Visibility =
                choosing ? Visibility.Visible : Visibility.Collapsed;
            clear.IsEnabled = !showingDialog;
            limitsButton.Visibility = folderBtn.Visibility = choosing ? Visibility.Collapsed : Visibility.Visible;
            importHeaderBtn.Visibility = choosing || empty == emptyDownloads && !games.HasRows
                ? Visibility.Collapsed : Visibility.Visible;
            countLabel.Text = L.Tr("已选 {count}").Replace("{count}", selected.Count.ToString());
            foreach (var (_, entry) in transferCommands) entry.Visibility = Visibility.Collapsed;
            if (choosing) ArrangeSelectionButtons();
        }
        void ArrangeSelectionButtons()
        {
            foreach (var (button, entry) in transferCommands)
            {
                if (entry.Visibility != Visibility.Visible) continue;
                entry.Visibility = Visibility.Collapsed;
                button.Visibility = Visibility.Visible;
            }
            headerActions.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (headerActions.DesiredSize.Width <= page.ActualWidth - (page.ActualWidth < 720 ? 32 : 48)) return;
            foreach (var (button, entry) in transferCommands)
            {
                if (button.Visibility == Visibility.Collapsed) continue;
                if (button.Content is StackPanel panel) entry.Text = panel.Children.OfType<TextBlock>().First().Text;
                entry.IsEnabled = button.IsEnabled;
                entry.Visibility = Visibility.Visible;
                button.Visibility = Visibility.Collapsed;
            }
        }
        categoriesBtn.Click += async (_, _) =>
        {
            if (showingDialog || selected.Count != 1 || stack.XamlRoot is not { } root) return;
            var task = manager.Snapshot().FirstOrDefault(item => selected.Contains(item.Uid));
            if (task is null) return;
            showingDialog = true;
            SyncSelectionButtons();
            try { await CategoryManagerDialog.EditDownloadAsync(root, AppHost.Instance.Library, task); }
            catch { feedback.Text = L.Tr("操作失败，请重试"); }
            finally { showingDialog = false; SyncSelectionButtons(); }
        };
        Task RemoveSelection(Control source) =>
            ConfirmRemoval(manager.Snapshot().Where(task => selected.Contains(task.Uid)).ToList(), source);
        removeSelected.Click += async (_, _) => await RemoveSelection(removeSelected);
        removeBatch.Click += async (_, _) => await RemoveSelection(removeBatch);

        string StateLabel(DownloadStatus state) => L.Tr(state switch
        {
            DownloadStatus.Queued => "等待下载", DownloadStatus.Running => "下载中", DownloadStatus.Paused => "已暂停",
            DownloadStatus.Completed => "下载完成", DownloadStatus.Failed => "下载失败", _ => "删除下载",
        });

        async Task ConfirmRemoval(IReadOnlyList<DownloadTaskItem> targets, Control source)
        {
            if (targets.Count == 0 || showingDialog || stack.XamlRoot is null) return;
            var index = list.Items.OfType<DownloadTaskItem>().TakeWhile(t => t.Uid != targets[0].Uid).Count();
            bool removed = false;
            showingDialog = true;
            SyncSelectionButtons();
            try
            {
                var names = string.Join("\n", targets.Select(t => t.Work.Title + " · " + t.ChapterTitle));
                var message = L.Tr("从下载列表移除「{title}」并删除已下载内容？").Replace("{title}", names);
                if (targets.Count == 1)
                {
                    var warning = targets[0].Work.Source == "local"
                        ? L.Tr("将删除书库中的导入副本，原始归档会保留。")
                        : L.Tr("已下载的文件也会一并删除。");
                    message = $"{names}\n{warning}";
                }
                var prompt = ParkKit.CreateDialog(stack.XamlRoot, L.Tr("删除下载？"),
                    new ScrollViewer { MaxHeight = 300, Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = message } },
                    primary: L.Tr("删除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                if (await prompt.ShowAsync() != ContentDialogResult.Primary) return;
                foreach (var task in targets)
                {
                    await manager.DeleteTaskAsync(task.Uid);
                    selected.Remove(task.Uid);
                    removed = true;
                }
                feedback.Text = "";
            }
            catch { feedback.Text = L.Tr("未完成：{items}").Replace("{items}", L.Tr("删除下载")); }
            finally
            {
                showingDialog = false;
                SyncSelectionButtons();
                if (removed)
                {
                    // Deletions can finish on either side of DownloadList's batched reload.
                    if (list.Items.OfType<DownloadTaskItem>().Any(t => t.Uid == targets[0].Uid))
                        restoreAfterReload = index;
                    else FocusTask(index);
                }
                else if (!source.IsLoaded || !source.Focus(FocusState.Keyboard)) FocusTask(index);
            }
        }

        list = new DownloadList(manager, BuildRow, RenderTasks) { Header = stack };
        list.SelectionChanged += SelectionChanged;
        void RenderTasks(DownloadList list)
        {
            listHost.Children.Clear();
            var state = StateFilter();
            var kind = KindFilter();
            var queue = manager.Snapshot();
            var tasks = queue.Where(t => Matches(t.Work, t.Status)).ToList();
            selected.IntersectWith(tasks.Select(task => task.Uid));
            SyncSelectionButtons();
            var invalid = manager.InvalidRecords();
            var damaged = invalid.Where(_ => state is null or DownloadStatus.Failed).ToList();
            foreach (var record in damaged)
            {
                var panel = new StackPanel { Spacing = 6 };
                panel.Children.Add(new TextBlock { Text = L.Tr("下载记录恢复失败"), FontWeight = FontWeights.SemiBold, Foreground = c.Error, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = record.Value, FontFamily = ParkTheme.MonoFont, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = L.Tr("原始记录和本地文件已保留，可以重试或仅移除记录。"), FontSize = 12.5, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap });
                var actions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
                var retryRecord = ParkKit.TonalButton(L.Tr("重试"), "\uE72C");
                var removeRecord = ParkKit.DangerButton(L.Tr("移除记录"), glyph: "\uE74D");
                async Task Recover(bool remove)
                {
                    if (showingDialog || !retryRecord.IsEnabled) return;
                    retryRecord.IsEnabled = removeRecord.IsEnabled = false;
                    try
                    {
                        if (remove)
                        {
                            showingDialog = true;
                            var confirm = ParkKit.CreateDialog(stack.XamlRoot,
                                L.Tr("移除损坏的下载记录？"),
                                new TextBlock { Text = L.Tr("只移除无法恢复的下载记录，保留本地文件。"), TextWrapping = TextWrapping.Wrap },
                                primary: L.Tr("移除记录"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                        }
                        await manager.RecoverRecordAsync(record.Key, remove);
                        feedback.Text = "";
                    }
                    catch { feedback.Text = L.Tr(remove ? "删除失败，请重试" : "下载记录恢复失败，请前往下载页处理"); }
                    finally { showingDialog = false; retryRecord.IsEnabled = removeRecord.IsEnabled = true; }
                }
                retryRecord.Click += async (_, _) => await Recover(false);
                removeRecord.Click += async (_, _) => await Recover(true);
                actions.Children.Add(retryRecord);
                actions.Children.Add(removeRecord);
                panel.Children.Add(actions);
                listHost.Children.Add(new Border
                {
                    Background = c.Card, BorderBrush = c.OutlineVariant, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12), Child = panel,
                });
            }
            var storedMovies = manager.StoredMovies;
            var movies = storedMovies.Where(m => Matches(m.Work, m.Status, true)).ToList();
            var emptyQueue = !queue.Any() && !storedMovies.Any() && !invalid.Any();
            var unfiltered = state is null && kind is null;
            tools.Visibility = emptyQueue && unfiltered ? Visibility.Collapsed : Visibility.Visible;
            export.Visibility = emptyQueue ? Visibility.Collapsed : Visibility.Visible;
            empty = null;
            importHeaderBtn.Visibility = selected.Count > 1 || emptyQueue && unfiltered && !games.HasRows ? Visibility.Collapsed : Visibility.Visible;
            foreach (var movie in movies)
            {
                var chapters = new StackPanel { Spacing = 8 };
                var detail = new WorkDetail(movie.Work, "", "", [], movie.Available, "", [], [], [], []);
                var available = new StackPanel { Spacing = 6 };
                chapters.Children.Add(available);
                var loadedCount = 0;
                var more = ParkKit.TonalButton(L.Tr("加载更多"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, L.Tr("加载更多") + " · " + movie.Work.Title);
                void LoadNext(bool moveFocus = false)
                {
                    Button? first = null;
                    foreach (var chapter in movie.Available.Skip(loadedCount).Take(30))
                    {
                        var play = ParkKit.TonalButton(chapter.Title);
                        first ??= play;
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(play, chapter.Title);
                        play.Click += async (_, _) =>
                        {
                            try
                            {
                                if (movie.Work.MediaKind == "novel")
                                {
                                    NovelReaderView.Open(hostWindow, detail, chapter, offline: true);
                                    return;
                                }
                                if (movie.Work.MediaKind == "bundle")
                                {
                                    hostWindow.NavigatePrimary(() => BundleView.Create(movie.Work,chapter,hostWindow));
                                    return;
                                }
                                var progress = await AppHost.Instance.Library.GetChapterProgressAsync(movie.Work.Source, movie.Work.Id);
                                if (hostWindow.OwnsActivePage(stack))
                                    MediaPlayerView.Open(hostWindow, detail, chapter,
                                        progress.GetValueOrDefault(chapter.Id)?.Position ?? 0, offline: true);
                            }
                            catch { feedback.Text = L.Tr("操作失败，请重试"); }
                        };
                        var row = new Grid { ColumnSpacing = 8 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        play.HorizontalAlignment = HorizontalAlignment.Stretch;
                        play.HorizontalContentAlignment = HorizontalAlignment.Left;
                        play.Content = new TextBlock { Text = chapter.Title, FontFamily = ParkTheme.SansFont, TextWrapping = TextWrapping.Wrap,
                            MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
                        if (movie.Work.Source != "local" && movie.Work.MediaKind != "bundle") DiscoveryTitles.Shared.Bind(play, (TextBlock)play.Content);
                        ToolTipService.SetToolTip(play, chapter.Title);
                        var share = ParkKit.TonalButton(L.Tr("分享"), "\uE72D");
                        Grid.SetColumn(share, 1);
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(share, L.Tr("分享") + " · " + chapter.Title);
                        share.Click += async (_, _) =>
                        {
                            share.IsEnabled = false;
                            using var pending = new CancellationTokenSource();
                            void Leave(object sender, RoutedEventArgs args) => pending.Cancel();
                            stack.Unloaded += Leave;
                            try
                            {
                                var file = await EpisodeShare.CreateAsync(manager, movie.Work, chapter, pending.Token);
                                pending.Token.ThrowIfCancellationRequested();
                                hostWindow.ShareFile(file);
                            }
                            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
                            catch { feedback.Text = L.Tr("操作失败，请重试"); }
                            finally { stack.Unloaded -= Leave; share.IsEnabled = true; }
                        };
                        row.Children.Add(play);
                        if (movie.Work.MediaKind == "video") row.Children.Add(share);
                        available.Children.Add(row);
                        loadedCount++;
                    }
                    if (moveFocus && first is not null)
                    {
                        first.Loaded += (_, _) =>
                        {
                            if (!first.IsLoaded) return;
                            first.Focus(FocusState.Keyboard);
                            first.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.15 });
                        };
                    }
                    more.Visibility = loadedCount < movie.Available.Count ? Visibility.Visible : Visibility.Collapsed;
                }
                more.Click += (_, _) => LoadNext(moveFocus: more.FocusState == FocusState.Keyboard);
                if (movie.PendingDeletion.HasValue)
                    chapters.Children.Add(new TextBlock { Text = L.Tr("删除失败，请重试"), Foreground = c.Error, TextWrapping = TextWrapping.Wrap });
                else if (movie.Available.Count == 0)
                    chapters.Children.Add(new TextBlock { Text = StateLabel(movie.Status), Foreground = c.OnSurfaceVariant });
                var movieActions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
                movieActions.Children.Add(more);
                if (movie.Next != null)
                {
                    var resume = movie.Status is DownloadStatus.Failed or DownloadStatus.Paused;
                    var change = ParkKit.TonalButton(L.Tr(movie.Status == DownloadStatus.Failed ? "重试" : resume ? "继续" : "暂停"),
                        movie.Status == DownloadStatus.Failed ? "\uE72C" : resume ? "\uE768" : "\uE769");
                    change.Click += async (_,_) =>
                    {
                        change.IsEnabled = false;
                        try { await manager.SetNativeQueuedAsync(movie.Work,resume); }
                        catch { feedback.Text = L.Tr("操作失败，请重试"); change.IsEnabled = true; }
                    };
                    movieActions.Children.Add(change);
                }
                var removeNative = ParkKit.DangerButton(movie.PendingDeletion.HasValue ? L.Tr("重试") : L.Tr("删除下载"), glyph: movie.PendingDeletion.HasValue ? "\uE72C" : "\uE74D");
                removeNative.Click+=async (_,_)=>{
                    if(showingDialog)return;
                    showingDialog=true;
                    try{
                        if (movie.PendingDeletion.HasValue)
                        {
                            await manager.RetryDeletionAsync(movie);
                            return;
                        }
                        var prompt = ParkKit.CreateDialog(stack.XamlRoot, L.Tr("删除下载？"),
                            new TextBlock { Text = movie.Work.Title, TextWrapping = TextWrapping.Wrap },
                            primary: L.Tr("删除下载"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                        if(await prompt.ShowAsync()==ContentDialogResult.Primary)await manager.RemoveNativeAsync(movie.Work);
                    }catch{feedback.Text=L.Tr("操作失败，请重试");}
                    finally{showingDialog=false;}
                };
                movieActions.Children.Add(removeNative);
                if (movie.Work.MediaKind == "video" && movie.Next is { } pendingChapter)
                {
                    var choose = ParkKit.TonalButton(L.Tr("选择下载线路"));
                    var pendingTitle = new TextBlock { Text = pendingChapter.Title, FontSize = 12.5, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap };
                    if (movie.Work.Source != "local" && movie.Work.MediaKind != "bundle") DiscoveryTitles.Shared.BindText(pendingTitle);
                    chapters.Children.Add(pendingTitle);
                    movieActions.Children.Add(choose);
                    choose.Click += async (_, _) =>
                    {
                        if (showingDialog) return;
                        showingDialog = true;
                        choose.IsEnabled = false;
                        using var pending = new CancellationTokenSource();
                        void Leave(object sender, RoutedEventArgs e) => pending.Cancel();
                        stack.Unloaded += Leave;
                        try
                        {
                            using var lines = await AppHost.Instance.Sources.DownloadLinesAsync(movie.Work, pendingChapter, pending.Token);
                            pending.Token.ThrowIfCancellationRequested();
                            var choices = lines.HostOptions();
                            var options = new ComboBox { ItemsSource = choices.Select(line => line.Label).ToArray(),
                                HorizontalAlignment = HorizontalAlignment.Stretch, Header = pendingChapter.Title,
                                SelectedIndex = Array.FindIndex(choices, line => line.Preferred) };
                            var dialog = ParkKit.CreateDialog(stack.XamlRoot, L.Tr("选择下载线路"), options,
                                primary: L.Tr("应用"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !pending.IsCancellationRequested && options.SelectedIndex >= 0)
                                await manager.ChooseEpisodeLineAsync(movie, pendingChapter, lines, choices[options.SelectedIndex].Indices[0]);
                        }
                        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
                        catch { feedback.Text = L.Tr("操作失败，请重试"); }
                        finally { stack.Unloaded -= Leave; showingDialog = false; choose.IsEnabled = true; }
                    };
                }
                chapters.Children.Add(movieActions);
                string kindLabel = movie.Work.MediaKind switch
                {
                    "novel" => L.Tr("小说"), "voice" => L.Tr("音声"), "video" => L.Tr("视频"), _ => "",
                };
                var group = new Expander
                {
                    Header = new TextBlock
                    {
                        Text = kindLabel.Length > 0 ? $"{kindLabel} · {movie.Work.Title}" : movie.Work.Title,
                        TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    Content = chapters,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                if (movie.Work.Source != "local" && movie.Work.MediaKind != "bundle")
                    DiscoveryTitles.Shared.SetText((TextBlock)group.Header, movie.Work.Title, kindLabel.Length > 0 ? kindLabel + " · " : "");
                group.Expanding += (_, _) => { if (loadedCount == 0) LoadNext(); };
                group.Collapsed += (_, _) =>
                {
                    available.Children.Clear();
                    loadedCount = 0;
                };
                listHost.Children.Add(group);
            }
            list.SelectionChanged -= SelectionChanged;
            try
            {
                list.ItemsSource = tasks;
                foreach (var task in tasks)
                    if (selected.Contains(task.Uid)) list.SelectedItems.Add(task);
            }
            finally { list.SelectionChanged += SelectionChanged; }
            if (restoreAfterReload is int row)
            {
                restoreAfterReload = null;
                if (SectionLifecycle.IsActive(page)) FocusTask(row);
            }
            if (tasks.Count == 0 && damaged.Count == 0 && movies.Count == 0)
            {
                empty = unfiltered ? emptyDownloads : filteredDownloads;
                empty.Visibility = games.HasRows ? Visibility.Collapsed : Visibility.Visible;
                listHost.Children.Add(empty);
            }
            listHost.Visibility = listHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        DownloadList.Row BuildRow(DownloadTaskItem t)
        {
            var g = new Grid { ColumnSpacing = 14, RowSpacing = 8, Tag = t.Uid };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                var titleLink = new HyperlinkButton
                {
                    Content = new TextBlock { Text = $"{t.Work.Title} · {t.ChapterTitle}",
                        FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                    Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left,
                };
                if (t.Work.Source != "local" && t.Work.MediaKind != "bundle") DiscoveryTitles.Shared.BindText((TextBlock)titleLink.Content);
                titleLink.Click += (_, _) => callbacks.OpenWork(t.Work, false);
                info.Children.Add(titleLink);
            var progress = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                    FontFamily = ParkTheme.MonoFont,
                    FontSize = 12,
                    Foreground = c.OnSurfaceVariant,
            };
            info.Children.Add(progress);
                g.Children.Add(info);

                var pb = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 1,
                    Value = t.ProgressRatio,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            info.Children.Add(pb);

            var taskActions = ParkKit.ToolGroup(6);
            var btns = taskActions;
            var captured = t;
            if (t.Status == DownloadStatus.Completed && t.Work.MediaKind == "comic")
            {
                btns = ParkKit.ToolGroup(6, ComicExportControls.Menu(captured, manager, feedback), taskActions);
                var read = ParkKit.PrimaryButton(L.Tr("开始阅读"), "\uE8F1");
                read.Click += async (_, _) =>
                {
                    read.IsEnabled = false;
                    try
                    {
                        var chapters = await AppHost.Instance.Library.GetChapterProgressAsync(captured.Work.Source, captured.Work.Id);
                        if (!hostWindow.OwnsActivePage(read)) return;
                        int page = chapters.GetValueOrDefault(captured.ChapterId)?.LastPage ?? 0;
                        ComicReaderView.Open(hostWindow, captured.Work, new ChapterInfo(captured.ChapterId, captured.ChapterTitle),
                            page, downloaded: captured);
                    }
                    catch { feedback.Text = L.Tr("操作失败，请重试"); }
                    finally { read.IsEnabled = true; }
                };
                taskActions.Children.Add(read);
            }
            if (t.Status is DownloadStatus.Queued or DownloadStatus.Running)
                taskActions.Children.Add(ParkKit.TonalButton(L.Tr("暂停"), "\uE769", onClick: () => AppHost.Instance.Downloads.Pause(captured.Uid)));
            else if (t.Status is DownloadStatus.Paused or DownloadStatus.Failed)
                taskActions.Children.Add(ParkKit.TonalButton(L.Tr(t.Status == DownloadStatus.Failed ? "重试" : "继续"),
                    t.Status == DownloadStatus.Failed ? "\uE72C" : "\uE768", onClick: () => AppHost.Instance.Downloads.ResumeTask(captured.Uid)));

            var remove = ParkKit.DangerButton(L.Tr("删除下载"), glyph: "\uE74D");
            remove.Click += async (_, _) => await ConfirmRemoval([captured], remove);
            taskActions.Children.Add(remove);
            btns.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(btns);
            void Arrange(double width)
            {
                bool narrow = width < 640;
                Grid.SetColumnSpan(info, narrow ? 2 : 1);
                Grid.SetColumn(btns, narrow ? 0 : 1);
                Grid.SetColumnSpan(btns, narrow ? 2 : 1);
                Grid.SetRow(btns, narrow ? 1 : 0);
            }
            Arrange(0);
            g.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
            var card = new Border
            {
                Background = c.Card,
                BorderBrush = c.OutlineVariant,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 12, 16, 12),
                Child = g,
            };
            return new DownloadList.Row(card, () =>
            {
                var known = t.TotalUnits > 0;
                progress.Text = StateLabel(t.Status) + (known ? $" · {t.CompletedUnits}/{t.TotalUnits}" : "");
                pb.IsIndeterminate = !known && t.Status == DownloadStatus.Running;
                pb.Visibility = pb.IsIndeterminate || known && t.Status != DownloadStatus.Completed
                    ? Visibility.Visible : Visibility.Collapsed;
                pb.Value = t.ProgressRatio;
            });
        }

        void SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (args.AddedItems.LastOrDefault() is DownloadTaskItem target) focusIndex = list.Items.IndexOf(target);
            foreach (var row in args.RemovedItems.OfType<DownloadTaskItem>()) selected.Remove(row.Uid);
            foreach (var row in args.AddedItems.OfType<DownloadTaskItem>()) selected.Add(row.Uid);
            SyncSelectionButtons();
        }

        mediaFilter.SelectionChanged += (_, _) =>
        {
            hostWindow.DownloadMediaFilter = (mediaFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            RenderTasks(list);
            games.Refresh();
        };
        statusFilter.SelectionChanged += (_, _) =>
        {
            hostWindow.DownloadFilter = (statusFilter.SelectedItem as ComboBoxItem)?.Tag as DownloadStatus?;
            RenderTasks(list);
            games.Refresh();
        };
        page.SetContentBody(ParkKit.SerifHeader(L.Tr("下载"), 26), headerActions, list);
        return page;
    }

    internal enum SubscriptionSection { Overview, Targets, Updates }

    private static async Task EditSubscriptionTarget(XamlRoot owner, Grid reviewHost, MainWindow window,
        JsonObject? original, CancellationToken ct)
    {
        var app = AppHost.Instance;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct);
        static string? FilterKeyword(string value)
        {
            if (value.Length > 2048 || !value.StartsWith('{')) return null;
            try {
                return JsonNode.Parse(value) is JsonObject data && data["filters"] is JsonObject
                    && data["keyword"] is JsonValue keyword && keyword.TryGetValue<string>(out var text) ? text : null;
            } catch (System.Text.Json.JsonException) { return null; }
            catch (ArgumentException) { return null; }
        }

        var oldTarget = original?["target"]?.ToString() ?? "";
        var keyword = original?["dimension"]?.ToString() == "filter" ? FilterKeyword(oldTarget) : null;
        var source = new ComboBox { Header = L.Tr("站点"), IsTextSearchEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dimension = new ComboBox { Header = L.Tr("订阅维度"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var target = new TextBox { Header = L.Tr("订阅目标"), Text = oldTarget, MaxLength = 2048 };
        var label = new TextBox { Header = L.Tr("备注名称（可选）"), Text = original?["label"]?.ToString() ?? "", MaxLength = 512 };
        var colors = ParkTheme.Current;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = colors.Error, FontSize = 12.5, Visibility = Visibility.Collapsed };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = colors.OnSurfaceVariant, FontSize = 12.5 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = colors.OnSurfaceVariant, FontSize = 12.5 };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var change = ParkKit.TonalButton(L.Tr("修改订阅目标"), "\uE70F");
        change.Visibility = keyword != null ? Visibility.Visible : Visibility.Collapsed;
        var summary = new TextBlock { Text = keyword ?? "", TextWrapping = TextWrapping.Wrap, Visibility = string.IsNullOrWhiteSpace(keyword) ? Visibility.Collapsed : Visibility.Visible };
        if (keyword != null) target.Visibility = Visibility.Collapsed;
        var retry = ParkKit.TonalButton(L.Tr("重试"), "\uE72C");
        retry.Visibility = Visibility.Collapsed;
        var manage = ParkKit.TonalButton(L.Tr("站点管理"), "\uE713");
        manage.Visibility = Visibility.Collapsed;
        var recoveryActions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, Children = { retry, manage } };
        var content = ParkKit.Form(owner);
        var form = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        var context = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = colors.OnSurfaceVariant, FontSize = 12.5 };
        if (original != null) form.Children.Add(context);
        else {
            form.Children.Add(source);
            form.Children.Add(dimension);
        }
        foreach (var control in new UIElement[] { summary, change, target, hint, error, label }) form.Children.Add(control);
        foreach (var control in new UIElement[] { status, recoveryActions, form }) content.Children.Add(control);
        var dialog = ParkKit.CreateDialog(owner, L.Tr(original == null ? "添加订阅" : "编辑订阅"),
            new ScrollViewer { MaxHeight = 460, Content = content },
            close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
        dialog.IsPrimaryButtonEnabled = false;

        var types = new Dictionary<string, List<(string Key, string Name, string? Hint, bool TagOnly)>>(StringComparer.Ordinal);
        string? Selected(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;
        bool tagOnly = false;
        void ValidateTarget()
        {
            var id = target.Text.Trim();
            var invalid = Selected(dimension) == "filter" && id.Length > 0 && id != oldTarget &&
                (tagOnly || id.StartsWith('{')) && FilterKeyword(id) == null;
            error.Text = invalid ? L.Tr("订阅筛选无效") : "";
            error.Visibility = invalid ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetHelpText(target, invalid ? error.Text + " " + hint.Text : hint.Text);
            dialog.IsPrimaryButtonEnabled = !invalid && id.Length > 0 && Selected(dimension) != null;
        }
        void SaveError(string message)
        {
            error.Text = L.Tr(message);
            error.Visibility = Visibility.Visible;
        }
        target.TextChanged += (_, _) => ValidateTarget();
        change.Click += (_, _) => {
            summary.Visibility = change.Visibility = Visibility.Collapsed;
            target.Visibility = hint.Visibility = Visibility.Visible;
            target.Focus(FocusState.Keyboard);
        };
        dimension.SelectionChanged += (_, _) => {
            var item = types.GetValueOrDefault(Selected(source) ?? "")?.Find(row => row.Key == Selected(dimension));
            tagOnly = item?.TagOnly == true || keyword != null;
            hint.Text = tagOnly ? L.Tr("打开作品详情页，在标签菜单中选择“{action}”。",
                    new Dictionary<string,object?> { ["action"] = L.Tr("订阅此标签更新") })
                : item?.Hint ?? (item?.Name is { Length: > 0 } name
                    ? L.Tr("输入所选站点的{type}，例如名称或原站 ID。", new Dictionary<string,object?> { ["type"] = name }) : "");
            hint.Visibility = hint.Text.Length > 0 ? target.Visibility : Visibility.Collapsed;
            ValidateTarget();
        };
        source.SelectionChanged += (_, _) => {
            dimension.Items.Clear();
            if (Selected(source) is not string key) return;
            var rows = types.GetValueOrDefault(key) ?? [];
            foreach (var row in rows) dimension.Items.Add(new ComboBoxItem { Tag = row.Key, Content = row.Name });
            if (original == null) dimension.SelectedIndex = Math.Max(0, rows.FindIndex(row => !row.TagOnly));
            else {
                var id = original["dimension"]!.ToString();
                var index = rows.FindIndex(row => row.Key == id);
                if (index < 0) dimension.Items.Add(new ComboBoxItem { Tag = id, Content = id });
                dimension.SelectedIndex = index < 0 ? rows.Count : index;
                context.Text = $"{(source.SelectedItem as ComboBoxItem)?.Content} · {(dimension.SelectedItem as ComboBoxItem)?.Content}";
            }
            form.Visibility = Visibility.Visible;
            dialog.PrimaryButtonText = L.Tr("保存");
        };

        void AddSite(string key, string name, JsonObject? manifest)
        {
            var rows = new List<(string Key, string Name, string? Hint, bool TagOnly)>();
            string Local(string text) => manifest?["i18n"]?[L.CurrentLocale]?[text]?.ToString() ?? L.Tr(text);
            if (manifest?["updateSubscriptions"]?["dimensions"] is JsonArray dims)
                foreach (var row in dims.OfType<JsonObject>()) {
                    var id = row["key"]?.ToString();
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var help = row["hint"]?.ToString();
                    rows.Add((id, Local(row["label"]?.ToString() ?? id), string.IsNullOrWhiteSpace(help) ? null : Local(help),
                        id == "filter" && help == "从详情页标签菜单添加"));
                }
            if (rows.Count == 0 && original == null) return;
            types[key] = rows;
            source.Items.Add(new ComboBoxItem { Tag = key, Content = name });
            if (source.SelectedIndex < 0 && (original != null || rows.Any(row => !row.TagOnly)))
                source.SelectedIndex = source.Items.Count - 1;
        }
        async Task PopulateSites()
        {
            var candidates = app.Sources.AllSources;
            if (original != null) {
                status.Visibility = Visibility.Collapsed;
                var key = original["source"]!.ToString();
                var info = candidates.FirstOrDefault(site => site.Key == key)?.Manifest;
                AddSite(key, info?.Name ?? key, info?.RawManifest);
                return;
            }
            retry.Visibility = manage.Visibility = Visibility.Collapsed;
            status.Text = L.Tr("加载中…");
            var incomplete = false;
            foreach (var site in candidates.Where(site => site.Enabled)) {
                try {
                    var manifest = await app.Sources.ReadPluginManifestAsync(site, scope.Token);
                    scope.Token.ThrowIfCancellationRequested();
                    if (manifest.Capabilities.SubscriptionUpdates) AddSite(site.Key, manifest.Name, manifest.RawManifest);
                } catch (OperationCanceledException) { throw; }
                catch (Exception) { incomplete = true; }
            }
            if (source.Items.Count == 0) {
                status.Text = L.Tr(incomplete ? "站点加载失败，请重试" : "在站点管理中启用或安装站点");
                retry.Visibility = manage.Visibility = Visibility.Visible;
            } else {
                if (source.SelectedIndex < 0) source.SelectedIndex = 0;
                status.Visibility = Visibility.Collapsed;
            }
        }
        var openManagement = false;
        manage.Click += (_, _) => { openManagement = true; dialog.Hide(); };
        var populate = PopulateSites();
        retry.Click += (_, _) => { if (populate.IsCompleted) populate = PopulateSites(); };
        try {
            // 等模态框关闭后再发起读取，允许原站确认页接收输入。失败时保留表单。
            while (await dialog.ShowAsync() == ContentDialogResult.Primary) {
                if (ct.IsCancellationRequested || !reviewHost.IsLoaded || window.IsGated) break;
                var key = (source.SelectedItem as ComboBoxItem)?.Tag as string;
                var dim = (dimension.SelectedItem as ComboBoxItem)?.Tag as string;
                var id = target.Text.Trim();
                var title = label.Text.Trim();
                if (key == null || dim == null || id.Length == 0) { SaveError("订阅目标无效"); continue; }
                try {
                    if (id != original?["target"]?.ToString()) {
                        var resolved = await app.Sources.ResolveSubscriptionTargetAsync(key, dim, id, ct,
                            (page, token) => SiteReview.ShowAsync(reviewHost, window, page, token));
                        id = resolved.Id;
                        if (title.Length == 0) title = resolved.Label;
                    }
                    if (dim == "filter" && (title.Length == 0 || title == id) && FilterKeyword(id) is { Length: > 0 } term) title = term;
                    if (title.Length == 0) title = id;
                    if (ct.IsCancellationRequested || !reviewHost.IsLoaded || window.IsGated) break;
                    if (original == null) {
                        var current = JsonNode.Parse(await app.Database.SubscriptionTargetsAsync(ct))!.AsArray();
                        if (current.OfType<JsonObject>().Any(row => row["source"]?.ToString() == key &&
                            row["dimension"]?.ToString() == dim && row["target"]?.ToString() == id)) {
                            SaveError("该订阅目标已存在");
                            continue;
                        }
                        await app.Database.SaveSubscriptionAsync(key, dim, id, title, ct);
                    }
                    else if (!await app.Database.EditSubscriptionAsync(original["id"]!.ToString(), key, dim, id, title, ct)) {
                        SaveError("该订阅目标已存在");
                        continue;
                    }
                    break;
                } catch (OperationCanceledException) { break; }
                catch (SourceError e) when (e.Code == "CANCELLED") { error.Text = ""; }
                catch (SourceError e) when (e.Code == "CONFIG") { SaveError("订阅目标无效"); }
                catch (SourceError e) when (e.Code == "UNSUPPORTED") { SaveError("不支持此订阅维度"); }
                catch (Exception) { SaveError("订阅保存失败，请重试"); }
                if (ct.IsCancellationRequested || !reviewHost.IsLoaded || window.IsGated) break;
            }
        } finally {
            scope.Cancel();
            try { await populate; } catch (OperationCanceledException) { }
        }
        if (openManagement && !ct.IsCancellationRequested && reviewHost.IsLoaded && !window.IsGated)
            window.OpenSourceManagement();
    }

    internal static FrameworkElement CreateSubscriptionsView(MainWindow window, WorkNavigationCallbacks callbacks,
        SubscriptionSection section = SubscriptionSection.Overview)
    {
        var c = ParkTheme.Current;
        var page = new WorkspacePage();
        var stack = new StackPanel { Spacing = 18, Padding = new Thickness(0, 4, 0, 36) };
        var list = new ScrollViewer { Content = stack, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollMode = ScrollMode.Disabled };
        var reviewPanel = new Grid();
        var bodyHost = new Grid();
        bodyHost.Children.Add(list);
        bodyHost.Children.Add(reviewPanel);
        var headerActions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var headerAdd = ParkKit.PrimaryButton(L.Tr("添加订阅"), "\uE710");
        var headerRefresh = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        headerAdd.Visibility = Visibility.Collapsed;
        if (section == SubscriptionSection.Targets)
            headerActions.Children.Add(ParkKit.TonalButton(L.Tr("订阅更新"), "\uE787", onClick: () =>
                window.NavigatePrimary(() => CreateSubscriptionsView(window, callbacks, SubscriptionSection.Updates), true, page)));
        headerActions.Children.Add(headerRefresh);
        if (section != SubscriptionSection.Updates) headerActions.Children.Add(headerAdd);
        var saved = new StackPanel { Spacing = 12 };
        stack.Children.Add(saved);
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = c.Error, Visibility = Visibility.Collapsed };
        message.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            message.Visibility = string.IsNullOrEmpty(message.Text) ? Visibility.Collapsed : Visibility.Visible);
        stack.Children.Add(message);
        page.SetContentBody(ParkKit.SerifHeader(L.Tr(section == SubscriptionSection.Updates ? "订阅更新" : "订阅"), 26),
            headerActions, bodyHost, maxWidth: 1080, wheelBody: () => list);
        CancellationTokenSource? session = null;
        var updating = false;
        var refreshVersion = 0;
        var app = AppHost.Instance;
        async Task Refresh(CancellationToken ct)
        {
            var revision = ++refreshVersion;
            var paged = window.SubscriptionPages.TryPeek(out var cursor);
            var targets = section == SubscriptionSection.Updates ? new JsonArray() :
                JsonNode.Parse(await app.Database.SubscriptionTargetsAsync(ct))!.AsArray();
            var events = section == SubscriptionSection.Targets ? new JsonArray() :
                JsonNode.Parse(await app.Database.SubscriptionEventsAsync(paged ? cursor.Time : null, cursor.Key ?? "",ct))!.AsArray();
            ct.ThrowIfCancellationRequested();
            if (revision != refreshVersion) return;
            saved.Children.Clear();
            async Task Run(Func<Task> action)
            {
                if (updating) return;
                updating = true; saved.IsHitTestVisible = false; headerAdd.IsEnabled = headerRefresh.IsEnabled = false;
                try { message.Text = ""; await action(); await Refresh(ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { message.Text = L.Tr("操作失败，请重试"); }
                catch (OperationCanceledException) { }
                finally { updating = false; saved.IsHitTestVisible = true; headerAdd.IsEnabled = headerRefresh.IsEnabled = true; }
            }
            if (section != SubscriptionSection.Updates)
            {
                var canSubscribe = app.Sources.AllSources.Any(s => s.Enabled && s.Manifest.Capabilities.SubscriptionUpdates);
                var emptyPage = targets.Count == 0 && events.Count == 0 && !paged;
                headerAdd.Visibility = canSubscribe && !emptyPage ? Visibility.Visible : Visibility.Collapsed;
                if (emptyPage)
                {
                    var add = !canSubscribe ? ParkKit.TonalButton(L.Tr("站点管理"), "\uE713", onClick: window.OpenSourceManagement) : ParkKit.PrimaryButton(L.Tr("添加订阅"), "\uE710",
                        onClick: () => _ = Run(() => EditSubscriptionTarget(page.XamlRoot, bodyHost, window, null, ct)));
                    saved.Children.Add(ParkKit.EmptyState("\uE787", L.Tr("还没有订阅"),
                        canSubscribe ? null : L.Tr("在站点管理中启用或安装站点"), action: add));
                }
            }
            var targetRows = new List<UIElement>();
            foreach (var item in targets.OfType<JsonObject>())
            {
                var id = item["id"]!.GetValue<string>();
                var label = item["label"]!.GetValue<string>();
                var source = item["source"]!.GetValue<string>();
                var enabled = item["enabled"]!.GetValue<bool>();
                var hasError = enabled && item["error"]?.ToString() is { Length: > 0 };
                var state = !enabled ? L.Tr("检查已暂停") : hasError
                    ? L.Tr("检查失败：{code}", new Dictionary<string,object?> { ["code"] = L.Tr(item["errorKey"]?.ToString() ?? "站点加载失败，请重试") })
                    : L.Tr("检查已开启");
                var row = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                info.Children.Add(new TextBlock { Text = state, FontSize = 12, Foreground = hasError ? c.Error : c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(info);
                var actions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
                actions.Children.Add(ParkKit.TonalButton(L.Tr("检查更新"), "\uE72C", onClick: () => _ = Run(async () =>
                    await app.Subscriptions.CheckAsync(id, source, true, ct, notify: true))));
                var options = ParkKit.DropDownButton(L.Tr("设置"), null, "\uE713");
                var commands = new MenuFlyout();
                var notify = item["notify"]!.GetValue<bool>();
                var edit = new MenuFlyoutItem { Text = L.Tr("编辑订阅") };
                edit.Click += (_, _) => _ = Run(() => EditSubscriptionTarget(page.XamlRoot, bodyHost, window, item, ct));
                commands.Items.Add(edit);
                var checks = new MenuFlyoutItem { Text = enabled ? L.Tr("暂停检查") : L.Tr("恢复检查") };
                checks.Click += (_, _) => _ = Run(() => app.Database.SetSubscriptionOptionAsync(id, !enabled, null, ct));
                var alerts = new MenuFlyoutItem { Text = notify ? L.Tr("关闭此订阅通知") : L.Tr("开启此订阅通知") };
                alerts.Click += (_, _) => _ = Run(() => app.Database.SetSubscriptionOptionAsync(id, null, !notify, ct));
                commands.Items.Add(checks); commands.Items.Add(alerts); options.Flyout = commands; actions.Children.Add(options);
                actions.Children.Add(ParkKit.DangerButton(L.Tr("移除订阅"), () => _ = Run(async () =>
                {
                    var dialog = ParkKit.CreateDialog(page.XamlRoot, L.Tr("移除订阅"),
                        new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                        primary: L.Tr("移除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                    if (await dialog.ShowAsync() == ContentDialogResult.Primary) await app.Database.RemoveSubscriptionAsync(id, ct);
                }), "\uE74D"));
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
                targetRows.Add(row);
            }
            if (targetRows.Count > 0) saved.Children.Add(ParkKit.RowGroupCard(L.Tr("订阅"), targetRows));
            if (section == SubscriptionSection.Targets) return;
            if (section == SubscriptionSection.Updates && events.Count == 0 && !paged)
                saved.Children.Add(ParkKit.EmptyState("\uE787", L.Tr("暂无订阅更新")));
            async Task Remove(string? key, string title)
            {
                var dialog = ParkKit.CreateDialog(page.XamlRoot, L.Tr(key == null ? "清空订阅更新" : "删除订阅更新"),
                    new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap },
                    primary: L.Tr(key == null ? "清空" : "删除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                await app.Database.RemoveSubscriptionEventsAsync(key, ct);
                if (key == null) window.SubscriptionPages.Clear();
                else if (events.Count == 1 && paged) window.SubscriptionPages.Pop();
            }
            if (events.Count > 0)
            {
                var manage = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
                manage.Children.Add(ParkKit.TonalButton(L.Tr("全部标为已读"), "\uE73E", onClick: () => _ = Run(() => app.Database.ReadAllSubscriptionEventsAsync(ct))));
                manage.Children.Add(ParkKit.DangerButton(L.Tr("清空订阅更新"), () => _ = Run(() => Remove(null, L.Tr("仅删除更新记录，保留订阅和已检查状态，不会重复推送已发现的内容。"))), "\uE74D"));
                saved.Children.Add(manage);
            }
            var eventRows = events.Take(100).OfType<JsonObject>()
                .Where(entry =>
                {
                    var route = entry["route"];
                    var kind = route?["kind"]?.ToString();
                    var workId = (kind == "chapter" ? route?["workId"] : route?["id"])?.ToString();
                    return !string.IsNullOrEmpty(workId);
                }).ToList();
            if (eventRows.Count > 0)
            {
                var eventRepeater = new ItemsRepeater
                {
                    Layout = new StackLayout { Spacing = 8 },
                    ItemTemplate = ParkKit.StretchBorderTemplate,
                    ItemsSource = eventRows,
                };
                eventRepeater.ElementPrepared += (sender, args) =>
                {
                    var host = (Border)args.Element;
                    host.Background = c.Card;
                    host.BorderBrush = c.OutlineVariant;
                    host.BorderThickness = new Thickness(1);
                    host.CornerRadius = new CornerRadius(10);
                    host.Padding = new Thickness(12, 8, 12, 8);
                    var entry = eventRows[args.Index];
                    var route = entry["route"];
                    var kind = route?["kind"]?.ToString();
                    var workId = (kind == "chapter" ? route?["workId"] : route?["id"])!.ToString();
                    var source = entry["source"]!.GetValue<string>();
                    var key = entry["key"]!.GetValue<string>();
                    var title = entry["title"]!.GetValue<string>();
                    var unread = entry["unread"]!.GetValue<bool>();
                    var row = new Grid { ColumnSpacing = 12 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var openBtn = new Button
                    {
                        Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(6, 4, 6, 4),
                        Content = new TextBlock
                        {
                            Text = title,
                            FontFamily = ParkTheme.SansFont,
                            FontWeight = unread ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = unread ? c.OnSurface : c.OnSurfaceVariant,
                            TextWrapping = TextWrapping.Wrap,
                            MaxLines = 2,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                    };
                    openBtn.Click += (_, _) => _ = Run(async () =>
                    {
                        async Task<bool> Review(SiteVerification page, CancellationToken token)
                        {
                            list.IsHitTestVisible = false;
                            try { return await SiteReview.ShowAsync(reviewPanel, window, page, token); }
                            finally { list.IsHitTestVisible = true; }
                        }
                        var detail = kind == "post"
                            ? await app.Sources.FetchSubscriptionPostAsync(source,
                                await app.Database.SubscriptionPostTargetAsync(key, source, ct) ?? throw new InvalidDataException(),
                                workId, ct, Review)
                            : await app.Sources.FetchDetailAsync(source, workId, ct: ct, review: Review);
                        if (detail.Item.Id != workId || detail.Item.Source != source) throw new InvalidDataException();
                        var chapter = kind == "chapter" ? detail.EffectiveChapters.FirstOrDefault(ch => ch.Id == route?["chapterId"]?.ToString()) : null;
                        var progress = chapter == null ? null : (await app.Library.GetChapterProgressAsync(source, workId)).GetValueOrDefault(chapter.Id);
                        ct.ThrowIfCancellationRequested();
                        if (kind != "chapter" || chapter != null) await app.Database.ReadSubscriptionEventAsync(key, ct);
                        ct.ThrowIfCancellationRequested();
                        if (chapter != null && detail.Item.MediaKind is "comic" or "novel" or "video" or "voice")
                            WorkDestination.OpenConsumptionView(detail, chapter.Id, chapter.Title, progress?.LastPage ?? 0, progress?.Position ?? 0, window);
                        else
                            window.NavigatePrimary(() => WorkDetailAndReadersViews.CreateWorkDetailView(detail.Item, window, callbacks, detail));
                    });
                    row.Children.Add(openBtn);
                    var readState = new TextBlock
                    {
                        Text = L.Tr(unread ? "未读" : "已读"),
                        FontSize = 12,
                        Foreground = unread ? c.Primary : c.OnSurfaceVariant,
                        FontWeight = unread ? FontWeights.SemiBold : FontWeights.Normal,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(readState, 1); row.Children.Add(readState);
                    var delete = ParkKit.DangerButton(L.Tr("删除"), () => _ = Run(() => Remove(key, title)), "\uE74D");
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, L.Tr("删除订阅更新") + " " + title);
                    Grid.SetColumn(delete, 2); row.Children.Add(delete);
                    host.Child = row;
                };
                eventRepeater.ElementClearing += (_, args) => ((Border)args.Element).Child = null;
                saved.Children.Add(eventRepeater);
            }
            var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            if (paged) navigation.Children.Add(ParkKit.TonalButton(L.Tr("上一页"), "\uE76B", onClick: () => _ = Run(() =>
            {
                window.SubscriptionPages.Pop(); return Task.CompletedTask;
            })));
            if (events.Count > 100) navigation.Children.Add(ParkKit.TonalButton(L.Tr("下一页"), "\uE76C", onClick: () => _ = Run(() =>
            {
                var last = events[99]!;
                window.SubscriptionPages.Push((last["createdAt"]!.GetValue<long>(), last["key"]!.GetValue<string>()));
                return Task.CompletedTask;
            })));
            if (navigation.Children.Count > 0) saved.Children.Add(navigation);
        }
        headerAdd.Click += (_, _) =>
        {
            if (session is not null && !updating) _ = EditSubscriptionTarget(page.XamlRoot, bodyHost, window, null, session.Token).ContinueWith(_ =>
                page.DispatcherQueue.TryEnqueue(async () => { if (session is { } s) try { await Refresh(s.Token); } catch { } }));
        };
        headerRefresh.Click += (_, _) =>
        {
            if (session is { } s && !updating) _ = Refresh(s.Token);
        };
        var dirty = true;
        var active = false;
        void CheckCompleted() => stack.DispatcherQueue.TryEnqueue(async () =>
        {
            dirty = true;
            if (!active || session == null || updating) return;
            dirty = false;
            try { await Refresh(session.Token); }
            catch (OperationCanceledException) { dirty = true; }
            catch (Exception) { message.Text = L.Tr("操作失败，请重试"); }
        });
        async void Activate()
        {
            if (active || !page.IsLoaded) return;
            active = true;
            session ??= new CancellationTokenSource();
            if (!dirty) return;
            dirty = false;
            try { await Refresh(session.Token); }
            catch (OperationCanceledException) { dirty = true; }
            catch (Exception) { message.Text = L.Tr("操作失败，请重试"); }
        }
        void Deactivate()
        {
            if (!active) return;
            active = false;
            session?.Cancel();
            session?.Dispose();
            session = null;
        }
        page.Loaded += (_, _) =>
        {
            app.Subscriptions.Changed -= CheckCompleted;
            app.Subscriptions.Changed += CheckCompleted;
            if (SectionLifecycle.IsActive(page)) Activate();
        };
        page.Unloaded += (_, _) =>
        {
            app.Subscriptions.Changed -= CheckCompleted;
            Deactivate();
        };
        SectionLifecycle.OnActivated(page, Activate);
        SectionLifecycle.OnDeactivated(page, Deactivate);

        return page;
    }

    public static FrameworkElement CreateSourceManageView(Action<InstalledSourceRecord> onOpenSource)
    {
        var c = ParkTheme.Current;
        var stack = new StackPanel { Spacing = 18, Padding = new Thickness(0, 0, 0, 36) };
        var probeTools = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };

        var statusBanner = new TextBlock
        {
            FontSize = 12.5,
            Foreground = c.Primary,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var filters = new SiteFilters();
        var count = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = c.OnSurfaceVariant };
        var list = new ItemsRepeater
        {
            Layout = new StackLayout(),
            VerticalCacheLength = 1,
            ItemTemplate = ParkKit.PaddedBorderTemplate,
        };
        var card = new Border
        {
            Background = c.Card, BorderBrush = c.OutlineVariant, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = list,
        };
        var sources = new List<InstalledSourceRecord>();
        var savingTargets = new Dictionary<string, bool>(StringComparer.Ordinal);
        long renderedVersion = -1;

        void BindSourceRow(Border host, int index)
        {
            host.BorderBrush = c.OutlineVariant;
            host.BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 0);
            var s = sources[index];
            if (host.Tag is not SourceRowParts parts)
            {
                parts = CreateSourceRowParts(onOpenSource, statusBanner, savingTargets);
                host.Tag = parts;
                host.Child = parts.Root;
            }
            parts.Bind(s);
        }

        list.ElementPrepared += (_, args) => BindSourceRow((Border)args.Element, args.Index);
        list.ElementClearing += (_, args) =>
        {
            if (((Border)args.Element).Tag is SourceRowParts parts) parts.Clear();
        };

        var empty = ParkKit.EmptyState("\uE774", L.Tr("还没有启用的站点"));
        var speedBtn = ParkKit.TonalButton(L.Tr("一键站点测速"), "\uEC4A");
        var batch = ParkKit.TonalButton(L.Tr("批量操作"), "\uE762");
        void RebuildList()
        {
            renderedVersion = AppHost.Instance.Sources.ChangeVersion;
            var all = AppHost.Instance.Sources.AllSources;
            filters.Categories(all.Select(site => site.Manifest.Category));
            sources = all.Where(filters.Matches).ToList();
            empty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            speedBtn.Visibility = filters.Bar.Visibility = count.Visibility =
                all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            batch.Visibility = sources.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            count.Text = sources.Count == 0 ? L.Tr("没有找到") : $"{sources.Count} / {all.Count}";
            card.Visibility = sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            list.ItemsSource = sources;
        }
        void SyncSourceList()
        {
            if (renderedVersion != AppHost.Instance.Sources.ChangeVersion) RebuildList();
        }
        stack.Loaded += (_, _) => SyncSourceList();

        CancellationTokenSource? probe = null;
        speedBtn.Click += async (_, _) =>
        {
            if (probe is not null) { probe.Cancel(); return; }
            using var active = new CancellationTokenSource();
            probe = active;
            ParkKit.SetTonalButtonLabel(speedBtn, L.Tr("取消探测"));
            statusBanner.Text = L.Tr("正在测速…");
            statusBanner.Visibility = Visibility.Visible;
            try
            {
                await AppHost.Instance.Sources.RunLatencyTestAsync(active.Token);
                statusBanner.Text = L.Tr("测速完成，已按响应耗时临时调整当前运行显示顺序");
                RebuildList();
            }
            catch (OperationCanceledException) { statusBanner.Text = L.Tr("已取消"); }
            catch { statusBanner.Text = L.Tr("加载失败"); }
            finally
            {
                probe = null;
                ParkKit.SetTonalButtonLabel(speedBtn, L.Tr("一键站点测速"));
            }
        };
        probeTools.Children.Add(speedBtn);
        var diagnostics = ParkKit.TonalButton(L.Tr("站点诊断"), "\uEC4A");
        diagnostics.Click += async (_, _) => {
            if (diagnostics.XamlRoot is { } root)
                await PluginSettings.DiagnoseAsync(root, sources.Where(site=>site.Enabled).ToArray());
        };
        probeTools.Children.Add(diagnostics);

        var resetOrderItem = new MenuFlyoutItem { Text = L.Tr("恢复原显示顺序"), Icon = new FontIcon { Glyph = "\uE777" } };
        resetOrderItem.Click += (_, _) =>
        {
            AppHost.Instance.Sources.ResetLatencyOrder();
            statusBanner.Visibility = Visibility.Collapsed;
            RebuildList();
        };

        var filterQueued = false;
        filters.Changed += () =>
        {
            if (filterQueued) return;
            filterQueued = list.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                filterQueued = false;
                RebuildList();
            });
        };
        stack.Unloaded += (_, _) => probe?.Cancel();

        var sortMenu = new MenuFlyout();
        void AddOrderMenuItems(string title, string reset, string prompt,
            Func<List<(string Key, string Name)>> entries, Func<IReadOnlyList<string>, Task> save)
        {
            async Task Save(IReadOnlyList<string> keys)
            {
                try { await save(keys); statusBanner.Visibility = Visibility.Collapsed; }
                catch { statusBanner.Text = L.Tr("保存失败，请重试"); statusBanner.Visibility = Visibility.Visible; }
            }
            var editItem = new MenuFlyoutItem { Text = L.Tr(title), Icon = new FontIcon { Glyph = "\uE8CB" } };
            editItem.Click += async (_, _) =>
            {
                var rows = entries();
                var items = new System.Collections.ObjectModel.ObservableCollection<SourceOrderItem>(
                    rows.Select(row => new SourceOrderItem(row.Key, row.Name)));
                var orderList = new ListView
                {
                    ItemsSource = items,
                    MaxHeight = 360,
                    SelectionMode = ListViewSelectionMode.Single,
                    SelectedIndex = items.Count > 0 ? 0 : -1,
                    CanReorderItems = true,
                    AllowDrop = true,
                };
                var upBtn = ParkKit.TonalButton(L.Tr("上移"), "\uE74A");
                var downBtn = ParkKit.TonalButton(L.Tr("下移"), "\uE74B");
                void UpdateArrows()
                {
                    upBtn.IsEnabled = orderList.SelectedIndex > 0;
                    downBtn.IsEnabled = orderList.SelectedIndex >= 0 && orderList.SelectedIndex + 1 < items.Count;
                }
                void Move(int offset)
                {
                    var i = orderList.SelectedIndex;
                    var to = i + offset;
                    if (i < 0 || to < 0 || to >= items.Count) return;
                    items.Move(i, to);
                    orderList.SelectedIndex = to;
                    orderList.ScrollIntoView(items[to]);
                    UpdateArrows();
                }
                upBtn.Click += (_, _) => Move(-1);
                downBtn.Click += (_, _) => Move(1);
                orderList.SelectionChanged += (_, _) => UpdateArrows();
                items.CollectionChanged += (_, _) => UpdateArrows();
                UpdateArrows();
                var controls = new StackPanel { Spacing = 8, Children = { orderList, new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Children = { upBtn, downBtn } } } };
                var dialog = ParkKit.CreateDialog(stack.XamlRoot, L.Tr(title), controls,
                    primary: L.Tr("保存"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Save(items.Select(row => row.Key).ToArray());
            };
            var resetItem = new MenuFlyoutItem { Text = L.Tr(reset), Icon = new FontIcon { Glyph = "\uE777" } };
            resetItem.Click += async (_, _) =>
            {
                var dialog = ParkKit.CreateDialog(stack.XamlRoot, L.Tr(reset),
                    new TextBlock { Text = L.Tr(prompt), TextWrapping = TextWrapping.Wrap },
                    primary: L.Tr("恢复"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Save([]);
            };
            sortMenu.Items.Add(editItem);
            sortMenu.Items.Add(resetItem);
        }
        AddOrderMenuItems("站点顺序", "恢复站点默认顺序", "将替换当前手动排列的站点顺序，是否继续？",
            () => AppHost.Instance.Sources.AllSources.Select(site => (site.Key, site.Manifest.Name)).ToList(),
            async keys =>
            {
                probe?.Cancel();
                await AppHost.Instance.Sources.SaveOrderAsync(keys);
                RebuildList();
            });
        sortMenu.Items.Add(new MenuFlyoutSeparator());
        AddOrderMenuItems("分类顺序", "恢复默认顺序", "将替换当前手动排列的分类顺序，是否继续？",
            () => AppSettings.Instance.DomainOrder.Select(key => (key, L.DomainDisplayName(key))).ToList(),
            async keys =>
            {
                AppSettings.Instance.DomainOrder = keys;
                await AppSettings.Instance.FlushAsync();
            });
        sortMenu.Items.Add(new MenuFlyoutSeparator());
        sortMenu.Items.Add(resetOrderItem);

        var sortMenuBtn = ParkKit.DropDownButton(L.Tr("排序"), sortMenu, "\uE8CB");
        probeTools.Children.Add(sortMenuBtn);
        var visibility = ParkKit.TonalButton(L.Tr("显示的分类"), "\uE890");
        visibility.Click += async (_, _) =>
        {
            var settings = AppSettings.Instance;
            var original = settings.HiddenDomains;
            var hidden = original.ToHashSet(StringComparer.Ordinal);
            var choices = new StackPanel { Spacing = 4 };
            foreach (var id in settings.DomainOrder)
            {
                var choice = new CheckBox { Content = L.DomainDisplayName(id), IsChecked = !hidden.Contains(id) };
                choice.Click += (_, _) =>
                {
                    if (choice.IsChecked == true) hidden.Remove(id);
                    else hidden.Add(id);
                };
                choices.Children.Add(choice);
            }
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(new TextBlock
            {
                Text = L.Tr("隐藏的分类不会出现在发现和搜索中。站点的启停状态不变。"),
                TextWrapping = TextWrapping.Wrap
            });
            body.Children.Add(new ScrollViewer { Content = choices, MaxHeight = 360 });
            var dialog = ParkKit.CreateDialog(stack.XamlRoot, L.Tr("显示的分类"), body,
                primary: L.Tr("保存"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || hidden.SetEquals(original)) return;
            visibility.IsEnabled = false;
            try
            {
                settings.HiddenDomains = hidden;
                await settings.FlushAsync();
                statusBanner.Visibility = Visibility.Collapsed;
            }
            catch
            {
                settings.HiddenDomains = original;
                statusBanner.Text = L.Tr("保存失败，请重试");
                statusBanner.Visibility = Visibility.Visible;
            }
            finally { visibility.IsEnabled = true; }
        };
        probeTools.Children.Add(visibility);

        var page = new WorkspacePage { Tag = new MainWindow.LocalSearchPage(filters.FocusSearch, () => filters.Bar.Visibility == Visibility.Visible) };
        SectionLifecycle.OnActivated(page, SyncSourceList);
        SectionLifecycle.OnDeactivated(page, () => probe?.Cancel());
        stack.Children.Add(RepositoryActions(statusBanner, RebuildList, filters, batch, page));
        stack.Children.Add(statusBanner);
        stack.Children.Add(empty);
        stack.Children.Add(filters.Bar);
        stack.Children.Add(count);
        stack.Children.Add(card);
        RebuildList();
        page.SetScrollingBody(ParkKit.SerifHeader(L.Tr("站点管理"), 26), probeTools, new ScrollViewer
        {
            Content = stack,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Disabled,
        });
        return page;
    }

    private sealed record SourceOrderItem(string Key, string Name)
    {
        public override string ToString() => Name;
    }

    private static Expander DiscoveryInterests()
    {
        var settings = AppSettings.Instance;
        var choices = new FlowWrapPanel { HorizontalSpacing = 12, VerticalSpacing = 4 };
        var group = new Expander
        {
            Header = L.Tr("发现首页显示的分类"),
            Content = choices,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        void Refresh()
        {
            var selected = settings.HomeCategories;
            var boxes = choices.Children.OfType<CheckBox>().ToArray();
            foreach (var box in boxes) box.IsChecked = selected.Count == 0 || selected.Contains((string)box.Tag);
            var count = boxes.Count(box => box.IsChecked == true);
            foreach (var box in boxes) box.IsEnabled = count != 1 || box.IsChecked != true;
        }
        foreach (var key in settings.DomainOrder)
        {
            var box = new CheckBox { Tag = key, Content = L.DomainDisplayName(key), MinWidth = 0 };
            box.Click += (_, _) =>
            {
                var selected = (settings.HomeCategories.Count == 0 ? settings.DomainOrder : settings.HomeCategories).ToList();
                if (box.IsChecked == true && !selected.Contains(key)) selected.Add(key);
                if (box.IsChecked != true && selected.Any(other => other != key && settings.DomainOrder.Contains(other))) selected.Remove(key);
                settings.HomeCategories = selected;
                Refresh();
            };
            choices.Children.Add(box);
        }
        void Changed(SettingsDomain domain, string key)
        {
            if (key == "homeCategories") group.DispatcherQueue.TryEnqueue(Refresh);
        }
        group.Loaded += (_, _) => { settings.Changed += Changed; Refresh(); };
        group.Unloaded += (_, _) => settings.Changed -= Changed;
        return group;
    }

    // Capture only captions at construction time. Never index editor values,
    // generated history, diagnostics, or controls added after loading.
    private static string SettingLabel(object? item) => item switch
    {
        string text => text,
        TextBlock caption => caption.Text,
        TextBox input => input.Header as string ?? AutomationProperties.GetName(input),
        PasswordBox password => password.Header as string ?? "",
        ComboBox choice => choice.Header as string ?? "",
        ToggleSwitch toggle => toggle.Header as string ?? "",
        NumberBox number => SettingLabel(number.Header),
        Slider slider => SettingLabel(slider.Header),
        Expander expander => string.Join("\n", SettingLabel(expander.Header), AutomationProperties.GetHelpText(expander),
            SettingLabel(expander.Content)),
        LocalBackupCatalog => string.Join("\n", L.Tr("本机备份"), L.Tr("备份目录"), L.Tr("从此备份恢复"), L.Tr("分享")),
        ContentControl content => SettingLabel(content.Content) + "\n" + AutomationProperties.GetHelpText(content),
        Panel panel => string.Join("\n", panel.Children.Select(SettingLabel)),
        _ => "",
    };

    // A setting's editor, description and actions must stay together.
    private static StackPanel SettingUnit(params UIElement[] controls)
    {
        var unit = new StackPanel { Spacing = 8 };
        foreach (var control in controls) unit.Children.Add(control);
        return unit;
    }

    private static TextBlock SettingNote(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = ParkTheme.Current.OnSurfaceVariant,
        FontSize = 12,
    };

    private sealed record SettingsIndex(string Title, string? Footer)
    {
        public List<(Border Row, string Caption)> Rows { get; } = [];
    }

    internal static Border SettingsCard(string title, IEnumerable<UIElement> rows, string? footer = null)
    {
        var index = new SettingsIndex(title, footer);
        var card = ParkKit.RowGroupCard(title, rows, footer,
            (row, _) => index.Rows.Add((row, SettingLabel(row.Child))));
        card.Tag = index;
        return card;
    }

    private static void BuildAppearanceSettings(StackPanel body)
    {
        var c = ParkTheme.Current;
        var themeCombo = new ComboBox { MinWidth = SettingPickerWidth };
        var themeOpts = new (string Key, string Label)[]
        {
            ("dark", L.Tr("暗色")),
            ("light", L.Tr("亮色")),
            ("system", L.Tr("跟随系统")),
        };
        foreach (var t in themeOpts) themeCombo.Items.Add(new ComboBoxItem { Content = t.Label, Tag = t.Key });
        themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(themeOpts, x => x.Key == AppSettings.Instance.ThemeMode));
        themeCombo.SelectionChanged += (_, _) =>
        {
            if (themeCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string k)
                AppSettings.Instance.ThemeMode = k;
        };

        var langCombo = new ComboBox { MinWidth = SettingPickerWidth };
        foreach (var l in PublicContract.Languages)
            langCombo.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Id });
        var curLoc = L.CurrentLocale;
        var locIdx = PublicContract.Languages.Select((l, i) => (l, i)).FirstOrDefault(x => x.l.Id == curLoc).i;
        langCombo.SelectedIndex = locIdx;
        langCombo.SelectionChanged += (_, _) =>
        {
            if (langCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string lid && lid != L.CurrentLocale)
                AppSettings.Instance.Language = lid;
        };

        var accentDots = new FlowWrapPanel { HorizontalSpacing = 10, VerticalSpacing = 8 };
        foreach (var (argb, labelKey) in AppSettings.PresetAccents)
        {
            var capturedArgb = argb;
            var swatchColor = ParkTheme.Hex(argb & 0xFFFFFF);
            // Keep the selection stroke off the fill so each circle has a single antialiased edge.
            var disk = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 28, Height = 28, Fill = ParkTheme.Brush(swatchColor),
            };
            var dotBtn = new Button
            {
                Width = 36,
                Height = 36,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(18),
                Background = c.Transparent,
                BorderThickness = new Thickness(0),
                Content = new Grid { Width = 36, Height = 36, Children = { disk } },
                Tag = argb,
            };
            AutomationProperties.SetName(dotBtn, L.Tr(labelKey));
            ToolTipService.SetToolTip(dotBtn, L.Tr(labelKey));
            dotBtn.Click += (_, _) =>
            {
                AppSettings.Instance.UseSystemAccent = false;
                AppSettings.Instance.SeedColor = capturedArgb;
            };
            accentDots.Children.Add(dotBtn);
        }

        var sysAccentSwitch = new ToggleSwitch
        {
            IsOn = AppSettings.Instance.UseSystemAccent,
            OnContent = string.Empty,
            OffContent = string.Empty,
        };
        sysAccentSwitch.Toggled += (_, _) => AppSettings.Instance.UseSystemAccent = sysAccentSwitch.IsOn;

        var scaleCombo = new ComboBox { MinWidth = SettingPickerWidth };
        for (int percent = 75; percent <= 200; percent += 5)
            scaleCombo.Items.Add($"{percent}%");
        scaleCombo.SelectionChanged += (_, _) =>
        {
            if (scaleCombo.SelectedIndex < 0) return;
            var percent = 75 + scaleCombo.SelectedIndex * 5;
            if (percent != AppSettings.Instance.DesktopScale) AppSettings.Instance.DesktopScale = percent;
        };

        void RefreshAppearanceControls()
        {
            var settings = AppSettings.Instance;
            themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(themeOpts, option => option.Key == settings.ThemeMode));
            scaleCombo.SelectedItem = $"{settings.DesktopScale}%";
            sysAccentSwitch.IsOn = settings.UseSystemAccent;
            foreach (var button in accentDots.Children.OfType<Button>())
            {
                var selected = !settings.UseSystemAccent && Equals(button.Tag, settings.SeedColor);
                ((Grid)button.Content).Background = selected ? c.SwatchRing : null;
                AutomationProperties.SetItemStatus(button, selected ? L.Tr("当前") : string.Empty);
            }
        }
        void OnAppearanceChanged(SettingsDomain domain, string key)
        {
            if (key is "themeMode" or "seedColor" or "useSystemAccent" or "desktopScale")
                body.DispatcherQueue.TryEnqueue(RefreshAppearanceControls);
        }
        themeCombo.Loaded += (_, _) =>
        {
            AppSettings.Instance.Changed += OnAppearanceChanged;
            RefreshAppearanceControls();
        };
        themeCombo.Unloaded += (_, _) => AppSettings.Instance.Changed -= OnAppearanceChanged;

        var displaySettings = ParkKit.TonalButton(L.Tr("Windows 显示设置"));
        var displayError = new TextBlock { Visibility = Visibility.Collapsed, Text = L.Tr("操作失败，请重试"), FontSize = 12, Foreground = c.Error, TextWrapping = TextWrapping.Wrap };
        displaySettings.Click += async (_, _) =>
        {
            displaySettings.IsEnabled = false;
            try
            {
                var opened = await Launcher.LaunchUriAsync(new Uri("ms-settings:display-advanced"));
                displayError.Visibility = opened ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception)
            {
                displayError.Visibility = Visibility.Visible;
            }
            finally { displaySettings.IsEnabled = true; }
        };
        var displayControls = new StackPanel { Spacing = 4 };
        displayControls.Children.Add(displaySettings);
        displayControls.Children.Add(displayError);
        body.Children.Add(SettingsCard(L.Tr("主题与颜色"),
        [
            MakeSettingRow(L.Tr("主题"), themeCombo),
            MakeSettingRow(L.Tr("跟随 Windows 系统强调色"), sysAccentSwitch),
            MakeSettingRow(L.Tr("强调色"), accentDots),
        ]));
        body.Children.Add(SettingsCard(L.Tr("界面与窗口"),
        [
            MakeSettingRow(L.Tr("界面语言"), langCombo),
            MakeSettingRow(L.Tr("界面缩放"), scaleCombo),
            MakeSettingRow(L.Tr("屏幕刷新率"), displayControls),
            CloseWindowSetting(),
        ]));
        AddDisplaySettings(body);
    }

    private static void BuildTranslationSettings(StackPanel body)
    {
        var c = ParkTheme.Current;
        var translateSearch = new ToggleSwitch { IsOn = AppSettings.Instance.AutoTranslateSearch, OnContent = "", OffContent = "" };
        translateSearch.Toggled += (_, _) => AppSettings.Instance.AutoTranslateSearch = translateSearch.IsOn;
        var autoTranslate = new ToggleSwitch { IsOn = AppSettings.Instance.AutoTranslateContent, OnContent = "", OffContent = "" };
        TranslationControl.BindAutomatic(autoTranslate);
        body.Children.Add(SettingsCard(L.Tr("搜索"), [SearchSuggestions.ExclusionControl()]));
        body.Children.Add(SettingsCard(L.Tr("内容翻译"),
        [
            SettingUnit(MakeSettingRow(L.Tr("自动翻译搜索关键词"), translateSearch),
            new TextBlock { Text = L.Tr("按站点语言补充译词，无痕模式下暂停"), FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap }),
            SettingUnit(MakeSettingRow(L.Tr("自动翻译可见内容"), autoTranslate),
            new TextBlock { Text = L.Tr("内置翻译会将所选标题、简介、标签、评论、正文、字幕、弹幕及搜索词发送至 Google 翻译。若遇限流或连接故障，相关文字会发送至微软翻译。命中当前语言词包的内容、账号凭据、Cookie 和阅读记录不会发送。"), FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap }),
            MakeSettingRow(L.Tr("提醒下载标签词库"), DictionarySettings.ReminderToggle(showHeader: false)),
        ]));

        var dictionaries = new Expander
        {
            Header = L.Tr("翻译包管理"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetHelpText(dictionaries, string.Join(" · ", L.Tr("安装内置词包"),
            L.Tr("检查官方可用词包"), L.Tr("从官方仓库下载更新"), L.Tr("移除词库")));
        dictionaries.Expanding += (_,_) => dictionaries.Content = new DictionarySettings(showReminder: false);
        dictionaries.Collapsed += (_,_) => dictionaries.Content = null;
        body.Children.Add(dictionaries);
    }

    private static void BuildModelSettings(StackPanel body)
    {
        var configure = ParkKit.TonalButton(L.Tr("配置模型连接"), "\uE713");
        AutomationProperties.SetHelpText(configure, string.Join(" · ", L.Tr("接口地址"), L.Tr("模型名称"),
            L.Tr("API 密钥"), L.Tr("回答随机性（温度）"), L.Tr("最大输出 Token 数")));
        var modelError = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ParkTheme.Current.Error, Visibility = Visibility.Collapsed };
        configure.Click += async (_, _) =>
        {
            modelError.Visibility = Visibility.Collapsed;
            try { await TavernSessionView.ConfigureModelAsync(configure.XamlRoot, CancellationToken.None); }
            catch (Exception) { modelError.Text = L.Tr("保存失败，请重试"); modelError.Visibility = Visibility.Visible; }
        };
        body.Children.Add(SettingsCard(L.Tr("酒馆"), [SettingUnit(MakeSettingRow(L.Tr("AI 服务设置"), configure), modelError)]));
    }

    private static void BuildNetworkSettings(StackPanel body)
    {
        var c = ParkTheme.Current;
        var proxyField = new TextBox { Header = L.Tr("HTTP 代理"), PlaceholderText = "192.168.1.1:8080",
            Text = HttpProxy.SavedAddress(), IsSpellCheckEnabled = false };
        var proxyNote = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = c.OnSurfaceVariant,
            Text = L.Tr("填写主机:端口，留空跟随系统。重启应用后生效。") };
        var saveProxy = ParkKit.TonalButton(L.Tr("保存代理"));
        proxyField.TextChanged += (_, _) => proxyNote.Text = L.Tr("填写主机:端口，留空跟随系统。重启应用后生效。");
        saveProxy.Click += async (_, _) =>
        {
            var address = proxyField.Text.Trim();
            if (address.Length > 0 && HttpProxy.Parse(address) is null)
            {
                proxyNote.Text = L.Tr("代理地址格式无效，请填写主机:端口");
                return;
            }
            saveProxy.IsEnabled = proxyField.IsEnabled = false;
            try
            {
                await HttpProxy.SaveAddressAsync(address);
                proxyField.Text = address;
                proxyNote.Text = L.Tr("已保存。重启应用后生效。");
            }
            catch (Exception) { proxyNote.Text = L.Tr("保存失败，请重试"); }
            finally { saveProxy.IsEnabled = proxyField.IsEnabled = true; }
        };
        var doh = new TextBox { Header = L.Tr("自定义加密 DNS 地址（DoH）"), PlaceholderText = "https://dns.google/dns-query",
            Text = HttpProxy.SavedDoh(), IsSpellCheckEnabled = false };
        var dohNote = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = c.OnSurfaceVariant,
            Text = L.Tr("优先通过此服务解析站点和媒体域名，失败时不回退。留空恢复默认。") };
        var saveDoh = ParkKit.TonalButton(L.Tr("保存 DoH"));
        saveDoh.Click += async (_, _) =>
        {
            var endpoint = doh.Text.Trim();
            if (!Park.Native.Bindings.ParkFfiMethods.ValidSiteDoh(endpoint))
            {
                dohNote.Text = L.Tr("请输入有效的公网 HTTPS DoH 地址");
                return;
            }
            saveDoh.IsEnabled = doh.IsEnabled = false;
            try
            {
                await HttpProxy.SaveDohAsync(endpoint);
                dohNote.Text = L.Tr("已保存。重启应用后生效。");
            }
            catch (Exception) { dohNote.Text = L.Tr("保存失败，请重试"); }
            finally { saveDoh.IsEnabled = doh.IsEnabled = true; }
        };
        var dnsFallback = new ToggleSwitch { IsOn = AppSettings.Instance.SiteDnsFallback, OnContent = string.Empty, OffContent = string.Empty };
        dnsFallback.IsEnabled = !HttpProxy.CustomDoh;
        dnsFallback.Toggled += (_, _) => AppSettings.Instance.SiteDnsFallback = dnsFallback.IsOn;
        var saving = new ComboBox
        {
            MinWidth = SettingPickerWidth,
            ItemTemplate = (DataTemplate)Application.Current.Resources["ParkSettingChoice"],
        };
        var levels = new[] { "off", "standard", "super" };
        foreach (var label in new[] { "关", "首页只显示站点入口", "首页和站点页均不自动加载作品" }) saving.Items.Add(L.Tr(label));
        saving.SelectedIndex = Math.Max(0, Array.IndexOf(levels, AppSettings.Instance.DataSavingLevel));
        saving.SelectionChanged += (_, _) => { if (saving.SelectedIndex >= 0) AppSettings.Instance.DataSavingLevel = levels[saving.SelectedIndex]; };
        body.Children.Add(SettingsCard(L.Tr("网络"),
        [
            MakeSettingRow(L.Tr("省流量模式"), saving),
            SettingUnit(proxyField, proxyNote, saveProxy),
            SettingUnit(doh, dohNote, saveDoh),
            SettingUnit(MakeSettingRow(L.Tr("解析失败时使用 Google DNS"), dnsFallback),
            new TextBlock { Text = L.Tr("原生请求解析失败时，通过 HTTPS 将站点或媒体域名发送给 Google。"),
                FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap }),
        ]));
    }

    private static void BuildVideoSettings(StackPanel body)
    {
        var skipOptions = new[] { 5, 10, 15, 30 };
        var skipSeconds = new ComboBox { MinWidth = 148, ItemsSource = skipOptions.Select(n => L.Tr("{seconds}秒", new Dictionary<string, object?> { ["seconds"] = n })).ToArray(),
            SelectedIndex = Array.IndexOf(skipOptions, AppSettings.Instance.VideoDoubleTapSeekSeconds) };
        skipSeconds.SelectionChanged += (_, _) =>
        {
            if (skipSeconds.SelectedIndex >= 0) AppSettings.Instance.VideoDoubleTapSeekSeconds = skipOptions[skipSeconds.SelectedIndex];
        };
        var holdSpeed = new ComboBox { MinWidth = 148, ItemsSource = new[] { "2×", "3×", "4×" },
            SelectedIndex = AppSettings.Instance.VideoLongPressSpeed - 2 };
        holdSpeed.SelectionChanged += (_, _) =>
        {
            if (holdSpeed.SelectedIndex >= 0) AppSettings.Instance.VideoLongPressSpeed = holdSpeed.SelectedIndex + 2;
        };
        body.Children.Add(SettingsCard(L.Tr("视频"),
        [
            MakeSettingRow(L.Tr("双击快进或快退的时长"), skipSeconds),
            MakeSettingRow(L.Tr("按住鼠标右键时的播放速度"), holdSpeed),
        ]));
        body.Children.Add(SettingsCard(L.Tr("短视频"),
        [
            Choice("竖屏播放模式", new[] { "ask", "standard", "immersive" }, AppSettings.Instance.VerticalPlaybackMode,
                mode => AppSettings.Instance.VerticalPlaybackMode = mode,
                mode => L.Tr(mode == "ask" ? "首次播放时询问" : mode == "standard" ? "标准模式" : "沉浸模式")),
        ]));
    }

    private static void BuildVoiceSettings(StackPanel body)
    {
        var backgroundVoice = new ToggleSwitch { IsOn = AppSettings.Instance.VoiceBackgroundPlayback, OnContent = string.Empty, OffContent = string.Empty };
        backgroundVoice.Toggled += (_, _) => AppSettings.Instance.VoiceBackgroundPlayback = backgroundVoice.IsOn;
        body.Children.Add(SettingsCard(L.Tr("音声"), [MakeSettingRow(L.Tr("在后台继续播放音声"), backgroundVoice)]));
    }

    private static void BuildLibraryUpdateSettings(StackPanel body)
    {
        var prefsForUpdates = AppSettings.Instance;
        var periods = new[] { 0, 6, 12, 24, 48, 72, 168, prefsForUpdates.LibraryUpdateHours }.Distinct().Order().ToArray();
        var period = new ComboBox
        {
            MinWidth = 148,
            ItemsSource = periods.Select(hours => hours == 0 ? L.Tr("不自动检查更新") :
                L.Tr("每 {hours} 小时", new Dictionary<string, object?> { ["hours"] = hours })).ToArray(),
            SelectedIndex = Array.IndexOf(periods, prefsForUpdates.LibraryUpdateHours)
        };
        period.SelectionChanged += (_, _) =>
        {
            if (period.SelectedIndex >= 0) prefsForUpdates.LibraryUpdateHours = periods[period.SelectedIndex];
        };
        var autoDownload = new ToggleSwitch { IsOn = prefsForUpdates.AutoDownloadNew, OnContent = string.Empty, OffContent = string.Empty };
        autoDownload.Toggled += (_, _) => prefsForUpdates.AutoDownloadNew = autoDownload.IsOn;
        body.Children.Add(SettingsCard(L.Tr("书库更新"),
        [
            MakeSettingRow(L.Tr("检查收藏更新的频率"), period),
            SettingUnit(MakeSettingRow(L.Tr("自动下载收藏作品的新章节"), autoDownload),
                SettingNote(L.Tr("书库更新发现新章节后自动加入下载队列"))),
        ]));
    }

    private static void BuildSubscriptionsSettings(StackPanel body, MainWindow hostWindow)
    {
        var subscriptionChecks = new ToggleSwitch { IsOn = AppSettings.Instance.SubscriptionUpdateHours > 0,
            OnContent = string.Empty, OffContent = string.Empty };
        subscriptionChecks.Toggled += (_, _) => AppSettings.Instance.SubscriptionUpdateHours = subscriptionChecks.IsOn ? 6 : 0;
        var subscriptionNotifications = new ToggleSwitch { IsOn = AppSettings.Instance.SubscriptionNotifications,
            OnContent = string.Empty, OffContent = string.Empty };
        subscriptionNotifications.Toggled += (_, _) => AppSettings.Instance.SubscriptionNotifications = subscriptionNotifications.IsOn;
        var subscriptionPreview = new ToggleSwitch { IsOn = AppSettings.Instance.SubscriptionNotificationPreview,
            IsEnabled = subscriptionNotifications.IsOn,
            OnContent = string.Empty, OffContent = string.Empty };
        subscriptionNotifications.Toggled += (_, _) => subscriptionPreview.IsEnabled = subscriptionNotifications.IsOn;
        subscriptionPreview.Toggled += (_, _) => AppSettings.Instance.SubscriptionNotificationPreview = subscriptionPreview.IsOn;
        var subscriptions = ParkKit.TonalButton(L.Tr("管理订阅站点与提醒"), "\uE787", onClick: hostWindow.OpenSubscriptionSettings);
        body.Children.Add(SettingsCard(L.Tr("订阅与通知"),
        [
            MakeSettingRow(L.Tr("自动检查订阅更新"), subscriptionChecks),
            MakeSettingRow(L.Tr("接收订阅更新通知"), subscriptionNotifications),
            MakeSettingRow(L.Tr("在通知中说明有新订阅内容"), subscriptionPreview),
            subscriptions,
        ]));
    }

    private static void BuildBlockSettings(StackPanel body, MainWindow hostWindow)
    {
        var blockInput = new TextBox
        {
            Text = string.Join(", ", AppSettings.Instance.BlockedTags),
            PlaceholderText = "ntr, female:*, title:regex:...",
            AcceptsReturn = false,
            Width = 340,
        };
        blockInput.LostFocus += (_, _) =>
        {
            var items = blockInput.Text.Split([',', '，', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            AppSettings.Instance.BlockedTags = items;
        };
        var identities = new StackPanel { Spacing = 6 };
        var ruleQueue = identities.DispatcherQueue;
        void LoadIdentities()
        {
            identities.Children.Clear();
            foreach (bool authors in new[] { false, true })
            foreach (var (id, value) in AppSettings.Instance.BlockedIdentities(authors))
            {
                var name = authors && value is System.Text.Json.Nodes.JsonObject rule ? rule["name"]?.ToString() : value?.ToString();
                var remove = ParkKit.DangerButton(L.Tr("取消屏蔽"));
                var caption = (name ?? id) + " · " + id;
                var setting = MakeSettingRow(caption, remove);
                var label = (TextBlock)setting.Children[0];
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(label,
                    Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove,
                    $"{L.Tr("取消屏蔽")} · {name ?? id} · \u2068{id}\u2069");
                remove.Click += async (_, _) =>
                {
                    if (hostWindow.IsGated || !remove.IsLoaded || !remove.IsEnabled) return;
                    label.Text = caption;
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(remove, string.Empty);
                    var epoch = hostWindow.NoticeEpoch;
                    var index = identities.Children.IndexOf((Panel)remove.Parent);
                    bool keyboard = remove.FocusState == FocusState.Keyboard;
                    remove.IsEnabled = false;
                    try
                    {
                        var removed = await AppSettings.Instance.UnblockIdentityAsync(authors, id, value);
                        if (epoch != hostWindow.NoticeEpoch || hostWindow.IsGated) return;
                        if (removed) hostWindow.ForgetBlock(authors, id);
                        else
                        {
                            if (identities.IsLoaded) LoadIdentities();
                            hostWindow.ShowToast(L.Tr("选择已变化，请重新确认。"), severity: InfoBarSeverity.Warning);
                        }
                        if (!identities.IsLoaded || !keyboard) return;
                        if (identities.Children.Count == 0) blockInput.Focus(FocusState.Keyboard);
                        else if (identities.Children[Math.Clamp(index, 0, identities.Children.Count - 1)] is Panel row)
                            row.Children.OfType<Button>().FirstOrDefault()?.Focus(FocusState.Keyboard);
                    }
                    catch
                    {
                        if (epoch == hostWindow.NoticeEpoch && !hostWindow.IsGated)
                        {
                            var message = L.Tr("保存失败，请重试");
                            label.Text = caption + "\n" + message;
                            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(remove, message);
                            remove.IsEnabled = true;
                            if (keyboard && remove.IsLoaded) remove.Focus(FocusState.Keyboard);
                        }
                    }
                    finally
                    {
                        remove.IsEnabled = true;
                    }
                };
                identities.Children.Add(setting);
            }
            identities.Visibility = identities.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void OnRulesChanged(SettingsDomain domain, string key)
        {
            if (key is not ("blockedWorks" or "blockedAuthors")) return;
            if (ruleQueue.HasThreadAccess)
            {
                if (identities.IsLoaded) LoadIdentities();
            }
            else ruleQueue.TryEnqueue(() => { if (identities.IsLoaded) LoadIdentities(); });
        }
        identities.Loaded += (_, _) =>
        {
            AppSettings.Instance.Changed += OnRulesChanged;
            LoadIdentities();
        };
        identities.Unloaded += (_, _) => AppSettings.Instance.Changed -= OnRulesChanged;
        body.Children.Add(SettingsCard(L.Tr("内容过滤"),
        [
            MakeSettingRow(L.Tr("屏蔽标签与规则"), blockInput),
            PresetRules.Create(),
            hostWindow.RecentBlocksPanel(LoadIdentities, blockInput),
            identities,
        ]));
    }

    private static void BuildPrivacySettings(StackPanel body, MainWindow hostWindow)
    {
        var incognitoSwitch = new ToggleSwitch { IsOn = AppSettings.Instance.Incognito, OnContent = string.Empty, OffContent = string.Empty };
        incognitoSwitch.Toggled += (_, _) =>
        {
            if (AppSettings.Instance.Incognito != incognitoSwitch.IsOn)
                AppSettings.Instance.Incognito = incognitoSwitch.IsOn;
        };
        void RefreshIncognito() => incognitoSwitch.DispatcherQueue.TryEnqueue(() =>
            incognitoSwitch.IsOn = AppSettings.Instance.Incognito);
        incognitoSwitch.Loaded += (_, _) =>
        {
            AppSettings.Instance.HistoryPrivacyChanged += RefreshIncognito;
            RefreshIncognito();
        };
        incognitoSwitch.Unloaded += (_, _) => AppSettings.Instance.HistoryPrivacyChanged -= RefreshIncognito;
        var onlineSuggestionsSwitch = new ToggleSwitch { IsOn = AppSettings.Instance.OnlineSearchSuggestions, OnContent = string.Empty, OffContent = string.Empty };
        onlineSuggestionsSwitch.Toggled += (_, _) => AppSettings.Instance.OnlineSearchSuggestions = onlineSuggestionsSwitch.IsOn;

        var secureSwitch = new ToggleSwitch { IsOn = AppSettings.Instance.SecureScreen, OnContent = string.Empty, OffContent = string.Empty };
        secureSwitch.Toggled += (_, _) => AppSettings.Instance.SecureScreen = secureSwitch.IsOn;

        var blurSwitch = new ToggleSwitch { IsOn = AppSettings.Instance.BlurCovers, OnContent = string.Empty, OffContent = string.Empty };
        blurSwitch.Toggled += (_, _) => AppSettings.Instance.BlurCovers = blurSwitch.IsOn;

        var lockSwitch = new ToggleSwitch { IsOn = AppSettings.Instance.AppLock, OnContent = string.Empty, OffContent = string.Empty };
        var delay = new ComboBox { MinWidth = 148 };
        var delayTitle = L.Tr("离开多久后重新锁定");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delay, delayTitle);
        foreach (var (seconds, label) in new[] { (0, "立即"), (60, "1 分钟"), (300, "5 分钟"), (900, "15 分钟") })
            delay.Items.Add(new ComboBoxItem { Tag = seconds, Content = L.Tr(label) });
        var delayRow = MakeSettingRow(delayTitle, delay);
        var lockFeedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ParkTheme.Current.Error, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(lockFeedback, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var lockGroup = new StackPanel { Spacing = 12, Children = { MakeSettingRow(L.Tr("Windows Hello 应用锁"), lockSwitch), lockFeedback, delayRow } };
        void RefreshLockControls()
        {
            var settings = AppSettings.Instance;
            lockSwitch.IsOn = settings.AppLock;
            delayRow.Visibility = settings.AppLock ? Visibility.Visible : Visibility.Collapsed;
            var chosen = delay.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, settings.AppLockAfter));
            if (chosen == null)
            {
                chosen = new ComboBoxItem { Tag = settings.AppLockAfter, Content = L.Tr("{seconds}秒", new Dictionary<string, object?> { ["seconds"] = settings.AppLockAfter }) };
                delay.Items.Add(chosen);
            }
            delay.SelectedItem = chosen;
        }
        delay.SelectionChanged += (_, _) =>
        {
            if (AppSettings.Instance.AppLock && delay.SelectedItem is ComboBoxItem { Tag: int seconds } && seconds != AppSettings.Instance.AppLockAfter)
                AppSettings.Instance.AppLockAfter = seconds;
        };
        void OnLockSettingChanged(SettingsDomain domain, string key)
        {
            if (key is "appLock" or "appLockAfter") body.DispatcherQueue.TryEnqueue(RefreshLockControls);
        }
        lockGroup.Loaded += (_, _) => { AppSettings.Instance.Changed += OnLockSettingChanged; RefreshLockControls(); };
        lockGroup.Unloaded += (_, _) => AppSettings.Instance.Changed -= OnLockSettingChanged;
        RefreshLockControls();
        lockSwitch.Toggled += async (_, _) =>
        {
            if (lockSwitch.IsOn && !AppSettings.Instance.AppLock)
            {
                lockFeedback.Visibility = Visibility.Collapsed;
                lockSwitch.IsEnabled = false;
                try
                {
                    if (!await NativeWindowHelper.IsWindowsHelloAvailableAsync())
                    {
                        lockFeedback.Text = L.Tr("设备没有设置锁屏或生物识别，无法开启");
                        lockFeedback.Visibility = Visibility.Visible;
                    }
                    else if (await NativeWindowHelper.AuthenticateWindowsHelloAsync(hostWindow, L.Tr("验证身份以开启应用锁")))
                        AppSettings.Instance.AppLock = true;
                }
                finally
                {
                    lockSwitch.IsEnabled = true;
                    RefreshLockControls();
                }
            }
            else if (!lockSwitch.IsOn && AppSettings.Instance.AppLock)
            {
                AppSettings.Instance.AppLock = false;
            }
        };

        body.Children.Add(SettingsCard(L.Tr("隐私"),
        [
            SettingUnit(MakeSettingRow(L.Tr("无痕模式"), incognitoSwitch),
                SettingNote(L.Tr("暂停记录历史、阅读进度与已读状态"))),
            SettingUnit(MakeSettingRow(L.Tr("联网获取搜索建议"), onlineSuggestionsSwitch),
                SettingNote(L.Tr("开启后，输入中的关键词可能发送给多个站点。无痕模式下暂停。"))),
        ]));
        body.Children.Add(SettingsCard(L.Tr("安全"),
        [
            MakeSettingRow(L.Tr("防截屏"), secureSwitch),
            MakeSettingRow(L.Tr("模糊封面"), blurSwitch),
            lockGroup,
        ]));

        var permissions = new StackPanel { Spacing = 8 };
        var permissionCard = SettingsCard(L.Tr("回复解锁并获取链接"), [permissions], L.Tr("获取链接时，应用会用你的账号公开回复，不再询问。"));
        foreach (var source in AppSettings.Instance.GameReplyPermissions)
        {
            var revoke = ParkKit.TonalButton(L.Tr("撤销"));
            var row = MakeSettingRow(source, revoke);
            revoke.Click += (_, _) =>
            {
                AppSettings.Instance.RevokeGameReply(source);
                permissions.Children.Remove(row);
                if (permissions.Children.Count == 0) body.Children.Remove(permissionCard);
            };
            permissions.Children.Add(row);
        }
        if (permissions.Children.Count > 0) body.Children.Add(permissionCard);
    }

    private static void BuildBackupSettings(StackPanel body, MainWindow hostWindow)
    {
        var c = ParkTheme.Current;
        var includeCredsCheck = new CheckBox { Content = L.Tr("包含站点登录与确认状态"), MinWidth = 0 };
        var backupCatalog=new LocalBackupCatalog(hostWindow);
        bool exporting=false,picking=false;
        var bookCheck=new CheckBox {Content=L.Tr("书库"),IsChecked=true,MinWidth=0};
        var appCheck=new CheckBox {Content=L.Tr("应用设置"),IsChecked=true,MinWidth=0};
        var sourceCheck=new CheckBox {Content=L.Tr("站点列表与站点设置"),IsChecked=true,MinWidth=0};
        var encrypted = new CheckBox { Content = L.Tr("用密码加密备份"), IsChecked = true, MinWidth = 0 };
        var exportKey = new PasswordBox { Header = L.Tr("备份密码") };
        var confirmKey = new PasswordBox { Header = L.Tr("确认备份密码") };
        var warning = new TextBlock { Text = L.Tr("未加密的备份可被他人直接读取。"),
            FontSize = 12, Foreground = c.Error, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var keepPassword = new TextBlock { Text = L.Tr("请妥善保管密码，遗失后无法恢复备份。"), FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap };
        var credentialNote = new TextBlock { Text = L.Tr("包括 Cookie、令牌、私有数据和敏感请求头。部分站点可能需要重新验证。"),
            FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        includeCredsCheck.Checked += (_, _) => { credentialNote.Visibility = Visibility.Visible; encrypted.IsChecked = true; encrypted.IsEnabled = false; };
        includeCredsCheck.Unchecked += (_, _) => { credentialNote.Visibility = Visibility.Collapsed; encrypted.IsEnabled = true; };
        encrypted.Checked += (_, _) => {
            keepPassword.Visibility = exportKey.Visibility = confirmKey.Visibility = Visibility.Visible;
            warning.Visibility = Visibility.Collapsed;
        };
        encrypted.Unchecked += (_, _) => {
            exportKey.Password = confirmKey.Password = "";
            keepPassword.Visibility = exportKey.Visibility = confirmKey.Visibility = Visibility.Collapsed;
            warning.Visibility = Visibility.Visible;
        };
        var backupFeedback = new TextBlock { FontSize = 12.5, Foreground = c.Primary, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        backupFeedback.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            backupFeedback.Visibility = string.IsNullOrEmpty(backupFeedback.Text) ? Visibility.Collapsed : Visibility.Visible);

        var exportBtn = ParkKit.PrimaryButton(L.Tr("导出 .parkbak 备份"), "\uEDE1", async () =>
        {
            if(exporting)return;
            exporting=true;
            try
            {
                bool protect = encrypted.IsChecked == true || includeCredsCheck.IsChecked == true;
                if (protect && (exportKey.Password.Length == 0 || exportKey.Password != confirmKey.Password))
                {
                    backupFeedback.Text = exportKey.Password.Length == 0 ? L.Tr("请输入密码") : L.Tr("两次输入的密码不一致");
                    return;
                }
                var path = await AppHost.Instance.Backups.WriteToDirectoryAsync(
                    AppPaths.BackupsDir,
                    new BackupOptions(bookCheck.IsChecked==true,appCheck.IsChecked==true,sourceCheck.IsChecked==true,
                        sourceCheck.IsChecked==true&&includeCredsCheck.IsChecked==true),
                    protect ? exportKey.Password : null);
                includeCredsCheck.IsChecked=false;
                exportKey.Password = confirmKey.Password = "";
                encrypted.IsChecked = true;
                backupFeedback.Text = L.Tr("备份已导出至：{path}", new Dictionary<string, object?> { ["path"] = path });
                await backupCatalog.Refresh();
            }
            catch (Exception){backupFeedback.Text=L.Tr("导出失败，请重试");}
            finally {exporting=false;}
        });

        void RefreshScope(){
            includeCredsCheck.IsEnabled=sourceCheck.IsChecked==true;
            if(!includeCredsCheck.IsEnabled)includeCredsCheck.IsChecked=false;
            exportBtn.IsEnabled=bookCheck.IsChecked==true||appCheck.IsChecked==true||sourceCheck.IsChecked==true;
        }
        foreach(var option in new[]{bookCheck,appCheck,sourceCheck,includeCredsCheck}){
            option.Checked+=(_,_)=>RefreshScope();option.Unchecked+=(_,_)=>RefreshScope();
        }
        var importBtn = ParkKit.TonalButton(L.Tr("导入并合并 .parkbak 备份"), "\uE8E5", onClick: async () =>
        {
            if(picking)return;
            picking=true;
            try
            {
                var picker = new FileOpenPicker();
                InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(hostWindow));
                picker.FileTypeFilter.Add(".parkbak");
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;
                var restore = await LocalBackupCatalog.ConfirmRestore(backupFeedback.XamlRoot,file.Name);
                if (!restore.Accepted) return;
                await MainWindow.RestoreBackupAsync(file.Path, restore.Password);
                backupFeedback.Text = L.Tr("恢复完成");
            }
            catch(Park.Native.Bindings.StorageException.InvalidBackup){backupFeedback.Text=L.Tr("密码或本机密钥不匹配，或备份文件无效。");}
            catch(Exception){backupFeedback.Text=L.Tr("操作失败，请重试");}
            finally{picking=false;}
        });

        var backupRow = new StackPanel { Spacing = 8 };
        backupRow.Children.Add(ParkKit.SectionHeading(L.Tr("备份内容")));
        backupRow.Children.Add(ParkKit.CheckFields(bookCheck, appCheck));
        backupRow.Children.Add(SettingNote(L.Tr("书库备份不含离线章节和媒体缓存。")));
        backupRow.Children.Add(ParkKit.CheckFields(sourceCheck, includeCredsCheck));
        backupRow.Children.Add(credentialNote);
        var passwords = ParkKit.Fields(exportKey, confirmKey);
        encrypted.Checked += (_, _) => passwords.Visibility = Visibility.Visible;
        encrypted.Unchecked += (_, _) => passwords.Visibility = Visibility.Collapsed;
        var protection = SettingUnit(encrypted, keepPassword, warning, passwords);
        var backupActions = SettingUnit(ParkKit.ToolGroup(8, exportBtn, importBtn), backupFeedback);
        var intervals=new (int Value,string Label)[]{(0,L.Tr("关")),(12,L.Tr("每 12 小时")),(24,L.Tr("每天")),(72,L.Tr("每 3 天")),(168,L.Tr("每周"))};
        var frequency=new ComboBox {MinWidth=148};
        foreach(var entry in intervals)frequency.Items.Add(new ComboBoxItem{Content=entry.Label,Tag=entry.Value});
        if(!intervals.Any(x=>x.Value==AppSettings.Instance.AutoBackupHours))
            frequency.Items.Add(new ComboBoxItem{Content=TimeSpan.FromHours(AppSettings.Instance.AutoBackupHours).ToString("g"),Tag=AppSettings.Instance.AutoBackupHours});
        frequency.SelectedItem=frequency.Items.OfType<ComboBoxItem>().First(x=>(int)x.Tag==AppSettings.Instance.AutoBackupHours);
        frequency.SelectionChanged+=(_,_)=>{if(frequency.SelectedItem is ComboBoxItem choice)AppSettings.Instance.AutoBackupHours=(int)choice.Tag;};
        var keep=new ComboBox {MinWidth=148,ItemsSource=new[]{1,2,3,5,10,AppSettings.Instance.AutoBackupKeep}.Distinct().Order().ToArray(),SelectedItem=AppSettings.Instance.AutoBackupKeep};
        keep.SelectionChanged+=(_,_)=>{if(keep.SelectedItem is int count)AppSettings.Instance.AutoBackupKeep=count;};
        if(AppHost.Instance.Backups.LastAutomaticFailed)backupFeedback.Text=L.Tr("导出失败，请重试");

        body.Children.Add(SettingsCard(L.Tr("备份与恢复") + " · .parkbak (Android ⇄ Windows)", [
            SettingUnit(backupRow, protection, backupActions),
        ]));
        body.Children.Add(SettingsCard(L.Tr("本机备份"), [backupCatalog]));
        body.Children.Add(SettingsCard(L.Tr("自动备份"), [
            SettingUnit(MakeSettingRow(L.Tr("自动备份频率"), frequency), new TextBlock { Text = L.Tr("打开应用或回到前台时，若已到设定时间，就会自动备份。"), FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap }),
            SettingUnit(MakeSettingRow(L.Tr("自动备份保留份数"), keep), new TextBlock { Text = L.Tr("仅清理自动备份，手工备份保留"), FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap }),
        ]));
    }

    private static void BuildAboutSettings(StackPanel body, MainWindow hostWindow)
    {
        var redactedCheck = new ToggleSwitch { IsOn = AppSettings.Instance.RedactDiagnosticLog, OnContent = string.Empty, OffContent = string.Empty };
        var logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = ParkTheme.MonoFont,
            FontSize = 11.5,
            Height = 180,
        };

        void RefreshLogs()
        {
            var involved = AppLog.Instance.Snapshot().Select(r => r.Fields.GetValueOrDefault("site")).ToHashSet(StringComparer.Ordinal);
            var versions = AppHost.Instance.Sources.AllSources.Where(s => involved.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Manifest.Version);
            logBox.Text = AppLog.Instance.ExportReport(
                redacted: redactedCheck.IsOn,
                pluginVersions: versions);
        }
        var logStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant, Visibility = Visibility.Collapsed };
        logStatus.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            logStatus.Visibility = string.IsNullOrEmpty(logStatus.Text) ? Visibility.Collapsed : Visibility.Visible);
        var log = AppLog.Instance;
        if (log.StartupDebugNotice) { logStatus.Text = L.Tr("已开启详细调试日志"); log.StartupDebugNotice = false; }
        redactedCheck.Toggled += async (_, _) =>
        {
            if (AppSettings.Instance.RedactDiagnosticLog == redactedCheck.IsOn) return;
            AppSettings.Instance.RedactDiagnosticLog = redactedCheck.IsOn;
            RefreshLogs();
            try { await AppSettings.Instance.FlushAsync(); }
            catch (Exception) { logStatus.Text = L.Tr("保存失败，请重试"); }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(logBox, L.Tr("运行日志"));
        var debugMode = new ComboBox { MinWidth = 148 };
        foreach (var label in new[] { "关", "仅本次开启", "仅下次开启" }) debugMode.Items.Add(L.Tr(label));
        debugMode.SelectedIndex = log.DebugScheduled ? 2 : log.DebugEnabled ? 1 : 0;
        var retained = new ToggleSwitch { IsOn = log.PersistentMode, OnContent = string.Empty, OffContent = string.Empty };
        var journalWrites = 0;
        var syncingJournal = false;
        async Task ChangeJournalAsync(Func<Task> change)
        {
            if (syncingJournal) return;
            if (journalWrites++ == 0) logStatus.Text = "";
            try { await change(); }
            catch (Exception) { logStatus.Text = L.Tr("保存失败，请重试"); }
            finally
            {
                // AppLog serializes writes. Only reconcile once the last edit has settled.
                if (--journalWrites == 0)
                {
                    syncingJournal = true;
                    try
                    {
                        debugMode.SelectedIndex = log.DebugScheduled ? 2 : log.DebugEnabled ? 1 : 0;
                        retained.IsOn = log.PersistentMode;
                        RefreshLogs();
                    }
                    finally { syncingJournal = false; }
                }
            }
        }
        debugMode.SelectionChanged += async (_, _) =>
            await ChangeJournalAsync(() => log.SetDebugModeAsync(debugMode.SelectedIndex == 1, debugMode.SelectedIndex == 2));
        retained.Toggled += async (_, _) =>
        {
            if (!syncingJournal && retained.IsOn != log.PersistentMode)
                await ChangeJournalAsync(() => log.SetPersistentAsync(retained.IsOn));
        };
        var refreshLog = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C", onClick: RefreshLogs);
        var exportLog = ParkKit.TonalButton(L.Tr("导出诊断日志"), "\uEDE1");
        exportLog.Click += async (_, _) =>
        {
            var report = logBox.Text;
            exportLog.IsEnabled = false;
            try {
                var picker = new FileSavePicker { SuggestedFileName = "hentaipark_log" };
                InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(hostWindow));
                picker.FileTypeChoices.Add(L.Tr("运行日志"), [".txt"]);
                var file = await picker.PickSaveFileAsync();
                if (file is null) return;
                using var transaction = await file.OpenTransactedWriteAsync();
                using var output = transaction.Stream.AsStreamForWrite();
                output.SetLength(0);
                await output.WriteAsync(System.Text.Encoding.UTF8.GetBytes(report));
                await output.FlushAsync();
                await transaction.CommitAsync();
            } catch (Exception) { logStatus.Text = L.Tr("日志导出失败"); }
            finally { exportLog.IsEnabled = true; }
        };

        var copyLogBtn = ParkKit.TonalButton(L.Tr("复制"), "\uE8C8", onClick: () =>
        {
            var dp = new DataPackage();
            dp.SetText(logBox.SelectionLength > 0 ? logBox.SelectedText : logBox.Text);
            Clipboard.SetContent(dp);
        });

        var diagHeader = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        diagHeader.Children.Add(refreshLog);
        diagHeader.Children.Add(exportLog);
        diagHeader.Children.Add(copyLogBtn);

        var licenses = ParkKit.TonalButton(L.Tr("开源许可证"), "\uE8A5");
        licenses.Click += async (_, _) =>
        {
            var assembly = typeof(LibraryAndSettingsViews).Assembly;
            const string prefix = "Park.Licenses.";
            var names = assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
                .OrderBy(name => name == prefix + "LICENSE" ? 0 : 1)
                .ThenBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var choice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var text = new TextBox
            {
                IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = ParkTheme.MonoFont, FontSize = 12,
                Height = Math.Clamp(licenses.XamlRoot.Size.Height * 0.4, 120, 380),
            };
            foreach (var name in names)
            {
                var file = name[prefix.Length..];
                choice.Items.Add(file == "LICENSE" ? "HentaiPark · AGPL-3.0-only" : file);
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(choice, L.Tr("开源许可证"));
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0) return;
                using var stream = assembly.GetManifestResourceStream(names[choice.SelectedIndex]);
                if (stream == null) { text.Text = L.Tr("加载失败"); return; }
                using var reader = new System.IO.StreamReader(stream);
                text.Text = reader.ReadToEnd();
                text.Select(0, 0);
            };
            choice.SelectedIndex = 0;
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(choice);
            content.Children.Add(text);
            var dialog = ParkKit.CreateDialog(licenses.XamlRoot, L.Tr("开源许可证"), content, close: L.Tr("返回"));
            await dialog.ShowAsync();
        };
        body.Children.Add(SettingsCard($"HentaiPark Windows v{PublicContract.AppVersion}+{PublicContract.BuildNumber} · AGPL-3.0-only",
        [
            UpdateControls(hostWindow),
            licenses,
        ]));
        body.Children.Add(SettingsCard(L.Tr("诊断日志"),
        [
            MakeSettingRow(L.Tr("详细调试日志"), debugMode),
            MakeSettingRow(L.Tr("退出后保留日志"), retained),
            MakeSettingRow(L.Tr("隐藏日志中的主机名和系统版本详情"), redactedCheck),
            SettingUnit(diagHeader, logBox, logStatus),
        ]));

        RefreshLogs();
    }

    private sealed class SourceRowParts
    {
        public required SourceRowPanel Root { get; init; }
        public required TextBlock NameText { get; init; }
        public required TextBlock MetaText { get; init; }
        public required Button OpenButton { get; init; }
        public required Button SettingsButton { get; init; }
        public required Button AccountButton { get; init; }
        public required ToggleSwitch Toggle { get; init; }
        public InstalledSourceRecord? Current;
        public bool Binding;
        public MenuFlyout? LazyMenu;

        public void Bind(InstalledSourceRecord s)
        {
            Current = s;
            LazyMenu = null;
            var latencyTag = s.LastLatencyMs is { } ms and < 9000 ? $" · {ms} ms" : string.Empty;
            NameText.Text = $"{s.Manifest.Name} ({L.DomainDisplayName(s.Manifest.Category)})";
            MetaText.Text = $"{s.Key} · v{s.Manifest.Version}{latencyTag}";
            ParkKit.SetTonalButtonLabel(OpenButton, L.Tr(s.Enabled ? "打开" : "站点设置"));
            ParkKit.SetButtonGlyph(OpenButton, s.Enabled ? "\uE76C" : "\uE713");
            SettingsButton.Visibility = s.Enabled ? Visibility.Visible : Visibility.Collapsed;
            AccountButton.Visibility = s.Enabled && SiteAccountDialog.IsSupported(s.Manifest)
                ? Visibility.Visible : Visibility.Collapsed;
            var prefix = s.Manifest.Name + " · ";
            AutomationProperties.SetName(OpenButton, prefix + L.Tr(s.Enabled ? "打开" : "站点设置"));
            AutomationProperties.SetName(SettingsButton, prefix + L.Tr("站点设置"));
            AutomationProperties.SetName(AccountButton, prefix + L.Tr("站点账号"));
            AutomationProperties.SetName(Toggle, prefix + L.Tr("启用"));
            Binding = true;
            try { Toggle.IsOn = s.Enabled; }
            finally { Binding = false; }
        }

        public void Clear()
        {
            Current = null;
            LazyMenu = null;
        }
    }

    private static SourceRowParts CreateSourceRowParts(
        Action<InstalledSourceRecord> onOpenSource,
        TextBlock statusBanner,
        Dictionary<string, bool> savingTargets)
    {
        var c = ParkTheme.Current;
        var g = new SourceRowPanel();
        var nameText = new TextBlock
        {
            FontFamily = ParkTheme.SansFont, FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurface,
        };
        var metaText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontFamily = ParkTheme.MonoFont,
            FontSize = 12,
            Foreground = c.OnSurfaceVariant,
        };
        var meta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { nameText, metaText } };
        g.Children.Add(meta);

        var openBtn = ParkKit.TonalButton(L.Tr("打开"), "\uE76C");
        var settingsBtn = ParkKit.TonalButton(L.Tr("站点设置"), "\uE713");
        var accountBtn = ParkKit.CompactIconButton("\uE77B", L.Tr("站点账号"));
        var actions = new FlowWrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        ParkKit.CompactCommands(g, 600, settingsBtn);
        actions.Children.Add(openBtn);
        actions.Children.Add(settingsBtn);
        actions.Children.Add(accountBtn);
        g.Children.Add(actions);

        var toggle = new ToggleSwitch
        {
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        g.Children.Add(toggle);

        var parts = new SourceRowParts
        {
            Root = g,
            NameText = nameText,
            MetaText = metaText,
            OpenButton = openBtn,
            SettingsButton = settingsBtn,
            AccountButton = accountBtn,
            Toggle = toggle,
        };

        MenuFlyout EnsureMenu(InstalledSourceRecord record)
        {
            if (parts.LazyMenu is null)
            {
                var menu = new MenuFlyout();
                menu.Items.Add(PluginSettings.MenuItem(openBtn, record));
                SiteAccountDialog.Attach(menu, openBtn, record);
                parts.LazyMenu = menu;
            }
            return parts.LazyMenu;
        }

        openBtn.Click += async (_, _) =>
        {
            if (parts.Current is not { } record) return;
            if (record.Enabled) onOpenSource(record);
            else await PluginSettings.ShowAsync(openBtn, record);
        };
        settingsBtn.Click += async (_, _) =>
        {
            if (parts.Current is not { } record) return;
            await PluginSettings.ShowAsync(settingsBtn, record);
        };
        accountBtn.Click += async (_, _) =>
        {
            if (parts.Current is { Enabled: true } record && accountBtn.XamlRoot is { } root)
                await SiteAccountDialog.ShowAsync(root, record);
        };

        g.ContextRequested += (_, args) =>
        {
            if (parts.Current is not { } record) return;
            args.Handled = true;
            var options = new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions();
            if (args.TryGetPosition(g, out var pt)) options.Position = pt;
            EnsureMenu(record).ShowAt(g, options);
        };

        toggle.Toggled += async (_, _) =>
        {
            if (parts.Binding || parts.Current is not { } record) return;
            var desired = toggle.IsOn;
            var alreadySaving = savingTargets.ContainsKey(record.Key);
            savingTargets[record.Key] = desired;
            if (alreadySaving) return;
            try
            {
                while (savingTargets.TryGetValue(record.Key, out var requested))
                {
                    await AppHost.Instance.Sources.SetSourceEnabledAsync(record.Key, requested);
                    if (savingTargets.TryGetValue(record.Key, out var latest) && latest == requested)
                    {
                        savingTargets.Remove(record.Key);
                        break;
                    }
                }
                if (parts.Current == record) parts.Bind(record);
            }
            catch
            {
                savingTargets.Remove(record.Key);
                if (parts.Current == record)
                {
                    parts.Binding = true;
                    try { toggle.IsOn = record.Enabled; }
                    finally { parts.Binding = false; }
                }
                statusBanner.Text = L.Tr("加载失败");
                statusBanner.Visibility = Visibility.Visible;
            }
        };

        return parts;
    }

    private static Panel MakeSettingRow(string label, FrameworkElement control)
    {
        var caption = new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontSize = 14,
            Foreground = ParkTheme.Current.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        if (control is Control && string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            AutomationProperties.SetLabeledBy(control, caption);

        if (control is ToggleSwitch toggle)
        {
            toggle.MinWidth = 0;
            toggle.VerticalAlignment = VerticalAlignment.Center;
            var g = new Grid { ColumnSpacing = 16 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(caption);
            Grid.SetColumn(toggle, 1);
            g.Children.Add(toggle);
            return g;
        }

        var row = new SettingRowPanel
        {
            StackThreshold = control is TextBox ? 530 : 390,
            ColumnSpacing = 16,
            RowSpacing = 8,
            WideControlWidth = control is TextBox ? 340 : double.NaN,
        };
        if (control is TextBox) control.Width = double.NaN;
        row.Children.Add(caption);
        row.Children.Add(control);
        return row;
    }
}
