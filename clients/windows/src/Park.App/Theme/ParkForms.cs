using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.Core.Localization;

namespace Park.App.Theme;

public static partial class ParkKit
{
    internal static Button QuietButton(string label, Action? click = null)
    {
        var button = new Button
        {
            Content = label,
            FontFamily = ParkTheme.SansFont,
            Style = ParkTheme.SharedStyle("ParkQuietButtonStyle"),
        };
        if (click != null) button.Click += (_, _) => click();
        return button;
    }

    // The content requests a comfortable width without forcing the dialog past its host.
    internal static StackPanel Form(XamlRoot root, double width = 388)
    {
        var panel = new StackPanel { Spacing = 12, MaxWidth = width, Padding = new Thickness(0, 2, 4, 4) };
        void Resize(XamlRoot sender, XamlRootChangedEventArgs? _) =>
            panel.MinWidth = Math.Clamp(sender.Size.Width - 104, 0, width);
        Resize(root, null);
        panel.Loaded += (_, _) => { Resize(root, null); root.Changed += Resize; };
        panel.Unloaded += (_, _) => root.Changed -= Resize;
        return panel;
    }

    internal static Grid SectionHeading(string label, FrameworkElement? action = null)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = SerifHeader(label, 14);
        title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        row.Children.Add(title);
        if (action != null)
        {
            Grid.SetColumn(action, 1);
            row.Children.Add(action);
        }
        return row;
    }

    internal static CalendarDatePicker DateField(string label) => new()
    {
        Header = label, PlaceholderText = L.Tr("选择日期"), MinWidth = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    // Collapse only the caption. Keep the same command, focus target and automation peer.
    internal static void CompactCommands(FrameworkElement host, double threshold, params Button[] buttons)
    {
        var labels = new List<TextBlock>();
        foreach (var button in buttons)
        {
            if (button.Content is not StackPanel content || !content.Children.OfType<FontIcon>().Any() ||
                content.Children.OfType<TextBlock>().FirstOrDefault() is not { } label) continue;
            labels.Add(label);
            var ownTip = ToolTipService.GetToolTip(button) == null;
            var ownName = string.IsNullOrEmpty(AutomationProperties.GetName(button));
            void Update()
            {
                if (ownTip) ToolTipService.SetToolTip(button, label.Text);
                if (ownName) AutomationProperties.SetName(button, label.Text);
            }
            Update();
            label.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => Update());
        }
        void Arrange(double width)
        {
            var state = width > 0 && width < threshold * CoverLayoutHelper.TextScaleFactor()
                ? Visibility.Collapsed : Visibility.Visible;
            foreach (var label in labels)
                if (label.Visibility != state) label.Visibility = state;
        }
        host.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        Arrange(host.ActualWidth);
    }

    internal static Border Divider() => new()
    {
        Background = ParkTheme.Current.OutlineVariant, Height = 1, Margin = new Thickness(0, 4, 0, 4),
    };

    internal static Panel CheckFields(CheckBox first, CheckBox second)
    {
        var row = Fields(first, second);
        foreach (var check in row.Children.OfType<CheckBox>())
        {
            check.VerticalAlignment = VerticalAlignment.Center;
            if (check.Content is not string label) continue;
            check.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(check, label);
        }
        return row;
    }

    internal static Panel Fields(params FrameworkElement[] controls) => Fields(12, controls);

    internal static Panel Fields(double gap, params FrameworkElement[] controls)
    {
        var fields = new FormColumns { Gap = gap };
        foreach (var control in controls)
        {
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
            control.VerticalAlignment = VerticalAlignment.Bottom;
            fields.Children.Add(control);
        }
        return fields;
    }
}
