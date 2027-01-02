using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Library;

namespace Park.App.Views;

internal static class StorageSettings
{
    internal static FrameworkElement Create()
    {
        var host = AppHost.Instance;
        var panel = new StackPanel { Spacing = 8 };
        var actions = new List<UIElement>();
        var controls = new ContentControl { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 12.5, Foreground = ParkTheme.Current.OnSurfaceVariant, Visibility = Visibility.Collapsed };
        feedback.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            feedback.Visibility = string.IsNullOrEmpty(feedback.Text) ? Visibility.Collapsed : Visibility.Visible);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);

        async Task<ulong> EstimateAsync(bool home)
        {
            var bytes = await host.Database.StorageCacheBytesAsync(AppPaths.CacheDir, home);
            if (!home) bytes += (ulong)await host.Images.CacheBytesAsync();
            return bytes;
        }

        void Add(string title, string actionLabel, Func<Task<string?>> operation)
        {
            var button = ParkKit.TonalButton(actionLabel, "\uE74D");
            AutomationProperties.SetName(button, L.Tr(title));
            button.Click += async (_, _) =>
            {
                if (!controls.IsEnabled) return;
                var focus = button.FocusState;
                bool restoreFocus = false;
                controls.IsEnabled = false;
                feedback.Text = L.Tr("计算中…");
                try
                {
                    var result = await operation();
                    restoreFocus = result == null;
                    feedback.Text = result ?? "";
                }
                catch
                {
                    restoreFocus = true;
                    feedback.Text = L.Tr("未完成：{items}").Replace("{items}", L.Tr(title));
                }
                finally
                {
                    controls.IsEnabled = true;
                    if (button.IsLoaded && restoreFocus)
                        button.Focus(focus == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
                }
            };
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = L.Tr(title),
                FontFamily = ParkTheme.SansFont,
                FontSize = 14,
                Foreground = ParkTheme.Current.OnSurface,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
            actions.Add(row);
        }
        foreach (var (label, home) in new[] { ("主页数据缓存", true), ("图片与订阅媒体缓存", false) })
        {
            Add(label, L.Tr("清除"), async () =>
            {
                var bytes = await EstimateAsync(home);
                if (!panel.IsLoaded) return null;
                var size = bytes < 1024 ? $"{bytes} B" : bytes < 1048576
                    ? $"{bytes / 1024d:N1} KiB" : $"{bytes / 1048576d:N1} MiB";
                var preview = L.Tr("预计可释放 {size}").Replace("{size}", size);
                if (bytes == 0) return L.Tr(label) + " · " + preview;
                feedback.Text = "";
                var confirm = ParkKit.CreateDialog(panel.XamlRoot, L.Tr("清除") + " · " + L.Tr(label),
                    new TextBlock { Text = preview, TextWrapping = TextWrapping.Wrap },
                    primary: L.Tr("清除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                if (await confirm.ShowAsync() != ContentDialogResult.Primary || !panel.IsLoaded) return null;
                if (await EstimateAsync(home) != bytes) return L.Tr("缓存大小已变化，请重新确认。");
                if (!panel.IsLoaded) return null;
                await host.Database.ClearStorageCacheAsync(AppPaths.CacheDir, home);
                if (home) DiscoveryFeed.InvalidateAll();
                else await host.Images.ClearCacheAsync();
                return L.Tr("缓存已清除");
            });
        }
        Add("删除已读章节的下载文件", L.Tr("删除"), async () =>
        {
            var accepted = await host.Downloads.ReadDownloadsAsync(host.Library);
            if (accepted.Count == 0) return L.Tr("已读章节没有可删除的下载文件");
            if (!panel.IsLoaded) return null;
            feedback.Text = "";
            var dialog = ParkKit.CreateDialog(panel.XamlRoot, L.Tr("删除已读章节的下载文件"),
                new TextBlock { Text = L.Tr("只删除已读漫画章节的下载文件。再次离线阅读需重新下载。本地导入的作品不受影响。"), TextWrapping = TextWrapping.Wrap },
                primary: L.Tr("删除 {value0} 个章节的下载文件").Replace("{value0}", DownloadCoordinator.ChapterCount(accepted).ToString()),
                close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !panel.IsLoaded) return null;
            var count = await host.Downloads.DeleteReadChaptersAsync(host.Library, confirmed: accepted);
            var result = L.Tr("已删除 {value0} 个章节的下载文件").Replace("{value0}", count.ToString());
            return count == DownloadCoordinator.ChapterCount(accepted)
                ? result : result + " · " + L.Tr("选择已变化，请重新确认。");
        });
        Add("清除站点 Cookie", L.Tr("清除"), async () =>
        {
            feedback.Text = "";
            var sites = new ComboBox { Header = L.Tr("站点"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var site in host.Sources.AllSources)
                sites.Items.Add(new ComboBoxItem { Tag = site.Key, Content = site.Manifest.Name });
            if (sites.Items.Count == 0) return L.Tr("没有可用站点，请先启用或添加。");
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock { Text = L.Tr("清除后可能需要重新登录或再次通过站点验证。"), TextWrapping = TextWrapping.Wrap });
            content.Children.Add(sites);
            var dialog = ParkKit.CreateDialog(panel.XamlRoot, L.Tr("清除哪个站点的 Cookie？"), content,
                primary: L.Tr("清除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
            dialog.IsPrimaryButtonEnabled = false;
            sites.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = sites.SelectedItem != null;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !panel.IsLoaded || sites.SelectedItem is not ComboBoxItem selected) return null;
            await host.Cookies.ClearAsync((string)selected.Tag);
            DiscoveryFeed.InvalidateSource((string)selected.Tag);
            return L.Tr("已清除 {value0} 的 Cookie").Replace("{value0}", selected.Content.ToString());
        });
        var card = LibraryAndSettingsViews.SettingsCard(L.Tr("存储空间"), actions);
        panel.Children.Add(card);
        panel.Children.Add(feedback);
        controls.Tag = card.Tag;
        return controls;
    }
}
