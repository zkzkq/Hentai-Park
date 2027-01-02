using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Park.App.Views;

internal static class FolderShelf
{
    private sealed record Reference(string Path, Dictionary<string, string> Positions);
    private static readonly string Data = Path.Combine(AppPaths.DataRoot, "readonly-folders.json");
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".avif" };

    internal static Button Entry(MainWindow window)
    {
        var entry = ParkKit.TonalButton(L.Tr("只读文件夹"), "\uE8B7", onClick: () =>
            window.NavigatePrimary(() => CreateFolderPage(window)));
        return entry;
    }

    private static async Task<List<Reference>> LoadRootsAsync(bool privateMode)
    {
        if (privateMode || !File.Exists(Data)) return [];
        return JsonSerializer.Deserialize<List<Reference>>(await File.ReadAllTextAsync(Data)) ?? [];
    }

    private static async Task SaveRootsAsync(List<Reference> roots, AppSettings.PlaybackHistoryScope history)
    {
        if (!AppSettings.Instance.MaySavePlayback(history)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Data)!);
        var temp = Data + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(roots));
            AppSettings.Instance.CommitPlaybackIfAllowed(history, () => File.Move(temp, Data, true));
        }
        finally { File.Delete(temp); }
    }

    private static FrameworkElement CreateFolderPage(MainWindow owner)
    {
        var page = new WorkspacePage();
        var c = ParkTheme.Current;
        var history = AppSettings.Instance.BeginPlaybackHistory();
        var initialized = false;
        var roots = new List<Reference>();
        Reference? activeRoot = null;

        var titleText = ParkKit.SerifHeader(L.Tr("只读文件夹"), 26);
        var addBtn = ParkKit.PrimaryButton(L.Tr("添加文件夹"), "\uE8F4");
        var upBtn = ParkKit.TonalButton(L.Tr("返回"), "\uE72B");
        var refreshBtn = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        upBtn.Visibility = refreshBtn.Visibility = Visibility.Collapsed;
        var headerTools = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, Children = { upBtn, refreshBtn, addBtn } };

        var status = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            Foreground = c.OnSurfaceVariant,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        var body = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 0, 36) };
        var contentHost = new StackPanel { Spacing = 10 };
        body.Children.Add(status);
        body.Children.Add(contentHost);
        page.SetScrollingBody(titleText, headerTools, new ScrollViewer { Content = body }, maxWidth: 1080);

        async Task RenderAsync()
        {
            contentHost.Children.Clear();
            status.Text = "";
            upBtn.Visibility = refreshBtn.Visibility = activeRoot is not null ? Visibility.Visible : Visibility.Collapsed;
            addBtn.Visibility = activeRoot is null ? Visibility.Visible : Visibility.Collapsed;
            titleText.Text = activeRoot?.Path ?? L.Tr("只读文件夹");

            if (activeRoot is null)
            {
                contentHost.Children.Add(new TextBlock
                {
                    Text = L.Tr("选择漫画所在的父文件夹，每个子文件夹为一本漫画。"),
                    FontFamily = ParkTheme.SansFont,
                    Foreground = c.OnSurfaceVariant,
                    TextWrapping = TextWrapping.Wrap,
                });
                if (roots.Count == 0)
                {
                    contentHost.Children.Add(ParkKit.EmptyState("\uE8B7", L.Tr("只读文件夹"),
                        L.Tr("选择漫画所在的父文件夹，每个子文件夹为一本漫画。")));
                    return;
                }
                var rows = new List<UIElement>(roots.Count);
                foreach (var root in roots.ToArray())
                {
                    var row = new Grid { ColumnSpacing = 12 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var openBtn = new Button
                    {
                        Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        Padding = new Thickness(4, 4, 4, 4),
                        Content = new TextBlock
                        {
                            Text = root.Path,
                            FontFamily = ParkTheme.SansFont,
                            FontSize = 14,
                            Foreground = c.OnSurface,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    };
                    openBtn.Click += async (_, _) => { activeRoot = root; await RenderAsync(); };
                    row.Children.Add(openBtn);
                    var removeBtn = ParkKit.DangerButton(L.Tr("移除"), async () =>
                    {
                        if (page.XamlRoot is not { } xaml) return;
                        var confirm = ParkKit.CreateDialog(xaml,
                            L.Tr("移除文件夹引用和阅读进度？原文件会保留。"),
                            root.Path, primary: L.Tr("移除"), close: L.Tr("取消"));
                        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                        roots.Remove(root);
                        try { await SaveRootsAsync(roots, history); }
                        catch { status.Text = L.Tr("操作失败，请重试"); }
                        await RenderAsync();
                    }, "\uE74D");
                    removeBtn.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(removeBtn, 1);
                    row.Children.Add(removeBtn);
                    rows.Add(row);
                }
                contentHost.Children.Add(ParkKit.RowGroupCard(null, rows));
                return;
            }

            var currentRoot = activeRoot;
            try
            {
                var dirs = await Task.Run(() =>
                {
                    if ((File.GetAttributes(currentRoot.Path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                    var opts = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
                    return Directory.EnumerateDirectories(currentRoot.Path, "*", opts)
                        .OrderBy(f => f, StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreCase))
                        .ToArray();
                });
                if (!page.IsLoaded || activeRoot != currentRoot) return;
                if (dirs.Length == 0)
                {
                    contentHost.Children.Add(ParkKit.EmptyState("\uE8B7", L.Tr("没有找到")));
                    return;
                }
                var grid = new FluidCardGridPanel { HorizontalSpacing = 12, VerticalSpacing = 12 };
                foreach (var dir in dirs)
                {
                    var bookName = Path.GetFileName(dir);
                    var face = new Grid { ColumnSpacing = 10 };
                    face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    face.ColumnDefinitions.Add(new ColumnDefinition());
                    face.Children.Add(new FontIcon { Glyph = "\uE736", FontSize = 18, Foreground = ParkTheme.Current.Primary });
                    var title = new TextBlock { Text = bookName, TextWrapping = TextWrapping.Wrap,
                        MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(title, 1);
                    face.Children.Add(title);
                    var card = new Button { Content = face, Style = ParkTheme.SharedStyle("ParkListRowButtonStyle"),
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        MinHeight = 60, Padding = new Thickness(12) };
                    ToolTipService.SetToolTip(card, bookName);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, bookName);
                    card.Click += (_, _) => owner.NavigatePrimary(() => CreateReaderPage(owner, roots, currentRoot, bookName, history), true, page);
                    grid.Children.Add(card);
                }
                contentHost.Children.Add(grid);
            }
            catch
            {
                status.Text = L.Tr("请重新选择文件夹以授予读取权限");
            }
        }

        addBtn.Click += async (_, _) =>
        {
            var picker = new FolderPicker();
            InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(owner));
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder == null || string.IsNullOrEmpty(folder.Path)) return;
            var existing = roots.FirstOrDefault(r => StringComparer.OrdinalIgnoreCase.Equals(r.Path, folder.Path));
            if (existing is null)
            {
                existing = new Reference(folder.Path, new());
                roots.Add(existing);
                try { await SaveRootsAsync(roots, history); }
                catch { status.Text = L.Tr("操作失败，请重试"); }
            }
            activeRoot = existing;
            await RenderAsync();
        };
        upBtn.Click += async (_, _) => { activeRoot = null; await RenderAsync(); };
        refreshBtn.Click += async (_, _) => await RenderAsync();
        page.Loaded += async (_, _) =>
        {
            // A retained reader and the shelf share the same root objects and positions.
            if (!initialized)
            {
                try { roots = await LoadRootsAsync(!history.Enabled); initialized = true; }
                catch { status.Text = L.Tr("加载失败"); return; }
            }
            await RenderAsync();
        };
        return page;
    }

    private static FrameworkElement CreateReaderPage(MainWindow owner, List<Reference> roots, Reference root, string bookName, AppSettings.PlaybackHistoryScope history)
    {
        var surface = new ReaderSurface { IsTabStop = true, Background = ParkTheme.Current.Surface };
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var prefs = AppSettings.Instance;
        var rtl = prefs.ReaderMode == ReaderPageMode.RightToLeft;
        var backBtn = ParkKit.TonalButton(L.Tr("返回"), "\uE72B", onClick: () => owner.GoBack());
        var titleBlock = new TextBlock
        {
            Text = bookName,
            FontFamily = ParkTheme.SansFont,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ParkTheme.Current.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        var prev = ParkKit.TonalButton(L.Tr("上一页"), "\uE76B");
        var pageText = new TextBlock
        {
            FontFamily = ParkTheme.MonoFont,
            FontSize = 13,
            Foreground = ParkTheme.Current.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var next = ParkKit.TonalButton(L.Tr("下一页"), "\uE76C");
        var dual = new CheckBox { Content = L.Tr("双页显示"), MinWidth = 0, IsChecked = prefs.ReaderDual == "always" };
        var split = new CheckBox { Content = L.Tr("将宽图拆成左右两页"), MinWidth = 0, IsChecked = prefs.ReaderSplitWide };
        var gray = new CheckBox { Content = L.Tr("灰度"), MinWidth = 0, IsChecked = prefs.ReaderGrayscale };
        var invert = new CheckBox { Content = L.Tr("反色"), MinWidth = 0, IsChecked = prefs.ReaderInvert };
        var windowBtn = ParkKit.TonalButton(L.Tr("窗口内全屏"), "\uE922");
        var fullBtn = ParkKit.TonalButton(L.Tr("全屏"), "\uE740");
        surface.RefreshLabels = surface.BindDisplayModes(owner, windowBtn, fullBtn);

        var chromeBar = new Border
        {
            Background = ParkKit.AcrylicSurfaceBrush(),
            BorderBrush = ParkTheme.Current.OutlineVariant,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 10, 16, 10),
            Child = new FlowWrapPanel
            {
                HorizontalSpacing = 10,
                VerticalSpacing = 8,
                Children = { backBtn, titleBlock, prev, pageText, next, dual, split, gray, invert, surface.FullScreenTranslation(owner), windowBtn, fullBtn },
            },
        };
        surface.Children.Add(chromeBar);

        var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        var second = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        var spread = new Grid { Padding = new Thickness(12), ColumnSpacing = 4 };
        spread.ColumnDefinitions.Add(new ColumnDefinition());
        spread.ColumnDefinitions.Add(new ColumnDefinition());
        spread.Children.Add(image);
        spread.Children.Add(second);
        Grid.SetRow(spread, 1);
        surface.Children.Add(spread);

        string[] files = [];
        var wide = new HashSet<int>();
        var index = 0;
        var half = false;
        var reading = false;
        var followWindow = prefs.ReaderDual == "landscape";
        bool Landscape() => surface.ActualWidth > surface.ActualHeight;
        int Stride(int i) => dual.IsChecked == true ? ComicSpreads.Width(i, files.Length, prefs.ReaderCoverSingle, wide.Contains) : 1;
        bool Split() => dual.IsChecked != true && split.IsChecked == true && wide.Contains(index);

        async Task Decode(int n, Image target)
        {
            if ((File.GetAttributes(files[n]) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            using var stream = File.OpenRead(files[n]);
            using var random = stream.AsRandomAccessStream();
            target.Source = await ComicPageColors.DecodeAsync(random, gray.IsChecked == true, invert.IsChecked == true,
                prefs.ReaderCrop, CancellationToken.None, dual.IsChecked != true && split.IsChecked == true ? rtl != half : null,
                isWide => { if (isWide) wide.Add(n); });
        }

        async Task Read(int n, bool lastHalf = false)
        {
            if (reading || n < 0 || n >= files.Length) return;
            reading = true;
            half = lastHalf;
            prev.IsEnabled = next.IsEnabled = false;
            dual.IsEnabled = split.IsEnabled = gray.IsEnabled = invert.IsEnabled = false;
            image.Source = second.Source = null;
            index = n;
            try
            {
                await Decode(n, image);
                if (!surface.IsLoaded) return;
                if (Stride(n) == 2 && n + 1 < files.Length) await Decode(n + 1, second);
                if (!surface.IsLoaded) return;
                var pair = Stride(n) == 2 && n + 1 < files.Length;
                second.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
                Grid.SetColumnSpan(image, pair ? 1 : 2);
                Grid.SetColumn(image, rtl && pair ? 1 : 0);
                Grid.SetColumn(second, rtl ? 0 : 1);
                if (!Split()) half = false;
                pageText.Text = $"{index + 1} / {files.Length}";
                if (prefs.MaySavePlayback(history))
                {
                    root.Positions[bookName] = Path.GetFileName(files[index]);
                    await SaveRootsAsync(roots, history);
                }
            }
            catch { pageText.Text = L.Tr("加载失败"); }
            finally
            {
                reading = false;
                dual.IsEnabled = gray.IsEnabled = invert.IsEnabled = true;
                split.IsEnabled = dual.IsChecked != true;
                prev.IsEnabled = index > 0 || half;
                next.IsEnabled = index + Stride(index) < files.Length || Split() && !half;
                if (surface.IsLoaded && followWindow && dual.IsChecked != Landscape())
                    surface.DispatcherQueue.TryEnqueue(UpdateLayoutMode);
            }
        }

        async Task StepPrev()
        {
            if (Split() && half) await Read(index);
            else await Read(ComicSpreads.Start(index - 1, Stride), true);
        }
        async Task StepNext()
        {
            if (Split() && !half) await Read(index, true);
            else await Read(index + Stride(index));
        }

        async void UpdateLayoutMode()
        {
            if (!surface.IsLoaded || !followWindow || reading || dual.IsChecked == Landscape()) return;
            dual.IsChecked = Landscape();
            if (files.Length > 0) await Read(ComicSpreads.Start(index, Stride));
        }
        surface.SizeChanged += (_, _) => UpdateLayoutMode();
        dual.Click += (_, _) => followWindow = false;
        prev.Click += async (_, _) => await StepPrev();
        next.Click += async (_, _) => await StepNext();
        foreach (var option in new[] { dual, split, gray, invert })
            option.Click += async (_, _) => await Read(ComicSpreads.Start(index, Stride));

        surface.KeyDown += async (_, e) =>
        {
            if (!ReaderSurface.AcceptsShortcut(owner, e)) return;
            if (e.Key is VirtualKey.Left or VirtualKey.A or VirtualKey.PageUp)
            {
                e.Handled = true;
                await (rtl ? StepNext() : StepPrev());
            }
            else if (e.Key is VirtualKey.Right or VirtualKey.D or VirtualKey.Space or VirtualKey.PageDown)
            {
                e.Handled = true;
                await (rtl ? StepPrev() : StepNext());
            }
        };

        surface.Loaded += async (_, _) =>
        {
            try
            {
                var path = Path.Combine(root.Path, bookName);
                files = await Task.Run(() =>
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                    var opts = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
                    return Directory.EnumerateFiles(path, "*", opts)
                        .Where(f => Images.Contains(Path.GetExtension(f)))
                        .OrderBy(f => f, StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreCase))
                        .ToArray();
                });
                if (!surface.IsLoaded) return;
                if (files.Length == 0) { pageText.Text = L.Tr("没有找到"); return; }
                if (followWindow) dual.IsChecked = Landscape();
                index = Math.Max(0, Array.FindIndex(files, f => Path.GetFileName(f) == root.Positions.GetValueOrDefault(bookName)));
                await Read(ComicSpreads.Start(index, Stride));
            }
            catch { pageText.Text = L.Tr("请重新选择文件夹以授予读取权限"); }
        };
        return surface;
    }
}
