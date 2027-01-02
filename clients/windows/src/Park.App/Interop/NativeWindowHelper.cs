using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.Security.Credentials.UI;
using WinRT.Interop;

namespace Park.App.Interop;

public static partial class NativeWindowHelper
{
    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint WM_NCDESTROY = 0x0082;
    private const nuint ThemeSubclassId = 0x48505448; // "HPTH"

    private static readonly Dictionary<nint, Action> ThemeCallbacks = new();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hWnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Frame(int Left, int Top, int Right, int Bottom);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out Frame frame, int size);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint handle);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(nint hwnd, nint region, int redraw);

    // Exclude invisible resize borders, especially the overhang of a maximized window.
    internal static Frame VisibleFrame(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<Frame>()) == 0
            ? frame : default;

    internal static bool ClipWindow(nint hwnd, Frame frame)
    {
        var region = CreateRectRgn(frame.Left, frame.Top, frame.Right, frame.Bottom);
        if (region == 0) return false;
        if (SetWindowRgn(hwnd, region, 1) != 0) return true; // Windows owns the region on success.
        DeleteObject(region);
        return false;
    }

    internal static void ClearWindowClip(nint hwnd) => SetWindowRgn(hwnd, 0, 1);

    internal static void SetFullScreen(nint hwnd, AppWindow window, bool full)
    {
        // Reapplying the default presenter can trigger a second, outward maximize animation.
        // This DWM attribute is write-only. Limit it to the synchronous presenter switch.
        int disable = 1, enable = 0;
        var applied = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disable, sizeof(int)) == 0;
        try { window.SetPresenter(full ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default); }
        finally
        {
            if (applied) DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref enable, sizeof(int));
        }
    }

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SetWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool RemoveWindowSubclass(
        nint hWnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe nint ThemeSubclassProc(
        nint hWnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        try
        {
            if (msg == WM_SETTINGCHANGE)
            {
                var setting = lParam == 0 ? null : Marshal.PtrToStringUni(lParam);
                if (setting is "ImmersiveColorSet" or "WindowsThemeElement" or "AppsUseLightTheme"
                    || (setting is null && wParam == 0))
                {
                    Action? callback;
                    lock (ThemeCallbacks)
                    {
                        ThemeCallbacks.TryGetValue(hWnd, out callback);
                    }
                    callback?.Invoke();
                }
            }
            else if (msg == WM_NCDESTROY)
            {
                lock (ThemeCallbacks)
                {
                    ThemeCallbacks.Remove(hWnd);
                }
                RemoveWindowSubclass(hWnd, &ThemeSubclassProc, uIdSubclass);
            }
        }
        catch
        {
            // Never let a managed exception cross an UnmanagedCallersOnly Win32 boundary.
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    internal static unsafe void RegisterThemeChangeListener(Window window, Action onChanged)
    {
        var hwnd = GetHwnd(window);
        if (hwnd == 0) return;
        bool install;
        lock (ThemeCallbacks)
        {
            install = !ThemeCallbacks.ContainsKey(hwnd);
            ThemeCallbacks[hwnd] = onChanged;
        }
        if (install && !SetWindowSubclass(hwnd, &ThemeSubclassProc, ThemeSubclassId, 0))
        {
            lock (ThemeCallbacks)
            {
                ThemeCallbacks.Remove(hwnd);
            }
        }
    }

    internal static unsafe void UnregisterThemeChangeListener(Window window)
    {
        var hwnd = GetHwnd(window);
        if (hwnd == 0) return;
        bool removed;
        lock (ThemeCallbacks)
        {
            removed = ThemeCallbacks.Remove(hwnd);
        }
        if (removed)
        {
            RemoveWindowSubclass(hwnd, &ThemeSubclassProc, ThemeSubclassId);
        }
    }

    public static nint GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    [LibraryImport("user32.dll")]
    internal static partial uint GetDoubleClickTime();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    internal static void Hide(Window window) => ShowWindow(GetHwnd(window), 0);
    internal static void Show(Window window)
    {
        var hwnd = GetHwnd(window);
        // Preserve maximized window state when restoring from the system tray.
        ShowWindow(hwnd, IsIconic(hwnd) ? 9 : 5);
        SetForegroundWindow(hwnd);
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string caption, uint flags);

    // 此时还没有可供 WinUI ContentDialog 附着的窗口，等用户确认后再退出应用。
    internal static void ShowStartupError(string message, bool rightToLeft)
    {
        const uint iconError = 0x10, right = 0x80000, rtlReading = 0x100000;
        MessageBoxW(0, message, "HentaiPark", iconError | (rightToLeft ? right | rtlReading : 0u));
    }

    public static AppWindow GetAppWindow(Window window)
    {
        var hwnd = GetHwnd(window);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(windowId);
    }

    /// <summary>
    /// Hardware-level anti-screenshot / screen-recording protection (Windows 10 2004+ / Windows 11).
    /// Equivalent to Android WindowManager.LayoutParams.FLAG_SECURE.
    /// </summary>
    public static bool ApplySecureScreen(Window window, bool enabled)
    {
        var hwnd = GetHwnd(window);
        if (hwnd == 0) return false;
        return SetWindowDisplayAffinity(hwnd, enabled ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
    }

    public static void ConfigureCustomTitleBar(Window window, UIElement customTitleBarElement, bool isDark)
    {
        var hwnd = GetHwnd(window);
        if (hwnd != 0)
        {
            var dark = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }

        var appWindow = GetAppWindow(window);
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(customTitleBarElement);

        var titleBar = appWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        var fg = isDark ? Windows.UI.Color.FromArgb(255, 236, 233, 227) : Windows.UI.Color.FromArgb(255, 31, 30, 28);
        var muted = isDark ? Windows.UI.Color.FromArgb(255, 163, 158, 148) : Windows.UI.Color.FromArgb(255, 98, 94, 87);
        var hoverBg = isDark ? Windows.UI.Color.FromArgb(24, 255, 255, 255) : Windows.UI.Color.FromArgb(20, 0, 0, 0);

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = fg;
        titleBar.ButtonInactiveForegroundColor = muted;
        titleBar.ButtonHoverBackgroundColor = hoverBg;
        titleBar.ButtonHoverForegroundColor = fg;
        titleBar.ButtonPressedBackgroundColor = hoverBg;
        titleBar.ButtonPressedForegroundColor = fg;
    }

    public static void ResizeWindow(Window window, int width, int height)
    {
        var appWindow = GetAppWindow(window);
        appWindow.Resize(new SizeInt32(width, height));
    }

    public static bool ToggleCompactOverlay(Window window)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            return false;
        }
        try
        {
            appWindow.SetPresenter(CompactOverlayPresenter.Create());
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> IsWindowsHelloAvailableAsync()
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            return availability == UserConsentVerifierAvailability.Available;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> AuthenticateWindowsHelloAsync(Window owner, string reason)
    {
        try
        {
            var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(GetHwnd(owner), reason);
            return result == UserConsentVerificationResult.Verified;
        }
        catch
        {
            return false;
        }
    }
}
