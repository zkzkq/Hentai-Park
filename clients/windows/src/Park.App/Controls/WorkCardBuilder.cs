using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.App.Views;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace Park.App.Controls;

public sealed record WorkNavigationCallbacks(
    Action<WorkItem, bool> OpenWork,
    Action<WorkItem> OpenInNewWindow,
    Action<string, string, JsonObject?>? SearchTagInSource = null);

public static class WorkCardBuilder
{
    private static readonly SolidColorBrush ScrimPillBrush = new(Windows.UI.Color.FromArgb(195, 17, 16, 15));
    private static readonly SolidColorBrush PillTextBrush = new(Windows.UI.Color.FromArgb(255, 245, 243, 239));
    private static readonly SolidColorBrush ProgressTrackBrush = new(Windows.UI.Color.FromArgb(150, 0, 0, 0));
    internal static readonly SolidColorBrush HoverScrimBrush = new(Windows.UI.Color.FromArgb(14, 255, 255, 255));
    internal static readonly SolidColorBrush BookInkBrush = new(Windows.UI.Color.FromArgb(255, 38, 37, 40));
    private static readonly BitmapImage?[] BookPapers = new BitmapImage?[6];

    internal static string SourceLabel(string key, SourceManifest? manifest) => key switch
    {
        "local" => L.Tr("本地导入"),
        "tavern-session" => L.Tr("酒馆") + " · " + L.Tr("会话"),
        _ => manifest?.Name ?? key,
    };
    // UTF-8 FNV-1a keeps the same artwork across devices and translated titles.
    internal static BitmapImage BookPaper(WorkItem item)
    {
        uint hash = 2166136261;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes($"{item.Source}/{item.Id}"))
            hash = unchecked((hash ^ b) * 16777619);
        var idx = (int)(hash % 6);
        return BookPapers[idx] ??= new BitmapImage(new Uri($"ms-appx:///BookArt/park_book_{idx}.png"));
    }

    internal static Grid BadgeRow(Border badge, Border star, bool reserveSelection = false)
    {
        var row = new Grid { Margin = new Thickness(7), ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Top };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = reserveSelection ? new GridLength(32) : GridLength.Auto });
        Grid.SetColumn(star, 1);
        row.Children.Add(badge);
        row.Children.Add(star);
        return row;
    }

    internal static void FitBadge(Grid row, Border badge, TextBlock meta, string? value, string? details)
    {
        var visible = !string.IsNullOrWhiteSpace(value);
        var trailing = row.ColumnDefinitions[1].Width;
        var star = row.Children[1];
        if (trailing.IsAuto && visible) star.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var reserved = trailing.IsAuto ? star.DesiredSize.Width : trailing.Value;
        var narrow = visible && row.ActualWidth > 0 && row.ActualWidth - reserved - row.ColumnSpacing < 36;
        badge.Visibility = visible && !narrow ? Visibility.Visible : Visibility.Collapsed;
        meta.Text = narrow ? (string.IsNullOrWhiteSpace(details) ? value : $"{value} · {details}") : details;
        meta.Visibility = narrow || details != null ? Visibility.Visible : Visibility.Collapsed;
    }

    public static Button CreateCard(
        WorkItem item,
        WorkNavigationCallbacks callbacks,
        double width = 186,
        bool showSource = true,
        string? shelfStatus = null,
        Action<Button, TextBlock>? bindTitle = null,
        double? aspectRatio = null,
        double? progressRatio = null,
        bool isFavorite = false,
        string? rankLabel = null,
        bool horizontalShelf = false,
        Action<MenuFlyout>? customizeMenu = null,
        bool reserveSelection = false)
    {
        var c = ParkTheme.Current;
        var srcManifest = AppHost.Instance.Sources.GetSource(item.Source)?.Manifest;
        var isLive = srcManifest?.Category == "live";
        var aspect = Math.Clamp(aspectRatio ?? CoverLayoutHelper.ItemAspect(item, srcManifest?.Category), 0.5, 1.9);

        var missing = string.IsNullOrWhiteSpace(item.Cover);
        var book = !isLive && missing && item.MediaKind == "novel" && !item.CoverBlurred && !AppSettings.Instance.BlurCovers;
        var compact = !isLive && missing && item.MediaKind == "voice" && horizontalShelf;
        var extended = item.MediaKind is "novel" or "game" or "voice";
        var hasFixedWidth = !double.IsNaN(width) && width > 20;
        var innerInitialWidth = hasFixedWidth ? Math.Max(64, width - 12) : 174;

        var coverHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Width = compact ? 48 : double.NaN,
            Height = compact ? 48 : double.NaN,
            VerticalAlignment = compact ? VerticalAlignment.Center : VerticalAlignment.Stretch,
            Background = c.ContainerHigh,
            CornerRadius = new CornerRadius(10),
            BorderBrush = c.SubtleBorder,
            BorderThickness = new Thickness(0.8),
        };

        UIElement coverContainer = compact
            ? coverHost
            : new AspectBox
            {
                Aspect = aspect,
                FallbackWidth = innerInitialWidth,
                MinHeightOnly = book,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Children = { coverHost },
            };

        // Semantic icon placeholder per DESIGN.md (never broken-image icon)
        var placeholderIcon = new FontIcon
        {
            Glyph = ParkKit.MediaSemanticGlyph(item.MediaKind),
            FontSize = 28,
            Foreground = c.OnSurfaceVariant,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        coverHost.Children.Add(placeholderIcon);

        var img = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        coverHost.Children.Add(img);

        if (book)
        {
            coverHost.Background = new ImageBrush { ImageSource = BookPaper(item), Stretch = Stretch.Fill };
            placeholderIcon.Visibility = Visibility.Collapsed;
        }
        else if (!missing)
        {
            var decodeWidth = hasFixedWidth ? Math.Clamp((int)Math.Ceiling(innerInitialWidth * 2), 180, 560) : 360;
            BindCover(srcManifest, item.Cover, img, placeholderIcon, item.CoverBlurred, decodeWidth);
        }

        bool ranked = !string.IsNullOrEmpty(rankLabel);
        var status = ranked ? rankLabel : isLive || book || compact ? null :
            !string.IsNullOrEmpty(item.Language) ? item.Language.ToUpperInvariant() : item.Badge;
        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(6),
            Background = ranked ? c.Primary : ScrimPillBrush,
            Child = new TextBlock
            {
                Text = status ?? "", FontFamily = ranked ? ParkTheme.MonoFont : ParkTheme.SansFont,
                FontSize = 11, FontWeight = FontWeights.SemiBold, MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ranked ? c.OnPrimary : PillTextBrush,
            },
        };
        var star = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(5, 4, 5, 4), CornerRadius = new CornerRadius(6),
            Background = ScrimPillBrush, Visibility = !isLive && isFavorite ? Visibility.Visible : Visibility.Collapsed,
            Child = new FontIcon { Glyph = "\uE735", FontSize = 11, Foreground = c.Primary },
        };
        var badges = BadgeRow(badge, star, reserveSelection);
        if (!string.IsNullOrEmpty(status) || star.Visibility == Visibility.Visible) coverHost.Children.Add(badges);
        badge.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;

        // Bottom-right duration pill on cover
        var showDurationOnCover = !isLive && !compact && !book && !string.IsNullOrEmpty(item.Duration);
        if (showDurationOnCover)
        {
            coverHost.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(7, 0, 7, progressRatio is > 0 ? 8 : 7),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(6),
                Background = ScrimPillBrush,
                Child = new TextBlock
                {
                    Text = item.Duration,
                    FontFamily = ParkTheme.MonoFont,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PillTextBrush,
                },
            });
        }

        // Bottom 3px reading / watch progress bar overlaid on cover
        if (progressRatio is double ratio && double.IsFinite(ratio) && ratio > 0.0)
        {
            var clamped = Math.Clamp(ratio, 0.04, 1.0);
            var barGrid = new Grid
            {
                Height = 3,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = ProgressTrackBrush,
            };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1.0 - clamped), GridUnitType.Star) });
            var fill = new Border { Background = c.Primary };
            barGrid.Children.Add(fill);
            coverHost.Children.Add(barGrid);
        }

        // Subtle 4% hover highlight scrim (never changes geometry per WINDOWS.md)
        var hoverOverlay = new Border
        {
            Background = HoverScrimBrush,
            Opacity = 0,
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(10),
        };
        coverHost.Children.Add(hoverOverlay);

        var rootStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 7,
        };
        if (!compact) rootStack.Children.Add(coverContainer);
        var copy = rootStack;
        UIElement content = rootStack;
        if (compact)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(6), Background = c.ContainerHigh,
                CornerRadius = new CornerRadius(10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(copy, 1);
            row.Children.Add(coverHost);
            row.Children.Add(copy);
            copy.VerticalAlignment = VerticalAlignment.Center;
            content = row;
        }
        else if (book)
        {
            copy = new StackPanel
            {
                Margin = new Thickness(16, reserveSelection ? 44 : isFavorite || !string.IsNullOrEmpty(rankLabel) ? 36 : 16, 10, 16),
                Spacing = 8, VerticalAlignment = VerticalAlignment.Top,
            };
            coverHost.Children.Insert(0, copy);
        }

        // Live cards only show cover per DESIGN.md
        TextBlock? title = null;
        if (!isLive)
        {
            var scale = CoverLayoutHelper.TextScaleFactor();
            var ink = BookInkBrush;
            title = new TextBlock
            {
                Text = item.Title,
                FontFamily = book ? ParkTheme.SerifFont : ParkTheme.SansFont,
                FontSize = book ? 17 : 14,
                LineHeight = book ? 23 : 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = book ? ink : c.OnSurface,
                MaxLines = book ? 4 : item.MediaKind == "game" ? 3 : 2,
                MinHeight = book || compact ? 0 : Math.Ceiling(40 * scale),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
            };
            copy.Children.Add(title);

            var metaParts = new List<string>();
            if (extended && item.Authors.Count > 0)
            {
                var authors = string.Join(" · ", item.Authors);
                if (book)
                    copy.Children.Add(new TextBlock { Text = authors, MaxLines = 2, FontSize = 13, Foreground = ink,
                        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis });
                else metaParts.Add(authors);
            }
            if (showSource) metaParts.Add(SourceLabel(item.Source, srcManifest));
            if (!string.IsNullOrEmpty(shelfStatus)) metaParts.Add(shelfStatus);
            if (item.Pages is > 0) metaParts.Add(L.Tr("{count} 页", new Dictionary<string, object?> { ["count"] = item.Pages }));
            if (!showDurationOnCover && !string.IsNullOrEmpty(item.Duration)) metaParts.Add(item.Duration);
            if (!string.IsNullOrEmpty(item.WorkCode)) metaParts.Add(item.WorkCode);
            if ((book || compact) && !string.IsNullOrWhiteSpace(item.Badge)) metaParts.Add(item.Badge);

            var details = metaParts.Count > 0 ? string.Join(" · ", metaParts) : extended ? null : " ";
            if (details != null || status != null)
            {
                var meta = new TextBlock
                {
                    FontFamily = ParkTheme.SansFont, FontSize = 12, Foreground = c.OnSurfaceVariant,
                    MaxLines = extended ? 2 : 1, TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = extended ? TextWrapping.Wrap : TextWrapping.NoWrap,
                };
                rootStack.Children.Add(meta);
                FitBadge(badges, badge, meta, status, details);
                if (!string.IsNullOrEmpty(status))
                    badges.SizeChanged += (_, _) => FitBadge(badges, badge, meta, status, details);
            }
        }

        var button = WorkButton(item, callbacks, content, card: true, coverHost: coverHost, hoverOverlay: hoverOverlay, customizeMenu: customizeMenu);
        if (!string.IsNullOrEmpty(status))
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(button, status);
            ToolTipService.SetToolTip(button, $"{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button)} · {status}");
        }
        if (compact) button.MinWidth = 248;
        if (hasFixedWidth) button.Width = width;
        if (title is not null)
        {
            // Translation binds to the unmodified site value. Only the displayed line break is local.
            if (item.Source is not ("local" or "tavern-session") && item.MediaKind != "bundle") bindTitle?.Invoke(button, title);
            if (book)
            {
                void FormatTitle()
                {
                    var value = title.Text.Replace("】（", "】\n（").Replace("】(", "】\n(");
                    if (value != title.Text) title.Text = value;
                }
                title.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => FormatTitle());
                FormatTitle();
            }
        }
        return button;
    }

    public static Button CreateListRow(
        WorkItem item,
        WorkNavigationCallbacks callbacks,
        bool showSource = true,
        string? shelfStatus = null,
        double? progressRatio = null,
        Action<Button, TextBlock>? bindTitle = null,
        Action<MenuFlyout>? customizeMenu = null)
    {
        var c = ParkTheme.Current;
        var srcManifest = AppHost.Instance.Sources.GetSource(item.Source)?.Manifest;
        var noCoverTextList = item.MediaKind == "novel" && string.IsNullOrEmpty(item.Cover);

        var aspect = CoverLayoutHelper.ItemAspect(item, srcManifest?.Category);
        double thumbW, thumbH;
        if (aspect >= 1.25)
        {
            thumbW = 120;
            thumbH = Math.Round(thumbW / Math.Min(aspect, 1.85));
        }
        else if (aspect >= 0.9)
        {
            thumbW = 84;
            thumbH = Math.Round(thumbW / aspect);
        }
        else
        {
            thumbW = 70;
            thumbH = Math.Clamp(Math.Round(thumbW / aspect), 84, 112);
        }

        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(12, 10, 12, 10) };
        if (!noCoverTextList)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(thumbW) });
        }
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var textCol = 0;
        if (!noCoverTextList)
        {
            textCol = 1;
            var thumbBox = new Grid
            {
                Width = thumbW,
                Height = thumbH,
                CornerRadius = new CornerRadius(8),
                Background = c.ContainerHigh,
                BorderBrush = c.SubtleBorder,
                BorderThickness = new Thickness(0.8),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var icon = new FontIcon
            {
                Glyph = ParkKit.MediaSemanticGlyph(item.MediaKind),
                FontSize = 20,
                Foreground = c.OnSurfaceVariant,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var img = new Image { Stretch = Stretch.Uniform };
            thumbBox.Children.Add(icon);
            thumbBox.Children.Add(img);
            if (!string.IsNullOrEmpty(item.Cover))
                BindCover(srcManifest, item.Cover, img, icon, item.CoverBlurred, decodePixelWidth: (int)Math.Ceiling(thumbW * 2));

            if (progressRatio is double ratio && double.IsFinite(ratio) && ratio > 0.0)
            {
                var clamped = Math.Clamp(ratio, 0.04, 1.0);
                var barGrid = new Grid
                {
                    Height = 3,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = ProgressTrackBrush,
                };
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped, GridUnitType.Star) });
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1.0 - clamped), GridUnitType.Star) });
                barGrid.Children.Add(new Border { Background = c.Primary });
                thumbBox.Children.Add(barGrid);
            }

            Grid.SetColumn(thumbBox, 0);
            grid.Children.Add(thumbBox);
        }

        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = item.Title,
            FontFamily = item.MediaKind is "article" or "novel" ? ParkTheme.SerifFont : ParkTheme.SansFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurface,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
        };
        info.Children.Add(title);

        if (!string.IsNullOrEmpty(item.Subtitle))
        {
            var subtitle = new TextBlock
            {
                Text = item.Subtitle,
                FontFamily = ParkTheme.SansFont,
                FontSize = 12.5,
                Foreground = c.OnSurfaceVariant,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
            };
            if (item.Source is not ("local" or "tavern-session") && item.MediaKind != "bundle")
                DiscoveryTitles.Shared.BindText(subtitle);
            info.Children.Add(subtitle);
        }

        var meta = new List<string>();
        if (showSource) meta.Add(SourceLabel(item.Source, srcManifest));
        if (!string.IsNullOrEmpty(shelfStatus)) meta.Add(shelfStatus);
        if (!string.IsNullOrEmpty(item.Language)) meta.Add(item.Language);
        // A source may already list the authors in its subtitle, separated by slashes.
        var credits = (item.Subtitle ?? "").Split(['/', '、', ',', '，', '·'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var additionalAuthors = item.Authors.Except(credits, StringComparer.Ordinal).ToArray();
        if (additionalAuthors.Length > 0) meta.Add(string.Join(", ", additionalAuthors));
        if (item.Pages is > 0) meta.Add(L.Tr("{count} 页", new Dictionary<string, object?> { ["count"] = item.Pages }));
        if (!string.IsNullOrEmpty(item.Duration)) meta.Add(item.Duration);
        if (item.Rating is > 0) meta.Add(L.Tr("评分 {rating}", new Dictionary<string, object?> { ["rating"] = $"{item.Rating:F1}" }));
        if (!string.IsNullOrEmpty(item.Uploaded)) meta.Add(item.Uploaded);

        if (meta.Count > 0)
        {
            info.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", meta),
                FontFamily = ParkTheme.SansFont,
                FontSize = 12,
                Foreground = c.OnSurfaceVariant,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
            });
        }

        Grid.SetColumn(info, textCol);
        grid.Children.Add(info);

        var button = WorkButton(item, callbacks, grid, card: false, customizeMenu: customizeMenu);
        if (item.Source is not ("local" or "tavern-session") && item.MediaKind != "bundle") bindTitle?.Invoke(button, title);
        return button;
    }

    private static Button WorkButton(
        WorkItem item,
        WorkNavigationCallbacks callbacks,
        UIElement content,
        bool card,
        Grid? coverHost = null,
        Border? hoverOverlay = null,
        Action<MenuFlyout>? customizeMenu = null)
    {
        var colors = ParkTheme.Current;
        var button = new Button
        {
            Style = ParkTheme.SharedStyle(card ? "ParkCardButtonStyle" : "ParkListRowButtonStyle"),
            Content = content,
        };

        if (coverHost is not null && hoverOverlay is not null)
        {
            button.PointerEntered += (_, _) =>
            {
                hoverOverlay.Opacity = 1;
                coverHost.BorderBrush = colors.Outline;
            };
            button.PointerExited += (_, _) =>
            {
                hoverOverlay.Opacity = 0;
                coverHost.BorderBrush = colors.SubtleBorder;
            };
        }

        // Lazily build the 8-item ContextFlyout only when the user invokes the context menu.
        MenuFlyout? lazyMenu = null;
        button.ContextRequested += (_, args) =>
        {
            if (!button.IsHitTestVisible) return;
            if (lazyMenu is null)
            {
                lazyMenu = BuildContextMenu(button, item, callbacks);
                customizeMenu?.Invoke(lazyMenu);
            }
            args.Handled = true;
            var options = new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions();
            if (args.TryGetPosition(button, out var pt)) options.Position = pt;
            lazyMenu.ShowAt(button, options);
        };
        var source = SourceLabel(item.Source, AppHost.Instance.Sources.GetSource(item.Source)?.Manifest);
        var cardLabel = item.Title + " · " + source;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, cardLabel);
        ToolTipService.SetToolTip(button, cardLabel);
        button.Click += (_, _) =>
        {
            var control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            callbacks.OpenWork(item, control.HasFlag(CoreVirtualKeyStates.Down));
        };
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            callbacks.OpenWork(item, true);
        }), true);
        return button;
    }

    public static async Task LoadCoverIntoImageAsync(SourceManifest? source, string url, Image targetImage, UIElement? placeholderToHide = null)
    {
        await PrivatePreview.LoadGate.WaitAsync();
        try
        {
            var bytes = await AppHost.Instance.Images.FetchImageBytesAsync(source, url);
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);

            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(stream);
            targetImage.Source = bmp;
            if (placeholderToHide is not null)
                placeholderToHide.Visibility = Visibility.Collapsed;
        }
        catch
        {
            // Keep clean semantic icon placeholder on failure
        }
        finally
        {
            PrivatePreview.LoadGate.Release();
        }
    }

    internal static void BindCover(SourceManifest? source, string url, Image target, UIElement? placeholder = null, bool forced = false, int decodePixelWidth = 0) =>
        PrivatePreview.Bind(target, (_, ct) => AppHost.Instance.Images.FetchImageBytesAsync(source, url, ct: ct), forced, placeholder, decodePixelWidth: decodePixelWidth);

    internal static MenuFlyout BuildContextMenu(Button anchor, WorkItem item, WorkNavigationCallbacks callbacks)
    {
        var menu = new MenuFlyout();

        var openTab = new MenuFlyoutItem
        {
            Text = L.Tr("在新标签页中打开"),
            Icon = new FontIcon { Glyph = "\uE8A7" },
        };
        openTab.Click += (_, _) => callbacks.OpenWork(item, true);
        menu.Items.Add(openTab);

        var openWin = new MenuFlyoutItem
        {
            Text = L.Tr("在独立窗口中打开"),
            Icon = new FontIcon { Glyph = "\uE78B" },
        };
        openWin.Click += (_, _) => callbacks.OpenInNewWindow(item);
        menu.Items.Add(openWin);

        menu.Items.Add(new MenuFlyoutSeparator());

        bool isFavorite = false;
        var favItem = new MenuFlyoutItem
        {
            Text = L.Tr("加入本地收藏"),
            Icon = new FontIcon { Glyph = "\uE734" },
        };
        favItem.Click += async (_, _) =>
        {
            if (!favItem.IsEnabled) return;
            favItem.IsEnabled = false;
            try
            {
                var target = !isFavorite;
                await FavoriteCommand.ToggleAsync(anchor, item, callbacks, target);
            }
            catch (Exception)
            {
                MainWindow.OwnerOf(anchor)?.ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error);
            }
            finally { favItem.IsEnabled = true; }
        };
        menu.Items.Add(favItem);

        var categories = new MenuFlyoutItem { Text = L.Tr("设置分类"), Visibility = Visibility.Collapsed };
        categories.Click += async (_, _) =>
        {
            if (anchor.XamlRoot is not { } root) return;
            try { await CategoryManagerDialog.EditFavoriteAsync(root, AppHost.Instance.Library, item); }
            catch { MainWindow.OwnerOf(anchor)?.ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error); }
        };
        menu.Items.Add(categories);

        var site = new MenuFlyoutItem { Text = L.Tr("原站互动"), Visibility = Visibility.Collapsed };
        site.Click += async (_, _) =>
        {
            if (anchor.XamlRoot is { } root) await SiteInteractionDialog.ShowAsync(root, item);
        };
        menu.Items.Add(site);

        int revision = 0;
        menu.Opening += async (_, _) =>
        {
            var opening = ++revision;
            site.Visibility = item.InteractionAvailable && AppHost.Instance.Sources.GetSource(item.Source) is { Enabled: true, Manifest.Capabilities.Interaction: true }
                ? Visibility.Visible : Visibility.Collapsed;
            favItem.IsEnabled = false;
            categories.Visibility = Visibility.Collapsed;
            try
            {
                var current = await AppHost.Instance.Library.IsFavoriteAsync(item.Source, item.Id);
                if (opening != revision) return;
                isFavorite = current;
                favItem.Text = L.Tr(current ? "取消本地收藏" : "加入本地收藏");
                categories.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
                favItem.IsEnabled = true;
            }
            catch { if (opening == revision) favItem.Text = L.Tr("加载失败"); }
        };
        menu.Closed += (_, _) => revision++;

        AddBlockActions(menu, anchor, item);

        var copyId = new MenuFlyoutItem
        {
            Text = L.Tr("复制"),
            Icon = new FontIcon { Glyph = "\uE8C8" },
        };
        copyId.Click += (_, _) =>
        {
            var val = item.WorkCode ?? item.Title;
            var pkg = new DataPackage();
            pkg.SetText(val);
            Clipboard.SetContent(pkg);
            MainWindow.OwnerOf(anchor)?.ShowToast(L.Tr("已复制「{label}」", new Dictionary<string, object?> { ["label"] = val }));
        };
        menu.Items.Add(copyId);

        return menu;
    }

    internal static Button DetailActions(MenuFlyout menu, WorkDetail detail)
    {
        var authors = Park.Core.Filtering.BlockRuleEngine.AuthorsOf(detail.Item, detail);
        if (menu.Items.Count == 0 && authors.Count == 0)
        {
            var button = ParkKit.TonalButton(L.Tr("屏蔽作品"), "\uE7B3");
            button.Click += BlockHandler(button, detail.Item, false);
            return button;
        }
        var more = ParkKit.DropDownButton(L.Tr("更多"), menu, "\uE712");
        AddBlockActions(menu, more, detail.Item, authors);
        return more;
    }

    private static void AddBlockActions(MenuFlyout menu, Button anchor, WorkItem item, IReadOnlyList<string>? knownAuthors = null)
    {
        foreach (bool author in new[] { false, true })
        {
            // Cards can still resolve authors on demand. An open detail already has the full list.
            if (author && knownAuthors is { Count: 0 }) continue;
            var action = new MenuFlyoutItem { Text = L.Tr(author ? "屏蔽作者" : "屏蔽作品") };
            action.Click += BlockHandler(anchor, item, author, knownAuthors);
            menu.Items.Add(action);
        }
    }

    private static RoutedEventHandler BlockHandler(Button anchor, WorkItem item, bool author, IReadOnlyList<string>? knownAuthors = null) =>
        async (sender, _) =>
        {
            if (sender is not Control action || anchor.XamlRoot is not { } root || !action.IsEnabled) return;
            var owner = MainWindow.OwnerOf(anchor);
            var epoch = owner?.NoticeEpoch;
            bool Available() => owner == null || (!owner.IsGated && owner.NoticeEpoch == epoch);
            if (!Available()) return;
            action.IsEnabled = false;
            try
            {
                string? selected = null;
                if (author)
                {
                    var authors = knownAuthors ?? Park.Core.Filtering.BlockRuleEngine.AuthorsOf(item);
                    if (authors.Count == 0 && knownAuthors == null)
                    {
                        var detail = await AppHost.Instance.Sources.FetchDetailAsync(item.Source, item.Id, item);
                        if (!Available()) return;
                        authors = Park.Core.Filtering.BlockRuleEngine.AuthorsOf(detail.Item, detail);
                    }
                    if (authors.Count == 0)
                    {
                        owner?.ShowToast(L.Tr("本站未提供作者信息"), severity: InfoBarSeverity.Warning);
                        return;
                    }
                    var picker = new ComboBox { ItemsSource = authors, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                    var prompt = ParkKit.CreateDialog(root, L.Tr("屏蔽作者"), picker, primary: L.Tr("确定"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                    if (await prompt.ShowAsync() != ContentDialogResult.Primary) return;
                    selected = (string)picker.SelectedItem;
                }
                if (!Available()) return;
                var change = await AppSettings.Instance.BlockIdentityAsync(item, selected);
                if (owner == null || !Available()) return;
                var name = selected ?? item.Title;
                if (change == null) owner.ShowToast($"{L.Tr(author ? "已屏蔽作者" : "已屏蔽作品")} · {name}");
                else owner.OfferBlockUndo(new BlockEdit(change, item.Source, name));
            }
            catch
            {
                if (Available()) owner?.ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error);
            }
            finally { action.IsEnabled = true; }
        };
}
