using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Park.App.Services;
using Park.App.Theme;
using Park.App.Views;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Windows.System;
using Windows.UI.Core;

namespace Park.App.Controls;

/// <summary>
/// True recyclable card visual tree for GridView / ItemsRepeater containers.
/// Allocates controls once per viewport container and updates properties in-place on Bind().
/// </summary>
internal sealed class RecycledWorkCard
{
    private static readonly SolidColorBrush ScrimPillBrush = new(Windows.UI.Color.FromArgb(195, 17, 16, 15));
    private static readonly SolidColorBrush PillTextBrush = new(Windows.UI.Color.FromArgb(255, 245, 243, 239));
    private static readonly SolidColorBrush ProgressTrackBrush = new(Windows.UI.Color.FromArgb(150, 0, 0, 0));

    public Button Root { get; }

    private readonly AspectBox _aspectBox;
    private readonly Grid _coverHost;
    private readonly FontIcon _placeholderIcon;
    private readonly Image _image;
    private readonly PrivatePreviewSlot _preview;
    private readonly Grid _badges;
    private string? _badgeValue, _details;
    private void FitBadge() => WorkCardBuilder.FitBadge(_badges, _topLeftBadge, _meta, _badgeValue, _details);
    private readonly Border _topLeftBadge;
    private readonly TextBlock _topLeftText;
    private readonly Border _favBadge;
    private readonly Border _durationBadge;
    private readonly TextBlock _durationText;
    private readonly Grid _progressBar;
    private readonly ColumnDefinition _progressFillCol;
    private readonly ColumnDefinition _progressRestCol;
    private readonly Border _hoverOverlay;
    private readonly StackPanel _bookCopy;
    private readonly TextBlock _bookTitle;
    private readonly TextBlock _bookAuthors;
    private readonly TextBlock _title;
    private readonly TextBlock _meta;

    private WorkItem? _item;
    private WorkNavigationCallbacks? _callbacks;
    private DiscoveryTitles? _titles;
    private MenuFlyout? _lazyMenu;

    public RecycledWorkCard()
    {
        var c = ParkTheme.Current;

        _placeholderIcon = new FontIcon
        {
            FontSize = 28,
            Foreground = c.OnSurfaceVariant,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _preview = new PrivatePreviewSlot(_image, _placeholderIcon);

        _bookTitle = new TextBlock
        {
            FontFamily = ParkTheme.SerifFont,
            FontSize = 17,
            LineHeight = 23,
            FontWeight = FontWeights.SemiBold,
            Foreground = WorkCardBuilder.BookInkBrush,
            MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
        };
        _bookTitle.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            var value = _bookTitle.Text.Replace("】（", "】\n（").Replace("】(", "】\n(");
            if (value != _bookTitle.Text) _bookTitle.Text = value;
        });
        _bookAuthors = new TextBlock
        {
            MaxLines = 2,
            FontSize = 13,
            Foreground = WorkCardBuilder.BookInkBrush,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
        };
        _bookCopy = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            Children = { _bookTitle, _bookAuthors },
        };

        _topLeftText = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 11, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = FontWeights.SemiBold,
            Foreground = PillTextBrush,
        };
        _topLeftBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(6),
            Background = ScrimPillBrush,
            Visibility = Visibility.Collapsed,
            Child = _topLeftText,
        };

        _favBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(5, 4, 5, 4),
            CornerRadius = new CornerRadius(6),
            Background = ScrimPillBrush,
            Visibility = Visibility.Collapsed,
            Child = new FontIcon { Glyph = "\uE735", FontSize = 11, Foreground = c.Primary },
        };

        _durationText = new TextBlock
        {
            FontFamily = ParkTheme.MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PillTextBrush,
        };
        _durationBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(7),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(6),
            Background = ScrimPillBrush,
            Visibility = Visibility.Collapsed,
            Child = _durationText,
        };

        _progressFillCol = new ColumnDefinition { Width = new GridLength(0.5, GridUnitType.Star) };
        _progressRestCol = new ColumnDefinition { Width = new GridLength(0.5, GridUnitType.Star) };
        _progressBar = new Grid
        {
            Height = 3,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = ProgressTrackBrush,
            Visibility = Visibility.Collapsed,
            ColumnDefinitions = { _progressFillCol, _progressRestCol },
            Children = { new Border { Background = c.Primary } },
        };

        _hoverOverlay = new Border
        {
            Background = WorkCardBuilder.HoverScrimBrush,
            Opacity = 0,
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(10),
        };

        _badges = WorkCardBuilder.BadgeRow(_topLeftBadge, _favBadge);
        _coverHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = c.ContainerHigh,
            CornerRadius = new CornerRadius(10),
            BorderBrush = c.SubtleBorder,
            BorderThickness = new Thickness(0.8),
            Children =
            {
                _bookCopy,
                _placeholderIcon,
                _image,
                _badges,
                _durationBadge,
                _progressBar,
                _hoverOverlay,
            },
        };

        _aspectBox = new AspectBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { _coverHost },
        };

        _title = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 14,
            LineHeight = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurface,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
        };
        _meta = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 12,
            Foreground = c.OnSurfaceVariant,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 7,
            Children = { _aspectBox, _title, _meta },
        };

        Root = new Button
        {
            Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
            Content = stack,
        };

        _badges.SizeChanged += (_, _) => FitBadge();
        Root.PointerEntered += (_, _) =>
        {
            _hoverOverlay.Opacity = 1;
            _coverHost.BorderBrush = ParkTheme.Current.Outline;
        };
        Root.PointerExited += (_, _) =>
        {
            _hoverOverlay.Opacity = 0;
            _coverHost.BorderBrush = ParkTheme.Current.SubtleBorder;
        };
        Root.Click += (_, _) =>
        {
            if (_item is null || _callbacks is null) return;
            var control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            _callbacks.OpenWork(_item, control.HasFlag(CoreVirtualKeyStates.Down));
        };
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (_item is null || _callbacks is null) return;
            if (!e.GetCurrentPoint(Root).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            _callbacks.OpenWork(_item, true);
        }), true);
        Root.ContextRequested += (_, args) =>
        {
            if (!Root.IsHitTestVisible || _item is null || _callbacks is null) return;
            _lazyMenu ??= WorkCardBuilder.BuildContextMenu(Root, _item, _callbacks);
            args.Handled = true;
            var options = new FlyoutShowOptions();
            if (args.TryGetPosition(Root, out var pt)) options.Position = pt;
            _lazyMenu.ShowAt(Root, options);
        };
    }

    public void Clear()
    {
        _titles?.Unbind(_title);
        _titles?.Unbind(_bookTitle);
        _preview.Clear();
        _item = null;
        _callbacks = null;
        _titles = null;
        _lazyMenu = null;
    }

    public void Bind(
        WorkItem item,
        WorkNavigationCallbacks callbacks,
        double width = double.NaN,
        bool showSource = true,
        string? shelfStatus = null,
        DiscoveryTitles? titles = null,
        double? aspectRatio = null,
        double? progressRatio = null,
        bool isFavorite = false,
        string? rankLabel = null)
    {
        _titles?.Unbind(_title);
        _titles?.Unbind(_bookTitle);
        _item = item;
        _callbacks = callbacks;
        _titles = titles;
        _lazyMenu = null;

        var c = ParkTheme.Current;
        var srcManifest = AppHost.Instance.Sources.GetSource(item.Source)?.Manifest;
        var isLive = srcManifest?.Category == "live";
        var aspect = Math.Clamp(aspectRatio ?? CoverLayoutHelper.ItemAspect(item, srcManifest?.Category), 0.5, 1.9);
        var missing = string.IsNullOrWhiteSpace(item.Cover);
        var book = !isLive && missing && item.MediaKind == "novel" && !item.CoverBlurred && !AppSettings.Instance.BlurCovers;
        var extended = item.MediaKind is "novel" or "game" or "voice";
        var hasFixedWidth = !double.IsNaN(width) && width > 20;
        var innerWidth = hasFixedWidth ? Math.Max(64, width - 12) : 174;

        Root.Width = hasFixedWidth ? width : double.NaN;
        _aspectBox.Aspect = aspect;
        _aspectBox.FallbackWidth = innerWidth;
        _aspectBox.MinHeightOnly = book;

        _placeholderIcon.Glyph = ParkKit.MediaSemanticGlyph(item.MediaKind);

        if (book)
        {
            _preview.Clear();
            _coverHost.Background = new ImageBrush { ImageSource = WorkCardBuilder.BookPaper(item), Stretch = Stretch.Fill };
            _placeholderIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            _coverHost.Background = c.ContainerHigh;
            if (!missing)
            {
                var decodeWidth = hasFixedWidth ? Math.Clamp((int)Math.Ceiling(innerWidth * 2), 180, 560) : 360;
                _preview.Bind((_, ct) => AppHost.Instance.Images.FetchImageBytesAsync(srcManifest, item.Cover, ct: ct),
                    item.CoverBlurred, decodePixelWidth: decodeWidth);
            }
            else
            {
                _preview.Clear();
            }
        }

        if (!string.IsNullOrEmpty(rankLabel))
        {
            _topLeftBadge.Background = c.Primary;
            _topLeftBadge.Padding = new Thickness(7, 2, 7, 2);
            _topLeftText.FontFamily = ParkTheme.MonoFont;
            _topLeftText.FontSize = 11;
            _topLeftText.Foreground = c.OnPrimary;
            _topLeftText.Text = rankLabel;
            _topLeftBadge.Visibility = Visibility.Visible;
        }
        else if (!isLive && !book && (!string.IsNullOrEmpty(item.Language) || !string.IsNullOrEmpty(item.Badge)))
        {
            _topLeftBadge.Background = ScrimPillBrush;
            _topLeftBadge.Padding = new Thickness(6, 2, 6, 2);
            _topLeftText.FontFamily = ParkTheme.SansFont;
            _topLeftText.FontSize = 11;
            _topLeftText.Foreground = PillTextBrush;
            _topLeftText.Text = !string.IsNullOrEmpty(item.Language) ? item.Language.ToUpperInvariant() : item.Badge!;
            _topLeftBadge.Visibility = Visibility.Visible;
        }
        else
        {
            _topLeftBadge.Visibility = Visibility.Collapsed;
        }

        _badgeValue = _topLeftBadge.Visibility == Visibility.Visible ? _topLeftText.Text : null;
        _details = null;
        _favBadge.Visibility = !isLive && isFavorite ? Visibility.Visible : Visibility.Collapsed;

        var showDurationOnCover = !isLive && !book && !string.IsNullOrEmpty(item.Duration);
        if (showDurationOnCover)
        {
            _durationText.Text = item.Duration!;
            _durationBadge.Margin = new Thickness(7, 0, 7, progressRatio is > 0 ? 8 : 7);
            _durationBadge.Visibility = Visibility.Visible;
        }
        else
        {
            _durationBadge.Visibility = Visibility.Collapsed;
        }

        if (progressRatio is double ratio && double.IsFinite(ratio) && ratio > 0.0)
        {
            var clamped = Math.Clamp(ratio, 0.04, 1.0);
            _progressFillCol.Width = new GridLength(clamped, GridUnitType.Star);
            _progressRestCol.Width = new GridLength(Math.Max(0.0001, 1.0 - clamped), GridUnitType.Star);
            _progressBar.Visibility = Visibility.Visible;
        }
        else
        {
            _progressBar.Visibility = Visibility.Collapsed;
        }

        if (isLive)
        {
            _bookCopy.Visibility = Visibility.Collapsed;
            _title.Visibility = Visibility.Collapsed;
            _meta.Visibility = Visibility.Collapsed;
        }
        else
        {
            var scale = ParkTheme.TextScaleFactor;
            TextBlock activeTitle;
            if (book)
            {
                _bookCopy.Margin = new Thickness(16, isFavorite || !string.IsNullOrEmpty(rankLabel) ? 36 : 16, 10, 16);
                _bookTitle.FontFamily = ParkTheme.SerifFont;
                _bookTitle.Text = item.Title;
                if (item.Authors.Count > 0)
                {
                    _bookAuthors.Text = string.Join(" · ", item.Authors);
                    _bookAuthors.Visibility = Visibility.Visible;
                }
                else _bookAuthors.Visibility = Visibility.Collapsed;
                _bookCopy.Visibility = Visibility.Visible;
                _title.Visibility = Visibility.Collapsed;
                activeTitle = _bookTitle;
            }
            else
            {
                _bookCopy.Visibility = Visibility.Collapsed;
                _title.FontFamily = ParkTheme.SansFont;
                _title.MaxLines = item.MediaKind == "game" ? 3 : 2;
                _title.MinHeight = Math.Ceiling(40 * scale);
                _title.Text = item.Title;
                _title.Visibility = Visibility.Visible;
                activeTitle = _title;
            }

            var metaParts = new List<string>(5);
            if (extended && !book && item.Authors.Count > 0) metaParts.Add(string.Join(" · ", item.Authors));
            if (showSource) metaParts.Add(WorkCardBuilder.SourceLabel(item.Source, srcManifest));
            if (!string.IsNullOrEmpty(shelfStatus)) metaParts.Add(shelfStatus);
            if (item.Pages is > 0) metaParts.Add(L.Tr("{count} 页", new Dictionary<string, object?> { ["count"] = item.Pages }));
            if (!showDurationOnCover && !string.IsNullOrEmpty(item.Duration)) metaParts.Add(item.Duration);
            if (!string.IsNullOrEmpty(item.WorkCode)) metaParts.Add(item.WorkCode);
            if (book && !string.IsNullOrWhiteSpace(item.Badge)) metaParts.Add(item.Badge);

            if (metaParts.Count > 0 || !extended)
            {
                _meta.FontFamily = ParkTheme.SansFont;
                _meta.MaxLines = extended ? 2 : 1;
                _meta.TextWrapping = extended ? TextWrapping.Wrap : TextWrapping.NoWrap;
                _details = metaParts.Count > 0 ? string.Join(" · ", metaParts) : " ";
                _meta.Visibility = Visibility.Visible;
            }
            else
            {
                _meta.Visibility = Visibility.Collapsed;
            }

            if (titles is not null && item.Source is not ("local" or "tavern-session") && item.MediaKind != "bundle")
                titles.Bind(Root, activeTitle);
        }

        var source = WorkCardBuilder.SourceLabel(item.Source, srcManifest);
        FitBadge();
        var cardLabel = item.Title + " · " + source + (_badgeValue == null ? "" : " · " + _badgeValue);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, cardLabel);
        ToolTipService.SetToolTip(Root, cardLabel);
    }
}

/// <summary>
/// True recyclable list-row visual tree for ListView / ItemsRepeater containers.
/// </summary>
internal sealed class RecycledWorkListRow
{
    private static readonly SolidColorBrush ProgressTrackBrush = new(Windows.UI.Color.FromArgb(150, 0, 0, 0));

    public Button Root { get; }

    private readonly ColumnDefinition _thumbCol;
    private readonly Grid _thumbBox;
    private readonly FontIcon _icon;
    private readonly Image _image;
    private readonly PrivatePreviewSlot _preview;
    private readonly Grid _progressBar;
    private readonly ColumnDefinition _progressFillCol;
    private readonly ColumnDefinition _progressRestCol;
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly TextBlock _meta;

    private WorkItem? _item;
    private WorkNavigationCallbacks? _callbacks;
    private DiscoveryTitles? _titles;
    private MenuFlyout? _lazyMenu;

    public RecycledWorkListRow()
    {
        var c = ParkTheme.Current;

        _icon = new FontIcon
        {
            FontSize = 20,
            Foreground = c.OnSurfaceVariant,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _image = new Image { Stretch = Stretch.Uniform };
        _preview = new PrivatePreviewSlot(_image, _icon);

        _progressFillCol = new ColumnDefinition { Width = new GridLength(0.5, GridUnitType.Star) };
        _progressRestCol = new ColumnDefinition { Width = new GridLength(0.5, GridUnitType.Star) };
        _progressBar = new Grid
        {
            Height = 3,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = ProgressTrackBrush,
            Visibility = Visibility.Collapsed,
            ColumnDefinitions = { _progressFillCol, _progressRestCol },
            Children = { new Border { Background = c.Primary } },
        };

        _thumbBox = new Grid
        {
            CornerRadius = new CornerRadius(8),
            Background = c.ContainerHigh,
            BorderBrush = c.SubtleBorder,
            BorderThickness = new Thickness(0.8),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _icon, _image, _progressBar },
        };

        _title = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurface,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
        };
        _subtitle = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 12.5,
            Foreground = c.OnSurfaceVariant,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        _meta = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 12,
            Foreground = c.OnSurfaceVariant,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Visibility = Visibility.Collapsed,
        };

        var info = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _title, _subtitle, _meta },
        };

        _thumbCol = new ColumnDefinition { Width = new GridLength(70) };
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(12, 10, 12, 10) };
        grid.ColumnDefinitions.Add(_thumbCol);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_thumbBox, 0);
        Grid.SetColumn(info, 1);
        grid.Children.Add(_thumbBox);
        grid.Children.Add(info);

        Root = new Button
        {
            Style = ParkTheme.SharedStyle("ParkListRowButtonStyle"),
            Content = grid,
        };

        Root.Click += (_, _) =>
        {
            if (_item is null || _callbacks is null) return;
            var control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            _callbacks.OpenWork(_item, control.HasFlag(CoreVirtualKeyStates.Down));
        };
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (_item is null || _callbacks is null) return;
            if (!e.GetCurrentPoint(Root).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            _callbacks.OpenWork(_item, true);
        }), true);
        Root.ContextRequested += (_, args) =>
        {
            if (!Root.IsHitTestVisible || _item is null || _callbacks is null) return;
            _lazyMenu ??= WorkCardBuilder.BuildContextMenu(Root, _item, _callbacks);
            args.Handled = true;
            var options = new FlyoutShowOptions();
            if (args.TryGetPosition(Root, out var pt)) options.Position = pt;
            _lazyMenu.ShowAt(Root, options);
        };
    }

    public void Clear()
    {
        _titles?.Unbind(_title);
        _titles?.Unbind(_subtitle);
        _preview.Clear();
        _item = null;
        _callbacks = null;
        _titles = null;
        _lazyMenu = null;
    }

    public void Bind(
        WorkItem item,
        WorkNavigationCallbacks callbacks,
        bool showSource = true,
        string? shelfStatus = null,
        double? progressRatio = null,
        DiscoveryTitles? titles = null)
    {
        _titles?.Unbind(_title);
        _titles?.Unbind(_subtitle);
        _item = item;
        _callbacks = callbacks;
        _titles = titles;
        _lazyMenu = null;

        var srcManifest = AppHost.Instance.Sources.GetSource(item.Source)?.Manifest;
        var noCoverTextList = item.MediaKind == "novel" && string.IsNullOrEmpty(item.Cover);

        if (noCoverTextList)
        {
            _preview.Clear();
            _thumbBox.Visibility = Visibility.Collapsed;
            _thumbCol.Width = new GridLength(0);
            ((Grid)Root.Content).ColumnSpacing = 0;
        }
        else
        {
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

            _thumbCol.Width = new GridLength(thumbW);
            ((Grid)Root.Content).ColumnSpacing = 14;
            _thumbBox.Width = thumbW;
            _thumbBox.Height = thumbH;
            _thumbBox.Visibility = Visibility.Visible;
            _icon.Glyph = ParkKit.MediaSemanticGlyph(item.MediaKind);

            if (!string.IsNullOrEmpty(item.Cover))
            {
                _preview.Bind((_, ct) => AppHost.Instance.Images.FetchImageBytesAsync(srcManifest, item.Cover, ct: ct),
                    item.CoverBlurred, decodePixelWidth: (int)Math.Ceiling(thumbW * 2));
            }
            else _preview.Clear();

            if (progressRatio is double ratio && double.IsFinite(ratio) && ratio > 0.0)
            {
                var clamped = Math.Clamp(ratio, 0.04, 1.0);
                _progressFillCol.Width = new GridLength(clamped, GridUnitType.Star);
                _progressRestCol.Width = new GridLength(Math.Max(0.0001, 1.0 - clamped), GridUnitType.Star);
                _progressBar.Visibility = Visibility.Visible;
            }
            else _progressBar.Visibility = Visibility.Collapsed;
        }

        _title.FontFamily = item.MediaKind is "article" or "novel" ? ParkTheme.SerifFont : ParkTheme.SansFont;
        _title.Text = item.Title;

        if (!string.IsNullOrEmpty(item.Subtitle))
        {
            _subtitle.Text = item.Subtitle;
            _subtitle.Visibility = Visibility.Visible;
        }
        else _subtitle.Visibility = Visibility.Collapsed;

        var meta = new List<string>(6);
        if (showSource) meta.Add(WorkCardBuilder.SourceLabel(item.Source, srcManifest));
        if (!string.IsNullOrEmpty(shelfStatus)) meta.Add(shelfStatus);
        if (!string.IsNullOrEmpty(item.Language)) meta.Add(item.Language);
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
            _meta.Text = string.Join(" · ", meta);
            _meta.Visibility = Visibility.Visible;
        }
        else _meta.Visibility = Visibility.Collapsed;

        if (titles is not null && item.Source is not ("local" or "tavern-session") && item.MediaKind != "bundle")
        {
            titles.Bind(Root, _title);
            if (_subtitle.Visibility == Visibility.Visible) titles.BindText(_subtitle);
        }

        var source = WorkCardBuilder.SourceLabel(item.Source, srcManifest);
        var label = item.Title + " · " + source;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, label);
        ToolTipService.SetToolTip(Root, label);
    }
}
