using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Runtime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Park.App.Views;

internal static class DetailThumbnails
{
    internal static FrameworkElement Create(WorkDetail detail, SourceManifest? site, Action<int> open, ReviewSitePage review)
    {
        var previews = detail.Thumbnails.ToList();
        var indices = previews.Where(p => p.Index.HasValue).Select(p => p.Index!.Value).ToHashSet();
        var tiles = previews.Where(p => p.Index is null).Select(p => (p.Url, p.X, p.Y)).ToHashSet();
        var remote = detail.HasThumbnailPages && (detail.ThumbnailTotal is null || detail.ThumbnailTotal > previews.Count);
        var page = 0;
        CancellationTokenSource? pending = null;
        var section = new StackPanel { Spacing = 8 };
        var settings = AppSettings.Instance;
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = ParkKit.SerifHeader(L.Tr("页面预览"), 18);
        heading.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(heading);
        var columns = new ComboBox { ItemsSource = Enumerable.Range(2, 7).ToArray(), SelectedItem = settings.PreviewColumns, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(columns, L.Tr("详情页每行预览图数"));
        ToolTipService.SetToolTip(columns, L.Tr("详情页每行预览图数"));
        var columnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = L.Tr("详情页每行预览图数"), FontSize = 12.5, Foreground = ParkTheme.Current.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center },
                columns,
            },
        };
        Grid.SetColumn(columnBar, 1);
        header.Children.Add(columnBar);
        section.Children.Add(header);
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 10 };
        void Place(FrameworkElement tile, int index)
        {
            int count = grid.ColumnDefinitions.Count;
            if (index % count == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(tile, index % count);
            Grid.SetRow(tile, index / count);
        }
        void Reflow(int count)
        {
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i = 0; i < count; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < grid.Children.Count; i++) Place((FrameworkElement)grid.Children[i], i);
        }
        Reflow(settings.PreviewColumns);
        columns.SelectionChanged += (_, _) =>
        {
            if (columns.SelectedItem is int count) { settings.PreviewColumns = count; Reflow(count); }
        };
        section.Children.Add(grid);
        const int initialCount = 8;
        const int batchSize = 20;
        var next = 0;
        var more = ParkKit.TonalButton(L.Tr("加载更多预览"));
        var collapse = ParkKit.TonalButton(L.Tr("收起"));
        var actions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        actions.Children.Add(more);
        actions.Children.Add(collapse);
        section.Children.Add(actions);

        void UpdateActions()
        {
            more.Visibility = next < previews.Count || remote ? Visibility.Visible : Visibility.Collapsed;
            collapse.Visibility = next > initialCount ? Visibility.Visible : Visibility.Collapsed;
        }

        void Append(int count)
        {
            var end = Math.Min(previews.Count, next + count);
            while (next < end)
            {
                var index = previews[next].Index ?? next;
                var entry = previews[next++];
                var label = ((long)index + 1).ToString();
                var image = new Image { Stretch = Stretch.Uniform };
                var frame = new AspectBox
                {
                    Aspect = 0.7,
                    FallbackWidth = 120,
                    MinBoxHeight = 48,
                    MaxBoxHeight = 208,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Children = { image },
                };
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(frame);
                content.Children.Add(new TextBlock { Text = label, FontFamily = ParkTheme.MonoFont, FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant, HorizontalAlignment = HorizontalAlignment.Center });
                var button = new Button
                {
                    Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                    Content = content,
                    Padding = new Thickness(4),
                    CornerRadius = new CornerRadius(8),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                AutomationProperties.SetName(button, L.Tr("页面预览") + " " + label);
                button.Click += (_, _) => open(index);
                BitmapBounds? crop=entry.Width>0&&entry.Height>0?new BitmapBounds{X=(uint)entry.X,Y=(uint)entry.Y,Width=(uint)entry.Width,Height=(uint)entry.Height}:null;
                PrivatePreview.Bind(image,(_,ct)=>AppHost.Instance.Images.FetchImageBytesAsync(site,entry.Url,ct:ct),detail.Item.CoverBlurred,crop:crop);
                Place(button, grid.Children.Count);
                grid.Children.Add(button);
            }
            UpdateActions();
        }

        async Task LoadMoreAsync()
        {
            if (next < previews.Count) { Append(batchSize); return; }
            if (!remote || pending != null) return;
            using var request = new CancellationTokenSource();
            pending = request;
            more.IsEnabled = collapse.IsEnabled = false;
            try
            {
                var batch = await AppHost.Instance.Sources.ReadThumbnailPageAsync(detail, page + 1, request.Token, review);
                request.Token.ThrowIfCancellationRequested();
                var count = previews.Count;
                previews.AddRange(batch.Items.Where(p => p.Index is int i ? indices.Add(i) : tiles.Add((p.Url, p.X, p.Y))));
                if (batch.HasNext && previews.Count == count)
                {
                    ParkKit.SetTonalButtonLabel(more, L.Tr("重试"));
                    return;
                }
                page++;
                remote = batch.HasNext;
                ParkKit.SetTonalButtonLabel(more, L.Tr("加载更多预览"));
                Append(batchSize);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch
            {
                if (!request.IsCancellationRequested)
                    ParkKit.SetTonalButtonLabel(more, L.Tr("重试"));
            }
            finally { pending = null; more.IsEnabled = collapse.IsEnabled = true; }
        }

        section.Unloaded += (_, _) => pending?.Cancel();
        more.Click += async (_, _) => await LoadMoreAsync();
        collapse.Click += (_, _) =>
        {
            while (next > initialCount) grid.Children.RemoveAt(--next);
            Reflow(grid.ColumnDefinitions.Count);
            ParkKit.SetTonalButtonLabel(more, L.Tr("加载更多预览"));
            UpdateActions();
            more.Focus(FocusState.Programmatic);
            header.StartBringIntoView();
        };
        Append(initialCount);
        return section;
    }
}
