using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Park.Core.Localization;

namespace Park.App.Views;

internal static class WorkHeading
{
    internal static StackPanel Create(string original, string? subtitle)
    {
        var panel = new StackPanel { Spacing = 6 };
        var title = ParkKit.SerifHeader(original);
        var secondary = string.IsNullOrWhiteSpace(subtitle) || subtitle == original ? null : new TextBlock
        {
            Text = subtitle, FontFamily = ParkTheme.SansFont, FontSize = 14,
            Foreground = ParkTheme.Current.OnSurfaceVariant,
        };
        var toggle = new HyperlinkButton
        {
            HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0),
            Visibility = Visibility.Collapsed,
        };
        var expanded = false;
        // Keep selection and the translation binding on the same native text blocks.
        // The probe stays unconstrained by the user's current disclosure state.
        var probe = new TextBlock { TextWrapping = TextWrapping.Wrap };
        bool Overflows(TextBlock block, double size, int lines)
        {
            probe.Text = block.Text;
            probe.FontFamily = block.FontFamily;
            probe.FontWeight = block.FontWeight;
            probe.FontSize = size;
            probe.FlowDirection = block.FlowDirection;
            var available = new Windows.Foundation.Size(panel.ActualWidth, double.PositiveInfinity);
            probe.MaxLines = 0;
            probe.Measure(available);
            var height = probe.DesiredSize.Height;
            probe.MaxLines = lines;
            probe.Measure(available);
            return height > probe.DesiredSize.Height + 0.5;
        }
        void Refresh()
        {
            if (panel.ActualWidth <= 0) return;
            var compact = panel.ActualWidth < 480;
            double normal = compact ? 22 : 26;
            title.FontSize = Overflows(title, normal, 2) ? (compact ? 18 : 22) : normal;
            var clipped = Overflows(title, title.FontSize, 4) ||
                (secondary != null && Overflows(secondary, secondary.FontSize, 2));
            if (!clipped) expanded = false;
            title.MaxLines = expanded ? 0 : 4;
            if (secondary != null) secondary.MaxLines = expanded ? 0 : 2;
            toggle.Content = L.Tr(expanded ? "收起" : "展开");
            toggle.Visibility = clipped ? Visibility.Visible : Visibility.Collapsed;
        }
        void Add(TextBlock block)
        {
            block.TextWrapping = TextWrapping.Wrap;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            block.IsTextSelectionEnabled = true;
            ToolTipService.SetToolTip(block, new TextBlock
            {
                Text = block.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 480,
            });
            panel.Children.Add(block);
            block.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => Refresh());
            DiscoveryTitles.Shared.BindText(block);
        }
        Add(title);
        if (secondary != null) Add(secondary);
        panel.Children.Add(toggle);
        toggle.Click += (_, _) => { expanded = !expanded; Refresh(); };
        panel.SizeChanged += (_, _) => Refresh();
        return panel;
    }
}
