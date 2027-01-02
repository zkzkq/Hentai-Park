using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Library;
using StorageFile = Windows.Storage.StorageFile;
using Windows.System;

namespace Park.App.Views;

internal static class ComicExportControls
{
    internal static Button Menu(DownloadTaskItem task, DownloadCoordinator manager, TextBlock message)
    {
        var button = ParkKit.TonalButton(L.Tr("导出"), "\uEDE1");
        var menu = new MenuFlyout();
        foreach (var pdf in new[] { false, true })
        {
            var item = new MenuFlyoutItem { Text = L.Tr(pdf ? "导出为 PDF" : "导出为 CBZ") };
            item.Click += async (_, _) =>
            {
                try
                {
                    int? pages = null;
                    if (pdf)
                    {
                        var options = new ComboBox { Header = L.Tr("每个 PDF 的页数上限"), HorizontalAlignment = HorizontalAlignment.Stretch };
                        foreach (var value in new[] { 100, 300, 1000, 0 })
                            options.Items.Add(new ComboBoxItem { Tag = value, Content = value == 0 ? L.Tr("不限") :
                                L.Tr("{value0} 页").Replace("{value0}", value.ToString()) });
                        options.SelectedItem = options.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                            Equals(i.Tag, AppSettings.Instance.PdfPagesPerFile)) ?? options.Items[1];
                        var confirm = ParkKit.CreateDialog(button.XamlRoot, L.Tr("导出 PDF"), options,
                            primary: L.Tr("导出"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                        pages = (int)((ComboBoxItem)options.SelectedItem).Tag;
                    }
                    message.Text = L.Tr("已在后台导出，可在“导出文件”中查看");
                    await manager.ExportComicAsync(task, pages);
                }
                catch (Exception error) { message.Text = L.Tr(DownloadCoordinator.ComicExportError(error)); }
            };
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        return button;
    }

    internal static Button Shelf(DownloadCoordinator manager, MainWindow window)
    {
        var button = ParkKit.TonalButton(L.Tr("导出文件"), "\uEDE1");
        button.Click += async (_, _) =>
        {
            var errorBanner = new TextBlock
            {
                FontFamily = ParkTheme.SansFont,
                Foreground = ParkTheme.Current.Error,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };
            errorBanner.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
                errorBanner.Visibility = string.IsNullOrWhiteSpace(errorBanner.Text) ? Visibility.Collapsed : Visibility.Visible);
            var rows = new StackPanel { Spacing = 8 };
            var container = new StackPanel { Spacing = 10, Children = { errorBanner, rows } };
            void Refresh()
            {
                rows.Children.Clear();
                errorBanner.Text = "";
                foreach (var job in manager.ExportJobs())
                {
                    var state = job.FileCount switch
                    {
                        null => L.Tr("正在导出…"),
                        < 0 => L.Tr(job.ErrorKey ?? "导出失败，请重试"),
                        _ => L.Tr("已导出 {value0} 个文件").Replace("{value0}", job.FileCount.ToString())
                    };
                    var jobRow = new Grid { ColumnSpacing = 8 };
                    jobRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    jobRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    jobRow.Children.Add(new TextBlock
                    {
                        Text = job.Title + (job.Pdf ? " · PDF · " : " · CBZ · ") + state,
                        FontFamily = ParkTheme.SansFont,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    if (job.FileCount.HasValue)
                    {
                        var removeJob = ParkKit.TonalButton(L.Tr("移除记录"), onClick: () => manager.RemoveExport(job.Id));
                        Grid.SetColumn(removeJob, 1);
                        jobRow.Children.Add(removeJob);
                    }
                    rows.Children.Add(jobRow);
                }
                try
                {
                    var files = DownloadCoordinator.ExportedFiles();
                    var names = files.ToLookup(file => file.Name, StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        var line = new Grid { ColumnSpacing = 8 };
                        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var link = new HyperlinkButton
                        {
                            Padding = new Thickness(0),
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Content = new TextBlock
                            {
                                Text = file.Name,
                                FontFamily = ParkTheme.SansFont,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                                MaxLines = 1,
                            },
                        };
                        ToolTipService.SetToolTip(link, file.FullName);
                        link.Click += async (_, _) =>
                        {
                            try { if (await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(file.FullName))) return; }
                            catch (Exception) { }
                            errorBanner.Text = L.Tr("离线文件不可用，请检查存储位置后重试");
                        };
                        line.Children.Add(link);
                        var share = ParkKit.TonalButton(L.Tr("分享"), "\uE72D");
                        share.VerticalAlignment = VerticalAlignment.Center;
                        share.Click += async (_, _) =>
                        {
                            try { await window.ShareFileAsync(file.FullName); }
                            catch { errorBanner.Text = L.Tr("操作失败，请重试"); }
                        };
                        Grid.SetColumn(share, 1);
                        line.Children.Add(share);
                        var remove = ParkKit.DangerButton(L.Tr("删除"), glyph: "\uE74D");
                        remove.VerticalAlignment = VerticalAlignment.Center;
                        var prompt = new StackPanel { Spacing = 8, MaxWidth = 320 };
                        prompt.Children.Add(new TextBlock { Text = L.Tr("删除导出文件？"), FontFamily = ParkTheme.SansFont, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                        prompt.Children.Add(new TextBlock { Text = names[file.Name].Count() > 1 ? file.FullName : file.Name, FontFamily = ParkTheme.SansFont, TextWrapping = TextWrapping.Wrap });
                        var confirm = new Flyout { Content = prompt };
                        var confirmRow = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Children =
                            {
                                ParkKit.TonalButton(L.Tr("取消"), onClick: () => confirm.Hide()),
                                ParkKit.DangerButton(L.Tr("删除"), () =>
                                {
                                    confirm.Hide();
                                    try { manager.RemoveExportedFile(file); }
                                    catch (Exception) { errorBanner.Text = L.Tr("操作失败，请重试"); }
                                }),
                            },
                        };
                        prompt.Children.Add(confirmRow);
                        remove.Flyout = confirm;
                        Grid.SetColumn(remove, 2);
                        line.Children.Add(remove);
                        rows.Children.Add(line);
                        if (names[file.Name].Count() > 1)
                            rows.Children.Add(new TextBlock { Text = file.DirectoryName, FontFamily = ParkTheme.MonoFont, FontSize = 11.5, Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap });
                    }
                    if (rows.Children.Count == 0) rows.Children.Add(new TextBlock { Text = L.Tr("还没有导出文件"), FontFamily = ParkTheme.SansFont, Foreground = ParkTheme.Current.OnSurfaceVariant });
                }
                catch (Exception reason) when (reason is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    errorBanner.Text = L.Tr("加载失败");
                }
            }
            void Changed() => rows.DispatcherQueue.TryEnqueue(Refresh);
            manager.ExportsChanged += Changed;
            try
            {
                Refresh();
                await ParkKit.CreateDialog(button.XamlRoot, L.Tr("导出文件"),
                    new ScrollViewer { MaxHeight = 460, Content = container }, close: L.Tr("完成")).ShowAsync();
            }
            finally { manager.ExportsChanged -= Changed; }
        };
        return button;
    }
}
