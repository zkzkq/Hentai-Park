using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;

namespace Park.App.Interop;

// WinUI 的内容窗口可能挡住直接挂在主窗口下的 WebView2。用自己的子窗口控制层级，
// 只覆盖网页区域，不依赖 WebView2 内部窗口的类名或创建顺序。
internal sealed partial class WebViewHost : IDisposable
{
    private const uint WS_CHILD = 0x40000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
    private const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
    private Rectangle? _bounds;
    internal nint Handle { get; private set; }

    internal WebViewHost(Window owner)
    {
        Handle = CreateWindowExW(0, "STATIC", null, WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            0, 0, 0, 0, NativeWindowHelper.GetHwnd(owner), 0, 0, 0);
        if (Handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal void Show(CoreWebView2Controller controller, Rectangle bounds)
    {
        if (_bounds == bounds) return;
        // 浏览器相对于子窗口布局。只有子窗口使用主窗口客户区中的坐标。
        controller.Bounds = new Rectangle(Point.Empty, bounds.Size);
        controller.IsVisible = true;
        // HWND_TOP 只改变同一父窗口中子窗口的顺序，不激活应用或置顶主窗口。
        if (!SetWindowPos(Handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        _bounds = bounds;
    }

    internal void Hide()
    {
        if (_bounds == null) return;
        ShowWindow(Handle, 0);
        _bounds = null;
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        DestroyWindow(Handle);
        Handle = 0;
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint exStyle, string className, string? name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(nint hwnd);
}
