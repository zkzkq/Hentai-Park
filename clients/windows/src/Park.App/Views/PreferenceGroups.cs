using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;

namespace Park.App.Views;

public static partial class LibraryAndSettingsViews
{
    private static (string, Func<int>, Action<int>)[] DownloadLimits(AppSettings settings) =>
        new (string, Func<int>, Action<int>)[]
        {
            ("同时下载的站点数", () => settings.DownloadSiteConcurrency, value => settings.DownloadSiteConcurrency = value),
            ("每个站点同时下载的作品数", () => settings.DownloadTaskConcurrency, value => settings.DownloadTaskConcurrency = value),
            ("每个任务同时下载的漫画页数", () => settings.DownloadConcurrency, value => settings.DownloadConcurrency = value)
        };

    private static Panel Switch(string label, bool value, Action<bool> change)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        toggle.Toggled += (_, _) => change(toggle.IsOn);
        return MakeSettingRow(L.Tr(label), toggle);
    }

    private const double SettingPickerWidth = 180;

    private static Panel Choice<T>(string label, IEnumerable<T> options, T selected, Action<T> change, Func<T, string>? title = null)
    {
        var values = options.ToArray();
        var box = new ComboBox
        {
            MinWidth = SettingPickerWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = (DataTemplate)Application.Current.Resources["ParkSettingChoice"],
        };
        foreach (var value in values) box.Items.Add(title == null ? $"{value}" : title(value));
        box.SelectedIndex = Array.IndexOf(values, selected);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) change(values[box.SelectedIndex]); };
        return MakeSettingRow(L.Tr(label), box);
    }

    private static Panel CloseWindowSetting()
    {
        var prefs = AppSettings.Instance;
        var closeOptions = new[]
        {
            WindowCloseAction.Ask,
            WindowCloseAction.MinimizeToTray,
            WindowCloseAction.Exit,
        };
        var closeBox = new ComboBox { MinWidth = SettingPickerWidth, MaxWidth = 260 };
        foreach (var option in closeOptions)
        {
            closeBox.Items.Add(L.Tr(option switch
            {
                WindowCloseAction.MinimizeToTray => "最小化到系统托盘",
                WindowCloseAction.Exit => "直接退出",
                _ => "每次询问",
            }));
        }
        var syncingClose = false;
        void SyncCloseSelection()
        {
            var index = Array.IndexOf(closeOptions, prefs.CloseAction);
            if (index < 0 || closeBox.SelectedIndex == index) return;
            syncingClose = true;
            try { closeBox.SelectedIndex = index; }
            finally { syncingClose = false; }
        }
        SyncCloseSelection();
        closeBox.SelectionChanged += (_, _) =>
        {
            if (syncingClose || closeBox.SelectedIndex < 0) return;
            prefs.CloseAction = closeOptions[closeBox.SelectedIndex];
        };
        void OnCloseActionChanged(SettingsDomain _, string key)
        {
            if (key is not ("closeAction" or "closeToTray")) return;
            closeBox.DispatcherQueue.TryEnqueue(SyncCloseSelection);
        }
        closeBox.Loaded += (_, _) =>
        {
            prefs.Changed -= OnCloseActionChanged;
            prefs.Changed += OnCloseActionChanged;
            SyncCloseSelection();
        };
        closeBox.Unloaded += (_, _) => prefs.Changed -= OnCloseActionChanged;

        return MakeSettingRow(L.Tr("关闭主窗口时"), closeBox);
    }

    private static void AddDisplaySettings(StackPanel body)
    {
        var prefs = AppSettings.Instance;
        body.Children.Add(SettingsCard(L.Tr("首页"),
        [
            DiscoveryInterests(),
            Switch("优先显示站点的最新作品", prefs.HomePreferLatest, b => prefs.HomePreferLatest = b),
        ]));
        body.Children.Add(SettingsCard(L.Tr("封面与相册"),
        [
            Choice("每行封面数", Enumerable.Range(0, 11), prefs.GridColumns, n => prefs.GridColumns = n,
                n => n == 0 ? L.Tr("自动") : n.ToString()),
            Choice("详情页每行预览图数", Enumerable.Range(2, 7), prefs.PreviewColumns, n => prefs.PreviewColumns = n),
            Choice("相册列数", Enumerable.Range(1, 6), prefs.AlbumColumns, n => prefs.AlbumColumns = n),
            Switch("默认收起同一作品的图片和视频", prefs.AlbumCollapsed, b => prefs.AlbumCollapsed = b),
        ]));
    }

    private static void BuildReadingSettings(StackPanel body)
    {
        var prefs = AppSettings.Instance;
        var comicFields = new StackPanel { Spacing = 10 };
        ComicReaderView.AddComicPreferences(comicFields, prefs.ReaderMode == ReaderPageMode.Vertical, () => { });
        var comicGroup = new Expander
        {
            Header = L.Tr("显示与翻页"),
            Content = comicFields,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var novelFields = new StackPanel { Spacing = 10 };
        NovelReaderView.AddNovelTypographyFields(novelFields, live: true, () => { });
        var novelGroup = new Expander
        {
            Header = L.Tr("文字排版"),
            Content = novelFields,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        body.Children.Add(SettingsCard(L.Tr("漫画"),
        [
            Choice("漫画默认翻页方式", Enum.GetValues<ReaderPageMode>(), prefs.ReaderMode, m => prefs.ReaderMode = m,
                m => L.Tr(m switch { ReaderPageMode.Vertical => "上下滚动（条漫）", ReaderPageMode.RightToLeft => "左右翻页（日漫，从右到左）", _ => "左右翻页（从左到右）" })),
            comicGroup,
        ]));
        body.Children.Add(SettingsCard(L.Tr("小说"),
        [
            Switch("分两栏显示正文", prefs.NovelTwoColumn, b => prefs.NovelTwoColumn = b),
            Choice("自动滚动速度", new[] { 10, 20, 30, 50, 75, 100, prefs.NovelAutoScroll }.Distinct().Order(),
                prefs.NovelAutoScroll, n => prefs.NovelAutoScroll = n, n => $"{n} px/s"),
            Choice("朗读速度", new[] { .4, .6, .8, 1, 1.2, 1.4, 1.6, prefs.NovelSpeechRate * 2 }.Distinct().Order(),
                prefs.NovelSpeechRate * 2, speed => prefs.NovelSpeechRate = speed / 2, speed => $"{speed:g}×"),
            novelGroup,
        ]));
    }

    private static void BuildShelfSettings(StackPanel body)
    {
        var prefs = AppSettings.Instance;
        static string Layout(bool grid) => L.Tr(grid ? "网格" : "列表");
        body.Children.Add(SettingsCard(L.Tr("视图布局"),
        [
            Choice("收藏视图", new[] { true, false }, prefs.LibraryGrid, b => prefs.LibraryGrid = b, Layout),
            Choice("历史视图", new[] { true, false }, prefs.HistoryGrid, b => prefs.HistoryGrid = b, Layout),
            Switch("在发现页显示「继续看」", prefs.ShowContinueShelf, b => prefs.ShowContinueShelf = b),
        ]));
        body.Children.Add(SettingsCard(L.Tr("收藏页显示信息"),
        [
            Switch("显示未读章节数", prefs.BadgeUnread, b => prefs.BadgeUnread = b),
            SettingUnit(Switch("显示已下载标记", prefs.BadgeDownloaded, b => prefs.BadgeDownloaded = b),
                SettingNote(L.Tr("只下载了部分章节的作品也会显示此标记。"))),
            Switch("显示来源站点", prefs.BadgeSource, b => prefs.BadgeSource = b),
        ], L.Tr("「显示未读章节数」也控制侧栏「收藏」旁的新章节数。")));
        body.Children.Add(SettingsCard(L.Tr("收藏分类"),
        [
            Switch("收藏时选择分类", prefs.AskCategoryOnFavorite, b => prefs.AskCategoryOnFavorite = b),
        ]));
        body.Children.Add(SettingsCard(L.Tr("同时下载上限"),
            DownloadLimits(prefs).Select(field => Choice(field.Item1, Enumerable.Range(1, 8), field.Item2(), field.Item3))));
        body.Children.Add(SettingsCard(L.Tr("导出 PDF"),
        [
            Choice("每个 PDF 的页数上限", new[] { 100, 300, 1000, 0, prefs.PdfPagesPerFile }.Distinct(),
                prefs.PdfPagesPerFile, value => prefs.PdfPagesPerFile = value, value => value == 0 ? L.Tr("不限") : value.ToString()),
        ]));
    }
}
