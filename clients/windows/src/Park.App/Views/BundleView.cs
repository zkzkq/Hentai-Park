using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.App.Shell;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Native.Bindings;

namespace Park.App.Views;

internal static class BundleView
{
    internal static FrameworkElement Create(WorkItem work, ChapterInfo chapter, MainWindow window)
    {
        var page = new Park.App.Controls.WorkspacePage();
        var body = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 0, 36) };
        var result = new ScrollViewer { Content = body };
        var loading = ParkKit.PageLoading();
        var status = new TextBlock { FontFamily = ParkTheme.SansFont, Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => status.Visibility = string.IsNullOrWhiteSpace(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        var preview = new TextBlock { FontFamily = ParkTheme.SansFont, Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        body.Children.Add(preview);
        body.Children.Add(loading);
        body.Children.Add(status);
        bool rendered = false;
        var image = new Image { MaxHeight = 520, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        var textPreview = new TextBlock { FontFamily = ParkTheme.MonoFont, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
        var closeViewer = ParkKit.TonalButton(L.Tr("关闭"), "\uE711");
        var viewerStack = new StackPanel { Spacing = 8, Children = { closeViewer, image, textPreview } };
        var viewerCard = new Border
        {
            Background = ParkTheme.Current.Card,
            BorderBrush = ParkTheme.Current.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Visibility = Visibility.Collapsed,
            Child = viewerStack,
        };
        body.Children.Add(viewerCard);
        var title = ParkKit.SerifHeader(work.Title, 26);
        if (work.Source != "local") DiscoveryTitles.Shared.BindText(title);
        page.SetScrollingBody(title, null, result, maxWidth: 960);
        var key = new ChapterKey(work.Source, work.Id, chapter.Id);
        BundleEntry[] entries = [];
        CancellationTokenSource? active = null;
        void Close()
        {
            active?.Cancel();
            image.Source = null;
            image.Visibility = Visibility.Collapsed;
            textPreview.Text = "";
            textPreview.Visibility = Visibility.Collapsed;
            viewerCard.Visibility = Visibility.Collapsed;
        }
        closeViewer.Click += (_, _) => Close();
        page.Unloaded += (_, _) => Close();
        ProgressStore Store() => ProgressStore.OpenWindowsDatabase(AppPaths.DatabaseFile);
        async Task Open(BundleEntry item)
        {
            Close();
            var current = active = new();
            var token = current.Token;
            var error = L.Tr("离线文件不可用，请检查存储位置后重试");
            status.Text = "";
            try
            {
                if (item.Kind is "audio" or "video")
                {
                    var names = entries.ToDictionary(row => row.Id, row => row.Name);
                    var tracks = entries.Where(row => row.Parent == item.Parent && row.Kind is "audio" or "video")
                        .Select(row => new ChapterInfo(row.Id, row.Name)
                        {
                            Kind = row.Kind,
                            Subtitles = row.Subtitles.Select(id => (id, names.GetValueOrDefault(id, id))).ToArray()
                        }).ToList();
                    var detail = new WorkDetail(work, "", "", [], tracks, item.Id, [], [], [], []);
                    var progress = await AppHost.Instance.Library.GetChapterProgressAsync(work.Source, work.Id, token);
                    if (token.IsCancellationRequested || !page.IsLoaded || window.IsGated) return;
                    MediaPlayerView.Open(window, detail, tracks.First(track => track.Id == item.Id),
                        MediaPlayerView.ResumePosition(progress.GetValueOrDefault(item.Id)), offline: true, bundle: key);
                }
                else
                {
                    var path = await Task.Run(() => { using var store = Store(); return store.BundleFile(key, item.Id).Path; }, token);
                    if (token.IsCancellationRequested || window.IsGated) return;
                    if (item.Kind == "image")
                    {
                        image.Source = new BitmapImage(new Uri(path));
                        image.Visibility = Visibility.Visible;
                        viewerCard.Visibility = Visibility.Visible;
                        viewerCard.StartBringIntoView();
                    }
                    else if (item.Kind is "subtitle" or "script")
                    {
                        textPreview.Text = await File.ReadAllTextAsync(path, token);
                        textPreview.Visibility = Visibility.Visible;
                        viewerCard.Visibility = Visibility.Visible;
                        viewerCard.StartBringIntoView();
                    }
                    else
                    {
                        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(item.Name) };
                        picker.FileTypeChoices.Add(L.Tr("文件"), [Path.GetExtension(path)]);
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, Park.App.Interop.NativeWindowHelper.GetHwnd(window));
                        var target = await picker.PickSaveFileAsync();
                        if (target != null && !token.IsCancellationRequested) File.Copy(path, target.Path, true);
                    }
                }
            }
            catch { if (!token.IsCancellationRequested) status.Text = error; }
        }
        page.Loaded += async (_, _) =>
        {
            if (rendered) return;
            try
            {
                var bundle = await Task.Run(() => { using var store = Store(); return store.OfflineBundle(key); });
                if (!page.IsLoaded) return;
                entries = bundle.Entries;
                rendered = true;
                loading.IsActive = false;
                loading.Visibility = Visibility.Collapsed;
                status.Text = "";
                if (bundle.PreviewOnly)
                {
                    preview.Text = L.Tr("受限内容，仅展示原站公开预览");
                    preview.Visibility = Visibility.Visible;
                }
                var seen = new HashSet<string>();
                static string GlyphFor(string kind) => kind switch
                {
                    "audio" => "\uE7F6",
                    "video" => "\uE714",
                    "image" => "\uEB9F",
                    "subtitle" or "script" => "\uE8A5",
                    _ => "\uE8B7",
                };
                void Entry(BundleEntry item)
                {
                    seen.Add(item.Id);
                    if (item.Kind == "directory") body.Children.Add(ParkKit.SerifHeader(item.Name, 18));
                    else body.Children.Add(ParkKit.TonalButton(item.Name, GlyphFor(item.Kind), onClick: async () => await Open(item)));
                }
                foreach (var block in bundle.Blocks)
                {
                    if (!string.IsNullOrEmpty(block.Text))
                    {
                        var paragraph = new TextBlock { Text = block.Text, FontFamily = ParkTheme.SansFont, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                        if (work.Source != "local") DiscoveryTitles.Shared.BindText(paragraph);
                        body.Children.Add(paragraph);
                    }
                    if (block.Asset != null && bundle.Entries.FirstOrDefault(e => e.Id == block.Asset) is { } asset) Entry(asset);
                }
                foreach (var item in bundle.Entries.Where(i => !seen.Contains(i.Id))) Entry(item);
            }
            catch
            {
                loading.IsActive = false;
                loading.Visibility = Visibility.Collapsed;
                status.Text = L.Tr("离线文件不可用，请检查存储位置后重试");
            }
        };
        return page;
    }
}
