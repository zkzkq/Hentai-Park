using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;

namespace Park.App.Views;

internal static class VerticalPlayback
{
    internal static ReaderSurface Prompt(Func<FrameworkElement> create)
    {
        var host = new ReaderSurface();
        var panel = new StackPanel { MaxWidth = 440, Spacing = 16, Margin = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(WorkDetailSection.Heading(L.Tr("竖屏播放模式")));
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.Tr("标准模式保留原有布局，沉浸模式以画面为主，操作靠右。稍后可在设置中更改。") });
        void Select(string mode)
        {
            AppSettings.Instance.VerticalPlaybackMode = mode;
            host.Children.Clear();
            host.Children.Add(create());
        }
        panel.Children.Add(ParkKit.TonalButton(L.Tr("标准模式"), onClick: () => Select("standard")));
        panel.Children.Add(ParkKit.TonalButton(L.Tr("沉浸模式"), onClick: () => Select("immersive")));
        host.Children.Add(new ScrollViewer { Content = panel, VerticalAlignment = VerticalAlignment.Center });
        return host;
    }

    internal static Grid Layer(MainWindow window, WorkDetail detail, string episodeTitle, bool offline,
        SourceManifest? source, bool drama, IReadOnlyList<ChapterInfo> episodes, int selected,
        Func<int, Task> play, bool auto, Action<bool> setAuto)
    {
        var item = detail.Item;
        var layer = new Grid { Padding = new Thickness(14) };
        var menu = new MenuFlyout();
        void Entry(string label, Action action)
        {
            var row = new MenuFlyoutItem { Text = L.Tr(label) };
            row.Click += (_, _) => action();
            menu.Items.Add(row);
        }
        if (!offline && source?.Capabilities.Videos == true && detail.EffectiveChapters.Count > 0)
            Entry("下载", async () => await ChapterDirectory.ChooseAsync(window, detail, true, false, () => Task.CompletedTask));
        if (drama && !offline) Entry("作品详情", () => window.OpenWork(item));
        FrameworkElement commands;
        if (menu.Items.Count == 0)
            commands = ParkKit.TonalToggleButton(L.Tr("自动连播"), isChecked: auto, onChanged: setAuto);
        else
        {
            var advance = new ToggleMenuFlyoutItem { Text = L.Tr("自动连播"), IsChecked = auto };
            advance.Click += (_, _) => setAuto(advance.IsChecked);
            menu.Items.Add(advance);
            commands = ParkKit.DropDownButton(L.Tr("更多"), menu, "\uE712");
        }
        commands.HorizontalAlignment = HorizontalAlignment.Right;
        commands.VerticalAlignment = VerticalAlignment.Top;
        layer.Children.Add(commands);

        var rail = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
        layer.Children.Add(rail);
        var favorite = ParkKit.TonalButton(L.Tr("收藏"), "\uE734");
        async Task Refresh()
        {
            var saved = await AppHost.Instance.Library.IsFavoriteAsync(item.Source, item.Id);
            if (!favorite.IsLoaded) return;
            ParkKit.SetTonalButtonSelection(favorite, saved, saved ? "\uE735" : "\uE734");
            ParkKit.SetTonalButtonLabel(favorite, L.Tr(saved ? "已收藏" : "收藏"));
        }
        void Error() => window.ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error);
        favorite.Loaded += async (_, _) => { try { await Refresh(); } catch { if (favorite.IsLoaded) Error(); } };
        favorite.Click += async (_, _) =>
        {
            favorite.IsEnabled = false;
            try { await FavoriteCommand.ToggleAsync(favorite, item, window.CreateCallbacks()); await Refresh(); }
            catch { if (favorite.IsLoaded) Error(); }
            finally { favorite.IsEnabled = true; }
        };
        rail.Children.Add(favorite);
        if (!offline && source?.Capabilities.Comments == true && item.RawJson["commentsAvailable"]?.ToString() != "false")
            rail.Children.Add(ParkKit.TonalButton(L.Tr("评论"), "\uE90A", onClick: async () =>
            {
                var body = new Grid();
                var section = WorkDetailSection.Create(detail, source, true, window.CreateCallbacks(),
                    (page, token) => SiteReview.ShowAsync(body, window, page, token),
                    (_, label) => new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, DiscoveryTitles.Shared);
                body.Children.Add(new ScrollViewer { Content = section, MaxHeight = Math.Max(160, layer.ActualHeight * .55) });
                await ParkKit.CreateDialog(layer.XamlRoot, L.Tr("评论"), body, close: L.Tr("关闭")).ShowAsync();
            }));

        var info = new StackPanel { Spacing = 6, Padding = new Thickness(10),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(144, 0, 0, 0)) };
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        info.Children.Add(new TextBlock { Text = drama ? $"{item.Title} · {episodeTitle}" : item.Title,
            FontSize = 17, TextWrapping = TextWrapping.Wrap, Foreground = white });
        var text = string.IsNullOrWhiteSpace(detail.Description) ? item.Subtitle : detail.Description;
        if (!string.IsNullOrWhiteSpace(text) && text != item.Title)
            info.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = white });
        var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 110, 108), Spacing = 6 };
        var scroll = new ScrollViewer { Content = info, MaxHeight = 112 };
        caption.Children.Add(scroll);
        if (drama && episodes.Count > 0)
        {
            var list = new ListView { ItemsSource = episodes, SelectedIndex = selected, DisplayMemberPath = nameof(ChapterInfo.Title),
                MaxHeight = 320, MaxWidth = 420, IsItemClickEnabled = true };
            var flyout = new Flyout { Content = list };
            flyout.Opened += (_, _) => { if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem); };
            list.ItemClick += async (_, args) =>
            {
                flyout.Hide();
                if (args.ClickedItem is ChapterInfo chapter) await play(list.Items.IndexOf(chapter));
            };
            var choose = ParkKit.TonalButton(L.Tr("选集") + $"  {selected+1}/{episodes.Count}", "\uE8FD");
            choose.Flyout = flyout;
            caption.Children.Add(choose);
        }
        layer.Children.Add(caption);
        layer.SizeChanged += (_, _) => scroll.MaxHeight = Math.Clamp(layer.ActualHeight * .18, 42, 150);
        return layer;
    }
}
