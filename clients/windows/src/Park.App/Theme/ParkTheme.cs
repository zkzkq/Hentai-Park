using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.Win32;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Park.App.Controls;
using Park.Core.Configuration;
using Park.Core.Localization;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Park.App.Theme;

public sealed record ParkColorScheme(
    bool IsDark,
    Color Surface,
    Color Workspace,
    Color Card,
    Color ContainerHigh,
    Color ContainerHighest,
    Color OnSurface,
    Color OnSurfaceVariant,
    Color Outline,
    Color OutlineVariant,
    Color Primary,
    Color OnPrimary,
    Color SecondaryContainer,
    Color OnSecondaryContainer,
    Color Error,
    Color OnError);

// 同一 UI 线程中的窗口共享语义画刷。更新颜色时保留控件及其阅读、播放与焦点状态。
public sealed class ParkBrushScheme
{
    private static SolidColorBrush Adopt(string key) =>
        Application.Current?.Resources is { } res && res.TryGetValue(key, out var existing) && existing is SolidColorBrush brush
            ? brush
            : new SolidColorBrush();

    public bool IsDark { get; private set; }
    public SolidColorBrush Transparent { get; } = Adopt("ParkTransparentBrush");
    public SolidColorBrush Surface { get; } = new();
    public SolidColorBrush Workspace { get; } = new();
    public SolidColorBrush Card { get; } = Adopt("ParkCardBrush");
    public SolidColorBrush ContainerHigh { get; } = Adopt("ParkContainerHighBrush");
    public SolidColorBrush ContainerHighest { get; } = Adopt("ParkContainerHighestBrush");
    public SolidColorBrush OnSurface { get; } = Adopt("ParkOnSurfaceBrush");
    public SolidColorBrush OnSurfaceVariant { get; } = Adopt("ParkOnSurfaceVariantBrush");
    public SolidColorBrush Outline { get; } = Adopt("ParkOutlineBrush");
    public SolidColorBrush OutlineVariant { get; } = Adopt("ParkOutlineVariantBrush");
    public SolidColorBrush Primary { get; } = Adopt("ParkPrimaryBrush");
    public SolidColorBrush PrimaryPointerOver { get; } = Adopt("ParkPrimaryPointerOverBrush");
    public SolidColorBrush PrimaryPressed { get; } = Adopt("ParkPrimaryPressedBrush");
    public SolidColorBrush OnPrimary { get; } = Adopt("ParkOnPrimaryBrush");
    public SolidColorBrush SecondaryContainer { get; } = Adopt("ParkSecondaryContainerBrush");
    public SolidColorBrush SecondaryContainerPointerOver { get; } = Adopt("ParkSecondaryContainerPointerOverBrush");
    public SolidColorBrush SecondaryContainerPressed { get; } = Adopt("ParkSecondaryContainerPressedBrush");
    public SolidColorBrush OnSecondaryContainer { get; } = Adopt("ParkOnSecondaryContainerBrush");
    public SolidColorBrush ContainerHighestPointerOver { get; } = Adopt("ParkContainerHighestPointerOverBrush");
    public SolidColorBrush ContainerHighestPressed { get; } = Adopt("ParkContainerHighestPressedBrush");
    public SolidColorBrush CardPointerOver { get; } = Adopt("ParkCardPointerOverBrush");
    public SolidColorBrush CardPressed { get; } = Adopt("ParkCardPressedBrush");
    public SolidColorBrush SubtleBorder { get; } = new();
    public SolidColorBrush Error { get; } = Adopt("ParkErrorBrush");
    public SolidColorBrush OnError { get; } = new();

    // The 36-DIP swatch needs a smooth 2-DIP ring. Fade just its edges, leaving the gap transparent.
    internal RadialGradientBrush SwatchRing { get; } = new()
    {
        GradientStops =
        {
            new GradientStop { Offset = 15d / 18 },
            new GradientStop { Offset = 16d / 18 },
            new GradientStop { Offset = 17d / 18 },
            new GradientStop { Offset = 1 },
        },
    };

    internal void Apply(ParkColorScheme colors)
    {
        IsDark = colors.IsDark;
        Transparent.Color = Color.FromArgb(0, 0, 0, 0);
        Surface.Color = colors.Surface;
        Workspace.Color = colors.Workspace;
        Card.Color = colors.Card;
        ContainerHigh.Color = colors.ContainerHigh;
        ContainerHighest.Color = colors.ContainerHighest;
        OnSurface.Color = colors.OnSurface;
        var clear = colors.OnSurface;
        clear.A = 0;
        var ring = SwatchRing.GradientStops;
        ring[0].Color = ring[3].Color = clear;
        ring[1].Color = ring[2].Color = colors.OnSurface;
        OnSurfaceVariant.Color = colors.OnSurfaceVariant;
        Outline.Color = colors.Outline;
        OutlineVariant.Color = colors.OutlineVariant;
        Primary.Color = colors.Primary;
        PrimaryPointerOver.Color = ParkTheme.ShiftTone(colors.Primary, colors.IsDark ? 0.06 : -0.06);
        PrimaryPressed.Color = ParkTheme.ShiftTone(colors.Primary, colors.IsDark ? -0.06 : -0.12);
        OnPrimary.Color = colors.OnPrimary;
        SecondaryContainer.Color = colors.SecondaryContainer;
        SecondaryContainerPointerOver.Color = ParkTheme.ShiftTone(colors.SecondaryContainer, colors.IsDark ? 0.05 : -0.05);
        SecondaryContainerPressed.Color = ParkTheme.ShiftTone(colors.SecondaryContainer, colors.IsDark ? -0.04 : -0.09);
        OnSecondaryContainer.Color = colors.OnSecondaryContainer;
        ContainerHighestPointerOver.Color = ParkTheme.ShiftTone(colors.ContainerHighest, colors.IsDark ? 0.06 : -0.05);
        ContainerHighestPressed.Color = ParkTheme.ShiftTone(colors.ContainerHighest, colors.IsDark ? -0.04 : -0.09);
        CardPointerOver.Color = ParkTheme.ShiftTone(colors.Card, colors.IsDark ? 0.04 : -0.03);
        CardPressed.Color = ParkTheme.ShiftTone(colors.Card, colors.IsDark ? 0.01 : -0.06);
        SubtleBorder.Color = Color.FromArgb(colors.IsDark ? (byte)28 : (byte)24, colors.OnSurface.R, colors.OnSurface.G, colors.OnSurface.B);
        Error.Color = colors.Error;
        OnError.Color = colors.OnError;
    }
}

/// <summary>
/// Park Fluent Editorial token engine aligned with lib/ui/theme.dart &amp; docs/design/WINDOWS.md:
/// - Warm neutral surfaces so covers carry the color
/// - WCAG AA (4.5:1) contrast calibration for all 6 preset accents + Windows system accent
/// - Dual-voice typography (Segoe UI Variable + script-matched CJK sans vs ParkSerif reading voice)
/// </summary>
public static class ParkTheme
{
    internal static bool HighContrast { get; set; }
    private static ParkBrushScheme? _palette;
    private static UISettings? _uiSettings;
    internal static event Action? SystemColorsChanged;
    private static double _textScaleFactor = 1.0;
    private static bool _animationsEnabled = true;

    public static ParkBrushScheme Current => _palette ?? Refresh();

    private static UISettings EnsureUISettings()
    {
        if (_uiSettings is not null) return _uiSettings;
        var ui = new UISettings();
        _textScaleFactor = Math.Clamp(ui.TextScaleFactor, 1.0, 1.5);
        _animationsEnabled = ui.AnimationsEnabled;
        ui.ColorValuesChanged += (_, _) => SystemColorsChanged?.Invoke();
        ui.TextScaleFactorChanged += (s, _) =>
        {
            try { _textScaleFactor = Math.Clamp(s.TextScaleFactor, 1.0, 1.5); } catch { }
        };
        ui.AnimationsEnabledChanged += (s, _) =>
        {
            try { _animationsEnabled = s.AnimationsEnabled; } catch { }
        };
        _uiSettings = ui;
        return ui;
    }

    public static double TextScaleFactor
    {
        get { try { EnsureUISettings(); } catch { } return _textScaleFactor; }
    }

    public static bool AnimationsEnabled
    {
        get { try { EnsureUISettings(); } catch { } return _animationsEnabled; }
    }

    internal static Style? SharedStyle(string key) =>
        Application.Current?.Resources is { } res && res.TryGetValue(key, out var val) && val is Style style
            ? style : null;

    internal static ParkBrushScheme Refresh()
    {
        var palette = _palette ??= new ParkBrushScheme();
        if (!HighContrast)
        {
            var scheme = BuildScheme(IsEffectiveDark(), ResolveSeedColor());
            palette.Apply(scheme);
            ApplyControlResources(Application.Current?.Resources, scheme);
            return palette;
        }
        var ui = EnsureUISettings();
        var bg = ui.UIElementColor(UIElementType.Window);
        var fg = ui.UIElementColor(UIElementType.WindowText);
        var selected = ui.UIElementColor(UIElementType.Highlight);
        var onSelected = ui.UIElementColor(UIElementType.HighlightText);
        palette.Apply(new ParkColorScheme(bg.R + bg.G + bg.B < 382, bg, bg, bg, bg, bg, fg, fg, fg, fg,
            selected, onSelected, selected, onSelected, fg, bg));
        return palette;
    }

    internal static void ApplyControlResources(ResourceDictionary? resources, ParkColorScheme? scheme = null)
    {
        if (resources is null || HighContrast) return;
        var colors = scheme ?? BuildScheme(IsEffectiveDark(), ResolveSeedColor());
        var primary = colors.Primary;
        var hover = ShiftTone(primary, colors.IsDark ? 0.06 : -0.06);
        var pressed = ShiftTone(primary, colors.IsDark ? -0.06 : -0.12);
        var light1 = ShiftTone(primary, 0.08);
        var light2 = ShiftTone(primary, 0.16);
        var light3 = ShiftTone(primary, 0.24);
        var dark1 = ShiftTone(primary, -0.08);
        var dark2 = ShiftTone(primary, -0.16);
        var dark3 = ShiftTone(primary, -0.24);

        void ApplyTo(ResourceDictionary dict)
        {
            dict["SystemAccentColor"] = primary;
            dict["SystemAccentColorLight1"] = light1;
            dict["SystemAccentColorLight2"] = light2;
            dict["SystemAccentColorLight3"] = light3;
            dict["SystemAccentColorDark1"] = dark1;
            dict["SystemAccentColorDark2"] = dark2;
            dict["SystemAccentColorDark3"] = dark3;

            dict["AccentFillColorDefaultBrush"] = new SolidColorBrush(primary);
            dict["AccentFillColorSecondaryBrush"] = new SolidColorBrush(hover);
            dict["AccentFillColorTertiaryBrush"] = new SolidColorBrush(pressed);
            dict["AccentTextFillColorPrimaryBrush"] = new SolidColorBrush(primary);
            dict["AccentTextFillColorSecondaryBrush"] = new SolidColorBrush(hover);
            dict["AccentTextFillColorTertiaryBrush"] = new SolidColorBrush(pressed);
            dict["TextOnAccentFillColorPrimaryBrush"] = new SolidColorBrush(colors.OnPrimary);
            dict["TextOnAccentFillColorSecondaryBrush"] = new SolidColorBrush(colors.OnPrimary);

            dict["NavigationViewSelectionIndicatorForeground"] = new SolidColorBrush(primary);
            dict["CheckBoxCheckBackgroundFillChecked"] = new SolidColorBrush(primary);
            dict["CheckBoxCheckBackgroundFillCheckedPointerOver"] = new SolidColorBrush(hover);
            dict["CheckBoxCheckBackgroundFillCheckedPressed"] = new SolidColorBrush(pressed);
            dict["CheckBoxCheckBackgroundStrokeChecked"] = new SolidColorBrush(primary);
            dict["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = new SolidColorBrush(hover);
            dict["CheckBoxCheckBackgroundStrokeCheckedPressed"] = new SolidColorBrush(pressed);
            dict["CheckBoxCheckGlyphForegroundChecked"] = new SolidColorBrush(colors.OnPrimary);
            dict["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = new SolidColorBrush(colors.OnPrimary);
            dict["CheckBoxCheckGlyphForegroundCheckedPressed"] = new SolidColorBrush(colors.OnPrimary);

            dict["ToggleSwitchFillOn"] = new SolidColorBrush(primary);
            dict["ToggleSwitchFillOnPointerOver"] = new SolidColorBrush(hover);
            dict["ToggleSwitchFillOnPressed"] = new SolidColorBrush(pressed);
            dict["ToggleSwitchKnobFillOn"] = new SolidColorBrush(colors.OnPrimary);
            dict["ToggleSwitchKnobFillOnPointerOver"] = new SolidColorBrush(colors.OnPrimary);
            dict["ToggleSwitchKnobFillOnPressed"] = new SolidColorBrush(colors.OnPrimary);

            dict["TextControlBorderBrushFocused"] = new SolidColorBrush(primary);
            dict["SliderTrackValueFill"] = new SolidColorBrush(primary);
            dict["SliderTrackValueFillPointerOver"] = new SolidColorBrush(hover);
            dict["SliderTrackValueFillPressed"] = new SolidColorBrush(pressed);
            dict["SliderThumbBackground"] = new SolidColorBrush(primary);
            dict["SliderThumbBackgroundPointerOver"] = new SolidColorBrush(hover);
            dict["SliderThumbBackgroundPressed"] = new SolidColorBrush(pressed);
            dict["ProgressBarForeground"] = new SolidColorBrush(primary);
            dict["AccentButtonBackground"] = new SolidColorBrush(primary);
            dict["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(hover);
            dict["AccentButtonBackgroundPressed"] = new SolidColorBrush(pressed);
            dict["AccentButtonForeground"] = new SolidColorBrush(colors.OnPrimary);
            dict["AccentButtonForegroundPointerOver"] = new SolidColorBrush(colors.OnPrimary);
            dict["AccentButtonForegroundPressed"] = new SolidColorBrush(colors.OnPrimary);
        }

        ApplyTo(resources);
        foreach (var entry in resources.ThemeDictionaries)
        {
            if (entry.Value is ResourceDictionary themed) ApplyTo(themed);
        }
    }

    internal static (Brush Background, Brush Ink) NovelPaper()
    {
        if (HighContrast) return (Current.Surface, Current.OnSurface);
        static Brush ColorBrush(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));
        return AppSettings.Instance.NovelTheme switch
        {
            "system" => (Current.Surface, Current.OnSurface),
            "white" => (ColorBrush(255, 255, 255), ColorBrush(37, 37, 37)),
            "green" => (ColorBrush(204, 226, 203), ColorBrush(36, 52, 41)),
            "dark" => (ColorBrush(25, 25, 25), ColorBrush(188, 183, 173)),
            _ => (ColorBrush(242, 232, 211), ColorBrush(62, 53, 43)),
        };
    }

    internal static ElementTheme DialogTheme => Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;

    internal static bool FollowsSystemTheme => AppSettings.Instance.ThemeMode is not "light" and not "dark";

    internal static bool FollowsSystemAccent => AppSettings.Instance.UseSystemAccent || AppSettings.Instance.SeedColor == 0;

    public static bool IsEffectiveDark()
    {
        var mode = AppSettings.Instance.ThemeMode;
        if (mode == "light") return false;
        if (mode == "dark") return true;
        try { EnsureUISettings(); } catch { }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch { /* fall back to UISettings */ }
        try
        {
            var bg = EnsureUISettings().GetColorValue(UIColorType.Background);
            return (bg.R + bg.G + bg.B) < 382;
        }
        catch
        {
            return true;
        }
    }

    public static Color ResolveSeedColor()
    {
        if (AppSettings.Instance.UseSystemAccent || AppSettings.Instance.SeedColor == 0)
        {
            try
            {
                return EnsureUISettings().GetColorValue(UIColorType.Accent);
            }
            catch { /* fallback */ }
        }
        var argb = AppSettings.Instance.SeedColor;
        if (argb == 0) argb = 0xFFC96442;
        return Color.FromArgb(
            255,
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF));
    }

    public static ParkColorScheme BuildScheme(bool dark, Color accent)
    {
        var primary = dark && accent == Color.FromArgb(255, 0xC9, 0x64, 0x42)
            ? Color.FromArgb(255, 0xD9, 0x77, 0x57)
            : (dark ? AdjustLightness(accent, 0.08) : accent);

        var textSurface = dark ? Hex(0x303C4E) : Hex(0xDAE1EB);
        for (var i = 0; i < 100 && ContrastRatio(primary, textSurface) < 4.5; i++)
        {
            primary = AdjustLightness(primary, dark ? 0.01 : -0.01);
        }

        var white = Hex(0xFFFFFF);
        var deep = Hex(0x1A1714);
        var onPrimary = ContrastRatio(white, primary) >= ContrastRatio(deep, primary) ? white : deep;
        for (var i = 0; i < 20 && ContrastRatio(onPrimary, primary) < 4.5; i++)
        {
            primary = AdjustLightness(primary, onPrimary == white ? -0.02 : 0.02);
        }

        if (dark)
        {
            return new ParkColorScheme(
                IsDark: true,
                Surface: Hex(0x0D1119),
                Workspace: Hex(0x111722),
                Card: Hex(0x191F2B),
                ContainerHigh: Hex(0x202938),
                ContainerHighest: Hex(0x283242),
                OnSurface: Hex(0xEDEDED),
                OnSurfaceVariant: Hex(0xAFBBCD),
                Outline: Hex(0x778498),
                OutlineVariant: Hex(0x303C4E),
                Primary: primary,
                OnPrimary: onPrimary,
                SecondaryContainer: AlphaBlend(primary, 0.18, Hex(0x161C26)),
                OnSecondaryContainer: AdjustLightness(primary, 0.16),
                Error: Hex(0xF08A84),
                OnError: Hex(0x2B0B09));
        }

        return new ParkColorScheme(
            IsDark: false,
            Surface: Hex(0xEDF1F8),
            Workspace: Hex(0xF4F7FB),
            Card: Hex(0xFFFFFF),
            ContainerHigh: Hex(0xE4EAF2),
            ContainerHighest: Hex(0xDAE1EB),
            OnSurface: Hex(0x171717),
            OnSurfaceVariant: Hex(0x555D69),
            Outline: Hex(0x778498),
            OutlineVariant: Hex(0xD3DBE7),
            Primary: primary,
            OnPrimary: onPrimary,
            SecondaryContainer: AlphaBlend(primary, 0.14, Hex(0xEDF1F8)),
            OnSecondaryContainer: AdjustLightness(primary, -0.14),
            Error: Hex(0xB3261E),
            OnError: Hex(0xFFFFFF));
    }

    private static string? _cachedFontLocale;
    private static FontFamily? _cachedSansFont;
    private static FontFamily? _cachedSerifFont;
    private static readonly FontFamily CachedMonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static void EnsureLocaleFonts()
    {
        var locale = L.CurrentLocale;
        if (string.Equals(_cachedFontLocale, locale, StringComparison.Ordinal) && _cachedSansFont is not null && _cachedSerifFont is not null)
            return;
        _cachedFontLocale = locale;
        _cachedSansFont = new(locale switch
        {
            "ja" => "Segoe UI Variable, Yu Gothic UI, Microsoft YaHei UI",
            "ko" => "Segoe UI Variable, Malgun Gothic, Microsoft YaHei UI",
            "zh-Hant" => "Segoe UI Variable, Microsoft JhengHei UI, Microsoft YaHei UI",
            _ => "Segoe UI Variable, Microsoft YaHei UI",
        });
        _cachedSerifFont = new(locale switch
        {
            "ja" => "Source Han Serif JP, Noto Serif CJK JP, Yu Mincho, Georgia, Yu Gothic UI",
            "ko" => "Source Han Serif KR, Noto Serif CJK KR, Batang, Georgia, Malgun Gothic",
            "zh-Hant" => "Source Han Serif TC, Noto Serif CJK TC, DFKai-SB, Georgia, Microsoft JhengHei UI",
            _ => "Source Han Serif SC, Noto Serif CJK SC, FangSong, Georgia, Microsoft YaHei UI",
        });
    }

    public static FontFamily SansFont { get { EnsureLocaleFonts(); return _cachedSansFont!; } }

    public static FontFamily SerifFont { get { EnsureLocaleFonts(); return _cachedSerifFont!; } }

    public static FontFamily MonoFont => CachedMonoFont;

    public static SolidColorBrush Brush(Color c) => new(c);

    public static SolidColorBrush SourceBrush(string? hex, SolidColorBrush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6 && uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return Brush(Hex(rgb));
        }
        return fallback;
    }

    public static Color Hex(uint rgb) => Color.FromArgb(
        255,
        (byte)((rgb >> 16) & 0xFF),
        (byte)((rgb >> 8) & 0xFF),
        (byte)(rgb & 0xFF));

    private static Color AlphaBlend(Color fg, double alpha, Color bg) => Color.FromArgb(
        255,
        (byte)Math.Clamp(Math.Round(fg.R * alpha + bg.R * (1 - alpha)), 0, 255),
        (byte)Math.Clamp(Math.Round(fg.G * alpha + bg.G * (1 - alpha)), 0, 255),
        (byte)Math.Clamp(Math.Round(fg.B * alpha + bg.B * (1 - alpha)), 0, 255));

    private static double RelativeLuminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    internal static Color ShiftTone(Color c, double delta) => AdjustLightness(c, delta);

    private static Color AdjustLightness(Color c, double delta)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s = 0, l = (max + min) / 2.0;

        if (Math.Abs(max - min) > 1e-6)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (Math.Abs(max - r) < 1e-6) h = (g - b) / d + (g < b ? 6 : 0);
            else if (Math.Abs(max - g) < 1e-6) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6.0;
        }

        l = Math.Clamp(l + delta, 0.0, 1.0);
        if (s == 0)
        {
            var gray = (byte)Math.Round(l * 255);
            return Color.FromArgb(255, gray, gray, gray);
        }

        static double Hue2Rgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 1.0 / 2.0) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            return p;
        }

        var qv = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var pv = 2 * l - qv;
        return Color.FromArgb(
            255,
            (byte)Math.Round(Hue2Rgb(pv, qv, h + 1.0 / 3.0) * 255),
            (byte)Math.Round(Hue2Rgb(pv, qv, h) * 255),
            (byte)Math.Round(Hue2Rgb(pv, qv, h - 1.0 / 3.0) * 255));
    }
}

public static partial class ParkKit
{
    private static DataTemplate? _blankBorderTemplate;
    private static DataTemplate? _stretchBorderTemplate;
    private static DataTemplate? _paddedBorderTemplate;
    private static DataTemplate? _wrappedTextTemplate;
    private static DataTemplate? _comicStripSlotTemplate;

    public static DataTemplate BlankBorderTemplate => _blankBorderTemplate ??=
        (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border/></DataTemplate>");

    public static DataTemplate StretchBorderTemplate => _stretchBorderTemplate ??=
        (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border HorizontalAlignment='Stretch'/></DataTemplate>");

    public static DataTemplate PaddedBorderTemplate => _paddedBorderTemplate ??=
        (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Padding='16,12'/></DataTemplate>");

    public static DataTemplate WrappedTextTemplate => _wrappedTextTemplate ??=
        (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding}' TextWrapping='Wrap'/></DataTemplate>");

    public static DataTemplate ComicStripSlotTemplate => _comicStripSlotTemplate ??=
        (DataTemplate)XamlReader.Load("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Grid MinHeight='320' MaxWidth='980'/></DataTemplate>");

    public static ProgressRing PageLoading() => new()
    {
        Width = 36, Height = 36, IsActive = true,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    public static TextBlock SerifHeader(string text, double size = 26) => new()
    {
        Text = text,
        FontFamily = ParkTheme.SansFont,
        FontSize = size,
        FontWeight = FontWeights.SemiBold,
        Foreground = ParkTheme.Current.OnSurface,
        TextWrapping = TextWrapping.Wrap,
    };

    public static Button TabButton(string label, bool selected = false, Action? onClick = null)
    {
        var c = ParkTheme.Current;
        var fg = selected ? c.Primary : c.OnSurfaceVariant;
        var stack = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontSize = 14,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fg,
        });
        stack.Children.Add(new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            Background = selected ? c.Primary : c.Transparent,
        });

        var btn = new Button
        {
            Style = ParkTheme.SharedStyle("ParkTabButtonStyle"),
            Content = stack,
            Foreground = fg,
        };
        if (onClick is not null) btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Button PrimaryButton(string label, string? glyph = null, Action? onClick = null)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(glyph))
            sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var btn = new Button
        {
            Style = ParkTheme.SharedStyle("ParkPrimaryButtonStyle"),
            Content = sp,
        };
        if (onClick is not null) btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Button TonalButton(string label, string? glyph = null, bool selected = false, Action? onClick = null)
    {
        var c = ParkTheme.Current;
        var fg = selected ? c.OnSecondaryContainer : c.OnSurface;

        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(glyph))
            sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var btn = new Button
        {
            Style = ParkTheme.SharedStyle(selected ? "ParkTonalSelectedButtonStyle" : "ParkTonalButtonStyle"),
            Content = sp,
        };
        if (onClick is not null) btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Button DangerButton(string label, Action? onClick = null, string? glyph = null)
    {
        var c = ParkTheme.Current;
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(glyph))
            sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = c.Error, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontWeight = FontWeights.Medium,
            Foreground = c.Error,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var button = new Button
        {
            Style = ParkTheme.SharedStyle("ParkDangerButtonStyle"),
            Content = sp,
        };
        if (onClick is not null) button.Click += (_, _) => onClick();
        return button;
    }

    public static DropDownButton DropDownButton(string label, Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase? flyout = null, string? glyph = null)
    {
        var c = ParkTheme.Current;
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(glyph))
            sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = c.OnSurface, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontWeight = FontWeights.Medium,
            Foreground = c.OnSurface,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var button = new DropDownButton
        {
            Content = sp,
            Flyout = flyout,
            Background = c.Card,
            Foreground = c.OnSurface,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 5, 10, 5),
            MinHeight = 34,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Resources["ButtonBackgroundPointerOver"] = c.ContainerHighestPointerOver;
        button.Resources["ButtonBackgroundPressed"] = c.ContainerHighestPressed;
        button.Resources["ButtonForegroundPointerOver"] = c.OnSurface;
        button.Resources["ButtonForegroundPressed"] = c.OnSurface;
        return button;
    }

    public static Microsoft.UI.Xaml.Controls.Primitives.ToggleButton TonalToggleButton(
        string label, string? glyph = null, bool isChecked = false, Action<bool>? onChanged = null, bool pill = false)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(glyph))
            sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = ParkTheme.SansFont,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var toggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
        {
            Style = ParkTheme.SharedStyle(pill ? "ParkTogglePillStyle" : "ParkTonalToggleButtonStyle"),
            Content = sp,
            IsChecked = isChecked,
        };
        if (onChanged is not null)
        {
            toggle.Checked += (_, _) => onChanged(true);
            toggle.Unchecked += (_, _) => onChanged(false);
        }
        return toggle;
    }

    public static ContentDialog CreateDialog(XamlRoot root, string title, object content,
        string? primary = null, string? secondary = null, string? close = null,
        ContentDialogButton defaultButton = ContentDialogButton.Close) => new()
    {
        XamlRoot = root,
        RequestedTheme = ParkTheme.DialogTheme,
        FlowDirection = L.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        SecondaryButtonText = secondary ?? "",
        CloseButtonText = close ?? "",
        DefaultButton = defaultButton,
    };

    // Move a tool group to the next line as a unit. Only wrap inside it if it cannot
    // fit on an empty line, e.g. with long translations or large text.
    public static FlowWrapPanel ToolGroup(double spacing, params UIElement[] controls)
    {
        var group = new FlowWrapPanel { HorizontalSpacing = spacing, VerticalSpacing = spacing,
            VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) group.Children.Add(control);
        return group;
    }

    public static Button CompactIconButton(string glyph, string tooltip, Action? onClick = null, bool selected = false)
    {
        var c = ParkTheme.Current;
        var fg = selected ? c.OnSecondaryContainer : c.OnSurfaceVariant;
        var btn = new Button
        {
            Style = ParkTheme.SharedStyle(selected ? "ParkCompactIconSelectedButtonStyle" : "ParkCompactIconButtonStyle"),
            Content = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = fg },
        };
        ToolTipService.SetToolTip(btn, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, tooltip);
        if (onClick is not null) btn.Click += (_, _) => onClick();
        return btn;
    }

    public static void SetTonalButtonLabel(Button button, string text)
    {
        if (button.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } tb)
            tb.Text = text;
        else if (button.Content is TextBlock single)
            single.Text = text;
        else
            button.Content = text;
    }

    public static void SetButtonGlyph(Button button, string glyph)
    {
        if (button.Content is FontIcon direct) direct.Glyph = glyph;
        else if (button.Content is StackPanel sp && sp.Children.OfType<FontIcon>().FirstOrDefault() is { } icon)
            icon.Glyph = glyph;
    }

    public static void SetCompactIconSelection(Button button, bool selected, string? glyph = null)
    {
        var colors = ParkTheme.Current;
        var foreground = selected ? colors.OnSecondaryContainer : colors.OnSurfaceVariant;
        if (button.Content is FontIcon icon)
        {
            if (glyph is not null) icon.Glyph = glyph;
            icon.Foreground = foreground;
        }
        button.Style = ParkTheme.SharedStyle(selected ? "ParkCompactIconSelectedButtonStyle" : "ParkCompactIconButtonStyle");
    }

    public static void SetTonalButtonSelection(Button button, bool selected, string? glyph = null)
    {
        var colors = ParkTheme.Current;
        var foreground = selected ? colors.OnSecondaryContainer : colors.OnSurface;
        if (button.Content is StackPanel content)
        {
            var icon = content.Children.OfType<FontIcon>().FirstOrDefault();
            var label = content.Children.OfType<TextBlock>().FirstOrDefault();
            if (icon is not null)
            {
                if (glyph is not null) icon.Glyph = glyph;
                icon.Foreground = foreground;
            }
            if (label is not null)
            {
                label.Foreground = foreground;
                label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }
        button.Style = ParkTheme.SharedStyle(selected ? "ParkTonalSelectedButtonStyle" : "ParkTonalButtonStyle");
    }

    public static Brush AcrylicSurfaceBrush(bool? forceDark = null)
    {
        var c = ParkTheme.Current;
        if (ParkTheme.HighContrast) return c.ContainerHigh;
        var dark = forceDark ?? c.IsDark;
        try
        {
            var tint = dark ? ParkTheme.Hex(0x211F1C) : ParkTheme.Hex(0xF6F4F0);
            return new AcrylicBrush
            {
                TintColor = tint,
                TintOpacity = dark ? 0.78 : 0.84,
                TintLuminosityOpacity = dark ? 0.72 : 0.85,
                FallbackColor = tint,
            };
        }
        catch
        {
            return c.ContainerHigh;
        }
    }

    private sealed class FadeToken { public int Generation; public bool TranslationEnabled; }
    private static readonly ConditionalWeakTable<UIElement, FadeToken> FadeTokens = new();

    internal static Style? ResourceStyle(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var raw) == true ? raw as Style : null;

    /// <summary>
    /// Snappy DWM Composition-thread page/section entrance (Opacity + subtle vertical slide).
    /// Starts synchronously on the SAME frame for already-loaded keep-alive views (zero blank frames,
    /// zero extra dispatcher hop) and directly on Loaded for freshly constructed views.
    /// </summary>
    public static void EnterView(UIElement element, double durationMs = 100, float fromOpacity = 0.78f, float offsetY = 6f)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var token = FadeTokens.GetOrCreateValue(element);
        var gen = ++token.Generation;

        if (!ParkTheme.AnimationsEnabled || durationMs <= 0)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = 1f;
            if (token.TranslationEnabled)
            {
                visual.StopAnimation("Translation");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
            }
            return;
        }

        if (offsetY > 0 && !token.TranslationEnabled)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            token.TranslationEnabled = true;
        }

        var clampedFrom = Math.Clamp(fromOpacity, 0f, 1f);

        void Start()
        {
            if (token.Generation != gen) return;
            try
            {
                var compositor = visual.Compositor;
                var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
                var duration = TimeSpan.FromMilliseconds(durationMs);

                var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                opacityAnim.InsertKeyFrame(0f, clampedFrom);
                opacityAnim.InsertKeyFrame(1f, 1f, easing);
                opacityAnim.Duration = duration;
                visual.StartAnimation("Opacity", opacityAnim);

                if (offsetY > 0 && token.TranslationEnabled)
                {
                    var slideAnim = compositor.CreateVector3KeyFrameAnimation();
                    slideAnim.InsertKeyFrame(0f, new Vector3(0f, offsetY, 0f));
                    slideAnim.InsertKeyFrame(1f, Vector3.Zero, easing);
                    slideAnim.Duration = duration;
                    visual.StartAnimation("Translation", slideAnim);
                }
            }
            catch
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = 1f;
                if (token.TranslationEnabled)
                {
                    visual.StopAnimation("Translation");
                    visual.Properties.InsertVector3("Translation", Vector3.Zero);
                }
            }
        }

        visual.StopAnimation("Opacity");
        if (token.TranslationEnabled) visual.StopAnimation("Translation");

        if (element is FrameworkElement fe && !fe.IsLoaded)
        {
            visual.Opacity = clampedFrom;
            if (offsetY > 0 && token.TranslationEnabled)
                visual.Properties.InsertVector3("Translation", new Vector3(0f, offsetY, 0f));
            void OnLoaded(object sender, RoutedEventArgs args)
            {
                fe.Loaded -= OnLoaded;
                if (token.Generation == gen) Start();
            }
            fe.Loaded += OnLoaded;
        }
        else
        {
            Start();
        }
    }

    /// <summary>
    /// Smooth DWM Composition-thread opacity fade-in (e.g., toast reveal or async detail content swap).
    /// </summary>
    public static void FadeIn(UIElement element, double durationMs = 120, double from = 0) =>
        EnterView(element, durationMs: durationMs, fromOpacity: (float)Math.Clamp(from, 0.0, 1.0), offsetY: 0f);

    public static Border RowGroupCard(string? sectionTitle, IEnumerable<UIElement> rows, string? footer = null,
        Action<Border, Border?>? rowCreated = null)
    {
        var c = ParkTheme.Current;
        var outer = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrEmpty(sectionTitle))
        {
            outer.Children.Add(new TextBlock
            {
                Text = sectionTitle,
                FontFamily = ParkTheme.SansFont,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = c.OnSurfaceVariant,
                Margin = new Thickness(2, 0, 0, 4),
            });
        }

        var cardStack = new StackPanel();
        var list = rows.ToList();
        var rowEntries = new List<(Border Row, Border? Divider, UIElement Child)>(list.Count);
        void SyncDividers()
        {
            bool seenVisible = false;
            foreach (var (row, divider, child) in rowEntries)
            {
                bool visible = child.Visibility == Visibility.Visible;
                row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (divider is not null)
                    divider.Visibility = visible && seenVisible ? Visibility.Visible : Visibility.Collapsed;
                if (visible) seenVisible = true;
            }
        }
        for (var i = 0; i < list.Count; i++)
        {
            Border? divider = null;
            if (i > 0)
            {
                divider = new Border
                {
                    Height = 1,
                    Background = c.OutlineVariant,
                    Margin = new Thickness(16, 0, 16, 0),
                };
                cardStack.Children.Add(divider);
            }
            var child = list[i];
            var row = new Border
            {
                Padding = new Thickness(16, 12, 16, 12),
                Child = child,
            };
            cardStack.Children.Add(row);
            rowEntries.Add((row, divider, child));
            child.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => SyncDividers());
            rowCreated?.Invoke(row, divider);
        }
        SyncDividers();

        var card = new Border
        {
            Background = c.Card,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = cardStack,
        };
        outer.Children.Add(card);

        if (!string.IsNullOrEmpty(footer))
        {
            outer.Children.Add(new TextBlock
            {
                Text = footer,
                FontFamily = ParkTheme.SansFont,
                FontSize = 12,
                Foreground = c.OnSurfaceVariant,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 4, 0),
            });
        }

        return new Border { Child = outer };
    }

    public static Border EmptyState(string iconGlyph, string title, string? subtitle = null, Button? action = null)
    {
        var c = ParkTheme.Current;
        var sp = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 440,
            Padding = new Thickness(24),
        };
        sp.Children.Add(new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(28),
            Background = c.ContainerHigh,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = iconGlyph,
                FontSize = 24,
                Foreground = c.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });
        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = ParkTheme.SansFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurface,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            sp.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontFamily = ParkTheme.SansFont,
                FontSize = 14,
                Foreground = c.OnSurfaceVariant,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        if (action is not null)
        {
            action.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(action);
        }
        return new Border { Child = sp, Padding = new Thickness(0, 32, 0, 32) };
    }

    /// <summary>
    /// Semantic placeholder glyph per DESIGN.md (never use broken-image icon when cover is absent):
    /// Audio -> Headphones, Novel/Comic -> Book, Game -> Controller, Video -> Film, Article -> Document.
    /// </summary>
    public static string MediaSemanticGlyph(string? mediaKind) => mediaKind switch
    {
        "voice" => "\uE7F6",   // Headphones
        "video" => "\uE714",   // Video film
        "game" => "\uE7FC",    // Gamepad
        "article" => "\uE8A5", // Document
        _ => "\uE736",         // Book / Reading
    };
}
