using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Network;
using Park.Engine.Sources;
using Windows.System;

namespace Park.App.Views;

internal sealed class RankingsView : WorkspacePage
{
    private static readonly string[] SectionOrder = ["market", "site"];
    private static readonly string[] KindOrder = ["work", "actress", "genre", "seller"];

    private readonly MainWindow _window;
    private readonly DiscoveryTitles _titles = DiscoveryTitles.Shared;
    private readonly List<RankingBoard> _allBoards;
    private readonly List<string> _categories;
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly StackPanel _selectorCardContent = new() { Spacing = 0 };
    private readonly FlowWrapPanel _boardSelectors = new() { HorizontalSpacing = 12, VerticalSpacing = 8 };
    private readonly FlowWrapPanel _inlineOptionHost = new() { HorizontalSpacing = 8, VerticalSpacing = 4, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly FlowWrapPanel _optionSelectors = new() { HorizontalSpacing = 14, VerticalSpacing = 8 };
    private readonly Border _optionBand = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _metricText = new()
    {
        FontFamily = ParkTheme.SansFont,
        FontSize = 12.5,
        Foreground = ParkTheme.Current.OnSurfaceVariant,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly StackPanel _metricBanner = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _hiddenNotice = new()
    {
        FontFamily = ParkTheme.SansFont,
        FontSize = 13,
        Foreground = ParkTheme.Current.OnSurfaceVariant,
        HorizontalAlignment = HorizontalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly StackPanel _footer = new() { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _blockedButton;
    private readonly Button _refreshButton;
    private readonly Button _configButton;

    private readonly Dictionary<string, Func<JsonNode?>> _optionReaders = [];
    private readonly List<WorkItem> _loadedItems = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _cursors = new(StringComparer.Ordinal);

    private RankingBoard? _board;
    private JsonObject? _options;
    private JsonNode? _cursor;
    private int _page = 1, _offset;
    private bool _hasNext = true;
    private bool _showBlocked;
    private bool _suppressSelectors;
    private int _generation;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _lifetime;

    internal RankingsView(MainWindow window, RankingBoard board)
        : this(window, board.Category, board) { }

    internal RankingsView(MainWindow window, string? initialDomain = null, RankingBoard? initialBoard = null)
    {
        _window = window;
        UsesVisibleDomains = true;
        var hidden = AppSettings.Instance.HiddenDomains;
        _allBoards = AppHost.Instance.Sources.RankingBoards()
            .Where(b => !hidden.Contains(b.Category) && !hidden.Contains(b.Source.Category))
            .Where(b => SectionOrder.Contains(b.Section) && KindOrder.Contains(b.Kind))
            .ToList();
        var domainOrder = AppSettings.Instance.DomainOrder;
        _categories = domainOrder.Concat(_allBoards.Select(b => b.Category))
            .Distinct(StringComparer.Ordinal)
            .Where(cat => _allBoards.Any(b => b.Category == cat))
            .ToList();

        _blockedButton = ParkKit.TonalButton(L.Tr("显示已屏蔽内容"), "\uED1A", onClick: ToggleBlocked);
        _refreshButton = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C", onClick: () => _ = LoadAsync(reset: true));
        _configButton = ParkKit.TonalButton(L.Tr("排行榜配置"), "\uE713", onClick: () => _ = OpenConfigurationAsync());
        _configButton.IsEnabled = _allBoards.Count > 0;

        var tools = new Park.App.Controls.FlowWrapPanel
        {
            HorizontalSpacing = 8, VerticalSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _blockedButton, _refreshButton, _configButton },
        };
        if (_allBoards.Count == 0)
        {
            _body.Children.Add(ParkKit.EmptyState(
                "\uE8CB",
                L.Tr("暂无可用排行榜"),
                L.Tr("在站点管理中启用或安装站点"),
                ParkKit.TonalButton(L.Tr("管理站点"), onClick: () => _window.OpenSourceManagement())));
        }
        else
        {
            var c = ParkTheme.Current;
            _optionBand.Background = c.ContainerHigh;
            _optionBand.BorderBrush = c.OutlineVariant;
            _optionBand.BorderThickness = new Thickness(0, 1, 0, 0);
            _optionBand.CornerRadius = new CornerRadius(0, 0, 11, 11);
            _optionBand.Padding = new Thickness(14, 8, 14, 8);
            var filterHeader = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Children =
                {
                    new FontIcon { Glyph = "\uE71C", FontSize = 11.5, Foreground = c.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = L.Tr("筛选"), FontSize = 12, FontWeight = FontWeights.Medium, Foreground = c.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center },
                },
            };
            var optionBandRow = new Grid { ColumnSpacing = 10 };
            optionBandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            optionBandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optionBandRow.Children.Add(filterHeader);
            Grid.SetColumn(_optionSelectors, 1);
            optionBandRow.Children.Add(_optionSelectors);
            _optionBand.Child = optionBandRow;

            _selectorCardContent.Children.Add(new Border { Padding = new Thickness(14, 10, 14, 10), Child = _boardSelectors });
            _selectorCardContent.Children.Add(_optionBand);
            var selectorCard = new Border
            {
                Background = c.Card,
                BorderBrush = c.OutlineVariant,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Child = _selectorCardContent,
            };
            _metricBanner.Children.Add(new FontIcon { Glyph = "\uE946", FontSize = 12.5, Foreground = c.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center });
            _metricBanner.Children.Add(_metricText);
            _body.Children.Add(selectorCard);
            _body.Children.Add(_metricBanner);
            _body.Children.Add(_hiddenNotice);
            _body.Children.Add(_rows);
            _body.Children.Add(_footer);

            var saved = AppSettings.Instance.GetRankingSelection();
            var startCategory = !string.IsNullOrWhiteSpace(initialDomain) && _categories.Contains(initialDomain)
                ? initialDomain
                : saved["category"]?.ToString() is { Length: > 0 } savedCat && _categories.Contains(savedCat)
                    ? savedCat
                    : _categories[0];
            _board = initialBoard is not null && _allBoards.Any(b => b.Id == initialBoard.Id)
                ? initialBoard
                : ChooseBoard(saved, startCategory);
            RebuildBoardSelectors();
        }

        _body.Padding = new Thickness(0, 0, 0, 36);
        SetScrollingBody(ParkKit.SerifHeader(L.Tr("排行榜"), 26), _allBoards.Count == 0 ? null : tools,
            new ScrollViewer { Content = _body }, maxWidth: 1080);
        Loaded += (_, _) =>
        {
            _lifetime = new CancellationTokenSource();
            if (_board != null && _loadedItems.Count == 0 && _pending == null)
                _ = LoadAsync(reset: true);
        };
        Unloaded += (_, _) =>
        {
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
            _pending?.Cancel();
            _pending = null;
        };
    }

    private string TranslateBoard(RankingBoard board, string value) => L.TranslatePlugin(board.Source.I18n, value);
    private static string SectionLabel(string section) => L.Tr(section == "market" ? "市场排行榜" : "站点排行榜");
    private static string KindLabel(string kind) => L.Tr(kind switch
    {
        "actress" => "女优榜",
        "genre" => "分类榜",
        "seller" => "卖家榜",
        _ => "作品榜",
    });

    private RankingBoard ChooseBoard(JsonObject saved, string category, string? section = null, string? kind = null)
    {
        var nav = saved["navigation"] as JsonObject;
        var inCat = _allBoards.Where(b => b.Category == category).ToList();
        var sections = SectionOrder.Where(s => inCat.Any(b => b.Section == s)).ToList();
        var preferredSection = section ?? nav?[$"section-{category}"]?.ToString() ?? saved["section"]?.ToString() ?? "market";
        var activeSection = sections.Contains(preferredSection) ? preferredSection : sections[0];
        var inSection = inCat.Where(b => b.Section == activeSection).ToList();
        var kinds = KindOrder.Where(k => inSection.Any(b => b.Kind == k)).ToList();
        var preferredKind = kind ?? nav?[$"kind-{category}-{activeSection}"]?.ToString() ?? saved["kind"]?.ToString() ?? "work";
        var activeKind = kinds.Contains(preferredKind) ? preferredKind : kinds[0];
        var matching = inSection.Where(b => b.Kind == activeKind).ToList();
        var preferredId = nav?[$"board-{category}-{activeSection}-{activeKind}"]?.ToString() ?? saved["selected"]?.ToString();
        return matching.FirstOrDefault(b => b.Id == preferredId) ?? matching[0];
    }

    private static JsonObject EnsureGroup(JsonObject root, string name)
    {
        if (root[name] is JsonObject existing) return existing;
        var created = new JsonObject();
        root[name] = created;
        return created;
    }

    private static void RememberBoard(JsonObject state, RankingBoard board)
    {
        state["category"] = board.Category;
        state["section"] = board.Section;
        state["kind"] = board.Kind;
        state["selected"] = board.Id;
        var nav = EnsureGroup(state, "navigation");
        nav[$"section-{board.Category}"] = board.Section;
        nav[$"kind-{board.Category}-{board.Section}"] = board.Kind;
        nav[$"board-{board.Category}-{board.Section}-{board.Kind}"] = board.Id;
    }

    private void SelectBoard(RankingBoard next, string? focusKey = null)
    {
        if (_board?.Id == next.Id) return;
        _board = next;
        AppSettings.Instance.UpdateRankingSelection(state => RememberBoard(state, next));
        _options = null;
        _optionReaders.Clear();
        _optionSelectors.Children.Clear();
        _inlineOptionHost.Children.Clear();
        _inlineOptionHost.Visibility = Visibility.Collapsed;
        _optionBand.Visibility = Visibility.Collapsed;
        RebuildBoardSelectors();
        if (focusKey is not null)
        {
            FrameworkElement? FindTarget(DependencyObject node)
            {
                if (node is FrameworkElement fe && Equals(fe.Tag, focusKey)) return fe;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    if (FindTarget(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
                return null;
            }
            if (FindTarget(_boardSelectors) is { } replacement)
            {
                void RestoreFocus(object sender, RoutedEventArgs args)
                {
                    replacement.Loaded -= RestoreFocus;
                    replacement.Focus(FocusState.Keyboard);
                }
                replacement.Loaded += RestoreFocus;
            }
        }
        _ = LoadAsync(reset: true);
    }

    private static ComboBox RankingPicker(string title, double minimum = 0, double maximum = double.PositiveInfinity, string? tag = null)
    {
        var picker = new ComboBox
        {
            MinWidth = minimum,
            MaxWidth = maximum,
            MinHeight = 32,
            Tag = tag,
            VerticalAlignment = VerticalAlignment.Center,
            ItemTemplate = ParkKit.WrappedTextTemplate,
        };
        AutomationProperties.SetName(picker, title);
        picker.SelectionChanged += (_, _) => ToolTipService.SetToolTip(picker, picker.SelectedItem);
        return picker;
    }

    private static FrameworkElement InlineField(string label, FrameworkElement control) => new FlowWrapPanel
    {
        HorizontalSpacing = 6,
        VerticalSpacing = 4,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new TextBlock
            {
                Text = label,
                FontFamily = ParkTheme.SansFont,
                FontSize = 12.5,
                Foreground = ParkTheme.Current.OnSurfaceVariant,
                VerticalAlignment = VerticalAlignment.Center,
            },
            control,
        },
    };

    private static Border SegmentedGroup<T>(IReadOnlyList<T> items, T active, Func<T, string> label, Func<T, string> focusTag, Action<T, string> onSelect)
    {
        var c = ParkTheme.Current;
        var row = new FlowWrapPanel { HorizontalSpacing = 2, VerticalSpacing = 2 };
        foreach (var item in items)
        {
            var current = EqualityComparer<T>.Default.Equals(item, active);
            var tag = focusTag(item);
            var btn = new Button
            {
                Style = ParkTheme.SharedStyle(current ? "ParkTonalSelectedButtonStyle" : "ParkTabButtonStyle"),
                MinHeight = 28,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(6),
                Tag = tag,
                Content = new TextBlock
                {
                    Text = label(item),
                    FontFamily = ParkTheme.SansFont,
                    FontSize = 12.5,
                    FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = current ? c.OnSecondaryContainer : c.OnSurfaceVariant,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var captured = item;
            btn.Click += (_, _) => { if (!current) onSelect(captured, tag); };
            row.Children.Add(btn);
        }
        return new Border
        {
            Background = c.ContainerHigh,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = row,
        };
    }

    private void RebuildBoardSelectors()
    {
        if (_board == null) return;
        _suppressSelectors = true;
        try
        {
            _boardSelectors.Children.Clear();
            var board = _board;

            if (_categories.Count > 1)
            {
                var catBox = RankingPicker(L.Tr("分类"), 116, 200, "cat");
                foreach (var cat in _categories) catBox.Items.Add(L.DomainDisplayName(cat));
                catBox.SelectedIndex = Math.Max(0, _categories.IndexOf(board.Category));
                catBox.SelectionChanged += (_, _) =>
                {
                    if (_suppressSelectors || catBox.SelectedIndex < 0) return;
                    var chosenCat = _categories[catBox.SelectedIndex];
                    if (chosenCat != _board?.Category)
                        SelectBoard(ChooseBoard(AppSettings.Instance.GetRankingSelection(), chosenCat), catBox.FocusState == FocusState.Keyboard ? "cat" : null);
                };
                _boardSelectors.Children.Add(InlineField(L.Tr("分类"), catBox));
            }

            var inCat = _allBoards.Where(b => b.Category == board.Category).ToList();
            var sections = SectionOrder.Where(s => inCat.Any(b => b.Section == s)).ToList();
            if (sections.Count > 1)
            {
                _boardSelectors.Children.Add(SegmentedGroup(sections, board.Section, SectionLabel, s => $"sec:{s}", (chosenSec, tag) =>
                    SelectBoard(ChooseBoard(AppSettings.Instance.GetRankingSelection(), _board!.Category, section: chosenSec), tag)));
            }

            var inSection = inCat.Where(b => b.Section == board.Section).ToList();
            var kinds = KindOrder.Where(k => inSection.Any(b => b.Kind == k)).ToList();
            if (kinds.Count > 1)
            {
                _boardSelectors.Children.Add(SegmentedGroup(kinds, board.Kind, KindLabel, k => $"kind:{k}", (chosenKind, tag) =>
                    SelectBoard(ChooseBoard(AppSettings.Instance.GetRankingSelection(), _board!.Category, _board.Section, chosenKind), tag)));
            }

            var matching = inSection.Where(b => b.Kind == board.Kind).ToList();
            var boardBox = RankingPicker(L.Tr("榜单"), 168, 300, "board");
            foreach (var item in matching) boardBox.Items.Add($"{item.Source.Name} · {TranslateBoard(item, item.Label)}");
            boardBox.SelectedIndex = Math.Max(0, matching.FindIndex(b => b.Id == board.Id));
            boardBox.SelectionChanged += (_, _) =>
            {
                if (_suppressSelectors || boardBox.SelectedIndex < 0) return;
                var chosen = matching[boardBox.SelectedIndex];
                if (chosen.Id != _board?.Id) SelectBoard(chosen, boardBox.FocusState == FocusState.Keyboard ? "board" : null);
            };
            _boardSelectors.Children.Add(InlineField(L.Tr("榜单"), boardBox));
            _boardSelectors.Children.Add(_inlineOptionHost);

            var metric = TranslateBoard(board, board.Metric);
            _metricText.Text = metric;
            _metricBanner.Visibility = string.IsNullOrWhiteSpace(metric) ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _suppressSelectors = false;
        }
    }

    private void BuildFilters(RankingBoard board, JsonArray definitions, Dictionary<(string, string), string> labels)
    {
        _optionReaders.Clear();
        _optionSelectors.Children.Clear();
        _inlineOptionHost.Children.Clear();
        _inlineOptionHost.Visibility = Visibility.Collapsed;
        _optionBand.Visibility = Visibility.Collapsed;
        var savedAll = AppSettings.Instance.GetRankingSelection();
        var savedBoard = savedAll["options"] is JsonObject map ? map[board.Id] as JsonObject : null;
        var validDefs = definitions.OfType<JsonObject>().Where(o => !string.IsNullOrWhiteSpace(o["key"]?.ToString())).ToList();
        var inlineSingle = validDefs.Count == 1 &&
            (validDefs[0]["type"]?.ToString() is null or "" or "select" or "single") &&
            (validDefs[0]["values"] as JsonArray)?.Count > 0;
        var hasManualTrigger = false;
        Panel target = inlineSingle ? _inlineOptionHost : _optionSelectors;
        if (inlineSingle)
        {
            _inlineOptionHost.Children.Add(new Border
            {
                Width = 1, Height = 20,
                Background = ParkTheme.Current.OutlineVariant,
                Margin = new Thickness(2, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        foreach (var option in validDefs)
        {
            var key = option["key"]!.ToString();
            var label = TranslateBoard(board, option["label"]?.ToString() ?? key);
            var fallback = option["default"];
            var choices = (option["values"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            var savedVal = savedBoard?[key];
            string Choice(JsonObject row)
            {
                var name = row["label"]?.ToString() ?? row["value"]?.ToString() ?? "";
                return labels.GetValueOrDefault((key, name)) ?? TranslateBoard(board, name);
            }

            switch (option["type"]?.ToString())
            {
                case "multi":
                    if (choices.Count == 0) continue;
                    var initialMulti = savedVal is JsonArray sa && sa.All(v => choices.Any(c => JsonNode.DeepEquals(v, c["value"])))
                        ? sa
                        : fallback as JsonArray ?? new JsonArray();
                    var selectedFlags = choices.Select(c => initialMulti.Any(v => JsonNode.DeepEquals(v, c["value"]))).ToArray();
                    var multiGroup = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    multiGroup.Children.Add(new TextBlock
                    {
                        Text = label,
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = ParkTheme.SansFont,
                        FontSize = 12,
                        Foreground = ParkTheme.Current.OnSurfaceVariant,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    for (var i = 0; i < choices.Count; i++)
                    {
                        var idx = i;
                        var chip = new CheckBox { Content = Choice(choices[idx]), IsChecked = selectedFlags[idx], MinWidth = 0 };
                        chip.Click += (_, _) =>
                        {
                            selectedFlags[idx] = chip.IsChecked == true;
                            _ = LoadAsync(reset: true);
                        };
                        multiGroup.Children.Add(chip);
                    }
                    target.Children.Add(multiGroup);
                    _optionReaders[key] = () => new JsonArray(
                        choices.Where((_, i) => selectedFlags[i]).Select(c => c["value"]?.DeepClone()).ToArray());
                    break;

                case "switch":
                    var initialFlag = savedVal?.GetValue<bool>() ?? fallback?.GetValue<bool>() ?? false;
                    var toggle = new CheckBox { Content = label, IsChecked = initialFlag, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
                    toggle.Checked += (_, _) => _ = LoadAsync(reset: true);
                    toggle.Unchecked += (_, _) => _ = LoadAsync(reset: true);
                    target.Children.Add(toggle);
                    _optionReaders[key] = () => JsonValue.Create(toggle.IsChecked == true);
                    break;

                case "text":
                    var text = new TextBox { PlaceholderText = label, Text = savedVal?.ToString() ?? fallback?.ToString() ?? "", MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetName(text, label);
                    target.Children.Add(InlineField(label, text));
                    _optionReaders[key] = () => JsonValue.Create(text.Text);
                    hasManualTrigger = true;
                    break;

                case "number":
                    var initialNum = savedVal?.GetValue<double>() ?? fallback?.GetValue<double>() ?? 0;
                    var number = new NumberBox
                    {
                        Value = initialNum,
                        Minimum = option["min"]?.GetValue<double>() ?? double.MinValue,
                        Maximum = option["max"]?.GetValue<double>() ?? double.MaxValue,
                        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    AutomationProperties.SetName(number, label);
                    target.Children.Add(InlineField(label, number));
                    _optionReaders[key] = () => double.IsFinite(number.Value) ? JsonValue.Create(number.Value) : fallback?.DeepClone();
                    hasManualTrigger = true;
                    break;

                default:
                    if (choices.Count == 0) continue;
                    var select = RankingPicker(label, 116, 240);
                    foreach (var c in choices) select.Items.Add(Choice(c));
                    var savedIdx = savedVal is not null ? choices.FindIndex(c => JsonNode.DeepEquals(savedVal, c["value"])) : -1;
                    var defaultIdx = choices.FindIndex(c => JsonNode.DeepEquals(fallback, c["value"]));
                    select.SelectedIndex = savedIdx >= 0 ? savedIdx : Math.Max(0, defaultIdx);
                    select.SelectionChanged += (_, _) =>
                    {
                        if (!_suppressSelectors) _ = LoadAsync(reset: true);
                    };
                    target.Children.Add(InlineField(label, select));
                    _optionReaders[key] = () => choices[Math.Clamp(select.SelectedIndex, 0, choices.Count - 1)]["value"]?.DeepClone();
                    break;
            }
        }
        if (hasManualTrigger)
        {
            var apply = ParkKit.PrimaryButton(L.Tr("筛选"), onClick: () => _ = LoadAsync(reset: true));
            apply.VerticalAlignment = VerticalAlignment.Center;
            _optionSelectors.Children.Add(apply);
        }
        if (inlineSingle && _inlineOptionHost.Children.Count > 1)
            _inlineOptionHost.Visibility = Visibility.Visible;
        else if (!inlineSingle && _optionSelectors.Children.Count > 0)
            _optionBand.Visibility = Visibility.Visible;
    }

    private void ToggleBlocked()
    {
        _showBlocked = !_showBlocked;
        var label = L.Tr(_showBlocked ? "隐藏已屏蔽内容" : "显示已屏蔽内容");
        ParkKit.SetTonalButtonLabel(_blockedButton, label);
        ParkKit.SetTonalButtonSelection(_blockedButton, _showBlocked, _showBlocked ? "\uE7B3" : "\uED1A");
        ToolTipService.SetToolTip(_blockedButton, label);
        AutomationProperties.SetName(_blockedButton, label);
        RenderVisibleRows();
    }

    private void RenderVisibleRows()
    {
        _rows.Children.Clear();
        if (_board == null) return;
        var blocker = AppHost.Instance.CurrentBlockEngine;
        var visible = _showBlocked ? _loadedItems : _loadedItems.Where(x => !blocker.IsBlocked(x)).ToList();
        var hidden = Math.Max(0, _loadedItems.Count - visible.Count);
        if (hidden > 0)
        {
            _hiddenNotice.Text = L.Tr("（已屏蔽 {value0} 部）").Replace("{value0}", hidden.ToString());
            _hiddenNotice.Visibility = Visibility.Visible;
        }
        else
        {
            _hiddenNotice.Visibility = Visibility.Collapsed;
        }
        foreach (var item in visible) _rows.Children.Add(RenderRow(_board, item));
    }

    private async Task LoadAsync(SiteVerification? resume = null, bool reset = false)
    {
        if (_lifetime == null || _board == null) return;
        var board = _board;
        if (reset)
        {
            _pending?.Cancel();
            _pending = null;
            _generation++;
        }
        else if (_pending != null) return;

        var gen = _generation;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pending = request;
        _footer.Children.Clear();
        _footer.Children.Add(new ProgressRing
        {
            IsActive = true,
            Width = 28,
            Height = 28,
            Margin = new Thickness(0, 16, 0, 16),
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        try
        {
            var sources = AppHost.Instance.Sources;
            if (_options == null)
            {
                _suppressSelectors = true;
                var definitions = await sources.RankingOptionsAsync(board, request.Token, resume);
                request.Token.ThrowIfCancellationRequested();
                if (gen != _generation || _board?.Id != board.Id) return;
                var labels = await DetailTagMenu.ReadChoicesAsync(board.Source.Key,
                    definitions.OfType<JsonObject>().SelectMany(option =>
                        (option["values"] as JsonArray ?? []).OfType<JsonObject>().Select(row =>
                            (option["key"]?.ToString() ?? "", row["label"]?.ToString() ?? ""))), request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (gen != _generation || _board?.Id != board.Id) return;
                BuildFilters(board, definitions, labels);
                _suppressSelectors = false;
                resume = null;
                reset = true;
            }
            if (reset)
            {
                var selected = new JsonObject();
                foreach (var (name, read) in _optionReaders) selected[name] = read();
                _options = selected;
                AppSettings.Instance.UpdateRankingSelection(state =>
                {
                    RememberBoard(state, board);
                    EnsureGroup(state, "options")[board.Id] = selected.DeepClone();
                });
                _loadedItems.Clear();
                _rows.Children.Clear();
                _hiddenNotice.Visibility = Visibility.Collapsed;
                _seen.Clear();
                _cursors.Clear();
                _page = 1;
                _offset = 0;
                _cursor = null;
                _hasNext = true;
            }
            if (!_hasNext)
            {
                _footer.Children.Clear();
                return;
            }
            var result = await sources.FetchRankingAsync(board, _page, _offset, _cursor, _options!, request.Token, resume);
            request.Token.ThrowIfCancellationRequested();
            if (gen != _generation || _board?.Id != board.Id) return;

            foreach (var item in result.Items)
            {
                if (_seen.Add(item.Uid)) _loadedItems.Add(item);
            }
            _offset += result.Items.Count;
            _page++;
            _cursor = result.Cursor;
            _hasNext = result.HasNext && (_cursor == null || _cursors.Add(_cursor.ToJsonString()));

            RenderVisibleRows();
            _footer.Children.Clear();
            if (_rows.Children.Count == 0 && !_hasNext)
            {
                _footer.Children.Add(ParkKit.EmptyState("\uE8CB", L.Tr("暂无可用排行榜")));
            }
            else if (_hasNext)
            {
                _footer.Children.Add(ParkKit.TonalButton(L.Tr("加载更多"), onClick: () => _ = LoadAsync()));
            }
        }
        catch (Exception) when (request.IsCancellationRequested || gen != _generation)
        {
            _suppressSelectors = false;
        }
        catch (Exception error)
        {
            _suppressSelectors = false;
            if (gen != _generation) return;
            _footer.Children.Clear();
            _footer.Children.Add(new TextBlock
            {
                Text = error is SourceError se
                    ? L.TranslatePlugin(board.Source.I18n, se.RawMessage, se.Params)
                    : L.Tr("排行榜解析失败"),
                Foreground = ParkTheme.Current.OnSurfaceVariant,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            _footer.Children.Add(VerificationView.Action(error, verified => LoadAsync(verified))
                ?? ParkKit.TonalButton(L.Tr("重试"), onClick: () => _ = LoadAsync()));
        }
        finally
        {
            if (ReferenceEquals(request, _pending)) _pending = null;
        }
    }

    private UIElement RenderRow(RankingBoard board, WorkItem item)
    {
        var c = ParkTheme.Current;
        var data = item.RawJson;
        var rankStr = data["rank"]?.ToString() ?? "";
        var itemKind = data["kind"]?.ToString() is { Length: > 0 } k ? k : board.Kind;
        var subtitle = !string.IsNullOrWhiteSpace(item.Subtitle)
            ? item.Subtitle
            : data["description"]?.ToString() ?? "";
        var workCount = data["workCount"]?.ToString() ?? "";
        var expanded = false;

        Action? openDetail = itemKind == "work" ? () => OpenDetail(board, item) : null;
        Action? openSearch = board.Kind != "seller" && !board.OpensWork ? () => OpenSearch(board, item) : null;
        Uri? externalUri = Uri.TryCreate(data["url"]?.ToString(), UriKind.Absolute, out var parsed) &&
            parsed.Scheme == Uri.UriSchemeHttps && parsed.IsDefaultPort && parsed.UserInfo.Length == 0 &&
            parsed.HostNameType == UriHostNameType.Dns
            ? parsed
            : null;

        var outer = new StackPanel();
        var rowGrid = new Grid { Padding = new Thickness(0, 12, 0, 12), ColumnSpacing = 8 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rankBlock = new TextBlock
        {
            Text = rankStr,
            FontFamily = ParkTheme.MonoFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurfaceVariant,
            MinWidth = 40,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        };
        if (!string.IsNullOrEmpty(rankStr))
            AutomationProperties.SetName(rankBlock, L.Tr("第 {rank} 名").Replace("{rank}", rankStr));
        rowGrid.Children.Add(rankBlock);

        var contentStack = new StackPanel { Spacing = 10 };
        Grid.SetColumn(contentStack, 1);
        rowGrid.Children.Add(contentStack);

        var mainGrid = new Grid { ColumnSpacing = 12 };
        var hasCover = !string.IsNullOrWhiteSpace(item.Cover);
        if (hasCover) mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        contentStack.Children.Add(mainGrid);

        if (hasCover)
        {
            var coverWidth = board.Category == "jav" ? 120.0 : 76.0;
            var slot = new Border
            {
                Width = coverWidth,
                Height = 104,
                CornerRadius = new CornerRadius(10),
                Background = c.ContainerHigh,
                BorderBrush = c.SubtleBorder,
                BorderThickness = new Thickness(0.8),
                VerticalAlignment = VerticalAlignment.Top,
            };
            slot.EffectiveViewportChanged += (_, e) =>
            {
                var rect = e.EffectiveViewport;
                if (rect.Width <= 0 || rect.Height <= 0 || rect.Bottom <= 0 || rect.Top >= slot.Height)
                    slot.Child = null;
                else if (slot.Child == null)
                {
                    var image = new Image { Stretch = Stretch.Uniform };
                    WorkCardBuilder.BindCover(board.Source, item.Cover, image, forced: item.CoverBlurred, decodePixelWidth: 240);
                    slot.Child = image;
                }
            };
            if (openDetail != null)
            {
                var coverButton = new Button
                {
                    Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                    Content = slot,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                AutomationProperties.SetName(coverButton, item.Title);
                coverButton.Click += (_, _) => openDetail();
                mainGrid.Children.Add(coverButton);
            }
            else
            {
                mainGrid.Children.Add(slot);
            }
        }

        var infoStack = new StackPanel { Spacing = 10 };
        Grid.SetColumn(infoStack, hasCover ? 1 : 0);
        mainGrid.Children.Add(infoStack);

        var infoTop = new Grid { ColumnSpacing = 8 };
        infoTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (externalUri != null) infoTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = item.Title,
            FontFamily = ParkTheme.SansFont,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = c.OnSurface,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TextBlock? subtitleText = string.IsNullOrWhiteSpace(subtitle) ? null : new TextBlock
        {
            Text = subtitle,
            FontFamily = ParkTheme.SansFont,
            FontSize = 12,
            Foreground = c.OnSurfaceVariant,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var textStack = new StackPanel { Spacing = 3 };
        textStack.Children.Add(titleText);
        if (subtitleText != null) textStack.Children.Add(subtitleText);
        if (!string.IsNullOrWhiteSpace(workCount))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = L.Tr("作品数：{count}").Replace("{count}", workCount),
                FontFamily = ParkTheme.SansFont,
                FontSize = 12,
                Foreground = c.OnSurfaceVariant,
            });
        }

        var expandBtn = new Button
        {
            Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
            Content = textStack,
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        expandBtn.Click += (_, _) =>
        {
            expanded = !expanded;
            titleText.MaxLines = expanded ? 0 : 3;
            if (subtitleText != null) subtitleText.MaxLines = expanded ? 0 : 2;
        };
        if (itemKind is "work" or "genre")
        {
            _titles.Bind(expandBtn, titleText);
            if (subtitleText != null) _titles.BindText(subtitleText);
        }
        infoStack.Children.Add(expandBtn);

        var actionBar = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
        if (openDetail != null) actionBar.Children.Add(ParkKit.TonalButton(L.Tr("详情"), "\uE946", onClick: openDetail));
        if (openSearch != null) actionBar.Children.Add(ParkKit.TonalButton(L.Tr("搜索"), "\uE721", onClick: openSearch));
        if (externalUri != null)
        {
            Button? openBtn = null;
            openBtn = ParkKit.TonalButton(L.Tr("打开原站"), "\uE8A7", onClick: async () =>
            {
                if (_lifetime == null || openBtn == null || !openBtn.IsEnabled) return;
                openBtn.IsEnabled = false;
                try
                {
                    if (PublicAddressValidator.HostInDomains(externalUri.IdnHost, board.Source.Domains))
                        await VerificationView.BrowseAsync(_window, board.Source.Key, board.Script, externalUri, _lifetime.Token);
                    else if (!await Launcher.LaunchUriAsync(externalUri))
                        ToolTipService.SetToolTip(openBtn, L.Tr("无法打开原站"));
                }
                catch (Exception)
                {
                    ToolTipService.SetToolTip(openBtn, L.Tr("无法打开原站"));
                }
                finally { openBtn.IsEnabled = true; }
            });
            actionBar.Children.Add(openBtn);
        }
        if (actionBar.Children.Count > 0) infoStack.Children.Add(actionBar);

        outer.Children.Add(rowGrid);
        outer.Children.Add(new Border { Height = 1, Background = c.OutlineVariant });
        return outer;
    }

    private void OpenSearch(RankingBoard board, WorkItem item)
    {
        var keyword = item.RawJson["keyword"]?.ToString()?.Trim();
        var query = string.IsNullOrEmpty(keyword) ? item.Title : keyword;
        var sites = SearchSitesFor(board.Category);
        var preference = AppSettings.Instance.MetadataSearchDestination(board.Category);
        var chosen = preference == "preferred"
            ? sites.FirstOrDefault()
            : sites.FirstOrDefault(s => s.Key == preference);
        if (chosen != null)
            _window.OpenSource(chosen.Key, query, category: board.Category, returnView: this);
        else
            _window.SearchAcrossSources(query, board.Category, returnView: this);
    }

    private void OpenRankedWork(WorkItem item)
    {
        static WorkItem Resolve(WorkItem row)
        {
            var id = row.RawJson["workId"]?.ToString();
            return string.IsNullOrWhiteSpace(id) ? row : row with { Id = id };
        }
        OpenFromResults(Resolve(item), _loadedItems.Select(Resolve), this);
    }

    private void OpenFromResults(WorkItem item, IEnumerable<WorkItem> results, FrameworkElement origin)
    {
        if (ShortVideoNavigation.Snapshot(item, results) is { } queue) _window.OpenQueuedWork(item, queue);
        else _window.OpenWork(item, origin);
    }

    private void OpenDetail(RankingBoard board, WorkItem item)
    {
        var preferred = AppSettings.Instance.RankingDetailDestination(board.Category);
        var candidates = DetailSitesFor(board.Category, board.Source.Key);
        var pinned = !string.IsNullOrEmpty(preferred) && candidates.Any(s => s.Key == preferred) ? preferred : null;

        if ((pinned == null || pinned == board.Source.Key) && board.OpensWork)
        {
            OpenRankedWork(item);
            return;
        }
        if ((pinned == null || pinned == board.Source.Key) && board.Source.Capabilities.MetadataDetail)
        {
            _window.NavigatePrimary(() => WorkInformation.Create(item, board.Source, _window, board), true, this);
            return;
        }
        _window.NavigatePrimary(() => CreateDetailResolver(board, item, candidates, pinned), true, this);
    }

    private FrameworkElement CreateDetailResolver(RankingBoard board, WorkItem item, List<InstalledSourceRecord> candidates, string? pinned)
    {
        var page = new WorkspacePage();
        var host = new Grid();
        var ordered = candidates.OrderBy(s => s.Key == board.Source.Key ? 0 : 1).ToList();
        var choice = pinned ?? ordered.FirstOrDefault()?.Key;
        var keyword = item.RawJson["keyword"]?.ToString()?.Trim();
        var query = string.IsNullOrEmpty(keyword) ? item.Title : keyword;
        CancellationTokenSource? active = null;

        static string Normalize(string text) =>
            Regex.Replace(text.ToLowerInvariant(), @"[\s_\-:：/\\.,，。!?！？()（）\[\]【】]", "");

        async Task ResolveAsync(string? sourceKey, SiteVerification? resume = null)
        {
            active?.Cancel();
            active?.Dispose();
            active = null;
            choice = sourceKey;
            host.Children.Clear();
            var site = ordered.FirstOrDefault(s => s.Key == sourceKey);
            if (site == null)
            {
                host.Children.Add(ParkKit.EmptyState("\uE721", L.Tr("未找到作品资料")));
                return;
            }
            if (site.Key == board.Source.Key && board.OpensWork)
            {
                OpenRankedWork(item);
                return;
            }
            if (site.Key == board.Source.Key && site.Manifest.Capabilities.MetadataDetail)
            {
                host.Children.Add(WorkInformation.Create(item, site.Manifest, _window, board));
                return;
            }
            host.Children.Add(ParkKit.PageLoading());
            var cts = new CancellationTokenSource();
            active = cts;
            try
            {
                var isMeta = site.Manifest.Capabilities.MetadataDetail && site.Manifest.Capabilities.MetadataSearch;
                var pageResult = await AppHost.Instance.Sources.SearchSourceAsync(
                    site.Key,
                    query,
                    page: 1,
                    ct: cts.Token,
                    review: (p, t) => SiteReview.ShowAsync(host, _window, p, t),
                    category: board.Category,
                    resume: resume,
                    manualVerification: true);
                cts.Token.ThrowIfCancellationRequested();

                var titleKey = Normalize(item.Title);
                var queryKey = Normalize(query);
                var exact = pageResult.Items.Where(w =>
                    (!string.IsNullOrEmpty(titleKey) && Normalize(w.Title) == titleKey) ||
                    (!string.IsNullOrEmpty(queryKey) && (
                        Normalize(w.RawJson["code"]?.ToString() ?? "") == queryKey ||
                        (!isMeta && Normalize(w.Id) == queryKey)))).ToList();
                if (exact.Count == 1)
                {
                    var match = exact[0];
                    if (isMeta)
                    {
                        host.Children.Clear();
                        host.Children.Add(WorkInformation.Create(match, site.Manifest, _window));
                    }
                    else
                    {
                        OpenFromResults(match, pageResult.Items, this);
                    }
                    return;
                }
                if (pageResult.Items.Count == 0 && pinned == null)
                {
                    var idx = ordered.FindIndex(s => s.Key == site.Key);
                    if (idx >= 0 && idx + 1 < ordered.Count)
                    {
                        await ResolveAsync(ordered[idx + 1].Key);
                        return;
                    }
                }
                RenderCandidates(site, isMeta, pageResult.Items, null);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!cts.IsCancellationRequested) RenderCandidates(site, false, [], error);
            }
        }

        void RenderCandidates(InstalledSourceRecord site, bool isMeta, IReadOnlyList<WorkItem> items, Exception? error)
        {
            host.Children.Clear();
            var content = new StackPanel { Spacing = 14, Padding = new Thickness(0, 0, 0, 36) };
            content.Children.Add(DiscoveryTitles.Remote(new TextBlock
            {
                Text = item.Title,
                FontFamily = ParkTheme.SansFont,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = ParkTheme.Current.OnSurface,
                TextWrapping = TextWrapping.Wrap,
            }));
            if (error != null)
            {
                var verify = VerificationView.Action(error, v => ResolveAsync(site.Key, v));
                content.Children.Add(ParkKit.EmptyState(
                    "\uE783",
                    error is SourceError se ? L.TranslatePlugin(site.Manifest.I18n, se.RawMessage, se.Params) : L.Tr("站点加载失败，请重试"),
                    site.Manifest.Name,
                    verify ?? ParkKit.TonalButton(L.Tr("重试"), "\uE72C", onClick: () => _ = ResolveAsync(site.Key))));
            }
            else if (items.Count == 0)
            {
                content.Children.Add(ParkKit.EmptyState("\uE721", L.Tr("未找到作品资料")));
            }
            else
            {
                content.Children.Add(new TextBlock
                {
                    Text = L.Tr("选择作品"),
                    FontFamily = ParkTheme.SansFont,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ParkTheme.Current.OnSurfaceVariant,
                });
                var rows = items.Select(candidate =>
                {
                    var code = candidate.RawJson["code"]?.ToString();
                    var sub = string.IsNullOrWhiteSpace(code) ? candidate.Id : code;
                    var rowStack = new StackPanel { Spacing = 2 };
                    rowStack.Children.Add(DiscoveryTitles.Remote(new TextBlock
                    {
                        Text = candidate.Title,
                        FontFamily = ParkTheme.SansFont,
                        FontWeight = FontWeights.Medium,
                        Foreground = ParkTheme.Current.OnSurface,
                        TextWrapping = TextWrapping.Wrap,
                    }));
                    if (!string.IsNullOrWhiteSpace(sub))
                    {
                        rowStack.Children.Add(new TextBlock
                        {
                            Text = sub,
                            FontFamily = ParkTheme.MonoFont,
                            FontSize = 12,
                            Foreground = ParkTheme.Current.OnSurfaceVariant,
                        });
                    }
                    var btn = new Button
                    {
                        Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                        Content = rowStack,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(4, 2, 4, 2),
                    };
                    btn.Click += (_, _) =>
                    {
                        if (isMeta) _window.NavigatePrimary(() => WorkInformation.Create(candidate, site.Manifest, _window), true, page);
                        else OpenFromResults(candidate, items, page);
                    };
                    return (UIElement)btn;
                });
                content.Children.Add(ParkKit.RowGroupCard(null, rows));
            }
            if (pinned == null)
            {
                var altWrap = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
                foreach (var other in ordered.Where(s => s.Key != site.Key))
                {
                    var targetKey = other.Key;
                    altWrap.Children.Add(ParkKit.TonalButton(other.Manifest.Name, onClick: () => _ = ResolveAsync(targetKey)));
                }
                if (altWrap.Children.Count > 0) content.Children.Add(altWrap);
            }
            host.Children.Add(new ScrollViewer { Content = content });
        }

        page.SetContentBody(ParkKit.SerifHeader(L.Tr("作品资料"), 26), null, host, maxWidth: 920);
        page.Loaded += (_, _) => _ = ResolveAsync(choice);
        page.Unloaded += (_, _) => { active?.Cancel(); active?.Dispose(); active = null; };
        return page;
    }

    private List<InstalledSourceRecord> DetailSitesFor(string category, string? origin) =>
        AppHost.Instance.Sources.AllSources.Where(s =>
            s.Enabled && !AppSettings.Instance.HiddenDomains.Contains(s.Manifest.Category) &&
            (s.Manifest.Category == category || _allBoards.Any(b => b.Source.Key == s.Key && b.Category == category)) &&
            ((s.Manifest.Capabilities.MetadataDetail && (s.Manifest.Capabilities.MetadataSearch || s.Key == origin)) ||
             (!s.Manifest.Capabilities.RankingOnly && s.Manifest.Capabilities.Search && s.Manifest.Capabilities.Detail)))
        .ToList();

    private static List<InstalledSourceRecord> SearchSitesFor(string category) =>
        AppHost.Instance.Sources.AllSources.Where(s =>
            s.Enabled && !AppSettings.Instance.HiddenDomains.Contains(s.Manifest.Category) &&
            s.Manifest.Category == category &&
            s.Manifest.Capabilities is { Search: true, MetadataOnly: false, RankingOnly: false } &&
            !(s.Manifest.RawManifest["reverseSearchOnly"] is JsonValue rv && rv.TryGetValue<bool>(out var only) && only))
        .ToList();

    private async Task OpenConfigurationAsync()
    {
        if (XamlRoot is null || _categories.Count == 0) return;
        var saved = AppSettings.Instance.GetRankingSelection();
        var savedDetails = saved["detailSources"] as JsonObject;
        var savedSearches = saved["searchSources"] as JsonObject;
        var groups = new StackPanel { Spacing = 16 };

        foreach (var category in _categories)
        {
            var cat = category;
            var originForCat = _board != null && _allBoards.Any(b => b.Source.Key == _board.Source.Key && b.Category == cat)
                ? _board.Source.Key
                : null;
            var detailSites = DetailSitesFor(cat, originForCat);
            var detailKeys = new List<string> { "" };
            var detailBox = RankingPicker(L.Tr("详情站点"));
            detailBox.Items.Add(L.Tr("源站优先"));
            foreach (var s in detailSites)
            {
                detailKeys.Add(s.Key);
                detailBox.Items.Add(s.Manifest.Name);
            }
            var currentDetail = savedDetails?[cat]?.ToString() ?? "";
            detailBox.SelectedIndex = Math.Max(0, detailKeys.IndexOf(currentDetail));
            detailBox.SelectionChanged += (_, _) =>
            {
                if (detailBox.SelectedIndex < 0) return;
                var value = detailKeys[detailBox.SelectedIndex];
                AppSettings.Instance.UpdateRankingSelection(state =>
                {
                    var map = EnsureGroup(state, "detailSources");
                    if (string.IsNullOrEmpty(value)) map.Remove(cat);
                    else map[cat] = value;
                });
            };

            var searchSites = SearchSitesFor(cat);
            var searchKeys = new List<string> { "", "preferred" };
            var searchBox = RankingPicker(L.Tr("搜索站点"));
            searchBox.Items.Add(L.Tr("全部"));
            searchBox.Items.Add(L.Tr("域首选项"));
            foreach (var s in searchSites)
            {
                searchKeys.Add(s.Key);
                searchBox.Items.Add(s.Manifest.Name);
            }
            var currentSearch = savedSearches?[cat]?.ToString() ?? "";
            searchBox.SelectedIndex = Math.Max(0, searchKeys.IndexOf(currentSearch));
            searchBox.SelectionChanged += (_, _) =>
            {
                if (searchBox.SelectedIndex < 0) return;
                var value = searchKeys[searchBox.SelectedIndex];
                AppSettings.Instance.UpdateRankingSelection(state =>
                {
                    EnsureGroup(state, "searchSources")[cat] = value;
                });
            };

            groups.Children.Add(ParkKit.RowGroupCard(
                L.DomainDisplayName(cat),
                [detailBox, searchBox]));
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ParkTheme.DialogTheme,
            Title = L.Tr("排行榜配置"),
            CloseButtonText = L.Tr("关闭"),
            DefaultButton = ContentDialogButton.Close,
            Content = new ScrollViewer { Content = groups, MaxHeight = 520 },
        };
        await dialog.ShowAsync();
    }
}
