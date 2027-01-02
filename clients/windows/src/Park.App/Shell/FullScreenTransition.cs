using System.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Park.App.Interop;
using Park.App.Theme;
using DisplayMode = Park.App.Shell.MainWindow.DisplayMode;
using Frame = Park.App.Interop.NativeWindowHelper.Frame;

namespace Park.App.Shell;

// Keep the live reader in the full-screen presenter throughout both directions.
// Only its visible frame and composition transform change between layout passes.
internal sealed class FullScreenTransition(
    nint hwnd, AppWindow window, FrameworkElement workspace, Action<DisplayMode> commit)
{
    private const double DurationMs = 150;
    private readonly CompositeTransform _transform = new();
    private DispatcherTimer? _deadline;
    private Frame _screen, _restored, _clip;
    private long _lastTick;
    private double _progress, _titleHeight;
    internal DisplayMode? PendingExit { get; private set; }

    internal void Enter(double titleHeight)
    {
        var frame = NativeWindowHelper.VisibleFrame(hwnd);
        _titleHeight = titleHeight * (workspace.XamlRoot?.RasterizationScale ?? 1);
        NativeWindowHelper.SetFullScreen(hwnd, window, true);
        _screen = NativeWindowHelper.VisibleFrame(hwnd);
        // Window regions are relative to the HWND in physical pixels. A window
        // can straddle monitors or be partly outside the current display.
        _restored = new(
            Math.Max(frame.Left, _screen.Left) - _screen.Left,
            Math.Max(frame.Top, _screen.Top) - _screen.Top,
            Math.Min(frame.Right, _screen.Right) - _screen.Left,
            Math.Min(frame.Bottom, _screen.Bottom) - _screen.Top);
        _progress = 0;
        AnimateTo(DisplayMode.FullScreen);
    }

    internal void AnimateTo(DisplayMode mode)
    {
        if (_deadline != null && (PendingExit ?? DisplayMode.FullScreen) == mode) return;
        PendingExit = mode == DisplayMode.FullScreen ? null : mode;
        if (!CanAnimate() || !DrawFrame())
        {
            Finish();
            return;
        }
        _lastTick = Stopwatch.GetTimestamp();
        if (_deadline == null)
        {
            // Rendering may stop when the window is hidden or minimized.
            _deadline = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DurationMs + 100) };
            _deadline.Tick += OnDeadline;
            CompositionTarget.Rendering += Render;
        }
        _deadline.Stop();
        _deadline.Start();
    }

    private bool CanAnimate() => ParkTheme.AnimationsEnabled && workspace.IsLoaded && window.IsVisible &&
        _restored.Right > _restored.Left && _restored.Bottom > _restored.Top + _titleHeight &&
        window.Presenter.Kind == AppWindowPresenterKind.FullScreen && NativeWindowHelper.VisibleFrame(hwnd) == _screen;

    private void OnDeadline(object? sender, object args) => Finish();

    private void Render(object? sender, object args)
    {
        var now = Stopwatch.GetTimestamp();
        var delta = Stopwatch.GetElapsedTime(_lastTick, now).TotalMilliseconds / DurationMs;
        _lastTick = now;
        _progress = Math.Clamp(_progress + (PendingExit == null ? delta : -delta), 0, 1);
        if (_progress is 0 or 1 || !CanAnimate() || !DrawFrame()) Finish();
    }

    private bool DrawFrame()
    {
        if (workspace.XamlRoot is not { } root) return false;
        var width = _screen.Right - _screen.Left;
        var height = _screen.Bottom - _screen.Top;
        var t = _progress * _progress * (3 - 2 * _progress);
        int Lerp(int start, int end) => (int)Math.Round(start + (end - start) * t);
        var frame = new Frame(Lerp(_restored.Left, 0), Lerp(_restored.Top, 0),
            Lerp(_restored.Right, width), Lerp(_restored.Bottom, height));
        if (frame != _clip)
        {
            if (!NativeWindowHelper.ClipWindow(hwnd, frame)) return false;
            _clip = frame;
        }

        // Leave room for the title bar even when the taskbar is hidden and a
        // maximized window has the same outer bounds as the screen.
        var top = frame.Top + (1 - t) * _titleHeight;
        var scale = Math.Min((double)(frame.Right - frame.Left) / width, (frame.Bottom - top) / height);
        var x = (frame.Left + frame.Right - width * scale) / 2;
        if (workspace.FlowDirection == FlowDirection.RightToLeft) x = width * (1 - scale) - x;
        _transform.ScaleX = _transform.ScaleY = scale;
        _transform.TranslateX = x / root.RasterizationScale;
        _transform.TranslateY = (top + frame.Bottom - height * scale) / (2 * root.RasterizationScale);
        if (workspace.RenderTransform != _transform) workspace.RenderTransform = _transform;
        return true;
    }

    internal void Finish()
    {
        if (PendingExit is { } target) commit(target);
        else Reset();
    }

    internal void Exit()
    {
        // Keep the last small frame clipped until Windows has restored the window.
        try { NativeWindowHelper.SetFullScreen(hwnd, window, false); }
        finally { Reset(); }
    }

    internal void Reset()
    {
        if (_deadline != null)
        {
            CompositionTarget.Rendering -= Render;
            _deadline.Stop();
            _deadline.Tick -= OnDeadline;
            _deadline = null;
        }
        PendingExit = null;
        _progress = 1;
        if (_clip == default) return;
        _clip = default;
        workspace.RenderTransform = null;
        NativeWindowHelper.ClearWindowClip(hwnd);
    }
}
