using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;

namespace Park.App.Views;

internal static class WorkInformation
{
    public static Grid Create(WorkItem work, SourceManifest source, MainWindow window, Park.Engine.Sources.RankingBoard? board = null)
    {
        var host = new Grid();
        CancellationTokenSource? loading = null;
        var loaded = false;

        async Task ReadAsync(SiteVerification? resume = null)
        {
            if (loading != null || loaded || !host.IsLoaded) return;
            using var request = new CancellationTokenSource();
            loading = request;
            host.Children.Clear();
            host.Children.Add(ParkKit.PageLoading());
            try
            {
                var data = await AppHost.Instance.Sources.FetchMetadataAsync(work.Source, work.Id,
                    request.Token, (page, token) => SiteReview.ShowAsync(host, window, page, token), resume,
                    board, work.RawJson["url"]?.ToString());
                request.Token.ThrowIfCancellationRequested();
                var c = ParkTheme.Current;
                var outer = new StackPanel { Spacing = 20 };
                void FitContent(double width)
                {
                    var inset = width < 720 ? 16 : 24;
                    outer.Width = Math.Min(1120, width);
                    outer.Padding = new Thickness(inset, 18, inset, 32);
                }
                FitContent(host.ActualWidth);
                var rightCol = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
                var cover = data["cover"]?.ToString();
                if (!string.IsNullOrWhiteSpace(cover))
                {
                    var aspect = CoverLayoutHelper.ItemAspect(work, source.Category);
                    var hero = new DetailHeroPanel
                    {
                        CoverWidth = aspect > 1.15 ? 320 : 220,
                        Aspect = aspect,
                        ColumnSpacing = 22,
                        StackedRowSpacing = 16,
                    };
                    var image = new Image { Stretch = Stretch.Uniform };
                    var coverBox = new Grid
                    {
                        MaxHeight = 420,
                        CornerRadius = new CornerRadius(12),
                        Background = c.Card,
                        BorderBrush = c.OutlineVariant,
                        BorderThickness = new Thickness(1),
                        Children = { image },
                    };
                    WorkCardBuilder.BindCover(source, cover, image, forced: work.CoverBlurred);
                    hero.Children.Add(coverBox);
                    hero.Children.Add(rightCol);
                    outer.Children.Add(hero);
                }
                else outer.Children.Add(rightCol);
                var titles = DiscoveryTitles.Shared;
                rightCol.Children.Add(WorkHeading.Create(data["title"]!.ToString(), data["subtitle"]?.ToString()));
                var code = data["code"]?.ToString() ?? "";
                if (!string.IsNullOrWhiteSpace(code))
                    rightCol.Children.Add(new TextBlock
                    {
                        Text = code, FontFamily = ParkTheme.MonoFont, FontSize = 14,
                        Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                    });
                var category = board?.Category ?? source.Category;
                var term = (category == "jav" ? code : data["title"]?.ToString())?.Trim() ?? "";
                if (term.Length > 0)
                {
                    var actions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
                    var target = ParkKit.PrimaryButton(L.Tr(category == "jav" ? "搜索 JAV 站点" : "搜索"), "\uE721", onClick: () =>
                    {
                        // Read live settings and source state at activation, not while showing a cached record.
                        var sites = AppHost.Instance.Sources.AllSources.Where(s => s.Enabled && s.Manifest.Category == category &&
                            s.Manifest.Capabilities is { Search: true, MetadataOnly: false, RankingOnly: false } &&
                            !(s.Manifest.RawManifest["reverseSearchOnly"] is System.Text.Json.Nodes.JsonValue reverse && reverse.TryGetValue<bool>(out var only) && only)).ToArray();
                        string preference = Park.Core.Configuration.AppSettings.Instance.MetadataSearchDestination(category);
                        var chosen = preference == "preferred" ? sites.FirstOrDefault() : sites.FirstOrDefault(s => s.Key == preference);
                        if (chosen != null) window.OpenSource(chosen.Key, term, category: category, returnView: host);
                        else window.SearchAcrossSources(term, category, returnView: host);
                    });
                    actions.Children.Add(target);
                    var alternatives = AppHost.Instance.Sources.AllSources.Where(s => s.Enabled && s.Key != source.Key && s.Manifest.OffersReference(category) && s.Manifest.Capabilities.MetadataSearch).ToArray();
                    if (alternatives.Length > 0)
                    {
                        var menu = new MenuFlyout();
                        foreach (var site in alternatives)
                        {
                            var option = new MenuFlyoutItem { Text = site.Manifest.Name };
                            option.Click += (_, _) => window.OpenSource(site.Key, term, category: category, returnView: host);
                            menu.Items.Add(option);
                        }
                        actions.Children.Add(ParkKit.DropDownButton(L.Tr("资料来源"), menu, "\uE8A7"));
                    }
                    rightCol.Children.Add(actions);
                }
                var infoStack = new StackPanel { Spacing = 14 };
                if (data["description"]?.ToString() is { Length: > 0 } description)
                {
                    var block = new TextBlock
                    {
                        Text = description, LineHeight = 22, Foreground = c.OnSurface,
                        TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                    };
                    titles.BindText(block);
                    infoStack.Children.Add(block);
                }
                var metaEntries = new List<(string Label, string Value)>();
                foreach (var (key, label) in new[] {
                    ("releaseDate", "发行日期"), ("duration", "时长"), ("director", "导演"), ("studio", "制作商"),
                    ("publisher", "发行商"), ("series", "系列"), ("rating", "评分"), ("actors", "演员"), ("authors", "作者") })
                {
                    var value = data[key] is JsonArray array
                        ? string.Join(", ", array.Select(item => item?.ToString()).Where(item => !string.IsNullOrWhiteSpace(item)))
                        : data[key]?.ToString();
                    if (!string.IsNullOrWhiteSpace(value)) metaEntries.Add((L.Tr(label), value));
                }
                if (metaEntries.Count > 0)
                {
                    var metaGrid = new Grid { ColumnSpacing = 24, RowSpacing = 10 };
                    metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    for (int i = 0; i < metaEntries.Count; i++)
                    {
                        if (i % 2 == 0) metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        var cell = new StackPanel { Spacing = 2 };
                        cell.Children.Add(new TextBlock { Text = metaEntries[i].Label, FontSize = 12, Foreground = c.OnSurfaceVariant });
                        cell.Children.Add(new TextBlock { Text = metaEntries[i].Value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = c.OnSurface });
                        Grid.SetRow(cell, i / 2);
                        Grid.SetColumn(cell, i % 2);
                        metaGrid.Children.Add(cell);
                    }
                    infoStack.Children.Add(metaGrid);
                }
                if (data["tags"] is JsonArray tags && tags.Count > 0)
                {
                    var names = tags.OfType<JsonValue>().Select(tag => tag.ToString()).Distinct().ToArray();
                    var terms = names.Select(name => new Park.Native.Bindings.DictionaryTerm(name, "")).ToArray();
                    var labels = await DetailTagMenu.ReadLabelsAsync(work.Source, terms, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    var flow = new FlowWrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
                    flow.Children.Add(new TextBlock { Text = L.Tr("标签"), FontSize = 12.5, Foreground = c.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                    var updates = new Dictionary<string, Action<string?>>();
                    foreach (var name in names)
                    {
                        var local = labels?.GetValueOrDefault(("", name));
                        var block = new TextBlock { Text = local ?? name, FontSize = 12.5, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
                        updates[name] = titles.BindTag(block, name, "", local);
                        flow.Children.Add(new Border
                        {
                            Background = c.ContainerHighest,
                            CornerRadius = new CornerRadius(14),
                            Padding = new Thickness(10, 4, 10, 4),
                            Child = block,
                        });
                    }
                    infoStack.Children.Add(flow);
                    if (names.Length > 0 && DictionarySettings.Offered(work.Source, L.CurrentLocale))
                    {
                        infoStack.Children.Add(new DictionaryReminder(window, work.Source, labels != null, async token =>
                        {
                            var current = await DetailTagMenu.ReadLabelsAsync(work.Source, terms, token);
                            token.ThrowIfCancellationRequested();
                            foreach (var (name, update) in updates) update(current?.GetValueOrDefault(("", name)));
                            return current != null;
                        }));
                    }
                }
                if (infoStack.Children.Count > 0)
                    outer.Children.Add(new Border
                    {
                        Background = c.Card,
                        BorderBrush = c.OutlineVariant,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(12),
                        Padding = new Thickness(20, 18, 20, 18),
                        Child = infoStack,
                    });
                host.Children.Clear();
                var scroll = new ScrollViewer { Content = outer, HorizontalContentAlignment = HorizontalAlignment.Center };
                scroll.SizeChanged += (_, args) => FitContent(args.NewSize.Width);
                host.Children.Add(scroll);
                ParkKit.EnterView(scroll, durationMs: 110, fromOpacity: 0.65f, offsetY: 6f);
                loaded = true;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception) when (request.IsCancellationRequested) { }
            catch (Exception error)
            {
                host.Children.Clear();
                var verify = VerificationView.Action(error, ReadAsync);
                var retry = verify ?? ParkKit.PrimaryButton(L.Tr("重试"), "\uE72C", () => _ = ReadAsync());
                var message = error switch
                {
                    SourceError { Code: "LOGIN_REQUIRED" } or SourceError { Status: 401 } =>
                        L.Tr("这个站点需要登录后才能浏览"),
                    _ when verify != null => L.Tr("站点验证暂未完成"),
                    SourceError se => L.TranslatePlugin(source.I18n, se.RawMessage, se.Params),
                    _ => L.Tr("站点加载失败，请重试")
                };
                host.Children.Add(ParkKit.EmptyState("\uE783", message, source.Name, retry));
            }
            finally
            {
                if (ReferenceEquals(loading, request)) loading = null;
            }
        }
        host.Loaded += (_, _) => _ = ReadAsync();
        host.Unloaded += (_, _) => { loading?.Cancel(); loading = null; };
        return host;
    }
}
