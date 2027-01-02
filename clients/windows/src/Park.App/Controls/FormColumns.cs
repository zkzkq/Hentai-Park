using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Park.App.Controls;

// Equal-width fields keep their labels attached. Stack the whole group on small viewports.
internal sealed class FormColumns : Panel
{
    internal double Gap { get; init; } = 12;
    private bool stacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Children.Count;
        if (count == 0) return default;
        var min = 152 * CoverLayoutHelper.TextScaleFactor();
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : min * count + Gap * (count - 1);
        stacked = width < min * count + Gap * (count - 1);
        var column = stacked ? width : (width - Gap * (count - 1)) / count;
        double height = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(column, double.PositiveInfinity));
            height = stacked ? height + child.DesiredSize.Height : Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height + (stacked ? Gap * (count - 1) : 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;
        double offset = 0;
        var column = Math.Max(0, (finalSize.Width - Gap * (Children.Count - 1)) / Children.Count);
        foreach (var child in Children)
        {
            var height = child.DesiredSize.Height;
            child.Arrange(stacked ? new Rect(0, offset, finalSize.Width, height)
                : new Rect(offset, 0, column, finalSize.Height));
            offset += (stacked ? height : column) + Gap;
        }
        return finalSize;
    }
}
