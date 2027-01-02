using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Park.Core;
using Park.Core.Configuration;
using Park.Core.Localization;

namespace Park.App.Views;

internal sealed class TranslationControl : Button
{
    private PageTranslation? _page;
    private readonly TextBlock _label = new()
    {
        FontSize = 14,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly StackPanel _wide;
    private Microsoft.UI.Xaml.Shapes.Path? _icon;
    private bool _compact;
    private readonly Flyout _panel = new();

    internal TranslationControl()
    {
        VerticalAlignment = VerticalAlignment.Center;
        MinHeight = 32;
        MinWidth = 0;
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(12, 0, 10, 0);
        _wide = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center,
            Children = { _label, new FontIcon { Glyph = "\uE70D", FontSize = 10, VerticalAlignment = VerticalAlignment.Center } },
        };
        Content = _wide;
        Flyout = _panel;
        _panel.Closed += (_, _) => _panel.Content = null;
        _panel.Opening += (_, _) =>
        {
            var content = BuildPanel();
            _panel.Content = new ScrollViewer
            {
                Content = content, MaxHeight = Math.Max(140, XamlRoot.Size.Height - 125),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
        };
        Loaded += (_, _) => { if (_page != null) _page.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => { if (_page != null) _page.Changed -= Refresh; };
        Refresh();
    }

    internal void SetPage(PageTranslation? page)
    {
        if (_page == page) return;
        if (_panel.IsOpen) _panel.Hide();
        if (IsLoaded && _page != null) _page.Changed -= Refresh;
        _page = page;
        if (IsLoaded && page != null) page.Changed += Refresh;
        Refresh();
    }

    internal void Compact(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        if (compact)
            _icon ??= (Microsoft.UI.Xaml.Shapes.Path)((DataTemplate)Application.Current.Resources["ParkTranslationIcon"]).LoadContent();
        Content = compact ? _icon : _wide;
        Width = compact ? 36 : double.NaN;
        Padding = compact ? new Thickness(0) : new Thickness(12, 0, 10, 0);
        Refresh();
    }

    internal void Refresh()
    {
        _label.Text = L.Tr("翻译");
        _label.FontFamily = ParkTheme.SansFont;
        var enabled = _page?.Enabled ?? AppSettings.Instance.AutoTranslateContent;
        var c = ParkTheme.Current;
        Background = enabled ? c.SecondaryContainer : _compact ? c.Transparent : c.ContainerHighest;
        Foreground = enabled ? c.OnSecondaryContainer : c.OnSurface;
        if (_icon != null) _icon.Stroke = Foreground;
        var hint = L.Tr("内容翻译") + " · " + (_page?.Original == true ? L.Tr("显示原文（仅当前页面）")
            : enabled ? L.Tr("翻译") + " · " + TargetLanguage : L.Tr("显示原文"));
        AutomationProperties.SetName(this, hint);
        ToolTipService.SetToolTip(this, hint);
    }

    private static string TargetLanguage => PublicContract.Languages.First(l => l.Id == L.CurrentLocale).Name;

    internal static void BindAutomatic(ToggleSwitch toggle)
    {
        var settings = AppSettings.Instance;
        void Sync() => toggle.IsOn = settings.AutoTranslateContent;
        void Changed(SettingsDomain domain, string key)
        {
            if (key == "autoTranslateContent") toggle.DispatcherQueue.TryEnqueue(Sync);
        }
        toggle.Loaded += (_, _) => { settings.Changed += Changed; Sync(); };
        toggle.Unloaded += (_, _) => settings.Changed -= Changed;
        toggle.Toggled += (_, _) =>
        {
            if (settings.AutoTranslateContent != toggle.IsOn) settings.AutoTranslateContent = toggle.IsOn;
        };
    }

    private StackPanel BuildPanel()
    {
        var page = _page;
        var c = ParkTheme.Current;
        var panel = new StackPanel { Width = 296, Spacing = 10 };
        panel.Children.Add(ParkKit.SerifHeader(L.Tr("内容翻译") + " · " + TargetLanguage, 16));
        ToggleSwitch Row(string name, bool value)
        {
            var toggle = new ToggleSwitch
            {
                IsOn = value, OnContent = "", OffContent = "", MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            AutomationProperties.SetName(toggle, name);
            var row = new Grid { ColumnSpacing = 12, MinHeight = 36 };
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = ParkTheme.SansFont, Foreground = c.OnSurface,
            });
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            panel.Children.Add(row);
            return toggle;
        }
        var automatic = Row(L.Tr("自动翻译可见内容"), AppSettings.Instance.AutoTranslateContent);
        BindAutomatic(automatic);
        if (page != null && (page.HasNovel || page.Bindings.Any(binding => binding.Translatable)))
        {
            var original = Row(L.Tr("显示原文（仅当前页面）"), page.Original);
            original.Toggled += (_, _) => { if (page.Original != original.IsOn) page.ShowOriginal(original.IsOn); };
            automatic.Toggled += (_, _) => original.IsOn = page.Original;
            var translate = ParkKit.TonalButton(L.Tr("翻译当前页面"), "\uE8C1", onClick: () =>
            {
                page.Translate();
                _panel.Hide();
            });
            translate.HorizontalAlignment = HorizontalAlignment.Stretch;
            panel.Children.Add(translate);
        }
        panel.Children.Add(new TextBlock
        {
            Text = L.Tr("内置翻译会将所选标题、简介、标签、评论、正文、字幕、弹幕及搜索词发送至 Google 翻译。若遇限流或连接故障，相关文字会发送至微软翻译。命中当前语言词包的内容、账号凭据、Cookie 和阅读记录不会发送。"),
            FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = c.OnSurfaceVariant,
        });
        return panel;
    }
}
