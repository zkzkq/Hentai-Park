using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Windows.Foundation;

namespace Park.App.Controls;

/// <summary>
/// Single-pass aspect-ratio container that computes its child height directly in MeasureOverride,
/// eliminating SizeChanged height mutations and double layout passes on cover cards and thumbnails.
/// </summary>
internal sealed class AspectBox : Panel
{
    private double _aspect = CoverLayoutHelper.PortraitAspect;
    private double _fallbackWidth = 174;
    private double _minHeight;
    private double _maxHeight = double.PositiveInfinity;
    private bool _minHeightOnly;

    public double Aspect
    {
        get => _aspect;
        set
        {
            var clamped = Math.Clamp(double.IsFinite(value) && value > 0 ? value : CoverLayoutHelper.PortraitAspect, 0.5, 1.9);
            if (Math.Abs(_aspect - clamped) > 0.0001) { _aspect = clamped; InvalidateMeasure(); }
        }
    }

    public double FallbackWidth
    {
        get => _fallbackWidth;
        set { if (Math.Abs(_fallbackWidth - value) > 0.5) { _fallbackWidth = value; InvalidateMeasure(); } }
    }

    public double MinBoxHeight
    {
        get => _minHeight;
        set { if (Math.Abs(_minHeight - value) > 0.5) { _minHeight = value; InvalidateMeasure(); } }
    }

    public double MaxBoxHeight
    {
        get => _maxHeight;
        set { if (Math.Abs(_maxHeight - value) > 0.5) { _maxHeight = value; InvalidateMeasure(); } }
    }

    public bool MinHeightOnly
    {
        get => _minHeightOnly;
        set { if (_minHeightOnly != value) { _minHeightOnly = value; InvalidateMeasure(); } }
    }

    private double ComputeHeight(double width)
    {
        var w = width > 20 ? width : _fallbackWidth;
        var h = Math.Round(w / _aspect);
        if (_minHeight > 0) h = Math.Max(_minHeight, h);
        if (double.IsFinite(_maxHeight)) h = Math.Min(_maxHeight, h);
        return Math.Max(1, h);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = !double.IsInfinity(availableSize.Width) && availableSize.Width > 0
            ? availableSize.Width
            : _fallbackWidth;
        var targetHeight = ComputeHeight(width);

        if (_minHeightOnly)
        {
            double maxH = targetHeight;
            foreach (var child in Children)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
                maxH = Math.Max(maxH, child.DesiredSize.Height);
            }
            return new Size(width, maxH);
        }

        foreach (var child in Children)
            child.Measure(new Size(width, targetHeight));
        return new Size(width, targetHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width > 0 ? finalSize.Width : _fallbackWidth;
        var height = _minHeightOnly ? Math.Max(ComputeHeight(width), finalSize.Height) : ComputeHeight(width);
        var rect = new Rect(0, 0, width, height);
        foreach (var child in Children)
            child.Arrange(rect);
        return new Size(width, height);
    }
}

/// <summary>
/// Responsive card grid that computes column count and fluid item width in MeasureOverride,
/// avoiding SizeChanged width mutations that cascade into child cover height re-layouts.
/// </summary>
internal sealed class FluidCardGridPanel : Panel
{
    public double Aspect { get; set; } = CoverLayoutHelper.PortraitAspect;
    public double HorizontalSpacing { get; set; } = 10;
    public double VerticalSpacing { get; set; } = 14;
    public int? FixedColumns { get; set; }

    private int _columns = 4;
    private double _itemWidth = 186;
    private readonly List<double> _rowHeights = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = !double.IsInfinity(availableSize.Width) && availableSize.Width > 100
            ? availableSize.Width
            : 960;
        _columns = CoverLayoutHelper.ComputeGridColumns(width, Aspect, FixedColumns);
        _itemWidth = CoverLayoutHelper.ComputeFluidItemWidth(width, _columns, HorizontalSpacing);
        _rowHeights.Clear();

        int col = 0;
        double rowH = 0;
        double totalHeight = 0;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                child.Measure(new Size(0, 0));
                continue;
            }
            child.Measure(new Size(_itemWidth, double.PositiveInfinity));
            rowH = Math.Max(rowH, child.DesiredSize.Height);
            if (++col == _columns)
            {
                _rowHeights.Add(rowH);
                totalHeight += rowH + VerticalSpacing;
                col = 0;
                rowH = 0;
            }
        }

        if (col > 0)
        {
            _rowHeights.Add(rowH);
            totalHeight += rowH;
        }
        else if (_rowHeights.Count > 0)
        {
            totalHeight -= VerticalSpacing;
        }

        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width, Math.Max(0, totalHeight));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width > 100 ? finalSize.Width : 960;
        var columns = Math.Max(1, _columns);
        var itemWidth = CoverLayoutHelper.ComputeFluidItemWidth(width, columns, HorizontalSpacing);

        int col = 0;
        int row = 0;
        double y = 0;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var rowH = row < _rowHeights.Count ? _rowHeights[row] : child.DesiredSize.Height;
            var x = col * (itemWidth + HorizontalSpacing);
            child.Arrange(new Rect(x, y, itemWidth, child.DesiredSize.Height));
            if (++col == columns)
            {
                col = 0;
                y += rowH + VerticalSpacing;
                row++;
            }
        }

        return new Size(finalSize.Width, Math.Max(finalSize.Height, y));
    }
}

/// <summary>
/// Single-pass responsive two-column / stacked detail hero panel.
/// Eliminates SizeChanged mutations on Grid ColumnDefinitions, Grid.SetRow/Column, and cover dimensions.
/// </summary>
internal sealed class DetailHeroPanel : Panel
{
    public double CoverWidth { get; set; } = 220;
    public double Aspect { get; set; } = CoverLayoutHelper.PortraitAspect;
    public double ColumnSpacing { get; set; } = 20;
    public double StackedRowSpacing { get; set; } = 18;

    private bool _sideBySide;
    private double _coverW;
    private double _coverH;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2) return new Size(0, 0);
        var cover = Children[0];
        var right = Children[1];

        var width = !double.IsInfinity(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 960;
        var sideWidth = width - CoverWidth - ColumnSpacing;
        _sideBySide = width >= 720 && sideWidth >= 440 * ParkTheme.TextScaleFactor;

        var ratio = Math.Clamp(Aspect, 0.5, 1.9);
        var stackedHeight = Math.Clamp(width * 0.4, 132, 204);
        var targetWidth = _sideBySide ? CoverWidth : stackedHeight * ratio;
        _coverW = Math.Min(targetWidth, width);
        _coverH = Math.Min(420, _coverW / ratio);

        cover.Measure(new Size(_coverW, _coverH));
        if (_sideBySide)
        {
            right.Measure(new Size(Math.Max(0, sideWidth), double.PositiveInfinity));
            return new Size(width, Math.Max(_coverH, right.DesiredSize.Height));
        }

        right.Measure(new Size(width, double.PositiveInfinity));
        return new Size(width, _coverH + StackedRowSpacing + right.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2) return finalSize;
        var cover = Children[0];
        var right = Children[1];

        if (_sideBySide)
        {
            cover.Arrange(new Rect(0, 0, _coverW, _coverH));
            var rightX = CoverWidth + ColumnSpacing;
            var rightW = Math.Max(0, finalSize.Width - rightX);
            right.Arrange(new Rect(rightX, 0, rightW, right.DesiredSize.Height));
            return new Size(finalSize.Width, Math.Max(_coverH, right.DesiredSize.Height));
        }

        var coverX = Math.Max(0, (finalSize.Width - _coverW) / 2);
        cover.Arrange(new Rect(coverX, 0, _coverW, _coverH));
        right.Arrange(new Rect(0, _coverH + StackedRowSpacing, finalSize.Width, right.DesiredSize.Height));
        return new Size(finalSize.Width, _coverH + StackedRowSpacing + right.DesiredSize.Height);
    }
}

/// <summary>
/// Responsive label + control setting row.
/// Avoids SizeChanged Grid row/column/width mutations across dozens of setting rows.
/// </summary>
internal sealed class SettingRowPanel : Panel
{
    public double StackThreshold { get; set; } = 390;
    public double ColumnSpacing { get; set; } = 16;
    public double RowSpacing { get; set; } = 8;
    public double WideControlWidth { get; set; } = double.NaN;

    private bool _stacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2) return new Size(0, 0);
        var caption = Children[0];
        var control = Children[1];
        var width = !double.IsInfinity(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 700;
        _stacked = width < StackThreshold * CoverLayoutHelper.TextScaleFactor();
        // A translated picker or checkbox needs its full label. Let plain captions wrap as usual.
        if (!_stacked && (caption is Control || control is ComboBox))
        {
            var available = new Size(width, double.PositiveInfinity);
            caption.Measure(available);
            control.Measure(available);
            _stacked = caption.DesiredSize.Width + ColumnSpacing + control.DesiredSize.Width > width;
        }

        if (_stacked)
        {
            caption.Measure(new Size(width, double.PositiveInfinity));
            control.Measure(new Size(width, double.PositiveInfinity));
            return new Size(width, caption.DesiredSize.Height + RowSpacing + control.DesiredSize.Height);
        }

        var controlBudget = double.IsNaN(WideControlWidth) ? width : Math.Min(WideControlWidth, width);
        control.Measure(new Size(controlBudget, double.PositiveInfinity));
        var actualControlW = double.IsNaN(WideControlWidth) ? control.DesiredSize.Width : Math.Min(WideControlWidth, width);
        var captionW = Math.Max(0, width - actualControlW - ColumnSpacing);
        caption.Measure(new Size(captionW, double.PositiveInfinity));
        return new Size(width, Math.Max(caption.DesiredSize.Height, control.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2) return finalSize;
        var caption = Children[0];
        var control = Children[1];

        if (_stacked)
        {
            var capH = caption.DesiredSize.Height;
            caption.Arrange(new Rect(0, 0, finalSize.Width, capH));
            control.Arrange(new Rect(0, capH + RowSpacing, finalSize.Width, control.DesiredSize.Height));
            return new Size(finalSize.Width, capH + RowSpacing + control.DesiredSize.Height);
        }

        var controlW = double.IsNaN(WideControlWidth) ? control.DesiredSize.Width : Math.Min(WideControlWidth, finalSize.Width);
        var captionW = Math.Max(0, finalSize.Width - controlW - ColumnSpacing);
        var rowH = Math.Max(caption.DesiredSize.Height, control.DesiredSize.Height);
        var capY = Math.Max(0, (rowH - caption.DesiredSize.Height) / 2);
        var ctrlY = Math.Max(0, (rowH - control.DesiredSize.Height) / 2);
        caption.Arrange(new Rect(0, capY, captionW, caption.DesiredSize.Height));
        control.Arrange(new Rect(Math.Max(0, finalSize.Width - controlW), ctrlY, controlW, control.DesiredSize.Height));
        return new Size(finalSize.Width, rowH);
    }
}

/// <summary>
/// Single-pass aligned tag-group list (namespace label + flowing tag chips, plus optional status line).
/// Eliminates DetailTagSearch.Groups SizeChanged layout thrashing.
/// </summary>
internal sealed class TagGroupsPanel : Panel
{
    public sealed class GroupRow
    {
        public required TextBlock Label { get; init; }
        public required FlowWrapPanel Tags { get; init; }
    }

    private readonly List<object> _entries = [];
    public double RowSpacing { get; set; } = 4;

    private double _labelWidth = 48;
    private bool _stacked;

    public FlowWrapPanel AddGroup(TextBlock label, FlowWrapPanel tags)
    {
        var row = new GroupRow { Label = label, Tags = tags };
        _entries.Add(row);
        Children.Add(label);
        Children.Add(tags);
        return tags;
    }

    public void AddFullWidth(UIElement element)
    {
        _entries.Add(element);
        Children.Add(element);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = !double.IsInfinity(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : 640;
        var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);

        double maxLabel = 48;
        foreach (var entry in _entries)
        {
            if (entry is not GroupRow row) continue;
            row.Label.Measure(natural);
            maxLabel = Math.Max(maxLabel, row.Label.DesiredSize.Width + 4);
        }
        _labelWidth = maxLabel;
        _stacked = maxLabel > width / 3.0;

        double totalHeight = 0;
        int visibleEntries = 0;
        foreach (var entry in _entries)
        {
            if (entry is GroupRow row)
            {
                if (_stacked)
                {
                    row.Label.Measure(new Size(width, double.PositiveInfinity));
                    row.Tags.Measure(new Size(width, double.PositiveInfinity));
                    totalHeight += row.Label.DesiredSize.Height + 4 + row.Tags.DesiredSize.Height;
                }
                else
                {
                    row.Label.Measure(new Size(_labelWidth, double.PositiveInfinity));
                    row.Tags.Measure(new Size(Math.Max(0, width - _labelWidth), double.PositiveInfinity));
                    totalHeight += Math.Max(row.Label.DesiredSize.Height, row.Tags.DesiredSize.Height);
                }
                visibleEntries++;
            }
            else if (entry is UIElement el)
            {
                el.Measure(new Size(width, double.PositiveInfinity));
                if (el.Visibility != Visibility.Collapsed)
                {
                    totalHeight += el.DesiredSize.Height;
                    visibleEntries++;
                }
            }
        }

        if (visibleEntries > 1) totalHeight += RowSpacing * (visibleEntries - 1);
        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width > 0 ? finalSize.Width : 640;
        double y = 0;
        bool first = true;

        foreach (var entry in _entries)
        {
            if (entry is GroupRow row)
            {
                if (!first) y += RowSpacing;
                first = false;
                if (_stacked)
                {
                    row.Label.Arrange(new Rect(0, y, width, row.Label.DesiredSize.Height));
                    y += row.Label.DesiredSize.Height + 4;
                    row.Tags.Arrange(new Rect(0, y, width, row.Tags.DesiredSize.Height));
                    y += row.Tags.DesiredSize.Height;
                }
                else
                {
                    var h = Math.Max(row.Label.DesiredSize.Height, row.Tags.DesiredSize.Height);
                    row.Label.Arrange(new Rect(0, y, _labelWidth, row.Label.DesiredSize.Height));
                    row.Tags.Arrange(new Rect(_labelWidth, y, Math.Max(0, width - _labelWidth), row.Tags.DesiredSize.Height));
                    y += h;
                }
            }
            else if (entry is UIElement el && el.Visibility != Visibility.Collapsed)
            {
                if (!first) y += RowSpacing;
                first = false;
                el.Arrange(new Rect(0, y, width, el.DesiredSize.Height));
                y += el.DesiredSize.Height;
            }
        }

        return new Size(finalSize.Width, y);
    }
}

// Keep the switch adjacent to the name when the other commands need a full row.
internal sealed class SourceRowPanel : Panel
{
    private bool _stacked;
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 3) return default;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 960;
        var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var (info, commands, toggle) = (Children[0], Children[1], Children[2]);
        toggle.Measure(natural);
        commands.Measure(natural);
        var budget = width - toggle.DesiredSize.Width - 12;
        // Fractional DPI can return 219.99998 for a 220 epx slot.
        _stacked = Math.Round(budget - commands.DesiredSize.Width - 12, 3) < 220;
        if (_stacked) commands.Measure(new Size(width, double.PositiveInfinity));
        else budget -= commands.DesiredSize.Width + 12;
        info.Measure(new Size(Math.Max(0, budget), double.PositiveInfinity));
        var height = Math.Max(info.DesiredSize.Height, toggle.DesiredSize.Height);
        return new Size(width, _stacked ? height + 8 + commands.DesiredSize.Height : Math.Max(height, commands.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 3) return finalSize;
        var (info, commands, toggle) = (Children[0], Children[1], Children[2]);
        var height = _stacked ? Math.Max(info.DesiredSize.Height, toggle.DesiredSize.Height) : finalSize.Height;
        var end = Math.Max(0, finalSize.Width - toggle.DesiredSize.Width);
        toggle.Arrange(new Rect(end, 0, toggle.DesiredSize.Width, height));
        var x = Math.Max(0, end - 12 - commands.DesiredSize.Width);
        commands.Arrange(_stacked ? new Rect(0, height + 8, finalSize.Width, commands.DesiredSize.Height)
            : new Rect(x, 0, commands.DesiredSize.Width, height));
        info.Arrange(new Rect(0, 0, Math.Max(0, (_stacked ? end : x) - 12), height));
        return finalSize;
    }
}
