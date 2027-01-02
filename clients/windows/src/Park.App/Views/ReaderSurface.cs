using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using DisplayMode = Park.App.Shell.MainWindow.DisplayMode;
using Park.App.Shell;
using Park.Core.Localization;
using Windows.System;

namespace Park.App.Views;

internal sealed class ReaderSurface : Grid
{
    internal Action? RefreshLabels { get; set; }
    internal Microsoft.Win32.SafeHandles.SafeFileHandle? DisplayRequest { get; set; }

    internal static bool AcceptsShortcut(MainWindow window, KeyRoutedEventArgs args, bool allowShiftSpace = false)
    {
        if (args.Handled || window.IsGated || !window.IsActiveWindow) return false;
        foreach (var modifier in new[] { VirtualKey.Menu, VirtualKey.Control, VirtualKey.Shift, VirtualKey.LeftWindows, VirtualKey.RightWindows })
        {
            if (!Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(modifier)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) continue;
            if (allowShiftSpace && modifier == VirtualKey.Shift && args.Key == VirtualKey.Space) continue;
            return false;
        }
        return AcceptsOrigin(args.OriginalSource as DependencyObject, args.Key);
    }

    internal static bool AcceptsOrigin(DependencyObject? origin, VirtualKey key)
    {
        // Window commands stay available after using the toolbar. Text edits and
        // popups always get first refusal, especially when Escape dismisses them.
        bool windowCommand = key is VirtualKey.F11 or VirtualKey.Escape;
        for (var node = origin; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is TextBox or RichEditBox or PasswordBox or NumberBox or ComboBox
                or FlyoutPresenter or MenuFlyoutPresenter or ContentDialog) return false;
            if (!windowCommand && node is (Slider or ListViewBase or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase))
                return false;
        }
        return true;
    }

    internal void BindEmbeddedChrome(MainWindow window, FrameworkElement chrome)
    {
        void Update() => chrome.Visibility = window.OwnsActivePage(this) &&
            window.ContentMode != DisplayMode.Normal ? Visibility.Collapsed : Visibility.Visible;
        Loaded += (_, _) => { window.ContentModeChanged += Update; Update(); };
        Unloaded += (_, _) => window.ContentModeChanged -= Update;
    }

    // Full screen hides the window title bar. Keep the same commands in the reader chrome.
    internal TranslationControl FullScreenTranslation(MainWindow window)
    {
        var button = new TranslationControl { Visibility = Visibility.Collapsed };
        button.Compact(true);
        void Sync() => button.Visibility = window.ContentMode == DisplayMode.FullScreen
            ? Visibility.Visible : Visibility.Collapsed;
        button.Loaded += (_, _) =>
        {
            button.SetPage(PageTranslation.Find(this) ?? window.CurrentTranslation);
            window.ContentModeChanged += Sync;
            Sync();
        };
        button.Unloaded += (_, _) => window.ContentModeChanged -= Sync;
        return button;
    }

    internal bool SupportsExpansion { get; private set; }

    internal Action BindDisplayModes(MainWindow window, Button inWindow, Button fullScreen, Action? arrange = null)
    {
        SupportsExpansion = true;
        Park.App.Theme.ParkKit.CompactCommands(this, 860, inWindow, fullScreen);
        var shell = window.Content;
        void Label(Button button, string label, string glyph, string shortcut)
        {
            Park.App.Theme.ParkKit.SetButtonGlyph(button, glyph);
            if (button.Content is StackPanel) Park.App.Theme.ParkKit.SetTonalButtonLabel(button, label);
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAcceleratorKey(button, shortcut);
            ToolTipService.SetToolTip(button, shortcut.Length > 0 ? $"{label} ({shortcut})" : label);
        }
        void Update()
        {
            bool full = window.ContentMode == DisplayMode.FullScreen;
            bool expanded = window.ContentMode == DisplayMode.InWindow;
            Label(inWindow, L.Tr(expanded ? "退出窗口内全屏" : "窗口内全屏"),
                expanded ? "\uE923" : "\uE922", expanded ? "Esc" : "");
            Label(fullScreen, L.Tr(full ? "退出全屏" : "全屏"), full ? "\uE73F" : "\uE740", full ? "Esc" : "F11");
        }
        void Changed()
        {
            Update();
            arrange?.Invoke();
        }
        void KeyPressed(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.F11 && !(e.Key == VirtualKey.Escape && window.ContentMode != DisplayMode.Normal)) return;
            if (!window.OwnsActivePage(this) || !AcceptsShortcut(window, e)) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown)
                window.ToggleContentMode(this, e.Key == VirtualKey.F11 ? DisplayMode.FullScreen : DisplayMode.Normal);
        }
        inWindow.Click += (_, _) => window.ToggleContentMode(this, DisplayMode.InWindow);
        fullScreen.Click += (_, _) => window.ToggleContentMode(this, DisplayMode.FullScreen);
        Loaded += (_, _) =>
        {
            window.ContentModeChanged += Changed;
            shell.PreviewKeyDown += KeyPressed;
            Changed();
        };
        Unloaded += (_, _) =>
        {
            window.ContentModeChanged -= Changed;
            shell.PreviewKeyDown -= KeyPressed;
            window.ReleaseContentMode(this);
        };
        return Update;
    }
}
