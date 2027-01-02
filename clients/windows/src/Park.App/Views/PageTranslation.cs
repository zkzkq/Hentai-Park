using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Shell;
using Park.Core.Configuration;
using Park.Core.Localization;

namespace Park.App.Views;

// The mounted page owns overrides and cached text. A retained tab can pause without losing either.
internal sealed class PageTranslation
{
    private static readonly ConditionalWeakTable<FrameworkElement, PageTranslation> Pages = new();
    private readonly FrameworkElement _root;
    private bool _manual;
    private bool _reported;
    internal bool Original { get; private set; }
    internal bool Enabled => !Original && (_manual || AppSettings.Instance.AutoTranslateContent);
    internal bool Active => SectionLifecycle.IsActive(_root) && _root.XamlRoot != null;
    internal int Attempt { get; private set; }
    internal readonly HashSet<DiscoveryTitles.TitleBinding> Bindings = [];
    internal readonly Dictionary<(string Language, string Text), string> Cache = [];
    internal event Action? Changed;
    internal bool HasNovel { get; set; }

    internal static PageTranslation For(FrameworkElement root) => Pages.GetValue(root, r => new(r));

    internal static PageTranslation? Find(FrameworkElement element)
    {
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement view && Pages.TryGetValue(view, out var page)) return page;
        return null;
    }

    private PageTranslation(FrameworkElement root)
    {
        _root = root;
        SectionLifecycle.OnActivated(root, Refresh);
        SectionLifecycle.OnDeactivated(root, Refresh);
        root.Loaded += (_, _) => AppSettings.Instance.Changed += PreferenceChanged;
        root.Unloaded += (_, _) => AppSettings.Instance.Changed -= PreferenceChanged;
    }

    private void PreferenceChanged(SettingsDomain domain, string key)
    {
        if (key is not ("autoTranslateContent" or "language")) return;
        void Apply()
        {
            if (key == "autoTranslateContent") _manual = Original = false;
            Refresh();
        }
        if (_root.DispatcherQueue.HasThreadAccess) Apply();
        else _root.DispatcherQueue.TryEnqueue(Apply);
    }

    internal void Translate()
    {
        _manual = true;
        Original = false;
        Refresh();
    }

    internal void ShowOriginal(bool value)
    {
        Original = value;
        Refresh();
    }

    private void Refresh()
    {
        Attempt++;
        _reported = false;
        foreach (var binding in Bindings.ToArray()) binding.Refresh();
        Changed?.Invoke();
    }

    internal void ReportFailure()
    {
        if (_reported || !Active) return;
        _reported = true;
        MainWindow.OwnerOf(_root)?.ShowToast(L.Tr("翻译失败，请重试"), severity: InfoBarSeverity.Warning);
    }
}
