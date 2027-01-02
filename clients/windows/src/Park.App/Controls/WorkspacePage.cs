using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Park.App.Controls;

// The shell mounts the active tab's navigation beside the page title.
internal class WorkspacePage : Grid
{
    internal bool UsesVisibleDomains { get; set; }
    internal Border HistoryHost { get; } = new() { VerticalAlignment = VerticalAlignment.Center };

    internal Grid WithHistory(FrameworkElement header)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.Children.Add(HistoryHost);
        SetColumn(header, 1);
        row.Children.Add(header);
        return row;
    }

    internal void SetScrollingBody(FrameworkElement title, FrameworkElement? actions, ScrollViewer scroll,
        double maxWidth = double.PositiveInfinity)
    {
        var heading = WithHistory(title);
        FrameworkElement header = actions == null ? heading : new HeaderPanel(heading, actions);
        header.MaxWidth = maxWidth;
        HorizontalStrip.ForwardVerticalWheel(header, () => scroll);
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        Children.Add(header);
        scroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        SetRow(scroll, 1);
        Children.Add(scroll);
        double lastInset = -1;
        void ApplyMargins(double width)
        {
            double inset = width < 720 ? 16 : 24;
            if (Math.Abs(inset - lastInset) < 0.1) return;
            lastInset = inset;
            header.Margin = new Thickness(inset, 12, inset, 12);
            scroll.MaxWidth = maxWidth + 2 * inset;
            scroll.Padding = new Thickness(inset, 0, inset, 0);
        }
        ApplyMargins(ActualWidth);
        SizeChanged += (_, args) => ApplyMargins(args.NewSize.Width);
    }

    internal void SetContentBody(FrameworkElement title, FrameworkElement? actions, FrameworkElement body,
        double maxWidth = double.PositiveInfinity, Func<ScrollViewer?>? wheelBody = null)
    {
        var heading = WithHistory(title);
        FrameworkElement header = actions == null ? heading : new HeaderPanel(heading, actions);
        header.MaxWidth = maxWidth;
        if (wheelBody is not null) HorizontalStrip.ForwardVerticalWheel(header, wheelBody);
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        Children.Add(header);
        SetRow(body, 1);
        Children.Add(body);
        void ApplyMargins(double width)
        {
            double inset = width < 720 ? 16 : 24;
            header.Margin = new Thickness(inset, 12, inset, 12);
            if (body is Control control && body is not ListViewBase)
                control.Padding = new Thickness(inset, 0, inset, 0);
            else if (body is Panel)
                body.Margin = new Thickness(inset, 0, inset, 0);
            // Only padding is inside the width cap. A panel's margin is already outside it.
            if (!double.IsInfinity(maxWidth))
                body.MaxWidth = body is Control and not ListViewBase ? maxWidth + 2 * inset : maxWidth;
        }
        ApplyMargins(ActualWidth);
        SizeChanged += (_, args) => ApplyMargins(args.NewSize.Width);
    }

    // When actions move below the title, give them the entire width, including
    // the space occupied by Back and Forward on the first line.
    private sealed class HeaderPanel : Panel
    {
        private readonly FrameworkElement _title;
        private readonly FrameworkElement _actions;
        private bool _stacked;

        internal HeaderPanel(FrameworkElement title, FrameworkElement actions)
        {
            _title = title;
            _actions = actions;
            Children.Add(title);
            Children.Add(actions);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _title.Measure(natural);
            _actions.Measure(natural);
            var width = _title.DesiredSize.Width + 12 + _actions.DesiredSize.Width;
            _stacked = width > availableSize.Width;
            if (!_stacked) return new Size(width, Math.Max(_title.DesiredSize.Height, _actions.DesiredSize.Height));
            _title.Measure(availableSize);
            _actions.Measure(availableSize);
            return new Size(availableSize.Width, _title.DesiredSize.Height + 8 + _actions.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var tools = _actions.DesiredSize;
            var heading = _title.DesiredSize;
            if (_stacked)
            {
                _title.Arrange(new Rect(0, 0, finalSize.Width, heading.Height));
                _actions.Arrange(new Rect(0, heading.Height + 8, finalSize.Width, tools.Height));
                return finalSize;
            }
            var titleWidth = Math.Max(0, finalSize.Width - tools.Width - 12);
            _title.Arrange(new Rect(0, Math.Max(0, (finalSize.Height - heading.Height) / 2), titleWidth, heading.Height));
            _actions.Arrange(new Rect(finalSize.Width - tools.Width,
                Math.Max(0, (finalSize.Height - tools.Height) / 2), tools.Width, tools.Height));
            return finalSize;
        }
    }
}
