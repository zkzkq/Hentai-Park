using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Park.App.Views;

internal static class VerticalSwipe
{
    internal static void Attach(Border frame, FrameworkElement picture, Func<object, bool> allowed, Action<int> move)
    {
        uint? pointer = null;
        Point start = default;
        bool vertical = false;
        var offset = new TranslateTransform();
        picture.RenderTransform = offset;

        void Cancel()
        {
            pointer = null;
            offset.Y = 0;
            vertical = false;
        }
        frame.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (pointer != null) { Cancel(); picture.ReleasePointerCaptures(); return; }
            var point = e.GetCurrentPoint(frame);
            // Capture on the picture so a fast mouse drag can leave its bounds,
            // while normal clicks still reach its tap and double-tap handlers.
            if (e.KeyModifiers != Windows.System.VirtualKeyModifiers.None ||
                !point.Properties.IsLeftButtonPressed || point.Properties.IsRightButtonPressed ||
                !allowed(e.OriginalSource) || !picture.CapturePointer(e.Pointer)) return;
            pointer = e.Pointer.PointerId;
            start = point.Position;
        }), true);
        frame.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            var point = e.GetCurrentPoint(frame).Position;
            var dx = Math.Abs(point.X - start.X);
            var dy = point.Y - start.Y;
            if (!vertical)
            {
                if (Math.Max(dx, Math.Abs(dy)) < 12) return;
                if (Math.Abs(dy) < dx * 1.35)
                {
                    Cancel();
                    picture.ReleasePointerCapture(e.Pointer);
                    return;
                }
                vertical = true;
            }
            offset.Y = Math.Clamp(dy * .35, -80, 80);
            e.Handled = true;
        }), true);
        frame.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            var end = e.GetCurrentPoint(frame).Position;
            var dy = end.Y - start.Y;
            var commit = Math.Abs(dy) >= Math.Clamp(frame.ActualHeight * .12, 40, 96)
                && Math.Abs(dy) >= Math.Abs(end.X - start.X) * 1.35;
            e.Handled |= vertical || commit;
            Cancel();
            picture.ReleasePointerCapture(e.Pointer);
            if (commit) move(-Math.Sign(dy));
        }), true);
        void Lost(object sender, PointerRoutedEventArgs e)
        {
            if (pointer == e.Pointer.PointerId) Cancel();
        }
        picture.PointerCanceled += Lost;
        picture.PointerCaptureLost += Lost;
        picture.Unloaded += (_, _) => Cancel();
    }
}
