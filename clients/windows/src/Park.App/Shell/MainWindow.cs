using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Theme;
using Park.App.Views;
using Park.Core.Configuration;
using Park.Core.Diagnostics;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace Park.App.Shell;

public sealed class MainWindow : Window
{
    private const int MaxRetainedViewsPerTab = 12;
    private const int MaxMountedOverlayViews = 4;
    private const int MaxCachedDomainSections = 4;

    private readonly Dictionary<string, FrameworkElement> _sectionCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _cachedDomainOrder = new();

    private sealed record NavEntry(
        Func<FrameworkElement> Build,
        FrameworkElement? RetainedView,
        double VerticalOffset);

    private sealed class WorkspaceTab
    {
        public required string Id { get; init; }
        public required bool IsPrimary { get; init; }
        public required Grid StageHost { get; init; }
        public FrameworkElement? ActiveView { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Glyph { get; set; } = "\uE80F";
        public WorkItem? InitialWork { get; init; }
        public Func<FrameworkElement>? CurrentBuilder { get; set; }
        public List<NavEntry> BackStack { get; } = [];
        public List<NavEntry> ForwardStack { get; } = [];
    }

    private readonly WorkItem? _standaloneWork;
    private readonly ShortVideoQueue? _standaloneQueue;
    private readonly FavoriteShelfView _shelf = new();
    internal DownloadStatus? DownloadFilter { get; set; }
    internal string? DownloadMediaFilter { get; set; }
    internal Stack<(long Time, string Key)> SubscriptionPages { get; } = new();
    private string _primarySectionTag = "discover";
    private bool _restoringNavigation;
    private Action? _pendingNavigation;
    private bool _processingNavigation;

    // Let WinUI finish the press/release event. A newer request supersedes
    // a queued selection before it can build a page or mutate the history.
    private void QueueNavigation(Action navigate)
    {
        var queued = _pendingNavigation != null;
        _pendingNavigation = navigate;
        if (queued) return;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            var latest = _pendingNavigation;
            _pendingNavigation = null;
            if (!IsGated && OpenWindows.Contains(this) && latest is not null)
            {
                _processingNavigation = true;
                try { latest(); }
                finally { _processingNavigation = false; }
            }
        })) _pendingNavigation = null;
    }

    private readonly Microsoft.UI.System.ThemeSettings _systemTheme;
    private Windows.UI.Color _appliedSeedColor;

    private readonly List<WorkspaceTab> _tabs = [];
    // Dragging a work tab ahead of the workspace changes visual order only.
    private WorkspaceTab PrimaryTab => _tabs.Single(tab => tab.IsPrimary);
    private WorkspaceTab _activeTab = null!;

    private Grid _rootGrid = null!;
    private readonly WorkspacePanel _workspace = new();
    private readonly FullScreenTransition _fullScreen;
    // Precision wheel events can outlive the player view replaced by the first step.
    internal ShortVideoWheel ShortVideoWheel { get; } = new();
    internal VoiceMiniPlayer VoiceBar { get; } = new();

    // Leave the native title bar and its caption hit rectangles in window coordinates.
    private sealed class WorkspacePanel : Panel
    {
        private readonly ScaleTransform transform = new();
        private double scale = 1.0;

        public void ApplyScale()
        {
            scale = AppSettings.Instance.DesktopScale / 100.0;
            if (Math.Abs(scale - 1.0) < 0.001)
            {
                scale = 1.0;
                if (Children.Count > 0) Children[0].RenderTransform = null;
            }
            else
            {
                transform.ScaleX = transform.ScaleY = scale;
                if (Children.Count > 0) Children[0].RenderTransform = transform;
            }
            InvalidateMeasure();
        }

        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size size)
        {
            var child = Children[0];
            if (scale == 1.0)
            {
                child.Measure(size);
                return child.DesiredSize;
            }
            child.Measure(new(size.Width / scale, size.Height / scale));
            return new(child.DesiredSize.Width * scale, child.DesiredSize.Height * scale);
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size size)
        {
            if (scale == 1.0)
            {
                Children[0].Arrange(new(0, 0, size.Width, size.Height));
                return size;
            }
            Children[0].Arrange(new(0, 0, size.Width / scale, size.Height / scale));
            return size;
        }
    }
    private TranslationControl _translationControl = null!;
    internal PageTranslation? CurrentTranslation => CurrentActiveView is { } view ? PageTranslation.For(view) : null;
    private Grid _titleBarDragRegion = null!;
    private readonly Border _workspaceHistory = new();
    private Border? _historyHost;
    private StackPanel _historyButtons = null!;
    private Button _backButton = null!;
    private Button _forwardButton = null!;
    // The shell keeps the global shortcut available on pages with a more specific search.
    internal sealed record LocalSearchPage(Action Focus, Func<bool>? Available = null);

    private bool TryFocusSearch(bool global)
    {
        if (IsGated || CurrentActiveView is not { } view || view is ReaderSurface) return false;
        if (!global && view.Tag is LocalSearchPage local)
        {
            if (local.Available?.Invoke() == false) return false;
            local.Focus();
            return true;
        }
        FocusGlobalSearch();
        return true;
    }
    private Button _globalSearchAction = null!;
    private AutoSuggestBox _globalSearchBox = null!;
    private Button _incognitoPill = null!;
    private NavigationView _navView = null!;
    private NavigationViewItem _discoverItem = null!;
    private NavigationViewItem _domainsItem = null!;
    private NavigationViewItem? _libraryItem;
    private CancellationTokenSource? _badgeRefresh;
    private TabView _tabView = null!;
    private bool _syncingTabView;
    private Grid _tabsContentHost = null!;
    private Grid _primaryStageHost = null!;
    internal static async Task RestoreBackupAsync(string file, string? password)
    {
        foreach (var window in OpenWindows) window.ClearToasts();
        try { await AppHost.Instance.Backups.RestoreAsync(file, password); }
        finally
        {
            foreach (var window in OpenWindows)
            {
                window.ClearToasts();
                window.InvalidateSectionCache();
                window.RefreshFavoriteBadge();
            }
        }
    }

    private Border _toastHost = null!;
    private readonly AdjustmentHint _scaleHint = new();
    private sealed record ToastRequest(string Message, string? Label, Action? Action, InfoBarSeverity Severity,
        int DurationMs, IUndoBatch? Batch = null);

    private readonly Queue<ToastRequest> _pendingToasts = new();
    private ToastRequest? _activeRequest;
    private InfoBar? _activeToast;
    internal int NoticeEpoch { get; private set; }

    private readonly RecentFavoriteChanges _recentFavorites = new();
    private readonly RecentBlockChanges _recentBlocks = new();
    private readonly HashSet<object> _restoringChanges = new(ReferenceEqualityComparer.Instance);

    private void ClearToasts()
    {
        NoticeEpoch++;
        _scaleHint.Clear();
        _recentFavorites.Clear();
        _recentBlocks.Clear();
        _pendingToasts.Clear();
        FinishToast();
    }

    private void FinishToast()
    {
        _toastTimer?.Stop();
        _toastTimer = null;
        _activeRequest = null;
        _activeToast = null;
        if (_toastHost is null) return;
        _toastHost.Visibility = Visibility.Collapsed;
        _toastHost.Child = null;
        while (!IsGated && _pendingToasts.TryDequeue(out var next))
        {
            if (next.Batch?.Count == 0) continue;
            PresentToast(next);
            break;
        }
    }

    private InfoBar? _browserNotice;
    private InfoBar? _browserProgress;
    private readonly Dictionary<Guid, string> _browserSteps = new();
    private readonly HashSet<Guid> _visibleSteps = new();

    private void OnBrowserProgress(Guid request, string? stage)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (_browserProgress is not { } bar || !OpenWindows.Contains(this)) return;
            if (stage == null)
            {
                _browserSteps.Remove(request);
                _visibleSteps.Remove(request);
            }
            else if (_browserSteps.TryAdd(request, stage))
            {
                await Task.Delay(2500);
                if (!OpenWindows.Contains(this) || !_browserSteps.ContainsKey(request)) return;
                _visibleSteps.Add(request);
            }
            else _browserSteps[request] = stage;
            var current = _browserSteps.FirstOrDefault(pair => _visibleSteps.Contains(pair.Key)).Value;
            bar.IsOpen = current != null;
            if (current != null) bar.Message = L.Tr(current);
        });
    }

    private bool _browserNoticeDismissed;
    private DispatcherTimer? _toastTimer;
    private Grid _onboardingOverlay = null!;
    private Grid _lockOverlay = null!;
    private Grid _shutdownOverlay = null!;
    private Grid? _compactPlayer;
    private Border? _videoFrame;

    private static readonly HashSet<MainWindow> OpenWindows = [];
    private static long? _inactiveSince;
    private static DispatcherTimer? _lockTimer;
    private static bool _locked;
    private static bool _promptOnActivation;
    private static bool _unlockPromptOpen;
    private bool _active;
    internal bool IsActiveWindow => _active;
    // 原生 WebView2 是独立 HWND，应用锁和窗口关闭必须同步隐藏它。
    internal event Action? StopVerification;
    internal event Action? ActiveTabChanged;
    internal event Action? GateChanged;
    internal bool HasVerification => StopVerification != null;
    internal static MainWindow? OwnerOf(FrameworkElement element) =>
        OpenWindows.FirstOrDefault(window => window.Content.XamlRoot == element.XamlRoot);
    private bool _closing;
    private bool _closePromptOpen;
    private bool _allowClose;
    private bool _hiddenToTray;
    private WindowsTray? _tray;
    private DataTransferManager? _shareManager;
    private StorageFile? _shareFile;

    internal async Task ShareFileAsync(string path)
    {
        StorageFile file;
        try { file = await StorageFile.GetFileFromPathAsync(path); }
        catch (PathTooLongException)
        {
            // WinRT 可以逐级打开文件夹，完整下载路径可能超过直接查找的长度限制。
            var info = new FileInfo(path);
            var directory = info.Directory!;
            var folder = await StorageFolder.GetFolderFromPathAsync(directory.Root.FullName);
            foreach (var name in Path.GetRelativePath(directory.Root.FullName, directory.FullName)
                                     .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                folder = await folder.GetFolderAsync(name);
            file = await folder.GetFileAsync(info.Name);
        }
        ShareFile(file);
    }

    internal void ShareFile(StorageFile file)
    {
        if (!OpenWindows.Contains(this)) return;
        ClearShareRequest();
        var hwnd = NativeWindowHelper.GetHwnd(this);
        _shareManager = DataTransferManagerInterop.GetForWindow(hwnd);
        _shareFile = file;
        _shareManager.DataRequested += SupplySharedFile;
        try { DataTransferManagerInterop.ShowShareUIForWindow(hwnd); }
        catch { ClearShareRequest(); throw; }
    }

    private void SupplySharedFile(DataTransferManager sender, DataRequestedEventArgs args)
    {
        if (_shareFile is not { } file) return;
        try
        {
            args.Request.Data.Properties.Title = file.Name;
            args.Request.Data.SetStorageItems([file], true);
        }
        finally { ClearShareRequest(); }
    }

    private void ClearShareRequest()
    {
        if (_shareManager is not null) _shareManager.DataRequested -= SupplySharedFile;
        _shareManager = null;
        _shareFile = null;
    }

    public MainWindow(WorkItem? standaloneWork = null) : this(standaloneWork, null) { }

    internal MainWindow(WorkItem? standaloneWork, ShortVideoQueue? queue)
    {
        _standaloneWork = standaloneWork;
        _standaloneQueue = queue;
        Title = "HentaiPark";

        _systemTheme = Microsoft.UI.System.ThemeSettings.CreateForWindowId(AppWindow.Id);
        ParkTheme.HighContrast = _systemTheme.HighContrast;
        ParkTheme.Refresh();
        _appliedSeedColor = ParkTheme.ResolveSeedColor();
        ApplyBackdrop();

        var hwnd = NativeWindowHelper.GetHwnd(this);
        _fullScreen = new(hwnd, AppWindow, _workspace, SetContentMode);
        if (AppHost.Instance.Sources.HostWindowHandle == 0)
        {
            AppHost.Instance.Sources.HostWindowHandle = hwnd;
        }

        NativeWindowHelper.ResizeWindow(this, standaloneWork is null ? 1440 : 1180, standaloneWork is null ? 900 : 840);

        if (OpenWindows.Count == 0) _promptOnActivation = _locked = AppSettings.Instance.AppLock;
        BuildShellLayout();
        ApplySecurityAndTheme();
        OpenWindows.Add(this);
        foreach (var existing in OpenWindows) existing.SyncTrayPresence();
        _rootGrid.Loaded += (_, _) =>
        {
            RefreshFavoriteBadge();
            SyncTrayPresence();
            LibraryAndSettingsViews.CheckAtStartup(this, _rootGrid);
        };
        if (_libraryItem != null) AppHost.Instance.Library.CollectionChanged += LibraryChanged;
        AppHost.Instance.Sources.SourcesChanged += OnSourcesChanged;
        Park.Engine.Runtime.BrowserProgress.Changed += OnBrowserProgress;

        AppSettings.Instance.Changed += OnSettingsChanged;
        L.LocaleChanged += RefreshShellLocale;
        _systemTheme.Changed += OnContrastChanged;
        ParkTheme.SystemColorsChanged += OnSystemColorsChanged;
        NativeWindowHelper.RegisterThemeChangeListener(this, OnSystemColorsChanged);
        Activated += OnWindowActivated;

        var appWindow = NativeWindowHelper.GetAppWindow(this);
        appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Branding", "app.ico"));
        appWindow.Changed += (_, change) =>
        {
            if (change.DidPresenterChange && appWindow.Presenter.Kind != AppWindowPresenterKind.CompactOverlay)
                RestorePlayerLayout();
        };
        appWindow.Closing += OnAppWindowClosing;
        Closed += (_, _) =>
        {
            // Application.Exit can close the HWND before the reader's Unloaded event.
            _closing = true;
            _fullScreen.Reset();
            _tray?.Dispose();
            _tray = null;
            ClearToasts();
            ClearShareRequest();
            Park.Engine.Runtime.BrowserProgress.Changed -= OnBrowserProgress;
            OpenWindows.Remove(this);
            AppHost.Instance.Library.CollectionChanged -= LibraryChanged;
            AppHost.Instance.Sources.SourcesChanged -= OnSourcesChanged;
            InvalidateSectionCache();
            _badgeRefresh?.Cancel();
            VoiceBar.Stop();
            AppSettings.Instance.Changed -= OnSettingsChanged;
            L.LocaleChanged -= RefreshShellLocale;
            _systemTheme.Changed -= OnContrastChanged;
            ParkTheme.SystemColorsChanged -= OnSystemColorsChanged;
            NativeWindowHelper.UnregisterThemeChangeListener(this);
            if (OpenWindows.Count == 0) StopLockTimer();
            else if (OpenWindows.Count == 1) OpenWindows.First().SyncTrayPresence();
        };
    }

    private FrameworkElement? CurrentActiveView => _activeTab?.ActiveView;

    internal bool OwnsActivePage(FrameworkElement element)
    {
        if (IsGated || !element.IsLoaded || CurrentActiveView is not { } page) return false;
        // Playlist players are nested, while a collapsed tab is still loaded.
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, page)) return true;
        return false;
    }

    internal WorkNavigationCallbacks CreateCallbacks() => new(
        OpenWork: (work, backgroundTab) =>
        {
            if (backgroundTab)
            {
                OpenWorkInTab(work, selectImmediately: false);
            }
            else
            {
                OpenWork(work, returnView: CurrentActiveView);
            }
        },
        OpenInNewWindow: work =>
        {
            var win = new MainWindow(standaloneWork: work);
            win.Activate();
        },
        SearchTagInSource: (sourceKey, keyword, filters) =>
        {
            OpenSource(sourceKey, keyword, filters, returnView: CurrentActiveView);
        });

    private void AdjustDesktopScale(int step)
    {
        var settings = AppSettings.Instance;
        settings.DesktopScale = step == 0 ? 100 : settings.DesktopScale + step;
        _scaleHint.Show($"{L.Tr("界面缩放")} {settings.DesktopScale}%");
    }

    private void BuildShellLayout()
    {
        var c = ParkTheme.Current;
        _rootGrid = new Grid
        {
            Background = SystemBackdrop is not null && !ParkTheme.HighContrast
                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : c.Surface,
            FlowDirection = L.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _rootGrid.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        void ScaleShortcut(VirtualKey key, int step, VirtualKeyModifiers modifiers = VirtualKeyModifiers.Control)
        {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            shortcut.Invoked += (_, e) =>
            {
                if (IsGated || CurrentActiveView is ReaderSurface) return;
                e.Handled = true;
                AdjustDesktopScale(step);
            };
            _rootGrid.KeyboardAccelerators.Add(shortcut);
        }
        ScaleShortcut((VirtualKey)0xBB, 5); // OEM plus
        ScaleShortcut((VirtualKey)0xBB, 5, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift);
        ScaleShortcut((VirtualKey)0xBD, -5); // OEM minus
        ScaleShortcut(VirtualKey.Add, 5);
        ScaleShortcut(VirtualKey.Subtract, -5);
        ScaleShortcut(VirtualKey.Number0, 0);
        ScaleShortcut(VirtualKey.NumberPad0, 0);
        int scaleWheel = 0;
        _workspace.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (IsGated || CurrentActiveView is ReaderSurface || e.KeyModifiers != VirtualKeyModifiers.Control) return;
            var props = e.GetCurrentPoint(_workspace).Properties;
            if (props.IsHorizontalMouseWheel) return;
            e.Handled = true;
            scaleWheel += props.MouseWheelDelta;
            if (Math.Abs(scaleWheel) < 120) return;
            AdjustDesktopScale(5 * (scaleWheel / 120));
            scaleWheel %= 120;
        }), true);

        // Global Ctrl+K, Alt+Left, Alt+Right, Ctrl+W keyboard accelerators
        var ctrlK = new KeyboardAccelerator { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        ctrlK.Invoked += (_, e) => e.Handled = TryFocusSearch(global: true);
        _rootGrid.KeyboardAccelerators.Add(ctrlK);

        var altLeft = new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu };
        altLeft.Invoked += (_, e) =>
        {
            if (!IsGated && _activeTab.BackStack.Count > 0)
            {
                e.Handled = true;
                NavigateBack();
            }
        };
        _rootGrid.KeyboardAccelerators.Add(altLeft);

        var altRight = new KeyboardAccelerator { Key = VirtualKey.Right, Modifiers = VirtualKeyModifiers.Menu };
        altRight.Invoked += (_, e) =>
        {
            if (!IsGated && _activeTab.ForwardStack.Count > 0)
            {
                e.Handled = true;
                NavigateForward();
            }
        };
        _rootGrid.KeyboardAccelerators.Add(altRight);

        var ctrlW = new KeyboardAccelerator { Key = VirtualKey.W, Modifiers = VirtualKeyModifiers.Control };
        ctrlW.Invoked += (_, e) =>
        {
            if (!IsGated && !_activeTab.IsPrimary)
            {
                e.Handled = true;
                CloseTab(_activeTab);
            }
        };
        _rootGrid.KeyboardAccelerators.Add(ctrlW);

        var ctrlF = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        ctrlF.Invoked += (_, e) => e.Handled = TryFocusSearch(global: false);
        _rootGrid.KeyboardAccelerators.Add(ctrlF);

        var ctrlComma = new KeyboardAccelerator { Key = (VirtualKey)0xBC, Modifiers = VirtualKeyModifiers.Control };
        ctrlComma.Invoked += (_, e) =>
        {
            if (IsGated || _standaloneWork is not null) return;
            e.Handled = true;
            SelectPrimarySection("settings", null);
            if (_navView is not null)
            {
                _restoringNavigation = true;
                try
                {
                    _navView.SelectedItem = _navView.FooterMenuItems.OfType<NavigationViewItem>()
                        .FirstOrDefault(item => Equals(item.Tag, "settings"));
                }
                finally { _restoringNavigation = false; }
            }
        };
        _rootGrid.KeyboardAccelerators.Add(ctrlComma);

        void CycleTab(int delta)
        {
            if (IsGated || _tabs.Count <= 1) return;
            var currentIndex = _tabs.IndexOf(_activeTab);
            var nextIndex = (currentIndex + delta + _tabs.Count) % _tabs.Count;
            SwitchToTab(_tabs[nextIndex]);
        }
        var ctrlTab = new KeyboardAccelerator { Key = VirtualKey.Tab, Modifiers = VirtualKeyModifiers.Control };
        ctrlTab.Invoked += (_, e) => { if (!IsGated && _tabs.Count > 1) { e.Handled = true; CycleTab(1); } };
        _rootGrid.KeyboardAccelerators.Add(ctrlTab);
        var ctrlShiftTab = new KeyboardAccelerator { Key = VirtualKey.Tab, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift };
        ctrlShiftTab.Invoked += (_, e) => { if (!IsGated && _tabs.Count > 1) { e.Handled = true; CycleTab(-1); } };
        _rootGrid.KeyboardAccelerators.Add(ctrlShiftTab);
        for (int tabIndex = 0; tabIndex < 9; tabIndex++)
        {
            var captured = tabIndex;
            var jumpTab = new KeyboardAccelerator { Key = VirtualKey.Number1 + captured, Modifiers = VirtualKeyModifiers.Control };
            jumpTab.Invoked += (_, e) =>
            {
                if (IsGated || _tabs.Count <= 1 || captured >= _tabs.Count) return;
                e.Handled = true;
                SwitchToTab(_tabs[captured]);
            };
            _rootGrid.KeyboardAccelerators.Add(jumpTab);
        }

        // Mouse back/forward side buttons (XButton1 / XButton2) per WINDOWS.md
        _rootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (IsGated || e.Handled) return;
            var props = e.GetCurrentPoint(_rootGrid).Properties;
            if (props.IsXButton1Pressed && _activeTab.BackStack.Count > 0)
            {
                e.Handled = true;
                NavigateBack();
            }
            else if (props.IsXButton2Pressed && _activeTab.ForwardStack.Count > 0)
            {
                e.Handled = true;
                NavigateForward();
            }
        }), handledEventsToo: false);

        // 1. Custom 46epx Immersive TitleBar
        var titleBar = BuildTitleBar(c);
        Grid.SetRow(titleBar, 0);

        // 2. Adaptive Workspace Body
        if (_standaloneWork is not null)
        {
            _primaryStageHost = new Grid
            {
                Background = c.Workspace,
            };
            var primaryTab = new WorkspaceTab
            {
                Id = "primary",
                IsPrimary = true,
                Title = L.Tr("工作区"),
                StageHost = _primaryStageHost,
            };
            _tabs.Add(primaryTab);
            _activeTab = primaryTab;

            _workspace.Children.Add(BuildWorkspace(_primaryStageHost));
        }
        else
        {
            _navView = BuildNavigationView(c);
            _workspace.Children.Add(_navView);
        }
        _workspace.ApplyScale();
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(_workspace);
        Grid.SetRow(VoiceBar, 1);
        content.Children.Add(VoiceBar);
        Grid.SetRow(content, 1);
        // WinUI chooses the first focusable descendant on activation. Start in
        // the workspace, not the title bar's editable AutoSuggestBox.
        _rootGrid.Children.Add(content);
        _rootGrid.Children.Add(titleBar);
        Grid.SetRow(_scaleHint, 1);
        _rootGrid.Children.Add(_scaleHint);

        // Non-blocking Toast / InfoBar host (above workspace, below lock/onboarding overlays)
        _toastHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(24, 0, 24, 24),
            MaxWidth = 520,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_toastHost, 1);
        _rootGrid.Children.Add(_toastHost);
        _browserProgress = new InfoBar
        {
            IsClosable = false, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(24, 0, 24, 84),
            MaxWidth = 520,
        };
        Grid.SetRow(_browserProgress, 1);
        _rootGrid.Children.Add(_browserProgress);

        // 站点全部无法加载的原因占窗口底部一行，不遮挡页面上的重试按钮。
        _browserNotice = new InfoBar
        {
            Severity = InfoBarSeverity.Error,
            Background = c.ContainerHigh,
            BorderBrush = c.OutlineVariant,
            CornerRadius = new CornerRadius(0),
        };
        _browserNotice.CloseButtonClick += (_, _) => _browserNoticeDismissed = true;
        Grid.SetRow(_browserNotice, 2);
        _rootGrid.Children.Add(_browserNotice);

        // Overlays: Onboarding (18+ gate), AppLock (Windows Hello), Graceful Shutdown
        _onboardingOverlay = BuildOnboardingOverlay(c);
        Grid.SetRowSpan(_onboardingOverlay, 2);
        _rootGrid.Children.Add(_onboardingOverlay);

        _lockOverlay = BuildLockOverlay(c);
        Grid.SetRowSpan(_lockOverlay, 2);
        _rootGrid.Children.Add(_lockOverlay);

        _shutdownOverlay = BuildShutdownOverlay(c);
        Grid.SetRowSpan(_shutdownOverlay, 2);
        _rootGrid.Children.Add(_shutdownOverlay);

        Content = _rootGrid;
        NativeWindowHelper.ConfigureCustomTitleBar(this, _titleBarDragRegion, c.IsDark);

        RefreshOverlaysVisibility();
        if (_standaloneWork is null) SelectPrimarySection("discover", domainFilter: null);
        else NavigatePrimary(() => WorkDestination.Create(_standaloneWork, this, CreateCallbacks(), _standaloneQueue), recordHistory: false);
    }

    // 每个站点失败都会报告一次。原因为空表示组件已恢复。
    internal static void ReportBrowserStatus(string? reason, bool missing)
    {
        foreach (var window in OpenWindows)
        {
            if (window._browserNotice is not { } notice) continue;
            if (reason is null)
            {
                notice.IsOpen = window._browserNoticeDismissed = false;
                continue;
            }
            if (window._browserNoticeDismissed) continue;
            notice.Message = L.Tr(reason);
            notice.ActionButton = missing
                ? notice.ActionButton ?? ParkKit.TonalButton(L.Tr("下载 WebView2"), onClick: () => _ = window.DownloadWebView2Async())
                : null;
            notice.IsOpen = true;
        }
    }

    private async Task DownloadWebView2Async()
    {
        // 微软提供的常青版安装程序固定地址。
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri("https://go.microsoft.com/fwlink/p/?LinkId=2124703"))) return;
        }
        catch (Exception error)
        {
            AppLog.Instance.Error(error);
        }
        if (OpenWindows.Contains(this)) ShowToast(L.Tr("无法打开链接"), severity: InfoBarSeverity.Error);
    }

    internal void ShowToast(
        string message,
        string? actionLabel = null,
        Action? action = null,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        int durationMs = 4200)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var epoch = NoticeEpoch;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (epoch == NoticeEpoch)
                PresentToast(new(message, actionLabel, action, severity, durationMs));
        });
    }

    internal FrameworkElement RecentFavoritesPanel(Action refresh, Control fallback) =>
        RecentPanel(_recentFavorites, RestoreFavoriteAsync, refresh, fallback);

    internal FrameworkElement RecentBlocksPanel(Action refresh, Control fallback) =>
        RecentPanel(_recentBlocks, RestoreBlockAsync, refresh, fallback);

    private FrameworkElement RecentPanel<T>(RecentChanges<T> changes, Func<T, Task<bool>> restore,
        Action refresh, Control fallback) where T : class =>
        changes.CreatePanel(async change =>
        {
            if (IsGated || AppSettings.Instance.Incognito) return;
            var epoch = NoticeEpoch;
            try
            {
                var restored = await restore(change);
                if (epoch == NoticeEpoch && !IsGated && (!restored || _activeToast?.ActionButton == null))
                    ShowToast(L.Tr(restored ? "已恢复" : "内容已更改，无法撤销"),
                        severity: restored ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            }
            catch (Exception)
            {
                if (epoch == NoticeEpoch && !IsGated)
                    ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error);
            }
        }, refresh, fallback);

    private Task<bool> RestoreFavoriteAsync(Park.Native.Bindings.FavoriteUndo change) =>
        RestoreChangeAsync(_recentFavorites, change, () => AppHost.Instance.Library.UndoFavoriteAsync(change));

    private Task<bool> RestoreBlockAsync(BlockEdit edit) =>
        RestoreChangeAsync(_recentBlocks, edit, () => AppSettings.Instance.UndoBlockAsync(edit.Change));

    private async Task<bool> RestoreChangeAsync<T>(RecentChanges<T> changes, T change, Func<Task<bool>> restore) where T : class
    {
        if (!_restoringChanges.Add(change)) return false;
        var epoch = NoticeEpoch;
        try
        {
            var restored = await restore();
            if (epoch != NoticeEpoch || IsGated) return false;
            // A version conflict expires the command. A write failure leaves it available for retry.
            changes.Forget(change);
            foreach (var pending in _pendingToasts) (pending.Batch as UndoBatch<T>)?.Forget(change);
            if (_activeRequest?.Batch is UndoBatch<T> current && _activeToast != null)
            {
                current.Forget(change);
                if (current.Count == 0) FinishToast();
                else UpdateUndoToast(_activeToast, current);
            }
            return restored;
        }
        finally { _restoringChanges.Remove(change); }
    }

    internal void OfferFavoriteUndo(Park.Native.Bindings.FavoriteUndo change, string title)
    {
        if (IsGated || change.Favorite == change.WasFavorite) return;
        _recentFavorites.Remember(change, title);
        OfferUndo(change, now => new FavoriteUndoBatch(change, now), RestoreFavoriteAsync);
    }

    internal void ForgetBlock(bool authors, string identity)
    {
        bool Matches(BlockEdit edit) => edit.Change.Authors == authors && edit.Change.Identity == identity;
        _recentBlocks.ForgetWhere(Matches);
        foreach (var pending in _pendingToasts) (pending.Batch as BlockUndoBatch)?.ForgetWhere(Matches);
        if (_activeRequest?.Batch is not BlockUndoBatch current || _activeToast == null) return;
        current.ForgetWhere(Matches);
        if (current.Count == 0) FinishToast();
        else UpdateUndoToast(_activeToast, current);
    }

    internal void OfferBlockUndo(BlockEdit change)
    {
        if (IsGated) return;
        _recentBlocks.Remember(change, change.Name);
        OfferUndo(change, now => new BlockUndoBatch(change, now), RestoreBlockAsync);
    }

    private void OfferUndo<T>(T change, Func<long, UndoBatch<T>> create, Func<T, Task<bool>> restore) where T : class
    {
        var now = Environment.TickCount64;
        var current = _activeRequest?.Batch as UndoBatch<T>;
        current?.RemoveSuperseded(change);
        foreach (var pending in _pendingToasts) (pending.Batch as UndoBatch<T>)?.RemoveSuperseded(change);
        // Once a user has focused or hovered the action, don't change the number of items it will undo.
        var last = _pendingToasts.Count > 0 ? _pendingToasts.Last().Batch as UndoBatch<T>
            : _toastTimer?.IsEnabled == true ? current : null;
        var appended = last?.TryAppend(change, now) == true;
        if (current?.Count == 0) FinishToast();
        else if (current != null && _activeToast != null)
        {
            UpdateUndoToast(_activeToast, current);
            if (appended && current == last && _toastTimer?.IsEnabled == true)
            {
                _toastTimer.Stop();
                _toastTimer.Start();
            }
        }
        if (appended) return;

        var batch = create(now);
        var epoch = NoticeEpoch;
        bool Available() => epoch == NoticeEpoch && !IsGated;
        PresentToast(new("", L.Tr("撤销"), async () =>
        {
            var failed = await batch.RestoreAsync(restore, Available);
            if (!Available()) return;
            if (failed == 0)
            {
                // Don't queue a stale success message behind the next actionable notice.
                if (_activeToast?.ActionButton == null) ShowToast(L.Tr("已恢复"));
            }
            else ShowToast(L.Tr(batch.FailureKey, new Dictionary<string, object?> { ["count"] = failed }),
                severity: InfoBarSeverity.Warning);
        }, InfoBarSeverity.Informational, 8000, batch));
    }

    private static void UpdateUndoToast(InfoBar bar, IUndoBatch batch)
    {
        var args = new Dictionary<string, object?> { ["count"] = batch.Count };
        bar.Message = batch.Message;
        if (bar.ActionButton is Button button)
        {
            var label = batch.Count == 1 ? L.Tr("撤销") : L.Tr("撤销这 {count} 项", args);
            button.Content = label;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        }
    }

    private void PresentToast(ToastRequest request)
    {
        if (IsGated || _toastHost is null) return;
        if (_activeToast?.ActionButton != null)
        {
            _pendingToasts.Enqueue(request);
            return;
        }
        _toastTimer?.Stop();
        var bar = new InfoBar
        {
            Message = request.Message,
            Severity = request.Severity,
            IsOpen = true,
            IsClosable = true,
            Background = ParkKit.AcrylicSurfaceBrush(),
            BorderBrush = ParkTheme.Current.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
        };
        if (!string.IsNullOrWhiteSpace(request.Label) && request.Action is { } action)
        {
            var button = ParkKit.TonalButton(request.Label, onClick: () =>
            {
                if (_activeToast != bar || IsGated) return;
                FinishToast();
                action();
            });
            button.MinHeight = 32;
            button.MinWidth = 0;
            button.Padding = new Thickness(12, 5, 12, 5);
            bar.ActionButton = button;
        }
        if (request.Batch != null) UpdateUndoToast(bar, request.Batch);
        bar.CloseButtonClick += (_, _) => { if (_activeToast == bar) FinishToast(); };
        _activeRequest = request;
        _activeToast = bar;
        var timer = _toastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(request.Action == null ? request.DurationMs : Math.Max(request.DurationMs, 8000))
        };
        bool over = false, focused = false;
        void UpdateTimer()
        {
            timer.Stop();
            if (!over && !focused && _activeToast == bar) timer.Start();
        }
        bar.PointerEntered += (_, _) => { over = true; UpdateTimer(); };
        bar.PointerExited += (_, _) => { over = false; UpdateTimer(); };
        bar.GotFocus += (_, _) => { focused = true; UpdateTimer(); };
        bar.LostFocus += (_, _) => { focused = false; UpdateTimer(); };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_activeToast == bar && !over && !focused) FinishToast();
        };
        _toastHost.Child = bar;
        _toastHost.Visibility = Visibility.Visible;
        ParkKit.FadeIn(_toastHost, 120);
        UpdateTimer();
    }

    internal enum DisplayMode { Normal, InWindow, FullScreen }
    private ReaderSurface? _expandedSurface;
    internal DisplayMode ContentMode { get; private set; }
    internal event Action? ContentModeChanged;
    internal bool CanGoBack => _activeTab.BackStack.Count > 0;
    internal void GoBack()
    {
        if (!IsGated && _activeTab.BackStack.Count > 0 &&
            _activeTab.BackStack[^1].RetainedView is { } retained &&
            _activeTab.StageHost.Children.Contains(retained))
        {
            NavigateBack();
            return;
        }
        QueueNavigation(NavigateBack);
    }

    internal void ToggleContentMode(ReaderSurface surface, DisplayMode mode)
    {
        if (!OwnsActivePage(surface) || AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay) return;
        var target = (_fullScreen.PendingExit ?? ContentMode) == mode ? DisplayMode.Normal : mode;
        if (ContentMode == DisplayMode.FullScreen)
        {
            _fullScreen.AnimateTo(target);
            return;
        }
        SetContentMode(target);
        _expandedSurface = ContentMode == DisplayMode.Normal ? null : surface;
    }

    internal void ReleaseContentMode(ReaderSurface surface)
    {
        if (_expandedSurface == surface && !_closing) SetContentMode(DisplayMode.Normal);
    }

    internal void ReplaceEmbeddedPlayer(ContentControl host, FrameworkElement next)
    {
        if (host.Content is ReaderSurface previous)
        {
            if (_videoFrame != null && OwnsActivePage(previous)) ExitPlayerOverlay();
            if (_expandedSurface == previous && next is ReaderSurface { SupportsExpansion: true } reader)
                _expandedSurface = reader;
        }
        host.Content = next;
    }

    private void LeaveContent()
    {
        ExitPlayerOverlay();
        SetContentMode(DisplayMode.Normal);
    }

    private void SetContentMode(DisplayMode mode)
    {
        if (_closing || mode == ContentMode) return;
        var full = mode == DisplayMode.FullScreen;
        // AppWindow.Changed runs synchronously inside SetPresenter. Its layout
        // handlers must see the destination mode, including on maximize.
        var previous = ContentMode;
        ContentMode = mode;
        try
        {
            if (full) _fullScreen.Enter(_titleBarDragRegion.ActualHeight);
            else if (previous == DisplayMode.FullScreen) _fullScreen.Exit();
        }
        catch
        {
            ContentMode = previous;
            throw;
        }
        if (mode == DisplayMode.Normal) _expandedSurface = null;
        _titleBarDragRegion.Visibility = full || IsGated ? Visibility.Collapsed : Visibility.Visible;
        _rootGrid.RowDefinitions[0].Height = new GridLength(full ? 0 : 46);
        if (_tabView is not null)
            _tabView.Visibility = mode == DisplayMode.Normal && _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _translationControl.SetPage(CurrentTranslation);
        UpdateGlobalSearch();
        UpdateHistoryButtons();
        ContentModeChanged?.Invoke();
    }

    private void UpdateGlobalSearch(bool expanded = false)
    {
        var immersiveReader = CurrentActiveView is ReaderSurface || ContentMode != DisplayMode.Normal;
        if (_navView is not null)
        {
            _navView.IsPaneVisible = !immersiveReader;
            if (immersiveReader) _navView.IsPaneOpen = false;
        }
        if (immersiveReader)
        {
            _scaleHint.Clear();
            _globalSearchAction.Visibility = Visibility.Collapsed;
            _globalSearchBox.Visibility = Visibility.Collapsed;
            return;
        }
        var local = !expanded && (CurrentActiveView?.Tag is LocalSearchPage);
        _globalSearchAction.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        _globalSearchBox.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FocusGlobalSearch()
    {
        UpdateGlobalSearch(expanded: true);
        _globalSearchBox.UpdateLayout();
        _globalSearchBox.Focus(FocusState.Keyboard);
    }

    private Grid BuildTitleBar(ParkBrushScheme c)
    {
        var bar = new Grid
        {
            Height = 46,
            Padding = new Thickness(16, 0, 142, 0),
            ColumnSpacing = 8,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // brand
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // fluid search/tools
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // incognito pill

        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var letter = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = c.Primary,
            Child = new TextBlock
            {
                Text = "P",
                FontFamily = ParkTheme.SansFont,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = c.OnPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var image = new Image { Stretch = Stretch.Uniform };
        var logo = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(6), IsHitTestVisible = false,
            Child = image, Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(logo,
            Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var logoFailed = false;
        image.ImageFailed += (_, _) =>
        {
            logoFailed = true;
            logo.Visibility = Visibility.Collapsed;
            letter.Visibility = Visibility.Visible;
        };
        image.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
        {
            DecodePixelWidth = 66, UriSource = new Uri("ms-appx:///Branding/app_icon.png"),
        };
        brandRow.Children.Add(letter);
        brandRow.Children.Add(logo);
        var brandTitle = new TextBlock
        {
            Text = "HentaiPark",
            FontFamily = ParkTheme.SansFont,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = c.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandRow.Children.Add(brandTitle);
        Grid.SetColumn(brandRow, 0);
        bar.Children.Add(brandRow);

        _titleBarDragRegion = bar;

        _globalSearchBox = new AutoSuggestBox
        {
            MinWidth = 120,
            MaxWidth = 400,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = L.Tr("全局搜索、粘贴链接或输入番号 (Ctrl+K)"),
            QueryIcon = new SymbolIcon(Symbol.Find),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_globalSearchBox, L.Tr("全局搜索"));
        SearchSuggestions.Attach(_globalSearchBox);
        _globalSearchBox.QuerySubmitted += (_, args) =>
        {
            if (SearchSuggestions.OpenSelection(_globalSearchBox, args)) return;
            var q = args.QueryText?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(q)) { SearchAcrossSources("", returnView: CurrentActiveView); return; }

            var direct = AppHost.Instance.Sources.TryResolveDirectInput(q);
            if (direct is var (srcRec, workId))
            {
                var stub = new WorkItem(srcRec.Key, workId, workId, string.Empty, string.Empty, false, null, null, null, null, null, string.Empty, srcRec.Manifest.Category, string.Empty, null, string.Empty, string.Empty, srcRec.Manifest.Type, null, [], [], null, []);
                OpenWork(stub, returnView: CurrentActiveView);
                return;
            }

            SearchAcrossSources(q, remember: true, returnView: CurrentActiveView);
        };
        var searchContainer = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
        };
        _globalSearchAction = ParkKit.TonalButton(L.Tr("全局搜索"), "\uE721", onClick: FocusGlobalSearch);
        _globalSearchAction.HorizontalAlignment = HorizontalAlignment.Center;
        _globalSearchAction.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(_globalSearchAction, _globalSearchBox.PlaceholderText);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_globalSearchAction, "Ctrl+K");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_globalSearchBox, "Ctrl+K");
        _globalSearchBox.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing || _globalSearchBox.XamlRoot is not { } root) return;
            // Moving focus inside the AutoSuggestBox template must not close its suggestions.
            for (var node = FocusManager.GetFocusedElement(root) as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
                if (node == _globalSearchBox) return;
            UpdateGlobalSearch();
        });
        _globalSearchBox.KeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Escape || _globalSearchBox.IsSuggestionListOpen ||
                !(CurrentActiveView?.Tag is LocalSearchPage)) return;
            args.Handled = true;
            UpdateGlobalSearch();
            _globalSearchAction.UpdateLayout();
            _globalSearchAction.Focus(FocusState.Keyboard);
        };
        searchContainer.Children.Add(_globalSearchAction);
        searchContainer.Children.Add(_globalSearchBox);
        Grid.SetColumn(searchContainer, 1);
        bar.Children.Add(searchContainer);

        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _translationControl = new TranslationControl();
        Grid.SetColumn(_translationControl, 2);
        bar.Children.Add(_translationControl);

        // Incognito status capsule in titlebar (focusable native Button!)
        _incognitoPill = new Button
        {
            Background = c.SecondaryContainer,
            Foreground = c.OnSecondaryContainer,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 4, 10, 4),
            MinHeight = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = AppSettings.Instance.Incognito ? Visibility.Visible : Visibility.Collapsed,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uED1A", FontSize = 13, Foreground = c.OnSecondaryContainer, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = L.Tr("无痕浏览"),
                        FontFamily = ParkTheme.SansFont,
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = c.OnSecondaryContainer,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new FontIcon { Glyph = "\uE711", FontSize = 10, Foreground = c.OnSecondaryContainer, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 },
                },
            },
        };
        _incognitoPill.Resources["ButtonBackgroundPointerOver"] = c.SecondaryContainerPointerOver;
        _incognitoPill.Resources["ButtonBackgroundPressed"] = c.SecondaryContainerPressed;
        _incognitoPill.Resources["ButtonForegroundPointerOver"] = c.OnSecondaryContainer;
        _incognitoPill.Resources["ButtonForegroundPressed"] = c.OnSecondaryContainer;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_incognitoPill, L.Tr("无痕浏览"));
        ToolTipService.SetToolTip(_incognitoPill, L.Tr("无痕浏览") + " · " + L.Tr("关闭"));
        _incognitoPill.Click += (_, _) => AppSettings.Instance.Incognito = false;
        Grid.SetColumn(_incognitoPill, 3);
        bar.Children.Add(_incognitoPill);

        // The whole row is caption space except for the interactive controls.
        void UpdateHitRegions()
        {
            if (bar.XamlRoot is null || !bar.IsLoaded || _titleBarDragRegion != bar) return;
            var scale = bar.XamlRoot.RasterizationScale;
            var regions = new List<Windows.Graphics.RectInt32>();
            foreach (FrameworkElement control in new FrameworkElement[] { _globalSearchAction, _globalSearchBox, _translationControl, _incognitoPill })
            {
                if (control.Visibility != Visibility.Visible || control.ActualWidth <= 0) continue;
                var origin = control.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point());
                var left = (int)Math.Floor(origin.X * scale);
                var top = (int)Math.Floor(origin.Y * scale);
                regions.Add(new Windows.Graphics.RectInt32(left, top,
                    (int)Math.Ceiling((origin.X + control.ActualWidth) * scale) - left,
                    (int)Math.Ceiling((origin.Y + control.ActualHeight) * scale) - top));
            }
            Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
                .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, regions.ToArray());
        }
        void LayoutTitle()
        {
            if (!bar.IsLoaded || bar.XamlRoot is not { } root || _titleBarDragRegion != bar) return;
            var wide = bar.ActualWidth >= 680;
            brandTitle.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            logo.Visibility = wide && !logoFailed ? Visibility.Visible : Visibility.Collapsed;
            letter.Visibility = logo.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            _translationControl.Compact(bar.ActualWidth < 800);
            // System caption insets are physical pixels. XAML mirrors padding for RTL.
            var left = Math.Ceiling(AppWindow.TitleBar.LeftInset / root.RasterizationScale) + 8;
            var right = Math.Ceiling(AppWindow.TitleBar.RightInset / root.RasterizationScale) + 8;
            bar.Padding = !wide ? new Thickness(16, 0, 142, 0) :
                bar.FlowDirection == FlowDirection.RightToLeft ? new Thickness(right, 0, left, 0)
                : new Thickness(left, 0, right, 0);
            var space = wide ? 16 : 8;
            searchContainer.Margin = new Thickness(space, 0, space, 0);
            DispatcherQueue.TryEnqueue(UpdateHitRegions);
        }
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => LayoutTitle();
        void WindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (args.DidPresenterChange) LayoutTitle();
        }
        var titleWindow = AppWindow;
        XamlRoot? attachedRoot = null;
        bar.Loaded += (_, _) =>
        {
            attachedRoot = bar.XamlRoot;
            attachedRoot.Changed += RootChanged;
            titleWindow.Changed += WindowChanged;
            LayoutTitle();
        };
        bar.Unloaded += (_, _) =>
        {
            if (attachedRoot != null) attachedRoot.Changed -= RootChanged;
            titleWindow.Changed -= WindowChanged;
        };
        bar.SizeChanged += (_, _) => LayoutTitle();
        bar.RegisterPropertyChangedCallback(FrameworkElement.FlowDirectionProperty, (_, _) => LayoutTitle());
        _globalSearchBox.SizeChanged += (_, _) => UpdateHitRegions();
        _translationControl.SizeChanged += (_, _) => UpdateHitRegions();
        _incognitoPill.SizeChanged += (_, _) => UpdateHitRegions();
        _globalSearchAction.SizeChanged += (_, _) => UpdateHitRegions();

        return bar;
    }

    private Grid BuildWorkspace(FrameworkElement content, TabView? tabs = null)
    {
        // Keep the history controls in the scaled workspace, beside the tab strip.
        var workspace = new Grid();
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new());
        workspace.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        workspace.ColumnDefinitions.Add(new());

        _backButton = ParkKit.CompactIconButton("\uE72B", L.Tr("返回"), GoBack);
        _forwardButton = ParkKit.CompactIconButton("\uE72A", L.Tr("前进"), () =>
        {
            if (!IsGated && _activeTab.ForwardStack.Count > 0 &&
                _activeTab.ForwardStack[^1].RetainedView is { } retained &&
                _activeTab.StageHost.Children.Contains(retained))
            {
                NavigateForward();
                return;
            }
            QueueNavigation(NavigateForward);
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_backButton, "Alt+Left");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_forwardButton, "Alt+Right");
        foreach (var button in new[] { _backButton, _forwardButton })
        {
            button.Resources["ButtonBackgroundDisabled"] = button.Background;
            ((FontIcon)button.Content).MirroredWhenRightToLeft = true;
        }
        _historyButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 4,
            Children = { _backButton, _forwardButton },
        };
        workspace.Children.Add(_workspaceHistory);
        if (tabs is not null)
        {
            Grid.SetColumn(tabs, 1);
            workspace.Children.Add(tabs);
        }
        Grid.SetRow(content, 1);
        Grid.SetColumnSpan(content, 2);
        workspace.Children.Add(content);
        return workspace;
    }

    private NavigationView BuildNavigationView(ParkBrushScheme c)
    {
        var nav = new NavigationView
        {
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            PaneDisplayMode = NavigationViewPaneDisplayMode.Auto,
            CompactModeThresholdWidth = 0,
            ExpandedModeThresholdWidth = 840,
            OpenPaneLength = 224,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };

        PopulateNavigation(nav);

        void OpenSection(NavigationViewItem? item, bool reenter)
        {
            if (_restoringNavigation || item?.Tag is not string tag) return;
            var primary = PrimaryTab;
            if (tag == _primarySectionTag && (!reenter || (primary.BackStack.Count == 0 && _activeTab == primary)))
            {
                if (reenter) _pendingNavigation = null;
                return;
            }
            // Cached sections stay mounted in _primaryStageHost: switch synchronously on this frame
            // so NavigationView's indicator and page reveal move together with zero dispatch lag.
            if (!IsGated && _sectionCache.ContainsKey(tag))
            {
                _pendingNavigation = null;
                _processingNavigation = true;
                try
                {
                    if (tag.StartsWith("domain:", StringComparison.Ordinal)) SelectPrimarySection("discover", tag[7..]);
                    else SelectPrimarySection(tag, null);
                }
                finally { _processingNavigation = false; }
                return;
            }
            QueueNavigation(() =>
            {
                if (tag.StartsWith("domain:", StringComparison.Ordinal)) SelectPrimarySection("discover", tag[7..]);
                else SelectPrimarySection(tag, null);
            });
        }
        nav.SelectionChanged += (_, args) => OpenSection(args.SelectedItemContainer as NavigationViewItem, false);
        nav.ItemInvoked += (_, args) => OpenSection(args.InvokedItemContainer as NavigationViewItem, true);

        // Multi-tab workspace: native WinUI TabView strip (auto-hides when only 1 tab is open),
        // keeping each tab's StageHost permanently mounted for zero spurious Unloaded events.
        _tabView = new TabView
        {
            IsAddTabButtonVisible = false,
            CanDragTabs = true,
            CanReorderTabs = true,
            TabWidthMode = TabViewWidthMode.SizeToContent,
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(4, 2, 4, 0),
        };
        _tabView.SizeChanged += (_, _) => FitTabHeaders(_tabView);
        _tabView.SelectionChanged += (_, _) =>
        {
            if (_syncingTabView) return;
            if (_tabView.SelectedItem is TabViewItem { Tag: WorkspaceTab tab })
                SwitchToTab(tab);
        };
        _tabView.TabCloseRequested += (_, args) =>
        {
            if (args.Tab.Tag is WorkspaceTab tab) CloseTab(tab);
        };
        _tabView.TabItemsChanged += (_, _) =>
        {
            if (_syncingTabView) return;
            var reordered = _tabView.TabItems.OfType<TabViewItem>()
                .Select(item => item.Tag as WorkspaceTab)
                .OfType<WorkspaceTab>()
                .ToList();
            if (reordered.Count == _tabs.Count)
            {
                _tabs.Clear();
                _tabs.AddRange(reordered);
            }
        };

        _tabsContentHost = new Grid
        {
            Background = c.Workspace,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1, 1, 0, 0),
            CornerRadius = new CornerRadius(8, 0, 0, 0),
        };

        _primaryStageHost = new Grid
        {
            Background = c.Workspace,
        };
        var primaryTab = new WorkspaceTab
        {
            Id = "primary",
            IsPrimary = true,
            Title = L.Tr("工作区"),
            Glyph = "\uE80F",
            StageHost = _primaryStageHost,
        };
        _tabs.Add(primaryTab);
        _activeTab = primaryTab;
        _tabsContentHost.Children.Add(_primaryStageHost);
        nav.Content = BuildWorkspace(_tabsContentHost, _tabView);
        RebuildTabStrip();
        return nav;
    }

    private static (string Prefix, string Suffix) SplitTabTitle(string title)
    {
        var elements = System.Globalization.StringInfo.ParseCombiningCharacters(title);
        if (elements.Length <= 12) return (title, "");
        var cut = elements[^5];
        if (!title[cut..].Any(char.IsDigit)) return (title, "");
        // Leave short volume labels intact, including the space before "Vol.12" or "Том 12".
        if (char.IsLetter(title, cut) && char.IsLetter(title, elements[^6]))
        {
            for (var i = 6; i <= 10; i++)
            {
                if (!char.IsWhiteSpace(title, elements[^i])) continue;
                return (title[..elements[^i]], title[elements[^i]..]);
            }
            if (title[cut] is >= '\u0600' and <= '\u08ff') return (title, "");
        }
        return (title[..cut], title[cut..]);
    }

    private static FrameworkElement TabHeading(string title, string? source)
    {
        var (prefix, suffix) = SplitTabTitle(title);
        var header = new Grid { MaxWidth = 260 };
        if (source is not null)
        {
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = source, MaxWidth = 96, Margin = new Thickness(0, 0, 6, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ParkTheme.Current.OnSurfaceVariant,
            });
        }
        var name = new TextBlock { Text = prefix, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, header.ColumnDefinitions.Count);
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(name);
        if (suffix.Length != 0)
        {
            var end = new TextBlock { Text = suffix };
            Grid.SetColumn(end, header.ColumnDefinitions.Count);
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            header.Children.Add(end);
        }
        return header;
    }

    private static string CompactTabSource(string source)
    {
        var elements = System.Globalization.StringInfo.ParseCombiningCharacters(source);
        if (elements.Length <= 8) return source;
        return source[..elements[2]] + "…" + source[elements[^5]..];
    }

    private static TabViewItem CreateTabItem(string title, string glyph, bool primary, string? source, string? shortSource)
    {
        var label = source is null ? title : title + " · " + source;
        var item = new TabViewItem
        {
            Header = TabHeading(title, shortSource),
            IconSource = new FontIconSource { Glyph = glyph },
            IsClosable = !primary,
        };
        ToolTipService.SetToolTip(item, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, label);
        return item;
    }

    private static void FitTabHeaders(TabView view)
    {
        if (view.ActualWidth <= 0) return;
        // Allow for the TabView scroll arrows plus icon, close button and tab padding.
        var width = Math.Clamp(view.ActualWidth - 172, 120, 260);
        foreach (var item in view.TabItems.OfType<TabViewItem>())
        {
            if (item.Header is Grid header && header.MaxWidth != width)
                header.MaxWidth = width;
        }
    }

    private void RebuildTabStrip()
    {
        if (_tabView is null) return;
        _syncingTabView = true;
        try
        {
            _tabView.Visibility = ContentMode == DisplayMode.Normal && _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            UpdateHistoryButtons();
            _tabView.TabItems.Clear();
            if (_tabs.Count <= 1) return;

            TabViewItem? activeItem = null;
            var sources = _tabs.ToDictionary(tab => tab, tab => tab.InitialWork is { } work
                ? WorkCardBuilder.SourceLabel(work.Source, AppHost.Instance.Sources.GetSource(work.Source)?.Manifest) : null);
            var badges = new Dictionary<WorkspaceTab, string>();
            foreach (var group in _tabs.GroupBy(tab => tab.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                if (group.Count() < 2) continue;
                foreach (var match in group.Where(tab => sources[tab] != null)
                             .GroupBy(tab => CompactTabSource(sources[tab]!), StringComparer.CurrentCultureIgnoreCase))
                {
                    var number = 0;
                    var ambiguous = match.Count() > 1;
                    foreach (var tab in match.OrderBy(tab => tab.Id, StringComparer.Ordinal))
                        badges[tab] = ambiguous ? $"{++number} · {match.Key}" : match.Key;
                }
            }
            foreach (var tab in _tabs)
            {
                var captured = tab;
                var item = CreateTabItem(tab.Title, tab.Glyph, tab.IsPrimary, sources[tab], badges.GetValueOrDefault(tab));
                item.Tag = tab;
                if (!tab.IsPrimary)
                {
                    item.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
                    {
                        if (!e.GetCurrentPoint(item).Properties.IsMiddleButtonPressed) return;
                        e.Handled = true;
                        CloseTab(captured);
                    }), handledEventsToo: true);
                }
                _tabView.TabItems.Add(item);
                if (ReferenceEquals(tab, _activeTab)) activeItem = item;
            }
            FitTabHeaders(_tabView);
            if (activeItem is not null) _tabView.SelectedItem = activeItem;
        }
        finally { _syncingTabView = false; }
    }

    private void SwitchToTab(WorkspaceTab tab)
    {
        if (ReferenceEquals(_activeTab, tab) || !_tabs.Contains(tab)) return;
        _pendingNavigation = null;
        StopVerification?.Invoke();
        LeaveContent();
        SectionLifecycle.SetActive(_activeTab.ActiveView, false);
        _activeTab.StageHost.Visibility = Visibility.Collapsed;
        _activeTab = tab;
        _activeTab.StageHost.Visibility = Visibility.Visible;
        SectionLifecycle.SetActive(_activeTab.ActiveView, true);
        ParkKit.EnterView(_activeTab.StageHost, durationMs: 95, fromOpacity: 0.80f, offsetY: 4f);
        ActiveTabChanged?.Invoke();
        RebuildTabStrip();
        UpdateNavigationState();
    }

    private void CloseTab(WorkspaceTab tab)
    {
        if (tab.IsPrimary) return;
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (ReferenceEquals(_activeTab, tab))
        {
            var next = _tabs[index == 0 ? 1 : index - 1];
            SwitchToTab(next);
        }
        foreach (var child in tab.StageHost.Children.OfType<FrameworkElement>().ToArray())
            SectionLifecycle.SetActive(child, false);
        tab.StageHost.Children.Clear();
        tab.ActiveView = null;
        tab.BackStack.Clear();
        tab.ForwardStack.Clear();
        _tabs.Remove(tab);
        _tabsContentHost?.Children.Remove(tab.StageHost);
        RebuildTabStrip();
        UpdateNavigationState();
    }

    private readonly List<Action> _navigationLabels = [];

    private void PopulateNavigation(NavigationView nav)
    {
        NavigationViewItem Item(string? tag, string glyph, Func<string> label, double iconSize = 16)
        {
            var item = new NavigationViewItem
            {
                Content = label(),
                Tag = tag,
                Icon = new FontIcon { Glyph = glyph, FontSize = iconSize },
                SelectsOnInvoked = tag != null,
            };
            _navigationLabels.Add(() => item.Content = label());
            return item;
        }

        NavigationViewItemHeader Header(Func<string> label)
        {
            var header = new NavigationViewItemHeader { Content = label() };
            _navigationLabels.Add(() => header.Content = label());
            return header;
        }

        nav.MenuItems.Add(Header(() => L.Tr("浏览")));
        _discoverItem = Item("discover", "\uE80F", () => L.Tr("发现"));
        nav.MenuItems.Add(_discoverItem);

        // A parent with no route only toggles its children, including in compact mode.
        _domainsItem = Item(null, "\uECA5", () => L.Tr("全部域"));
        var hidden = AppSettings.Instance.HiddenDomains;
        foreach (var key in AppSettings.Instance.DomainOrder)
        {
            var child = Item($"domain:{key}", "\uE8B7", () => L.DomainDisplayName(key), 13);
            child.Visibility = hidden.Contains(key) ? Visibility.Collapsed : Visibility.Visible;
            _domainsItem.MenuItems.Add(child);
        }
        _domainsItem.Visibility = AppSettings.Instance.DomainOrder.All(hidden.Contains) ? Visibility.Collapsed : Visibility.Visible;
        nav.MenuItems.Add(_domainsItem);
        nav.MenuItems.Add(Item("rankings", "\uE9D2", () => L.Tr("排行榜")));

        nav.MenuItems.Add(new NavigationViewItemSeparator());
        nav.MenuItems.Add(Header(() => L.Tr("书库")));
        _libraryItem = Item("library", "\uE8F1", () => L.Tr("收藏"));
        nav.MenuItems.Add(_libraryItem);
        nav.MenuItems.Add(Item("history", "\uE81C", () => L.Tr("历史")));
        nav.MenuItems.Add(Item("subscriptions", "\uE787", () => L.Tr("订阅")));
        nav.MenuItems.Add(Item("downloads", "\uE896", () => L.Tr("下载")));

        nav.MenuItems.Add(new NavigationViewItemSeparator());
        nav.MenuItems.Add(Header(() => L.Tr("工具")));
        nav.MenuItems.Add(Item("reverse", "\uEB9F", () => L.Tr("图片反搜")));
        nav.MenuItems.Add(Item("tavern", "\uE8BD", () => L.Tr("酒馆")));

        nav.FooterMenuItems.Add(Item("sources", "\uE774", () => L.Tr("站点管理")));
        nav.FooterMenuItems.Add(Item("settings", "\uE713", () => L.Tr("设置")));
    }

    private void LibraryChanged(LibraryCollection collection)
    {
        if (collection is LibraryCollection.Favorites or LibraryCollection.Chapters)
            DispatcherQueue.TryEnqueue(RefreshFavoriteBadge);
    }

    private async void RefreshFavoriteBadge()
    {
        if (_libraryItem is not { } item || !OpenWindows.Contains(this)) return;
        _badgeRefresh?.Cancel();
        void Display(int count)
        {
            item.InfoBadge = count > 0 ? new InfoBadge { Value = count } : null;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, count > 0
                ? L.Tr("收藏，{value0} 个新章节", new Dictionary<string, object?> { ["value0"] = count })
                : L.Tr("收藏"));
        }
        if (IsGated || !AppSettings.Instance.BadgeUnread) { Display(0); return; }
        using var request = new CancellationTokenSource();
        _badgeRefresh = request;
        try
        {
            // Merge rapid writes from the same check or reading session. SQLite reads can run synchronously.
            await Task.Delay(200, request.Token);
            var count = await Task.Run(() => AppHost.Instance.Library.UnreadFavoriteUpdatesAsync(request.Token), request.Token);
            if (!request.IsCancellationRequested && !IsGated && AppSettings.Instance.BadgeUnread) Display(count);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) { if (!request.IsCancellationRequested) Display(0); }
        finally { if (_badgeRefresh == request) _badgeRefresh = null; }
    }

    internal void SearchAcrossSources(string keyword, string? category = null, bool metadataOnly = false, bool remember = false, FrameworkElement? returnView = null)
    {
        NavigateInActiveTab(() => DiscoverAndSearchViews.CreateAggregateSearchView(keyword, CreateCallbacks(), this, category, metadataOnly, remember), recordHistory: true, returnView: returnView ?? CurrentActiveView);
    }

    public void OpenWorkInTab(WorkItem work, bool selectImmediately) =>
        OpenWorkInTab(work, selectImmediately, () => WorkDestination.Create(work, this, CreateCallbacks()));

    private void OpenWorkInTab(WorkItem work, bool selectImmediately, Func<FrameworkElement> builder)
    {
        if (_tabsContentHost is null)
        {
            NavigatePrimary(builder);
            return;
        }

        var host = new Grid
        {
            Background = ParkTheme.Current.Workspace,
            Visibility = Visibility.Collapsed,
        };
        var initialView = builder();
        PageTranslation.For(initialView);
        host.Children.Add(initialView);
        SectionLifecycle.SetActive(initialView, selectImmediately);
        var tab = new WorkspaceTab
        {
            Id = Guid.NewGuid().ToString("N"),
            IsPrimary = false,
            Title = string.IsNullOrWhiteSpace(work.Title) ? work.Id : work.Title,
            Glyph = ParkKit.MediaSemanticGlyph(work.MediaKind),
            InitialWork = work,
            StageHost = host,
            ActiveView = initialView,
            CurrentBuilder = builder,
        };
        _tabs.Add(tab);
        _tabsContentHost.Children.Add(host);

        if (selectImmediately)
            SwitchToTab(tab);
        else
            RebuildTabStrip();
    }

    internal void OpenQueuedWork(WorkItem item, ShortVideoQueue queue, bool background = false)
    {
        FrameworkElement Create() => WorkDestination.Create(item, this, CreateCallbacks(), queue);
        if (background) OpenWorkInTab(item, false, Create);
        else NavigatePrimary(Create);
    }

    internal void OpenWork(WorkItem work, FrameworkElement? returnView = null) =>
        NavigateInActiveTab(() => WorkDestination.Create(work, this, CreateCallbacks()), recordHistory: true, returnView: returnView ?? CurrentActiveView);

    internal void OpenSource(string source, string? keyword = null, System.Text.Json.Nodes.JsonObject? filters = null,
        string? link = null, WorkPage? initialPage = null, string? category = null, FrameworkElement? returnView = null,
        bool focusSearch = false)
    {
        NavigateInActiveTab(() => DiscoverAndSearchViews.CreateSourceBrowseView(source, keyword, CreateCallbacks(), this, filters, link, initialPage, category, focusSearch), recordHistory: true, returnView: returnView ?? CurrentActiveView);
    }

    public void NavigatePrimary(Func<FrameworkElement> pageBuilder, bool recordHistory = true) =>
        NavigateInActiveTab(pageBuilder, recordHistory, CurrentActiveView);

    internal void NavigatePrimary(Func<FrameworkElement> pageBuilder, bool recordHistory, FrameworkElement? returnView) =>
        NavigateInActiveTab(pageBuilder, recordHistory, returnView ?? CurrentActiveView);

    private bool IsCachedPrimarySection(FrameworkElement view)
    {
        foreach (var cached in _sectionCache.Values)
            if (ReferenceEquals(cached, view)) return true;
        return false;
    }

    private void PruneStageChildren(WorkspaceTab tab)
    {
        var keep = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
        if (tab.ActiveView is not null) keep.Add(tab.ActiveView);
        if (tab.IsPrimary)
        {
            foreach (var cached in _sectionCache.Values) keep.Add(cached);
        }

        int overlayBudget = MaxMountedOverlayViews;
        for (int distance = 1; distance <= Math.Max(tab.BackStack.Count, tab.ForwardStack.Count) && overlayBudget > 0; distance++)
        {
            KeepOverlay(tab.BackStack, distance);
            KeepOverlay(tab.ForwardStack, distance);
        }

        void KeepOverlay(List<NavEntry> stack, int distance)
        {
            if (overlayBudget <= 0 || stack.Count < distance) return;
            var view = stack[^distance].RetainedView;
            if (view is null || view is ReaderSurface || keep.Contains(view)) return;
            keep.Add(view);
            overlayBudget--;
        }

        for (int i = tab.StageHost.Children.Count - 1; i >= 0; i--)
        {
            var child = tab.StageHost.Children[i];
            if (keep.Contains(child)) continue;
            if (child is FrameworkElement fe) SectionLifecycle.SetActive(fe, false);
            tab.StageHost.Children.RemoveAt(i);
        }
    }

    private bool MountAndShow(WorkspaceTab tab, FrameworkElement nextView, bool keepPreviousMounted, bool animate, bool isSectionSwitch)
    {
        var previousView = tab.ActiveView;
        PageTranslation.For(nextView);
        var alreadyMounted = tab.StageHost.Children.Contains(nextView);

        if (ReferenceEquals(previousView, nextView))
        {
            if (!alreadyMounted) tab.StageHost.Children.Add(nextView);
            nextView.Visibility = Visibility.Visible;
            SectionLifecycle.SetActive(nextView, true);
            PruneStageChildren(tab);
            return true;
        }

        if (previousView is not null)
        {
            SectionLifecycle.SetActive(previousView, false);
            if (previousView is ReaderSurface || (!keepPreviousMounted && !(tab.IsPrimary && IsCachedPrimarySection(previousView))))
            {
                tab.StageHost.Children.Remove(previousView);
            }
            else
            {
                previousView.Visibility = Visibility.Collapsed;
            }
        }

        nextView.Visibility = Visibility.Visible;
        if (!alreadyMounted)
            tab.StageHost.Children.Add(nextView);
        tab.ActiveView = nextView;
        SectionLifecycle.SetActive(nextView, true);
        PruneStageChildren(tab);

        if (animate)
        {
            if (isSectionSwitch)
                ParkKit.EnterView(nextView, durationMs: 95, fromOpacity: alreadyMounted ? 0.78f : 0.68f, offsetY: 5f);
            else
                ParkKit.EnterView(nextView, durationMs: 110, fromOpacity: alreadyMounted ? 0.78f : 0.65f, offsetY: alreadyMounted ? 5f : 8f);
        }
        return alreadyMounted;
    }

    private void NavigateInActiveTab(Func<FrameworkElement> pageBuilder, bool recordHistory, FrameworkElement? returnView, WorkspaceTab? targetTab = null, bool isSectionSwitch = false)
    {
        _pendingNavigation = null;
        // Defer user initiated cold page construction until pointer feedback is painted.
        if (!_processingNavigation && _rootGrid.IsLoaded)
        {
            QueueNavigation(() => NavigateInActiveTab(pageBuilder, recordHistory, returnView, targetTab, isSectionSwitch));
            return;
        }
        var tab = targetTab ?? _activeTab;
        if (!ReferenceEquals(tab, _activeTab))
            SwitchToTab(tab);

        if (recordHistory && tab.CurrentBuilder is not null)
        {
            var currentView = tab.ActiveView;
            var offset = CaptureScrollOffset(currentView);
            // Retain live browse/discover/detail/library views for instant Back with exact scroll restoration,
            // while NEVER retaining ReaderSurface so media/audio/display handles always release on navigation.
            var canRetain = currentView is not null && currentView is not ReaderSurface &&
                            (returnView is null || ReferenceEquals(currentView, returnView));
            tab.BackStack.Add(new NavEntry(tab.CurrentBuilder, canRetain ? currentView : null, offset));
            tab.ForwardStack.Clear();
            TrimRetainedViews(tab);
        }

        var previousView = tab.ActiveView;
        tab.CurrentBuilder = pageBuilder;
        ExitPlayerOverlay();
        var nextView = pageBuilder();
        // Replacing an episode or chapter continues the same viewing session.
        if (!recordHistory && _expandedSurface != null && nextView is ReaderSurface { SupportsExpansion: true } reader)
            _expandedSurface = reader;
        else
            SetContentMode(DisplayMode.Normal);
        MountAndShow(tab, nextView, keepPreviousMounted: recordHistory, animate: recordHistory || previousView is not null, isSectionSwitch: isSectionSwitch);
        UpdateNavigationState();
    }

    private static void TrimRetainedViews(WorkspaceTab tab)
    {
        int budget = MaxRetainedViewsPerTab;
        // Both stacks are nearest at the tail. Keep nearby pages in either direction.
        for (int distance = 1; distance <= Math.Max(tab.BackStack.Count, tab.ForwardStack.Count); distance++)
        {
            Visit(tab.BackStack, distance);
            Visit(tab.ForwardStack, distance);
        }

        void Visit(List<NavEntry> stack, int distance)
        {
            if (stack.Count < distance || stack[^distance].RetainedView is null) return;
            if (budget > 0) budget--;
            else stack[^distance] = stack[^distance] with { RetainedView = null };
        }
    }

    private static double CaptureScrollOffset(FrameworkElement? view)
    {
        if (view is null) return 0;
        var sv = InfiniteScrollHelper.FindScrollViewer(view);
        return sv?.VerticalOffset ?? 0;
    }

    private static void RestoreScrollOffset(FrameworkElement view, double offset)
    {
        if (offset <= 0.5) return;
        void Apply()
        {
            var sv = InfiniteScrollHelper.FindScrollViewer(view);
            sv?.ChangeView(null, offset, null, disableAnimation: true);
        }
        if (view.IsLoaded) view.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Apply);
        else
        {
            void Once(object sender, RoutedEventArgs args)
            {
                view.Loaded -= Once;
                view.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Apply);
            }
            view.Loaded += Once;
        }
    }

    internal void OpenSourceManagement() =>
        NavigateInActiveTab(() => LibraryAndSettingsViews.CreateSourceManageView(
            source => OpenSource(source.Key, returnView: CurrentActiveView)), true, CurrentActiveView);

    internal void OpenSubscriptionSettings() =>
        NavigateInActiveTab(() => LibraryAndSettingsViews.CreateSubscriptionsView(this, CreateCallbacks(),
            LibraryAndSettingsViews.SubscriptionSection.Targets), recordHistory: true, returnView: CurrentActiveView);

    private void NavigateBack()
    {
        _pendingNavigation = null;
        var tab = _activeTab;
        if (tab.BackStack.Count == 0) return;
        LeaveContent();

        var currentView = tab.ActiveView;
        if (tab.CurrentBuilder is not null)
        {
            var canRetain = currentView is not null && currentView is not ReaderSurface;
            tab.ForwardStack.Add(new NavEntry(tab.CurrentBuilder, canRetain ? currentView : null, CaptureScrollOffset(currentView)));
        }

        var prev = tab.BackStack[^1];
        tab.BackStack.RemoveAt(tab.BackStack.Count - 1);
        TrimRetainedViews(tab);
        tab.CurrentBuilder = prev.Build;
        var view = prev.RetainedView ?? prev.Build();
        var wasMounted = MountAndShow(tab, view, keepPreviousMounted: true, animate: true, isSectionSwitch: false);
        if (!wasMounted) RestoreScrollOffset(view, prev.VerticalOffset);
        UpdateNavigationState();
    }

    private void NavigateForward()
    {
        _pendingNavigation = null;
        var tab = _activeTab;
        if (tab.ForwardStack.Count == 0) return;
        LeaveContent();

        var currentView = tab.ActiveView;
        if (tab.CurrentBuilder is not null)
        {
            var canRetain = currentView is not null && currentView is not ReaderSurface;
            tab.BackStack.Add(new NavEntry(tab.CurrentBuilder, canRetain ? currentView : null, CaptureScrollOffset(currentView)));
        }

        var next = tab.ForwardStack[^1];
        tab.ForwardStack.RemoveAt(tab.ForwardStack.Count - 1);
        TrimRetainedViews(tab);
        tab.CurrentBuilder = next.Build;
        var view = next.RetainedView ?? next.Build();
        var wasMounted = MountAndShow(tab, view, keepPreviousMounted: true, animate: true, isSectionSwitch: false);
        if (!wasMounted) RestoreScrollOffset(view, next.VerticalOffset);
        UpdateNavigationState();
    }

    private void UpdateNavigationState()
    {
        if (_backButton is null || _activeTab is null) return;
        // Submitting a global query keeps the same title bar alive. Move focus
        // off its editor before the new page changes the available commands.
        if (!IsGated && _globalSearchBox.XamlRoot is { } root)
        {
            for (var node = FocusManager.GetFocusedElement(root) as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node != _globalSearchBox) continue;
                if (_navView?.SelectedItem is NavigationViewItem selected && selected.IsLoaded)
                    selected.Focus(FocusState.Programmatic);
                else if (_discoverItem?.IsLoaded == true)
                    _discoverItem.Focus(FocusState.Programmatic);
                break;
            }
        }
        _translationControl.SetPage(CurrentTranslation);
        UpdateGlobalSearch();
        UpdateHistoryButtons();
    }

    private void UpdateHistoryButtons()
    {
        var canBack = _activeTab.BackStack.Count > 0;
        var canForward = _activeTab.ForwardStack.Count > 0;
        _backButton.IsEnabled = canBack;
        _forwardButton.IsEnabled = canForward;
        _backButton.Opacity = canBack ? 1 : 0.38;
        _forwardButton.Opacity = canForward ? 1 : 0.38;
        var visible = ContentMode == DisplayMode.Normal && (_tabs.Count > 1 || canBack || canForward);
        _historyButtons.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // Skip reparenting collapsed history buttons across pages on every top-level sidebar switch.
        if (!visible) return;
        var host = _tabs.Count == 1 && CurrentActiveView is WorkspacePage page
            ? page.HistoryHost : _workspaceHistory;
        if (host != _historyHost)
        {
            // An unloaded page can still own the buttons even when Parent is null.
            if (_historyHost is not null) _historyHost.Child = null;
            _historyHost = host;
            _historyButtons.Margin = host == _workspaceHistory
                ? new Thickness(12, 4, 8, 4) : new Thickness(0, 0, 12, 0);
            host.Child = _historyButtons;
        }
    }

    private Func<FrameworkElement> BuildDiscoverBuilder(string? domainFilter)
    {
        void OpenHistory(HistoryDomainScope? scope)
        {
            var history = new FavoriteShelfView(showHistory: true, historyScope: scope);
            NavigateInActiveTab(() => history.Create(CreateCallbacks(), this), recordHistory: true, returnView: CurrentActiveView);
        }

        FrameworkElement Create() => DiscoverAndSearchViews.CreateDiscoverView(
            domainFilter,
            CreateCallbacks(),
            onSelectDomain: OpenDiscoverDomain,
            onOpenSource: (src, category) => OpenSource(src.Key, category: category, returnView: CurrentActiveView),
            onOpenRankings: () => NavigateInActiveTab(() => DiscoverAndSearchViews.CreateRankingsView(CreateCallbacks(), this, domainFilter), recordHistory: true, returnView: CurrentActiveView),
            onOpenReverseSearch: () => NavigateInActiveTab(() => DiscoverAndSearchViews.CreateReverseSearchView(this), recordHistory: true, returnView: CurrentActiveView),
            onOpenHistory: OpenHistory,
            onReferenceSearch: (keyword, category) => SearchAcrossSources(keyword, category, metadataOnly: true, returnView: CurrentActiveView),
            onDomainSearch: (keyword, category) => SearchAcrossSources(keyword, category, remember: true, returnView: CurrentActiveView),
            onSearchSource: src => OpenSource(src.Key, returnView: CurrentActiveView, focusSearch: true));

        return () =>
        {
            if (domainFilter != null && AppSettings.Instance.HiddenDomains.Contains(domainFilter))
                return BuildDiscoverBuilder(null)();
            var view = Create();
            void SyncNavSelection()
            {
                if (!ReferenceEquals(PrimaryTab.ActiveView, view) || _navView is null) return;
                _primarySectionTag = domainFilter is null ? "discover" : "domain:" + domainFilter;
                var target = domainFilter is null ? _discoverItem : _domainsItem.MenuItems.OfType<NavigationViewItem>()
                    .FirstOrDefault(item => Equals(item.Tag, _primarySectionTag));
                if (target == null || ReferenceEquals(_navView.SelectedItem, target)) return;
                _restoringNavigation = true;
                try { _navView.SelectedItem = target; }
                finally { _restoringNavigation = false; }
            }
            view.Loaded += (_, _) => SyncNavSelection();
            SectionLifecycle.OnActivated(view, SyncNavSelection);
            return view;
        };
    }

    internal void OpenDiscoverDomain(string? domainFilter)
    {
        // Clicking a domain capsule on Discover preserves Back history instead of wiping it.
        QueueNavigation(() => NavigateInActiveTab(BuildDiscoverBuilder(domainFilter), recordHistory: true, returnView: CurrentActiveView));
    }

    private void OnSourcesChanged() =>
        DispatcherQueue.TryEnqueue(InvalidateDiscoverCache);

    private void InvalidateDiscoverCache()
    {
        _sectionCache.Remove("discover");
        foreach (var key in _cachedDomainOrder.ToArray())
            _sectionCache.Remove(key);
        _cachedDomainOrder.Clear();
        if (_tabs.Count > 0) PruneStageChildren(PrimaryTab);
    }

    private void InvalidateSectionCache()
    {
        _sectionCache.Clear();
        _cachedDomainOrder.Clear();
        if (_tabs.Count > 0) PruneStageChildren(PrimaryTab);
    }

    private void SelectPrimarySection(string section, string? domainFilter)
    {
        var primary = PrimaryTab;
        if (!ReferenceEquals(_activeTab, primary)) SwitchToTab(primary);
        var sectionKey = domainFilter is null ? section : "domain:" + domainFilter;
        _primarySectionTag = sectionKey;
        primary.BackStack.Clear();
        primary.ForwardStack.Clear();

        Func<FrameworkElement> factory = section switch
        {
            "rankings" => () => DiscoverAndSearchViews.CreateRankingsView(CreateCallbacks(), this, null),
            "reverse" => () => DiscoverAndSearchViews.CreateReverseSearchView(this),
            "library" => () => _shelf.Create(CreateCallbacks(), this),
            "history" => () => new FavoriteShelfView(showHistory: true).Create(CreateCallbacks(), this),
            "downloads" => () => LibraryAndSettingsViews.CreateDownloadsView(this, CreateCallbacks()),
            "subscriptions" => () => LibraryAndSettingsViews.CreateSubscriptionsView(this, CreateCallbacks()),
            "tavern" => () => TavernCatalogView.Create(this),
            "sources" => () => LibraryAndSettingsViews.CreateSourceManageView(
                src => OpenSource(src.Key, returnView: CurrentActiveView)),
            "settings" => () => LibraryAndSettingsViews.CreateSettingsView(this),
            _ => BuildDiscoverBuilder(domainFilter),
        };

        var cacheable = section is not ("history" or "tavern");
        Func<FrameworkElement> cachedBuilder = () =>
        {
            if (cacheable && _sectionCache.TryGetValue(sectionKey, out var cached))
            {
                if (sectionKey.StartsWith("domain:", StringComparison.Ordinal))
                {
                    _cachedDomainOrder.Remove(sectionKey);
                    _cachedDomainOrder.AddLast(sectionKey);
                }
                return cached;
            }
            var created = factory();
            if (cacheable)
            {
                _sectionCache[sectionKey] = created;
                if (sectionKey.StartsWith("domain:", StringComparison.Ordinal))
                {
                    _cachedDomainOrder.Remove(sectionKey);
                    _cachedDomainOrder.AddLast(sectionKey);
                    while (_cachedDomainOrder.Count > MaxCachedDomainSections)
                    {
                        var oldest = _cachedDomainOrder.First!.Value;
                        _cachedDomainOrder.RemoveFirst();
                        _sectionCache.Remove(oldest);
                    }
                }
            }
            return created;
        };

        NavigateInActiveTab(cachedBuilder, recordHistory: false, returnView: null, targetTab: primary, isSectionSwitch: true);
    }

    private Grid BuildOnboardingOverlay(ParkBrushScheme c) =>
        new OnboardingView(this, c, () =>
        {
            InvalidateSectionCache();
            if (_standaloneWork is null) SelectPrimarySection("discover", null);
            RefreshOverlaysVisibility();
        });

    private Grid BuildLockOverlay(ParkBrushScheme c)
    {
        var overlay = new Grid
        {
            Background = c.Surface,
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel
        {
            Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(new FontIcon
        {
            Glyph = "\uE72E",
            FontSize = 42,
            Foreground = c.Primary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = L.Tr("HentaiPark 已锁定"),
            FontFamily = ParkTheme.SansFont,
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = c.OnSurface,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        var unlockBtn = ParkKit.PrimaryButton(L.Tr("Windows Hello 解锁"), "\uE928", async () => await VerifyUnlockAsync());
        unlockBtn.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(unlockBtn);

        overlay.Children.Add(panel);
        return overlay;
    }

    private static Grid BuildShutdownOverlay(ParkBrushScheme c)
    {
        var overlay = new Grid
        {
            Background = c.Surface,
            Opacity = 0.94,
            Visibility = Visibility.Collapsed,
        };
        var sp = new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sp.Children.Add(new ProgressRing { IsActive = true, Width = 36, Height = 36 });
        sp.Children.Add(new TextBlock
        {
            Text = L.Tr("正在安全保存数据并关闭运行时…"),
            FontFamily = ParkTheme.SansFont,
            FontSize = 14,
            Foreground = c.OnSurface,
        });
        overlay.Children.Add(sp);
        return overlay;
    }

    private void RefreshOverlaysVisibility()
    {
        if (_onboardingOverlay is null) return;
        if (IsGated)
        {
            LeaveContent();
            StopVerification?.Invoke();
        }
        var needsOnboarding = !AppSettings.Instance.AdultConfirmed || !AppSettings.Instance.Onboarded;
        _onboardingOverlay.Visibility = needsOnboarding ? Visibility.Visible : Visibility.Collapsed;
        _lockOverlay.Visibility = (!needsOnboarding && _locked) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var child in _rootGrid.Children.Take(2))
            child.Visibility = IsGated || child == _titleBarDragRegion && ContentMode == DisplayMode.FullScreen
                ? Visibility.Collapsed : Visibility.Visible;
        if (IsGated) ClearToasts();
        else DispatcherQueue.TryEnqueue(() => LibraryAndSettingsViews.CheckAtStartup(this, _rootGrid));
        if (_browserProgress is not null) _browserProgress.Visibility = IsGated ? Visibility.Collapsed : Visibility.Visible;
        if (_browserNotice is not null) _browserNotice.Visibility = IsGated ? Visibility.Collapsed : Visibility.Visible;
        if (_compactPlayer is not null) _compactPlayer.Visibility = IsGated ? Visibility.Collapsed : Visibility.Visible;
        RefreshFavoriteBadge();
        GateChanged?.Invoke();
    }

    internal void ExitPlayerOverlay(Border? owner = null)
    {
        if (_compactPlayer == null || owner != null && owner != _videoFrame) return;
        if (!_closing && AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        RestorePlayerLayout();
    }

    internal void TogglePlayerOverlay(Border frame)
    {
        if (IsGated) return;
        if (_compactPlayer is not null)
        {
            ExitPlayerOverlay(frame);
            return;
        }
        if (!OwnsActivePage(frame) || ContentMode != DisplayMode.Normal ||
            frame.Child is not Grid player || !NativeWindowHelper.ToggleCompactOverlay(this)) return;
        _videoFrame = frame;
        frame.Child = null;
        _compactPlayer = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        _compactPlayer.Children.Add(player);
        var restore = ParkKit.TonalButton(L.Tr("退出画中画"), "\uE8A7", onClick: () => TogglePlayerOverlay(frame));
        restore.HorizontalAlignment = HorizontalAlignment.Right;
        restore.VerticalAlignment = VerticalAlignment.Top;
        restore.Margin = new Thickness(8);
        _compactPlayer.Children.Add(restore);
        Grid.SetRowSpan(_compactPlayer, 2);
        _rootGrid.Children.Insert(_rootGrid.Children.IndexOf(_onboardingOverlay), _compactPlayer);
    }

    private void RestorePlayerLayout()
    {
        if (_compactPlayer is not { } layer || _videoFrame is not { } frame) return;
        var player = layer.Children[0];
        layer.Children.RemoveAt(0);
        _rootGrid.Children.Remove(layer);
        frame.Child = player;
        _compactPlayer = null;
        _videoFrame = null;
    }

    private bool Exiting => _closing || _allowClose || AppHost.Instance.Shutdown.Failed;
    internal bool IsGated => _locked || !AppSettings.Instance.AdultConfirmed || !AppSettings.Instance.Onboarded || Exiting;

    private readonly SemaphoreSlim _promptSlot = new(1, 1);

    // WinUI permits one ContentDialog per XamlRoot. Retain the result of a check while
    // another prompt or a user-initiated dialog owns the window, without fetching again.
    internal async Task<ContentDialogResult?> ShowPromptAsync(ContentDialog dialog, Func<bool> relevant,
        CancellationToken token = default)
    {
        static bool ContainsDialog(DependencyObject node)
        {
            if (node is ContentDialog) return true;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (ContainsDialog(VisualTreeHelper.GetChild(node, i))) return true;
            return false;
        }

        bool Valid() => !token.IsCancellationRequested && !_closing && OpenWindows.Contains(this) &&
            _rootGrid.IsLoaded && relevant();
        await _promptSlot.WaitAsync(token);
        try
        {
            var retries = 0;
            while (Valid())
            {
                var blocker = VisualTreeHelper.GetOpenPopupsForXamlRoot(_rootGrid.XamlRoot)
                    .FirstOrDefault(p => p.IsOpen && p.Child is { } child && ContainsDialog(child));
                if (IsGated || !IsActiveWindow || blocker != null)
                {
                    var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Wake() => changed.TrySetResult();
                    void OnChanged(object? sender, object args) => Wake();
                    if (blocker != null) blocker.Closed += OnChanged;
                    Activated += OnChanged;
                    Closed += OnChanged;
                    GateChanged += Wake;
                    ActiveTabChanged += Wake;
                    try { await changed.Task.WaitAsync(token); }
                    finally
                    {
                        if (blocker != null) blocker.Closed -= OnChanged;
                        Activated -= OnChanged;
                        Closed -= OnChanged;
                        GateChanged -= Wake;
                        ActiveTabChanged -= Wake;
                    }
                    continue;
                }
                void HideIfGated() { if (IsGated) dialog.Hide(); }
                GateChanged += HideIfGated;
                try
                {
                    var result = await dialog.ShowAsync();
                    return Valid() && !IsGated ? result : null;
                }
                // A dialog can still be closing after its popup leaves the visual tree.
                catch (Exception error) when ((error is System.Runtime.InteropServices.COMException or InvalidOperationException)
                    && retries++ < 3) { await Task.Delay(150, token); }
                finally { GateChanged -= HideIfGated; }
            }
            return null;
        }
        finally { _promptSlot.Release(); }
    }

    private static void StopLockTimer()
    {
        _lockTimer?.Stop();
        _inactiveSince = null;
    }

    private static void SetLocked(bool value)
    {
        StopLockTimer();
        _promptOnActivation = _locked = value;
        if (value) DesktopAudio.Pause();
        foreach (var window in OpenWindows)
        {
            window.RefreshOverlaysVisibility();
            window.ApplySecurityAndTheme();
        }
    }

    private async Task VerifyUnlockAsync()
    {
        if (Exiting || _hiddenToTray || !_locked || _unlockPromptOpen ||
            !AppSettings.Instance.Onboarded || !AppSettings.Instance.AdultConfirmed) return;
        _promptOnActivation = false;
        _unlockPromptOpen = true;
        try
        {
            if (await NativeWindowHelper.AuthenticateWindowsHelloAsync(this, L.Tr("验证身份以解锁 HentaiPark")) &&
                !Exiting && !_hiddenToTray && OpenWindows.Contains(this))
                SetLocked(false);
        }
        finally { _unlockPromptOpen = false; }
    }

    private void ApplySecurityAndTheme()
    {
        var secure = AppSettings.Instance.SecureScreen || AppSettings.Instance.AppLock || _locked;
        NativeWindowHelper.ApplySecureScreen(this, secure);
        if (_rootGrid is not null)
        {
            _rootGrid.RequestedTheme = ParkTheme.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        }
    }

    private void ApplyBackdrop()
    {
        SystemBackdrop = !ParkTheme.HighContrast && MicaController.IsSupported()
            ? new MicaBackdrop { Kind = MicaKind.BaseAlt } : null;
        if (_rootGrid is not null)
        {
            _rootGrid.Background = SystemBackdrop is not null && !ParkTheme.HighContrast
                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : ParkTheme.Current.Surface;
        }
    }

    private void OnSystemColorsChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing || _rootGrid is null || !OpenWindows.Contains(this) || ParkTheme.HighContrast) return;
            var targetTheme = ParkTheme.IsEffectiveDark() ? ElementTheme.Dark : ElementTheme.Light;
            var themeChanged = ParkTheme.FollowsSystemTheme && _rootGrid.RequestedTheme != targetTheme;
            var accentChanged = ParkTheme.FollowsSystemAccent && _appliedSeedColor != ParkTheme.ResolveSeedColor();
            if (themeChanged || accentChanged)
                RefreshWindowTheme();
        });
    }

    private void OnContrastChanged(Microsoft.UI.System.ThemeSettings settings, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing || !OpenWindows.Contains(this)) return;
            ParkTheme.HighContrast = _systemTheme.HighContrast;
            ApplyBackdrop();
            RefreshWindowTheme();
        });
    }

    private void OnSettingsChanged(SettingsDomain domain, string key)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (key == "incognito") ClearToasts();
            if (_incognitoPill is not null)
                _incognitoPill.Visibility = AppSettings.Instance.Incognito ? Visibility.Visible : Visibility.Collapsed;

            if (key == "desktopScale") _workspace.ApplyScale();
            if (key == "badgeUnread") RefreshFavoriteBadge();
            if (key == "voiceBackgroundPlayback" && !AppSettings.Instance.VoiceBackgroundPlayback)
                VoiceBar.Stop();
            if (key is "secureScreen" or "appLock")
                ApplySecurityAndTheme();
            if (key == "appLock" && !AppSettings.Instance.AppLock) SetLocked(false);
            if (key is "adultConfirmed" or "onboarded") RefreshOverlaysVisibility();
            if (key is "closeAction" or "closeToTray" or "adultConfirmed" or "onboarded") SyncTrayPresence();
            if (key == "hiddenDomains")
            {
                var hidden = AppSettings.Instance.HiddenDomains;
                if (_domainsItem is not null)
                {
                    foreach (var child in _domainsItem.MenuItems.OfType<NavigationViewItem>())
                        if (child.Tag is string tag && tag.StartsWith("domain:", StringComparison.Ordinal))
                            child.Visibility = hidden.Contains(tag[7..]) ? Visibility.Collapsed : Visibility.Visible;
                    _domainsItem.Visibility = AppSettings.Instance.DomainOrder.All(hidden.Contains) ? Visibility.Collapsed : Visibility.Visible;
                }
                _sectionCache.Remove("rankings");
                foreach (var tab in _tabs)
                {
                    foreach (var stack in new[] { tab.BackStack, tab.ForwardStack })
                        for (int i = 0; i < stack.Count; i++)
                            if (stack[i].RetainedView is WorkspacePage { UsesVisibleDomains: true })
                                stack[i] = stack[i] with { RetainedView = null };
                }
            }
            if (key == "domainOrder" && _domainsItem is not null)
            {
                var items = _domainsItem.MenuItems;
                var order = AppSettings.Instance.DomainOrder;
                for (var i = 0; i < order.Count; i++)
                {
                    var item = items.OfType<NavigationViewItem>().FirstOrDefault(child => Equals(child.Tag, "domain:" + order[i]));
                    if (item == null || items.IndexOf(item) == i) continue;
                    items.Remove(item);
                    items.Insert(i, item);
                }
            }

            if (key is "homeDimension" or "homeMedia" or "homeCategories" or "hiddenDomains" or "domainOrder" or "dataSavingMode" or "incognito" or "adultConfirmed")
                InvalidateDiscoverCache();

            if (key is "themeMode" or "seedColor" or "useSystemAccent")
                RefreshWindowTheme();
        });
    }

    private void RefreshWindowTheme()
    {
        ParkTheme.Refresh();
        _appliedSeedColor = ParkTheme.ResolveSeedColor();
        var targetTheme = ParkTheme.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        // Toggle theme cleanly so WinUI re-evaluates updated ThemeDictionary accent brushes on live controls.
        _rootGrid.RequestedTheme = targetTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        _rootGrid.RequestedTheme = targetTheme;
        _rootGrid.Background = SystemBackdrop is not null && !ParkTheme.HighContrast
            ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            : ParkTheme.Current.Surface;
        NativeWindowHelper.ConfigureCustomTitleBar(this, _titleBarDragRegion, ParkTheme.Current.IsDark);
        RebuildTabStrip();
    }

    private void RefreshShellLocale()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!OpenWindows.Contains(this) || _closing) return;
            InvalidateSectionCache();
            _translationControl.Refresh();
            _rootGrid.FlowDirection = L.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            ToolTipService.SetToolTip(_backButton, L.Tr("返回"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_backButton, L.Tr("返回"));
            ToolTipService.SetToolTip(_forwardButton, L.Tr("前进"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_forwardButton, L.Tr("前进"));
            _globalSearchBox.PlaceholderText = L.Tr("全局搜索、粘贴链接或输入番号 (Ctrl+K)");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_globalSearchBox, L.Tr("全局搜索"));
            ParkKit.SetTonalButtonLabel(_globalSearchAction, L.Tr("全局搜索"));
            ToolTipService.SetToolTip(_globalSearchAction, _globalSearchBox.PlaceholderText);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_globalSearchAction, "Ctrl+K");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(_globalSearchBox, "Ctrl+K");
            ((StackPanel)_incognitoPill.Content).Children.OfType<TextBlock>().Single().Text = L.Tr("无痕浏览");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_incognitoPill, L.Tr("无痕浏览"));
            ToolTipService.SetToolTip(_incognitoPill, L.Tr("无痕浏览") + " · " + L.Tr("关闭"));

            if (_standaloneWork is null)
            {
                // Preserve WinUI's selected container and expanded subtree during a language change.
                foreach (var refresh in _navigationLabels) refresh();

                PrimaryTab.Title = L.Tr("工作区");
                RebuildTabStrip();
                foreach (var tab in _tabs.Where(t => !t.IsPrimary))
                {
                    if (tab.ActiveView is ReaderSurface reader) reader.RefreshLabels?.Invoke();
                    else if (tab.CurrentBuilder is not null)
                        MountAndShow(tab, tab.CurrentBuilder(), keepPreviousMounted: false, animate: false, isSectionSwitch: false);
                }
            }

            var primary = PrimaryTab;
            if (primary.ActiveView is ReaderSurface primaryReader) primaryReader.RefreshLabels?.Invoke();
            else if (primary.CurrentBuilder is not null)
                MountAndShow(primary, primary.CurrentBuilder(), keepPreviousMounted: false, animate: false, isSectionSwitch: false);
            UpdateNavigationState();
            if (_compactPlayer?.Children.OfType<Button>().FirstOrDefault() is { } restore)
                ParkKit.SetTonalButtonLabel(restore, L.Tr("退出画中画"));

            _tray?.UpdateLabels(L.Tr("显示主窗口"), L.Tr("退出"));
            var c = ParkTheme.Current;
            RefreshOverlay(ref _onboardingOverlay, BuildOnboardingOverlay(c));
            RefreshOverlay(ref _lockOverlay, BuildLockOverlay(c));
            RefreshOverlay(ref _shutdownOverlay, BuildShutdownOverlay(c));
            RefreshOverlaysVisibility();
        });
    }

    private void RefreshOverlay(ref Grid current, Grid next)
    {
        Grid.SetRowSpan(next, 2);
        _rootGrid.Children[_rootGrid.Children.IndexOf(current)] = next;
        current = next;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _active = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_active && !Exiting && !_hiddenToTray) _ = CheckBackup();
        static async Task CheckBackup()
        {
            try { await AppHost.Instance.Backups.AutomaticIfDueAsync(AppPaths.BackupsDir); }
            catch (Exception) { /* Backup settings exposes the failed check; the next activation can retry. */ }
        }
        if (!AppSettings.Instance.AppLock) return;
        if (_active)
        {
            if (_inactiveSince is long since && Environment.TickCount64 - since >= AppSettings.Instance.AppLockAfter * 1000L)
                SetLocked(true);
            StopLockTimer();
            if (_promptOnActivation && !Exiting && !_hiddenToTray)
                DispatcherQueue.TryEnqueue(async () => { if (_active && _promptOnActivation) await VerifyUnlockAsync(); });
            return;
        }
        if (_locked) return;
        // 同一消息循环内切换应用窗口不启动离开计时。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (OpenWindows.Any(w => w._active) || OpenWindows.Count == 0 || _inactiveSince.HasValue || _locked || !AppSettings.Instance.AppLock) return;
            _inactiveSince = Environment.TickCount64;
            if (AppSettings.Instance.AppLockAfter == 0) { SetLocked(true); return; }
            if (_lockTimer is null)
            {
                _lockTimer = new DispatcherTimer();
                _lockTimer.Tick += (_, _) => SetLocked(true);
            }
            _lockTimer.Interval = TimeSpan.FromSeconds(AppSettings.Instance.AppLockAfter);
            _lockTimer.Start();
        });
    }

    private void EnsureTray()
    {
        var openLabel = L.Tr("显示主窗口");
        var exitLabel = L.Tr("退出");
        if (_tray is not null)
        {
            _tray.UpdateLabels(openLabel, exitLabel);
            return;
        }
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Branding", "app.ico");
        _tray = new WindowsTray(
            restore: () => DispatcherQueue.TryEnqueue(RestoreFromTray),
            exit: () => DispatcherQueue.TryEnqueue(() => _ = RequestExitAsync(fromTray: true)),
            openLabel: openLabel,
            exitLabel: exitLabel,
            iconPath: iconPath);
    }

    private void SyncTrayPresence()
    {
        if (_closing || _allowClose || !OpenWindows.Contains(this)) return;
        var keepTray = AppSettings.Instance.AdultConfirmed && AppSettings.Instance.Onboarded &&
            (_hiddenToTray || (OpenWindows.Count == 1 && AppSettings.Instance.CloseAction == WindowCloseAction.MinimizeToTray));
        if (keepTray)
        {
            EnsureTray();
        }
        else if (_tray is not null)
        {
            _tray.Dispose();
            _tray = null;
        }
    }

    private void HideToTray()
    {
        if (_hiddenToTray) return;
        _fullScreen.Finish();
        _hiddenToTray = true;
        EnsureTray();
        NativeWindowHelper.Hide(this);
    }

    private void RestoreFromTray()
    {
        if (_closing || _allowClose || !OpenWindows.Contains(this)) return;
        _hiddenToTray = false;
        NativeWindowHelper.Show(this);
        SyncTrayPresence();
    }

    private bool HasOpenContentDialog()
    {
        if (_rootGrid?.XamlRoot is not { } xamlRoot) return false;
        static bool ContainsDialog(DependencyObject node)
        {
            if (node is ContentDialog) return true;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (ContainsDialog(VisualTreeHelper.GetChild(node, i))) return true;
            return false;
        }
        return VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot)
            .Any(p => p.IsOpen && p.Child is { } child && ContainsDialog(child));
    }

    private async Task PromptCloseActionAsync()
    {
        if (_closePromptOpen || _closing || _allowClose || !OpenWindows.Contains(this)) return;
        _closePromptOpen = true;
        try
        {
            await Task.Yield();
            if (_closing || _allowClose || !OpenWindows.Contains(this) || _rootGrid?.XamlRoot is not { } xamlRoot)
                return;
            if (IsGated)
            {
                if (!AppSettings.Instance.AdultConfirmed || !AppSettings.Instance.Onboarded || _locked)
                    await RequestExitAsync();
                return;
            }

            var c = ParkTheme.Current;
            var description = new TextBlock
            {
                Text = L.Tr("选择点击关闭按钮时的操作。可随时在设置中更改。"),
                Foreground = c.OnSurfaceVariant,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13.5,
            };
            var trayOption = new RadioButton
            {
                Content = L.Tr("最小化到系统托盘"),
                GroupName = "WindowCloseAction",
                IsChecked = true,
            };
            var exitOption = new RadioButton
            {
                Content = L.Tr("直接退出"),
                GroupName = "WindowCloseAction",
            };
            var rememberCheck = new CheckBox
            {
                Content = L.Tr("记住我的选择，不再询问"),
                Margin = new Thickness(0, 4, 0, 0),
            };
            var body = new StackPanel { Spacing = 8, MinWidth = 300 };
            body.Children.Add(description);
            body.Children.Add(trayOption);
            body.Children.Add(exitOption);
            body.Children.Add(rememberCheck);

            bool confirmed;
            if (!HasOpenContentDialog())
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = L.Tr("关闭主窗口"),
                    Content = body,
                    PrimaryButtonText = L.Tr("确定"),
                    CloseButtonText = L.Tr("取消"),
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = _rootGrid.RequestedTheme,
                    FlowDirection = L.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                };
                void HideIfGated() { if (IsGated) dialog.Hide(); }
                GateChanged += HideIfGated;
                try
                {
                    confirmed = await dialog.ShowAsync() == ContentDialogResult.Primary && !IsGated;
                }
                catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    dialog.Content = null;
                    confirmed = await ShowCloseFallbackPopupAsync(xamlRoot, body);
                }
                finally { GateChanged -= HideIfGated; }
            }
            else
            {
                confirmed = await ShowCloseFallbackPopupAsync(xamlRoot, body);
            }

            if (!confirmed || _closing || _allowClose || !OpenWindows.Contains(this) || IsGated) return;
            var chosen = trayOption.IsChecked == true ? WindowCloseAction.MinimizeToTray : WindowCloseAction.Exit;
            if (rememberCheck.IsChecked == true)
                AppSettings.Instance.CloseAction = chosen;
            if (chosen == WindowCloseAction.MinimizeToTray)
            {
                HideToTray();
            }
            else
            {
                await RequestExitAsync();
            }
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    private async Task<bool> ShowCloseFallbackPopupAsync(XamlRoot xamlRoot, StackPanel body)
    {
        var c = ParkTheme.Current;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmButton = ParkKit.PrimaryButton(L.Tr("确定"), onClick: () => completion.TrySetResult(true));
        var cancelButton = ParkKit.TonalButton(L.Tr("取消"), onClick: () => completion.TrySetResult(false));
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
        };
        actions.Children.Add(confirmButton);
        actions.Children.Add(cancelButton);

        var layout = new StackPanel { Spacing = 14 };
        layout.Children.Add(new TextBlock
        {
            Text = L.Tr("关闭主窗口"),
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = c.OnSurface,
            TextWrapping = TextWrapping.Wrap,
        });
        layout.Children.Add(body);
        layout.Children.Add(actions);

        var card = new Border
        {
            Background = c.Card,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(24),
            MaxWidth = 440,
            MinWidth = 340,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = layout,
        };
        var backdrop = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 0, 0, 0)),
            RequestedTheme = _rootGrid.RequestedTheme,
            FlowDirection = L.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Width = xamlRoot.Size.Width,
            Height = xamlRoot.Size.Height,
        };
        backdrop.Children.Add(card);
        backdrop.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; completion.TrySetResult(false); }
            else if (e.Key == VirtualKey.Enter) { e.Handled = true; completion.TrySetResult(true); }
        };
        void SyncSize(XamlRoot root, XamlRootChangedEventArgs _)
        {
            backdrop.Width = root.Size.Width;
            backdrop.Height = root.Size.Height;
        }
        void CancelIfGated() { if (IsGated) completion.TrySetResult(false); }
        xamlRoot.Changed += SyncSize;
        GateChanged += CancelIfGated;

        var popup = new Microsoft.UI.Xaml.Controls.Primitives.Popup
        {
            XamlRoot = xamlRoot,
            IsLightDismissEnabled = false,
            Child = backdrop,
        };
        popup.IsOpen = true;
        confirmButton.Focus(FocusState.Programmatic);
        try
        {
            var result = await completion.Task;
            return result && !IsGated;
        }
        finally
        {
            popup.IsOpen = false;
            xamlRoot.Changed -= SyncSize;
            GateChanged -= CancelIfGated;
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        if (_closing || _closePromptOpen) return;
        StopVerification?.Invoke();
        if (!Exiting && OpenWindows.Count == 1 && AppSettings.Instance.AdultConfirmed && AppSettings.Instance.Onboarded && !_hiddenToTray)
        {
            switch (AppSettings.Instance.CloseAction)
            {
                case WindowCloseAction.MinimizeToTray:
                    HideToTray();
                    return;
                case WindowCloseAction.Ask when !_locked:
                    _ = PromptCloseActionAsync();
                    return;
            }
        }
        _ = RequestExitAsync();
    }

    internal bool CanUpgrade => !IsGated && OpenWindows.Count == 1;

    internal async Task ExitForUpdateAsync(Action launch)
    {
        if (!CanUpgrade || _allowClose) return;
        _launchUpdate = launch;
        try { await RequestExitAsync(); }
        finally { _launchUpdate = null; }
    }

    private Action? _launchUpdate;

    private async Task RequestExitAsync(bool fromTray = false)
    {
        if (_closing || _allowClose || !OpenWindows.Contains(this)) return;
        _fullScreen.Finish();
        _closing = true;
        // Keep the icon until Closed. A failed save must leave a way back in.
        if (fromTray) HideToTray();
        GateChanged?.Invoke();
        StopVerification?.Invoke();
        // Closing may have originated in AppWindow.Closing itself.
        await Task.Yield();
        if (!await TavernSessionView.TryCloseDraftAsync(Content.XamlRoot))
        {
            _closing = false;
            GateChanged?.Invoke();
            if (_hiddenToTray) RestoreFromTray();
            return;
        }
        if (OpenWindows.FirstOrDefault(window => window != this && !window._allowClose) is { } next)
        {
            AppHost.Instance.Sources.HostWindowHandle = NativeWindowHelper.GetHwnd(next);
            AppHost.Instance.JsEngine.ChangeParent(AppHost.Instance.Sources.HostWindowHandle);
            _allowClose = true;
            Close();
            return;
        }

        _shutdownOverlay.Visibility = Visibility.Visible;
        DesktopAudio.Pause();
        var detached = new List<(WorkspaceTab Tab, NavEntry Entry)>();
        async Task DetachViews()
        {
            // Reattach the player for Unloaded without changing the native window presenter.
            RestorePlayerLayout();
            VoiceBar.Stop();
            _sectionCache.Clear();
            _cachedDomainOrder.Clear();
            foreach (var tab in _tabs)
            {
                if (tab.CurrentBuilder is not null && tab.ActiveView is FrameworkElement view)
                {
                    detached.Add((tab, new NavEntry(tab.CurrentBuilder,
                        view is ReaderSurface ? null : view, CaptureScrollOffset(view))));
                }
                foreach (var child in tab.StageHost.Children.OfType<FrameworkElement>().ToArray())
                    SectionLifecycle.SetActive(child, false);
                tab.StageHost.Children.Clear();
                tab.ActiveView = null;
            }
            // Allow Unloaded to queue the last position before the barrier drains.
            await Task.Yield();
        }

        var shutdown = AppHost.Instance.Shutdown;
        if (await shutdown.ExitAsync(DetachViews))
        {
            try { _launchUpdate?.Invoke(); }
            catch { NativeWindowHelper.ShowStartupError(L.Tr("无法打开安装程序，请重试或前往官方发布页下载"), L.IsRtl); }
            _allowClose = true;
            Close();
            return;
        }

        _closing = false;
        // Only a failed shutdown needs a usable desktop window again.
        if (_compactPlayer == null && AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        if (detached.Count != 0) SetContentMode(DisplayMode.Normal);
        if (shutdown.Detached)
        {
            // Stop is committed. Only retrying shutdown is safe.
            _shutdownOverlay.Children.Clear();
            var retry = ParkKit.PrimaryButton(L.Tr("重试"), onClick: () => _ = RequestExitAsync());
            retry.HorizontalAlignment = HorizontalAlignment.Center;
            retry.VerticalAlignment = VerticalAlignment.Center;
            _shutdownOverlay.Children.Add(retry);
            if (_hiddenToTray) RestoreFromTray();
            return;
        }
        _shutdownOverlay.Visibility = Visibility.Collapsed;
        foreach (var (tab, entry) in detached)
        {
            var view = entry.RetainedView ?? entry.Build();
            MountAndShow(tab, view, keepPreviousMounted: false, animate: false, isSectionSwitch: false);
            RestoreScrollOffset(view, entry.VerticalOffset);
        }
        RefreshOverlaysVisibility();
        if (_hiddenToTray) RestoreFromTray();
        ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error);
    }
}
