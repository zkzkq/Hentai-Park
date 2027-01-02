using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;

namespace Park.App.Controls;

/// <summary>
/// Genuine flowing wrap layout where every child sizes to its own content width
/// and wraps naturally to subsequent lines (unlike GridView/ItemsWrapGrid which
/// locks all cells to the first item's width).
/// </summary>
public sealed class FlowWrapPanel : Panel
{
    public double HorizontalSpacing { get; set; } = 6;
    public double VerticalSpacing { get; set; } = 6;
    public bool BalanceActions { get; init; }

    // WinUI rounds the arranged width to device pixels. Reusing the measured
    // breaks and line heights prevents fractional differences and ensures
    // every child aligns against the full height of its final line.
    private readonly List<int> _breaks = [];
    private readonly List<double> _lineHeights = [];
    internal int MeasuredRows => _lineHeights.Count;

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? double.PositiveInfinity
            : availableSize.Width;

        _breaks.Clear();
        _lineHeights.Clear();
        int visible = 0;
        // For a toolbar ending in 3+1 (or longer), keep the last two commands
        // together if they fit. Leave feeds, chips and selection lists in source order.
        int lastCommand = -1;
        if (BalanceActions)
        {
            for (var i = Children.Count - 1; i >= 0; i--)
                if (Children[i].Visibility == Visibility.Visible) { lastCommand = i; break; }
        }
        double previousWidth = 0, previousHeight = 0, heightBeforePrevious = 0;
        double lineWidth = 0;
        double lineHeight = 0;
        double totalWidth = 0;
        double totalHeight = 0;

        for (var index = 0; index < Children.Count; index++)
        {
            var child = Children[index];
            // A collapsed child must finish measurement so showing it invalidates this panel.
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            if (child.Visibility == Visibility.Collapsed) continue;
            var desired = child.DesiredSize;

            if (lineWidth > 0 && lineWidth + HorizontalSpacing + desired.Width > maxWidth)
            {
                var lineStart = _breaks.Count == 0 ? 0 : _breaks[^1];
                if (index == lastCommand && visible - lineStart >= 3 &&
                    previousWidth + HorizontalSpacing + desired.Width <= maxWidth)
                {
                    _breaks.Add(visible - 1);
                    _lineHeights.Add(heightBeforePrevious);
                    totalWidth = Math.Max(totalWidth, lineWidth - previousWidth - HorizontalSpacing);
                    totalHeight += heightBeforePrevious + VerticalSpacing;
                    lineWidth = previousWidth + HorizontalSpacing + desired.Width;
                    lineHeight = Math.Max(previousHeight, desired.Height);
                    visible++;
                    continue;
                }
                _breaks.Add(visible);
                _lineHeights.Add(lineHeight);
                totalWidth = Math.Max(totalWidth, lineWidth);
                totalHeight += lineHeight + VerticalSpacing;
                lineWidth = desired.Width;
                lineHeight = desired.Height;
            }
            else
            {
                heightBeforePrevious = lineHeight;
                if (lineWidth > 0) lineWidth += HorizontalSpacing;
                lineWidth += desired.Width;
                lineHeight = Math.Max(lineHeight, desired.Height);
            }
            previousWidth = desired.Width;
            previousHeight = desired.Height;
            visible++;
        }

        if (visible > 0) _lineHeights.Add(lineHeight);
        totalWidth = Math.Max(totalWidth, lineWidth);
        totalHeight += lineHeight;
        return new Size(
            double.IsInfinity(maxWidth) ? totalWidth : Math.Min(maxWidth, totalWidth),
            totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var maxWidth = finalSize.Width > 0 ? finalSize.Width : double.PositiveInfinity;
        int visible = 0, line = 0;
        double x = 0;
        double y = 0;
        double currentRowHeight = _lineHeights.Count > 0 ? _lineHeights[0] : 0;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var desired = child.DesiredSize;
            var childWidth = Math.Min(desired.Width, maxWidth);

            if (line < _breaks.Count && visible == _breaks[line])
            {
                y += currentRowHeight + VerticalSpacing;
                line++;
                x = 0;
                currentRowHeight = line < _lineHeights.Count ? _lineHeights[line] : desired.Height;
            }

            if (x > 0) x += HorizontalSpacing;
            var rowHeight = Math.Max(currentRowHeight, desired.Height);
            var arrangedY = y;
            var align = child is FrameworkElement fe ? fe.VerticalAlignment : VerticalAlignment.Center;
            if (rowHeight > desired.Height)
            {
                arrangedY = align switch
                {
                    VerticalAlignment.Top => y,
                    VerticalAlignment.Bottom => y + (rowHeight - desired.Height),
                    _ => y + (rowHeight - desired.Height) / 2,
                };
            }
            child.Arrange(new Rect(x, arrangedY, childWidth, desired.Height));
            visible++;
            x += childWidth;
        }

        return new Size(finalSize.Width, visible > 0 ? y + currentRowHeight : 0);
    }
}
