using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;
using NoteEntry = Park.Native.Bindings.NovelNote;
using Windows.Media.Core;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;
using Windows.System;

namespace Park.App.Views;

public static class WorkDetailAndReadersViews
{
    public static FrameworkElement CreateWorkDetailView(
        WorkItem initialWork,
        MainWindow hostWindow,
        WorkNavigationCallbacks callbacks,
        WorkDetail? openedDetail = null) =>
        CreateWorkDetailView(initialWork, hostWindow, callbacks, openedDetail, null);

    internal static FrameworkElement CreateWorkDetailView(WorkItem initialWork, MainWindow hostWindow,
        WorkNavigationCallbacks callbacks, WorkDetail? openedDetail, ShortVideoQueue? workQueue)
    {
        var record = AppHost.Instance.Sources.GetSource(initialWork.Source);
        if (record is not null && (record.Manifest.Capabilities.MetadataOnly ||
            record.Manifest.Capabilities is { RankingOnly: true, MetadataDetail: true }))
            return WorkInformation.Create(initialWork, record.Manifest, hostWindow);
        var c = ParkTheme.Current;
        var stageHost = new Grid();
        var historyScope = AppSettings.Instance.BeginPlaybackHistory();
        bool visitRecorded = false;

        var revealBlockedTemporarily = false;
        int generation = 0;
        bool rendered = false;
        WorkDetail? displayed = null;
        bool wasBlocked = false;
        void FilterChanged(SettingsDomain domain, string key)
        {
            if (domain != SettingsDomain.Filter && key != "incognito") return;
            stageHost.DispatcherQueue.TryEnqueue(() =>
            {
                if (!stageHost.IsLoaded || displayed == null || !rendered) return;
                if (key != "incognito" && wasBlocked == AppHost.Instance.CurrentBlockEngine.IsBlocked(displayed)) return;
                revealBlockedTemporarily = false;
                _ = LoadDetailAsync();
            });
        }
        CancellationTokenSource? pending = null;

        async Task LoadDetailAsync(SiteVerification? resume = null)
        {
            if (!stageHost.IsLoaded) return;
            int current = ++generation;
            pending?.Cancel();
            rendered = false;
            stageHost.Children.Clear();
            stageHost.Children.Add(ParkKit.PageLoading());
            using var request = new CancellationTokenSource();
            pending = request;
            bool CanRender() => stageHost.IsLoaded && generation == current;
            try
            {
                var srcRec = AppHost.Instance.Sources.GetSource(initialWork.Source);
                var detail = displayed ?? openedDetail ?? await AppHost.Instance.Sources.FetchDetailAsync(initialWork.Source, initialWork.Id, initialWork, request.Token,
                    review: (page, token) => SiteReview.ShowAsync(stageHost, hostWindow, page, token),
                    resume: resume, manualVerification: true);
                request.Token.ThrowIfCancellationRequested();
                // Run independent local DB and dictionary reads concurrently off the UI thread.
                var isFavTask = AppHost.Instance.Library.IsFavoriteAsync(detail.Item.Source, detail.Item.Id, request.Token);
                var chProgressTask = AppHost.Instance.Library.GetChapterProgressAsync(detail.Item.Source, detail.Item.Id, request.Token);
                var recentHistTask = AppHost.Instance.Library.GetWorkHistoryAsync(detail.Item, request.Token);
                var installedLabelsTask = DetailTagMenu.ReadLabelsAsync(detail, request.Token);
                await Task.WhenAll(isFavTask, chProgressTask, recentHistTask, installedLabelsTask);
                request.Token.ThrowIfCancellationRequested();
                var isFav = isFavTask.Result;
                var chProgress = chProgressTask.Result;
                var recentHist = recentHistTask.Result;
                var installedLabels = installedLabelsTask.Result;
                var tagLabels = installedLabels ?? [];
                stageHost.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!CanRender()) return;
                    rendered = true;
                    stageHost.Children.Clear();
                    displayed = detail;
                    wasBlocked = AppHost.Instance.CurrentBlockEngine.IsBlocked(detail);
                    if (!revealBlockedTemporarily && wasBlocked)
                    {
                        var revealBtn = ParkKit.TonalButton(L.Tr("临时显示本页已屏蔽内容"), "\uE7B3", onClick: () =>
                        {
                            revealBlockedTemporarily = true;
                            _ = LoadDetailAsync();
                        });
                        stageHost.Children.Add(ParkKit.EmptyState("\uE7BA", L.Tr("已隐藏屏蔽内容"), detail.Item.Source, revealBtn));
                        return;
                    }

                    var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                    var outer = new StackPanel { Spacing = 24, MaxWidth = 1220, Padding = new Thickness(24, 18, 24, 32), HorizontalAlignment = HorizontalAlignment.Center };
                    stageHost.SizeChanged += (_, sizeArgs) =>
                    {
                        var inset = sizeArgs.NewSize.Width < 720 ? 16 : 24;
                        outer.Padding = new Thickness(inset, 18, inset, 32);
                    };

                    var aspect = CoverLayoutHelper.ItemAspect(detail.Item, srcRec?.Manifest.Category);
                    double coverWidth = aspect > 1.15 ? 320 : 220;
                    var heroGrid = new DetailHeroPanel
                    {
                        CoverWidth = coverWidth,
                        Aspect = aspect,
                        ColumnSpacing = 20,
                        StackedRowSpacing = 18,
                    };

                    var coverBox = new Grid
                    {
                        VerticalAlignment = VerticalAlignment.Stretch,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        MaxHeight = 420,
                        CornerRadius = new CornerRadius(12),
                        Background = c.Card,
                        BorderBrush = c.OutlineVariant,
                        BorderThickness = new Thickness(1),
                    };
                    var phIcon = new FontIcon
                    {
                        Glyph = ParkKit.MediaSemanticGlyph(detail.Item.MediaKind),
                        FontSize = 40,
                        Foreground = c.OnSurfaceVariant,
                    };
                    var coverImg = new Image { Stretch = Stretch.Uniform };
                    coverBox.Children.Add(phIcon);
                    coverBox.Children.Add(coverImg);
                    var previewCover = initialWork.Cover;
                    var detailCover = detail.Item.Cover;
                    var blurred = initialWork.CoverBlurred || detail.Item.CoverBlurred;
                    if (!string.IsNullOrEmpty(previewCover) && !string.IsNullOrEmpty(detailCover) && previewCover != detailCover)
                    {
                        PrivatePreview.Bind(coverImg, async (_, ct) =>
                        {
                            var images = AppHost.Instance.Images;
                            try { return await images.FetchImageBytesAsync(srcRec?.Manifest, previewCover, ct: ct); }
                            catch (Exception) when (!ct.IsCancellationRequested)
                            {
                                return await images.FetchImageBytesAsync(srcRec?.Manifest, detailCover, ct: ct);
                            }
                        }, blurred, phIcon);
                    }
                    else if ((string.IsNullOrEmpty(previewCover) ? detailCover : previewCover) is { Length: > 0 } cover)
                        WorkCardBuilder.BindCover(srcRec?.Manifest, cover, coverImg, phIcon, blurred);
                    heroGrid.Children.Add(coverBox);

                    var rightCol = new StackPanel { Spacing = 14 };
                    var titles = DiscoveryTitles.Shared;
                    rightCol.Children.Add(WorkHeading.Create(detail.Item.Title, detail.Item.Subtitle));
                    if (detail.Item.CharacterCount is long count)
                        rightCol.Children.Add(new TextBlock { Text = $"{L.Tr("字数")} · {count:N0}", Foreground = c.OnSurfaceVariant });

                    var previewOnly = detail.Item.RawJson["previewOnly"]?.ToString() == "true" ||
                        detail.Item.RawJson["locked"]?.ToString() == "true";
                    if (previewOnly)
                    {
                        rightCol.Children.Add(new TextBlock
                        {
                            Text = L.Tr("公开预览，完整内容请到原站查看"),
                            Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap,
                        });
                    }

                    // Primary + Secondary Action Bar
                    var actionRow = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8 };
                    if (srcRec?.Manifest is { Category: "onlineGame", Capabilities.OnlineGame: true })
                        actionRow.Children.Add(ParkKit.PrimaryButton(L.Tr("开始游戏"), "\uE7FC", () =>
                            hostWindow.NavigatePrimary(() => GamePlayerView.Create(detail.Item,srcRec.ScriptSha256,hostWindow))));
                    if (srcRec?.Manifest is { Category:"game",Capabilities.GameResources:true })
                        actionRow.Children.Add(ParkKit.TonalButton(L.Tr("查看游戏资源"), "\uE71D", onClick:() =>
                            hostWindow.NavigatePrimary(() => new GameResourceView(detail.Item,hostWindow))));

                    // Back reuses this view and its scroll offset. Refresh only the local
                    // progress for this work, without reloading the plugin or all chapter views.
                    var positions = new DetailResume(scroll, hostWindow, detail, recentHist, chProgress, stageHost);
                    var positionsStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
                    positions.Failed += () =>
                    {
                        positionsStatus.Text = L.Tr("操作失败，请重试");
                        positionsStatus.Visibility = Visibility.Visible;
                    };
                    positions.Changed += () => positionsStatus.Visibility = Visibility.Collapsed;
                    var primaryLabel = detail.Item.MediaKind is "video" or "voice" ? L.Tr("播放") : L.Tr("阅读");
                    var articleStack = new StackPanel { Spacing = 14, MaxWidth = 820 };
                    if (detail.Item.MediaKind == "article" && detail.Blocks.Count > 0)
                        actionRow.Children.Add(ParkKit.PrimaryButton(L.Tr("阅读"), "\uE8F1", () => articleStack.StartBringIntoView()));
                    if (detail.Item.MediaKind == "tavern" && srcRec?.Manifest.RawManifest["capabilities"]?["tavernAsset"]?.GetValue<bool>() == true)
                        actionRow.Children.Add(TavernSourceView.Entry(detail.Item, hostWindow));

                    FrameworkElement? voiceDirectory = null;
                    if (detail.Item.MediaKind == "voice" && detail.Item.RawJson["voiceRoot"] is System.Text.Json.Nodes.JsonObject root &&
                        root["type"]?.ToString() == "directory" && root["id"]?.ToString() is { Length: > 0 } rootId && srcRec != null)
                    {
                        voiceDirectory = VoiceDirectoryView.Create(detail, rootId, srcRec.ScriptSha256, ReviewSection, (album, track) =>
                        {
                            positions.Open(() => WorkDestination.OpenConsumptionView(album, track.Id, track.Title,
                                0, positions.Chapter(track.Id)?.Position ?? 0, hostWindow));
                        });
                        actionRow.Children.Add(ParkKit.PrimaryButton(L.Tr("目录"), "\uE8FD", () => voiceDirectory.StartBringIntoView()));
                    }
                    else if (detail.EffectiveChapters.Count > 0)
                    {
                        string PrimaryLabel() => !positions.Continuing ? primaryLabel : detail.Item.MediaKind switch
            {
                "comic" or "novel" => L.Tr("继续阅读"),
                "video" or "voice" => L.Tr("继续播放"),
                _ => primaryLabel
            };
            var glyph = detail.Item.MediaKind switch
            {
                "voice" => "\uE7F6", "video" => "\uE768", _ => "\uE8F1"
            };
            var primary = ParkKit.PrimaryButton(PrimaryLabel(), glyph, () => positions.Open(() =>
                        {
                            var target = positions.Target;
                            WorkDestination.OpenConsumptionView(detail, target.ChapterId, target.ChapterTitle,
                                target.Page, target.PositionSeconds, hostWindow, workQueue);
                        }));
                        positions.Changed += () => ParkKit.SetTonalButtonLabel(primary, PrimaryLabel());
                        actionRow.Children.Add(primary);
                    }

                    var favBtn = ParkKit.TonalButton(L.Tr("本地收藏"), isFav ? "\uE735" : "\uE734", selected: isFav);
                    var favoriteStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
                    int favoriteRevision = 0;
                    async Task ReadFavoriteAsync()
                    {
                        int revision = ++favoriteRevision;
                        try
                        {
                            bool current = await AppHost.Instance.Library.IsFavoriteAsync(detail.Item.Source, detail.Item.Id);
                            if (!favBtn.IsLoaded || favoriteRevision != revision) return;
                            ParkKit.SetTonalButtonSelection(favBtn, current, current ? "\uE735" : "\uE734");
                        }
                        catch (Exception) { if (favBtn.IsLoaded) FavoriteError(); }
                    }
                    void FavoriteError()
                    {
                        favoriteStatus.Text = L.Tr("操作失败，请重试");
                        favoriteStatus.Visibility = Visibility.Visible;
                    }
                    void WorkChanged(string uid)
                    {
                        if (uid == detail.Item.Uid) favBtn.DispatcherQueue.TryEnqueue(() => _ = ReadFavoriteAsync());
                    }
                    bool firstFavLoad = true;
                    favBtn.Loaded += (_, _) =>
                    {
                        AppHost.Instance.Library.WorkChanged += WorkChanged;
                        if (firstFavLoad) firstFavLoad = false;
                        else _ = ReadFavoriteAsync();
                    };
                    favBtn.Unloaded += (_, _) => { favoriteRevision++; AppHost.Instance.Library.WorkChanged -= WorkChanged; };
                    favBtn.Click += async (_, _) =>
                    {
                        if (!favBtn.IsEnabled) return;
                        favBtn.IsEnabled = false;
                        favoriteStatus.Visibility = Visibility.Collapsed;
                        try { await FavoriteCommand.ToggleAsync(favBtn, detail.Item, callbacks); }
                        catch (Exception) { if (favBtn.IsLoaded) FavoriteError(); }
                        finally { favBtn.IsEnabled = true; }
                    };
                    actionRow.Children.Add(favBtn);
                    if (detail.Item.InteractionAvailable && srcRec?.Manifest.Capabilities.Interaction == true &&
                        srcRec.Manifest.RawManifest["capabilities"]?["favorites"]?.GetValue<bool>() == true)
                    {
                        var original = ParkKit.TonalButton(L.Tr("原站收藏"), "\uE734");
                        original.Click += async (_, _) =>
                        {
                            if (original.XamlRoot is { } root) await SiteInteractionDialog.ShowAsync(root, detail.Item);
                        };
                        actionRow.Children.Add(original);
                    }
                    else if (detail.Item.InteractionAvailable && srcRec?.Manifest.Capabilities.Interaction == true)
                    {
                        var interactionBtn = ParkKit.TonalButton(L.Tr("原站互动"), "\uE8BD");
                        interactionBtn.Click += async (_, _) =>
                        {
                            if (interactionBtn.XamlRoot is { } root) await SiteInteractionDialog.ShowAsync(root, detail.Item);
                        };
                        actionRow.Children.Add(interactionBtn);
                    }
                    if (detail.Chapters is { Count: > 0 } && detail.CanSubscribeWork)
                    {
                        var subscribe = ParkKit.TonalButton(L.Tr("订阅作品更新"), "\uE787");
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(subscribe,L.Tr("订阅作品更新"));
                        CancellationTokenSource? saving=null;
                        subscribe.Unloaded+=(_,_)=>saving?.Cancel();
                        subscribe.Click+=async (_,_) => {
                            if(saving is not null)return;
                            using var request=new CancellationTokenSource();saving=request;subscribe.IsEnabled=false;
                            try {
                                var app=AppHost.Instance;
                                var normalize = (string source, string dimension, string input, CancellationToken token) =>
                                    app.Sources.NormalizeSubscriptionAsync(source, dimension, input, token,
                                        (page, reviewToken) => SiteReview.ShowAsync(stageHost, hostWindow, page, reviewToken));
                                var result=await DetailSubscriptions.SaveAsync(app.Database,detail.Item.Source,"work",detail.Item.Id,
                                    detail.Item.Title,normalize,request.Token);
                                if(!request.IsCancellationRequested){
                                    favoriteStatus.Text=result.Added?L.Tr("已添加更新订阅"):L.Tr("该订阅目标已存在");
                                    favoriteStatus.Visibility=Visibility.Visible;
                                }
                            }
                            catch(OperationCanceledException) when(request.IsCancellationRequested){ }
                            catch(Exception){if(subscribe.IsLoaded)FavoriteError();}
                            finally{saving=null;subscribe.IsEnabled=true;}
                        };
                        actionRow.Children.Add(subscribe);
                    }

                    bool descending = false;
                    var capabilities = srcRec?.Manifest.Capabilities;
                    if (Park.Library.DownloadCoordinator.IsAttachmentBundle(detail.Item))
                    {
                        var bundleButton = ParkKit.TonalButton(L.Tr("下载"), "\uE896");
                        bundleButton.Click += async (_, _) =>
                        {
                            bundleButton.IsEnabled = false;
                            try
                            {
                                await AppHost.Instance.Downloads.EnqueueNativeAsync(detail.Item, []);
                                ParkKit.SetTonalButtonLabel(bundleButton,L.Tr("已加入下载队列"));
                            }
                            catch { ParkKit.SetTonalButtonLabel(bundleButton,L.Tr("重试")); bundleButton.IsEnabled = true; }
                        };
                        actionRow.Children.Add(bundleButton);
                    }
                    else if ((capabilities?.Chapter == true || capabilities?.TextChapter == true ||
                        detail.Item.MediaKind == "video" && capabilities?.Videos == true && srcRec?.Manifest.Category != "live") && detail.EffectiveChapters.Count > 0)
                    {
                        actionRow.Children.Add(ParkKit.TonalButton(L.Tr("下载"), "\uE896", onClick: async () =>
                            await ChapterDirectory.ChooseAsync(hostWindow, detail, true, descending, () => Task.CompletedTask)));
                    }

                    var menu = new MenuFlyout();
                    if (!string.IsNullOrEmpty(detail.Url) && Uri.TryCreate(detail.Url, UriKind.Absolute, out var origUri))
                    {
                        if (previewOnly)
                            actionRow.Children.Add(ParkKit.TonalButton(L.Tr("打开原站"), "\uE8A7",
                                onClick: () => _ = Launcher.LaunchUriAsync(origUri)));
                        else
                        {
                            var originalSite = new MenuFlyoutItem { Text = L.Tr("打开原站"), Icon = new FontIcon { Glyph = "\uE8A7" } };
                            originalSite.Click += (_, _) => _ = Launcher.LaunchUriAsync(origUri);
                            menu.Items.Add(originalSite);
                        }
                    }
                    actionRow.Children.Add(WorkCardBuilder.DetailActions(menu, detail));
                    if (wasBlocked)
                        actionRow.Children.Add(ParkKit.TonalButton(L.Tr("隐藏已屏蔽内容"), "\uE7B3", onClick: () =>
                        {
                            revealBlockedTemporarily = false;
                            _ = LoadDetailAsync();
                        }));
                    rightCol.Children.Add(actionRow);
                    rightCol.Children.Add(favoriteStatus);
                    rightCol.Children.Add(positionsStatus);

                    // Keep the synopsis and tags aligned with the full-width chapter section.
                    var overview = new StackPanel { Spacing = 12 };
                    if (!string.IsNullOrWhiteSpace(detail.Description))
                    {
                        var description = new TextBlock
                        {
                            Text = detail.Description,
                            FontFamily = ParkTheme.SansFont,
                            FontSize = 14,
                            LineHeight = 22,
                            MaxWidth = 720,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Foreground = c.OnSurface,
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true,
                        };
                        titles.BindText(description);
                        overview.Children.Add(description);
                    }

                    string TranslateGroup(string label) => L.TranslatePlugin(srcRec?.Manifest.I18n, label);
                    if (DetailTagSearch.Create(detail, (source, keyword, filters) =>
                        hostWindow.OpenSource(source, keyword, filters, returnView: stageHost), tagLabels, TranslateGroup) is { } multiTag)
                        overview.Children.Add(multiTag);
                    var tagList = DetailTagSearch.Groups();
                    // 同名标签只检索作品，不能替代插件提供的精确作者主页。
                    var authorSearch = detail.Item.RawJson["authorSearch"] as System.Text.Json.Nodes.JsonObject;
                    var hasProfile = srcRec?.Manifest.Capabilities.SearchAuthors == true && authorSearch?["url"] is not null;
                    if (detail.Item.Authors.Count > 0 && (hasProfile || !detail.TagGroups.SelectMany(group => group.Tags)
                        .Any(tag => detail.Item.Authors.Contains(tag.Name))))
                    {
                        var authors = DetailTagSearch.AddGroup(tagList, L.Tr("作者"));
                        foreach (var author in detail.Item.Authors)
                        {
                            var authorButton = DetailTagSearch.Chip(author);
                            var status = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
                            DetailTagMenu.Attach(authorButton,status,detail.Item.Source,new TagEntry(author,
                                authorSearch?["keyword"]?.ToString() ?? author, Filters:authorSearch?["filters"] as System.Text.Json.Nodes.JsonObject),
                                "",null,detail.CanSubscribe,ReviewSection);
                            if (authorSearch?["url"]?.ToString() is { Length: > 0 } address)
                                authors.Children.Add(ContentLink(address, author, authorButton, status));
                            else
                            {
                                authorButton.Click += (_, _) => callbacks.SearchTagInSource?.Invoke(detail.Item.Source,
                                    authorSearch?["keyword"]?.ToString() ?? author, authorSearch?["filters"] as System.Text.Json.Nodes.JsonObject);
                                authors.Children.Add(authorButton);
                                tagList.AddFullWidth(status);
                            }
                        }
                    }

                    var tagUpdates = new List<Action<Dictionary<(string,string),string>>>();
                    foreach (var group in detail.TagGroups)
                    {
                        if (group.Tags.Count == 0) continue;
                        var wrap = DetailTagSearch.AddGroup(tagList, TranslateGroup(group.Label));
                        var tagStatus = new TextBlock { Visibility=Visibility.Collapsed, TextWrapping=TextWrapping.Wrap };
                        foreach (var tag in group.Tags)
                        {
                            var label = tagLabels.GetValueOrDefault((group.Namespace,tag.Name));
                            var chip = DetailTagSearch.Chip(label ?? tag.Name, tag.Count, click: () => callbacks.SearchTagInSource?.Invoke(detail.Item.Source, tag.Keyword, tag.Filters));
                            DetailTagMenu.Attach(chip,tagStatus,detail.Item.Source,tag,group.Namespace,label,detail.CanSubscribe,ReviewSection);
                            var refreshLabel = titles.BindTag((TextBlock)chip.Content, tag.Name, group.Namespace, label);
                            tagUpdates.Add(labels =>
                            {
                                var translated = labels.GetValueOrDefault((group.Namespace,tag.Name));
                                refreshLabel(translated);
                                DetailTagMenu.Attach(chip,tagStatus,detail.Item.Source,tag,group.Namespace,translated,detail.CanSubscribe,ReviewSection);
                            });
                            wrap.Children.Add(chip);
                        }
                        tagList.AddFullWidth(tagStatus);
                    }
                    if (tagList.Children.Count > 0) overview.Children.Add(tagList);

                    if (tagUpdates.Count > 0 && DictionarySettings.Offered(detail.Item.Source,L.CurrentLocale))
                    {
                        var guide = new DictionaryReminder(hostWindow, detail.Item.Source, installedLabels != null, async token =>
                        {
                            var labels = await DetailTagMenu.ReadLabelsAsync(detail, token);
                            token.ThrowIfCancellationRequested();
                            // The multi-tag picker holds the same map as the visible chips.
                            tagLabels.Clear();
                            if (labels != null)
                                foreach (var pair in labels) tagLabels[pair.Key] = pair.Value;
                            foreach (var refresh in tagUpdates) refresh(tagLabels);
                            return labels != null;
                        });
                        overview.Children.Add(guide);
                    }
                    heroGrid.Children.Add(rightCol);
                    outer.Children.Add(heroGrid);
                    if (detail.Variants.Count > 0 || !string.IsNullOrWhiteSpace(detail.Item.WorkCode))
                    {
                        var editions = new List<UIElement>();
                        foreach (var variant in detail.Variants)
                        {
                            var labels = (variant.RawJson["editions"] as System.Text.Json.Nodes.JsonArray)?
                                .Select(entry => L.TranslatePlugin(srcRec?.Manifest.I18n, entry?.ToString() ?? string.Empty))
                                .Where(label => !string.IsNullOrWhiteSpace(label));
                            var label = string.Join(" · ", labels ?? []);
                            var edition = ParkKit.TonalButton(label.Length == 0 ? variant.Title : label,
                                onClick: () => callbacks.OpenWork(variant, false));
                            if (label.Length == 0) titles.BindButton(edition);
                            editions.Add(edition);
                        }
                        if (detail.Item.WorkCode?.Trim() is { Length: > 0 } code && srcRec is not null)
                        {
                            if (srcRec.Manifest.Capabilities.Search)
                                editions.Add(ParkKit.TonalButton(L.Tr("站内查找版本"),
                                    onClick: () => callbacks.SearchTagInSource?.Invoke(detail.Item.Source, code, null)));
                            editions.Add(ParkKit.TonalButton(L.Tr("跨站查找版本"),
                                onClick: () => hostWindow.SearchAcrossSources(code, srcRec.Manifest.Category)));
                        }
                        if (editions.Count > 0)
                        {
                            var editionFlow = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
                            foreach (var edition in editions) editionFlow.Children.Add(edition);
                            outer.Children.Add(ParkKit.RowGroupCard(L.Tr("其他版本"), [editionFlow]));
                        }
                    }
                    if (overview.Children.Count > 0)
                        outer.Children.Add(new Border
                        {
                            Child = overview, Padding = new Thickness(18, 16, 18, 16),
                            Background = c.Card,
                            BorderBrush = c.OutlineVariant,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(12),
                        });

                    // Article Sequential Blocks (for type: 'article' feed posts)
                    if (detail.Blocks.Count > 0)
                    {
                        var media = detail.Blocks.Where(block => block.Type == "image" && !string.IsNullOrEmpty(block.Url)
                            || block.Type == "video" && !string.IsNullOrWhiteSpace(block.VideoId)).ToList();
                        var videos = media.Where(row => row.Type == "video")
                            .Select((row, i) => new ChapterInfo(row.VideoId!, $"{L.Tr("播放视频")} {i + 1}")).ToList();
                        void Gallery(ArticleBlock selected)
                        {
                            positions.Open(() => hostWindow.NavigatePrimary(() =>
                            {
                                var gallery = new ReaderSurface();
                                gallery.RowDefinitions.Add(new RowDefinition());
                                gallery.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                                var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
                                    VerticalContentAlignment = VerticalAlignment.Stretch };
                                gallery.Children.Add(stage);
                                var previous = ParkKit.TonalButton(L.Tr("上一条"), "\uE76B");
                                var next = ParkKit.TonalButton(L.Tr("下一条"), "\uE76C");
                                var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontFamily = ParkTheme.MonoFont, Foreground = c.OnSurfaceVariant };
                                var bar = new Border
                                {
                                    Background = c.ContainerHigh,
                                    BorderBrush = c.OutlineVariant,
                                    BorderThickness = new Thickness(0, 1, 0, 0),
                                    Padding = new Thickness(16, 10, 16, 10),
                                    Child = new StackPanel
                                    {
                                        Orientation = Orientation.Horizontal,
                                        HorizontalAlignment = HorizontalAlignment.Center,
                                        Spacing = 12,
                                        Children = { previous, count, next },
                                    },
                                };
                                Grid.SetRow(bar, 1);
                                gallery.Children.Add(bar);
                                gallery.BindEmbeddedChrome(hostWindow, bar);
                                gallery.IsTabStop = true;
                                int index = media.IndexOf(selected);
                                void Update(int target)
                                {
                                    index = target;
                                    previous.IsEnabled = index > 0;
                                    next.IsEnabled = index + 1 < media.Count;
                                    count.Text = $"{index + 1} / {media.Count}";
                                }
                                void Display(int target)
                                {
                                    if (target < 0 || target >= media.Count) return;
                                    Update(target);
                                    var block = media[target];
                                    if (block.Type == "image")
                                    {
                                        var image = new Image { Stretch = Stretch.Uniform };
                                        stage.Content = image;
                                        _ = WorkCardBuilder.LoadCoverIntoImageAsync(srcRec?.Manifest, block.Url!, image);
                                    }
                                    else
                                    {
                                        var chapter = videos.First(v => v.Id == block.VideoId);
                                        var post = detail with { Chapters = videos, SingleChapterId = chapter.Id };
                                        MediaPlayerView.Open(hostWindow, post, chapter,
                                            MediaPlayerView.ResumePosition(positions.Chapter(chapter.Id)),
                                            embedded: view => hostWindow.ReplaceEmbeddedPlayer(stage, view), autoplay: false,
                                            articleChanged: id => Update(media.FindIndex(row => row.VideoId == id)));
                                    }
                                }
                                previous.Click += (_, _) => Display(index - 1);
                                next.Click += (_, _) => Display(index + 1);
                                gallery.PreviewKeyDown += (_, e) =>
                                {
                                    if (!ReaderSurface.AcceptsShortcut(hostWindow, e)) return;
                                    if (e.Key == VirtualKey.Left && index > 0) { Display(index - 1); e.Handled = true; }
                                    else if (e.Key == VirtualKey.Right && index + 1 < media.Count) { Display(index + 1); e.Handled = true; }
                                };
                                Display(index);
                                return gallery;
                            }));
                        }
                        foreach (var blk in detail.Blocks)
                        {
                            if (blk.Type == "text" && !string.IsNullOrWhiteSpace(blk.Text))
                            {
                                articleStack.Children.Add(DiscoveryTitles.Remote(new TextBlock
                                {
                                    Text = blk.Text,
                                    FontFamily = ParkTheme.SansFont,
                                    FontSize = 15,
                                    LineHeight = 26,
                                    Foreground = c.OnSurface,
                                    TextWrapping = TextWrapping.Wrap,
                                    IsTextSelectionEnabled = true,
                                }));
                            }
                            else if (blk.Type == "image" && !string.IsNullOrEmpty(blk.Url))
                            {
                                var blkImg = new Image { MaxHeight = 680, Stretch = Stretch.Uniform };
                                _ = WorkCardBuilder.LoadCoverIntoImageAsync(srcRec?.Manifest, blk.Url, blkImg);
                                var zoom = new Button
                                {
                                    Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                                    Padding = new Thickness(0),
                                    CornerRadius = new CornerRadius(10),
                                    Content = blkImg,
                                    HorizontalAlignment = HorizontalAlignment.Stretch,
                                };
                                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(zoom, L.Tr("图片"));
                                zoom.Click += (_, _) => Gallery(blk);
                                articleStack.Children.Add(zoom);
                            }
                            else if (blk.Type == "video" && !string.IsNullOrWhiteSpace(blk.VideoId))
                            {
                                var target = new ChapterInfo(blk.VideoId, L.Tr("播放视频"));
                                var frame = new Grid { Height = 180, Background = c.ContainerHigh, CornerRadius = new CornerRadius(12) };
                                if (!string.IsNullOrWhiteSpace(blk.Preview))
                                {
                                    var image = new Image { Stretch = Stretch.Uniform };
                                    var placeholder = new FontIcon { Glyph = "\uE714", Foreground = c.OnSurfaceVariant };
                                    frame.Children.Add(placeholder);
                                    frame.Children.Add(image);
                                    WorkCardBuilder.BindCover(srcRec?.Manifest, blk.Preview, image, placeholder, blk.Blurred);
                                }
                                var play = ParkKit.PrimaryButton(target.Title, "\uE768", () =>
                                    Gallery(blk));
                                titles.BindButton(play);
                                play.HorizontalAlignment = HorizontalAlignment.Center;
                                play.VerticalAlignment = VerticalAlignment.Center;
                                frame.Children.Add(play);
                                articleStack.Children.Add(frame);
                            }
                        }
                        outer.Children.Add(articleStack);
                    }

                    if (detail.HasComments)
                        outer.Children.Add(WorkDetailSection.Create(detail, srcRec?.Manifest, true, callbacks,
                            ReviewSection, (address, label) => ContentLink(address, label), titles));

                    // Chapters / Episodes List (virtualized with true row recycling for large chapter counts)
                    if (voiceDirectory != null) outer.Children.Add(voiceDirectory);
                    else if (detail.EffectiveChapters.Count > 0 && detail.Blocks.Count == 0)
                    {
                        var directory = new StackPanel { Spacing = 8 };
                        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                        var sort = ParkKit.TonalButton(L.Tr(descending ? "倒序" : "正序"), "\uE8CB");
                        const int chapterPreviewCount = 8;
                        bool expanded = false;
                        var expand = ParkKit.TonalButton(L.Tr("展开"), "\uE70D");
                        expand.HorizontalAlignment = HorizontalAlignment.Stretch;
                        var orderedChapters = new List<ChapterInfo>();
                        var chapterGlyph = detail.Item.MediaKind switch
                        {
                            "voice" => "\uE7F6",
                            "video" => "\uE768",
                            _ => "\uE8F1",
                        };
                        var chapterRepeater = new ItemsRepeater
                        {
                            Layout = new StackLayout(),
                            VerticalCacheLength = 1.5,
                            ItemTemplate = ParkKit.BlankBorderTemplate,
                        };
                        var activeChapterRows = new Dictionary<Border, (TextBlock Title, Button Action)>();

                        void BindChapterRow(Border host, int index)
                        {
                            host.BorderBrush = c.OutlineVariant;
                            host.BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 0);
                            if (!activeChapterRows.TryGetValue(host, out var parts))
                            {
                                var rowGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 6, 12, 6) };
                                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                                var titleLbl = new TextBlock
                                {
                                    FontFamily = ParkTheme.SansFont,
                                    VerticalAlignment = VerticalAlignment.Center,
                                    TextWrapping = TextWrapping.Wrap,
                                };
                                rowGrid.Children.Add(titleLbl);
                                var actionBadge = new StackPanel
                                {
                                    Orientation = Orientation.Horizontal,
                                    Spacing = 6,
                                    VerticalAlignment = VerticalAlignment.Center,
                                };
                                actionBadge.Children.Add(new FontIcon { Glyph = chapterGlyph, FontSize = 13, Foreground = c.OnSurfaceVariant });
                                actionBadge.Children.Add(new TextBlock { Text = primaryLabel, FontSize = 13, Foreground = c.OnSurfaceVariant });
                                Grid.SetColumn(actionBadge, 1);
                                rowGrid.Children.Add(actionBadge);
                                var openRowBtn = new Button
                                {
                                    Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                                    HorizontalAlignment = HorizontalAlignment.Stretch,
                                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                                    Padding = new Thickness(4, 6, 4, 6),
                                    CornerRadius = new CornerRadius(0),
                                    Content = rowGrid,
                                };
                                openRowBtn.Click += (sender, _) =>
                                {
                                    if (((Button)sender).Tag is not ChapterInfo chapter) return;
                                    positions.Open(() =>
                                    {
                                        var position = positions.Chapter(chapter.Id);
                                        WorkDestination.OpenConsumptionView(detail, chapter.Id, chapter.Title,
                                            position?.LastPage ?? 0, position?.Position ?? 0, hostWindow, workQueue);
                                    });
                                };
                                host.Child = openRowBtn;
                                parts = (titleLbl, openRowBtn);
                                activeChapterRows[host] = parts;
                            }
                            var ch = orderedChapters[index];
                            var snap = positions.Chapter(ch.Id);
                            var read = snap?.Read == true;
                            titles.SetText(parts.Title, ch.Title, read ? "✓ " : "");
                            parts.Title.Foreground = read ? c.OnSurfaceVariant : c.OnSurface;
                            parts.Action.Tag = ch;
                        }

                        chapterRepeater.ElementPrepared += (_, args) => BindChapterRow((Border)args.Element, args.Index);
                        chapterRepeater.ElementClearing += (_, args) =>
                        {
                            if (activeChapterRows.TryGetValue((Border)args.Element, out var parts))
                            {
                                titles.Unbind(parts.Title);
                                parts.Action.Tag = null;
                            }
                        };

                        var chapterCard = new Border
                        {
                            Background = c.Card,
                            BorderBrush = c.OutlineVariant,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(12),
                            Child = chapterRepeater,
                        };

                        void RenderDirectory()
                        {
                            ParkKit.SetTonalButtonLabel(sort, L.Tr(descending ? "倒序" : "正序"));
                            var ordered = descending ? detail.EffectiveChapters.Reverse() : detail.EffectiveChapters;
                            orderedChapters = (expanded ? ordered : ordered.Take(chapterPreviewCount)).ToList();
                            chapterRepeater.ItemsSource = orderedChapters;
                            ParkKit.SetTonalButtonLabel(expand, expanded ? L.Tr("收起") : $"{L.Tr("展开")} (+{detail.EffectiveChapters.Count - chapterPreviewCount})");
                            ParkKit.SetButtonGlyph(expand, expanded ? "\uE70E" : "\uE70D");
                        }
                        expand.Click += (_, _) =>
                        {
                            expanded = !expanded;
                            RenderDirectory();
                            if (!expanded) directory.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                        };
                        sort.Click += (_, _) => { descending = !descending; RenderDirectory(); };
                        controls.Children.Add(sort);
                        TextBlock? incognitoNotice = null;
                        if (detail.Item.MediaKind != "video")
                        {
                            var manage = ParkKit.TonalButton(L.Tr("管理章节"), "\uE8FD", onClick: async () =>
                                await ChapterDirectory.ChooseAsync(hostWindow, detail, false, descending, positions.RefreshAsync));
                            manage.IsEnabled = !AppSettings.Instance.Incognito;
                            controls.Children.Add(manage);
                            if (!manage.IsEnabled)
                                incognitoNotice = new TextBlock { Text = L.Tr("无痕模式下无法更改已读状态"), FontSize = 12, Foreground = c.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap };
                        }
                        positions.ReadMarksChanged += () =>
                        {
                            foreach (var (host, parts) in activeChapterRows)
                            {
                                if (parts.Action.Tag is not ChapterInfo ch) continue;
                                var read = positions.Chapter(ch.Id)?.Read == true;
                                titles.SetText(parts.Title, ch.Title, read ? "✓ " : "");
                                parts.Title.Foreground = read ? c.OnSurfaceVariant : c.OnSurface;
                            }
                        };
                        RenderDirectory();
                        var chapterHeader = new Grid { ColumnSpacing = 12 };
                        chapterHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                        chapterHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                        chapterHeader.Children.Add(new TextBlock
                        {
                            Text = $"{L.Tr("章节")} · {detail.EffectiveChapters.Count}",
                            FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = c.OnSurface,
                            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                        });
                        Grid.SetColumn(controls, 1);
                        chapterHeader.Children.Add(controls);
                        directory.Children.Add(chapterHeader);
                        if (incognitoNotice is not null) directory.Children.Add(incognitoNotice);
                        directory.Children.Add(chapterCard);
                        if (detail.EffectiveChapters.Count > chapterPreviewCount)
                            directory.Children.Add(expand);
                        outer.Children.Add(directory);
                    }

                    if (detail.Item.MediaKind == "comic" && detail.EffectiveChapters.Count > 0 &&
                        (detail.Thumbnails.Count > 0 || detail.HasThumbnailPages && detail.ThumbnailTotal != 0))
                    {
                        outer.Children.Add(new DeferredPanel(320, slot =>
                            slot.Children.Add(DetailThumbnails.Create(detail, srcRec?.Manifest, page =>
                                positions.Open(() =>
                                {
                                    var target = positions.Target;
                                    WorkDestination.OpenConsumptionView(detail, target.ChapterId, target.ChapterTitle, page, 0, hostWindow);
                                }), ReviewSection))));
                    }

                    FrameworkElement ContentLink(string address, string label, Button? control = null, TextBlock? feedback = null)
                    {
                        var button = control ?? ParkKit.TonalButton(label);
                        var status = feedback ?? new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
                        var panel = new StackPanel { Spacing = 4 };
                        panel.Children.Add(button);
                        panel.Children.Add(status);
                        CancellationTokenSource? pending = null;
                        button.Unloaded += (_, _) => pending?.Cancel();
                        button.Click += async (_, _) =>
                        {
                            using var request = new CancellationTokenSource();
                            pending = request;
                            button.IsEnabled = false;
                            status.Visibility = Visibility.Collapsed;
                            try
                            {
                                var target = await AppHost.Instance.Sources.ResolveContentLinkAsync(detail.Item.Source, address, request.Token, ReviewSection);
                                request.Token.ThrowIfCancellationRequested();
                                if (target.Kind == "search") hostWindow.OpenSource(target.Source, link: target.Target, returnView: stageHost);
                                else if (target.Kind == "author-playlist" && control is not null)
                                {
                                    button.IsEnabled = true;
                                    AuthorPlaylistViews.ShowMenu(hostWindow, stageHost, button, panel, status,
                                        target.Source, target.Target, label);
                                }
                                else if (target.Kind == "author-playlist") hostWindow.OpenSource(target.Source,link:target.Target,returnView:stageHost);
                                else if (target.Kind == "work")
                                    hostWindow.OpenWork(WorkItem.FromJson(target.Source, new System.Text.Json.Nodes.JsonObject { ["id"] = target.Target, ["title"] = label }), returnView: stageHost);
                                else if (!await Launcher.LaunchUriAsync(new Uri(target.Target))) throw new InvalidOperationException();
                            }
                            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                            catch (Exception) { status.Text = L.Tr("无法打开原站"); status.Visibility = Visibility.Visible; }
                            finally { pending = null; button.IsEnabled = true; }
                        };
                        return panel;
                    }

                    Task<bool> ReviewSection(SiteVerification page, CancellationToken token) =>
                        SiteReview.ShowAsync(stageHost, hostWindow, page, token);
                    void AddRecommendations(string heading, IReadOnlyList<WorkItem> items)
                    {
                        var works = items.Where(w => !AppHost.Instance.CurrentBlockEngine.IsBlocked(w)).ToList();
                        if (works.Count == 0) return;
                        outer.Children.Add(new DeferredPanel(280, slot =>
                        {
                            slot.Spacing = 10;
                            slot.Children.Add(WorkDetailSection.Heading(heading));
                            slot.Children.Add(WorkDetailSection.Cards(works, srcRec?.Manifest, callbacks, titles));
                        }));
                    }
                    AddRecommendations(L.Tr("同系列"), detail.Series);
                    foreach (var section in detail.RelatedSections)
                        AddRecommendations(string.IsNullOrWhiteSpace(section.Title) ? L.Tr("相关作品") : L.Tr(section.Title), section.Items);
                    if (detail.HasRelated)
                        outer.Children.Add(new DeferredPanel(280, slot =>
                            slot.Children.Add(WorkDetailSection.Create(detail, srcRec?.Manifest, false, callbacks, ReviewSection, (address, label) => ContentLink(address, label), titles))));
                    else AddRecommendations(L.Tr("相关作品"), detail.Related);
                    scroll.Content = outer;
                    if (historyScope.Enabled && !visitRecorded &&
                        srcRec?.Manifest.Capabilities is { MetadataOnly: false, RankingOnly: false } &&
                        (detail.Item.MediaKind != "article" || articleStack.Children.Count > 0))
                    {
                        // 后台标签也会加载详情，等作品首次成为当前页再记一次。
                        void RecordVisit()
                        {
                            if (visitRecorded || !hostWindow.OwnsActivePage(scroll)) return;
                            visitRecorded = true;
                            Park.Core.Lifecycle.PendingDisposals.Instance.Add(
                                AppHost.Instance.Library.RecordWorkVisitAsync(detail.Item, historyScope));
                        }
                        scroll.Loaded += (_, _) => RecordVisit();
                        SectionLifecycle.OnActivated(stageHost, RecordVisit);
                    }
                    stageHost.Children.Add(scroll);
                    ParkKit.EnterView(scroll, durationMs: 110, fromOpacity: 0.65f, offsetY: 6f);
                });
            }
            catch (Exception) when (request.IsCancellationRequested) { }
            catch (Exception error)
            {
                stageHost.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!CanRender()) return;
                    rendered = true;
                    stageHost.Children.Clear();
                    var verify = VerificationView.Action(error, LoadDetailAsync);
                    var retry = verify ?? ParkKit.PrimaryButton(L.Tr("重试"), "\uE72C", () => _ = LoadDetailAsync());
                    var message = verify == null ? L.Tr("加载失败") : L.Tr("站点验证暂未完成");
                    stageHost.Children.Add(ParkKit.EmptyState("\uE783", message, $"{initialWork.Title} · {initialWork.Source}", retry));
                });
            }
            finally { if (pending == request) pending = null; }
        }

        stageHost.Unloaded += (_, _) =>
        {
            AppSettings.Instance.Changed -= FilterChanged;
            generation++;
            pending?.Cancel();
        };
        stageHost.Loaded += (_, _) =>
        {
            AppSettings.Instance.Changed += FilterChanged;
            if (!rendered) _ = LoadDetailAsync();
            else FilterChanged(SettingsDomain.Filter, string.Empty);
        };
        return stageHost;
    }
}
