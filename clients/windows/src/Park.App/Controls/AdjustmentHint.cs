using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;

namespace Park.App.Controls;

// Continuous adjustments replace one local value, independently of actionable notifications.
internal sealed class AdjustmentHint : Grid
{
    private readonly TextBlock value = new()
    {
        FontFamily = ParkTheme.SansFont, FontWeight = FontWeights.SemiBold, FontSize = 15,
        Foreground = ParkTheme.Current.OnSurface, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
    };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer timer;
    private string? held;

    internal AdjustmentHint()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(12, 16, 12, 0);
        Padding = new Thickness(14, 8, 14, 8);
        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1);
        BorderBrush = ParkTheme.Current.OutlineVariant;
        Background = ParkTheme.Current.ContainerHigh;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(value, AutomationLiveSetting.Polite);
        Children.Add(value);
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1100);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Display(held);
        Unloaded += (_, _) => Clear();
    }

    internal void Show(string text)
    {
        Display(text);
        timer.Stop();
        timer.Start();
    }

    internal void Hold(string? text)
    {
        if (text != null) timer.Stop();
        held = text;
        if (!timer.IsRunning) Display(held);
    }

    internal void Clear()
    {
        timer.Stop();
        Hold(null);
    }

    private void Display(string? text)
    {
        value.Text = text ?? "";
        Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }
}
