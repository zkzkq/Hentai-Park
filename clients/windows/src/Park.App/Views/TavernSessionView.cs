using System.Text;
using System.Text.Json;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Park.App.Controls;
using Park.App.Interop;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Lifecycle;
using Park.Core.Localization;
using Park.Engine.Security;
using Park.Library;
using Park.Native.Bindings;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Park.App.Views;

internal static class TavernSessionView
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<XamlRoot, Func<Task<bool>>> OpenDrafts = new();

    internal static Task<bool> TryCloseDraftAsync(XamlRoot root) =>
        OpenDrafts.TryGetValue(root, out var close) ? close() : Task.FromResult(true);

    private sealed record Message(string Sender, string Content, string Role, string Status);

    public static void Open(MainWindow window, ParkDatabase db, string id, string title) =>
        window.NavigatePrimary(() => CreateWorkspace(db, id, title, window), recordHistory: true);

    public static void OpenNew(MainWindow window, ParkDatabase db, TavernSessionEditor chat, string title)
    {
        // A private chat has no database row. Transfer its handle once, and
        // release it if a newer queued navigation supersedes this request.
        var id = chat.Id;
        TavernSessionEditor? pending = chat;
        window.NavigatePrimary(() =>
        {
            var page = CreateWorkspace(db, id, title, window, pending);
            pending = null;
            return page;
        }, recordHistory: true);
        void ReleaseUnused() { pending?.Dispose(); pending = null; }
        if (!window.DispatcherQueue.TryEnqueue(ReleaseUnused)) ReleaseUnused();
    }

    private static string Str(JsonElement o, string k) =>
        o.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "";

    private static Message[] ReadMessages(JsonElement data) =>
        data.GetProperty("messages").EnumerateArray().Select(x =>
        {
            var label = Str(x, "name");
            var role = Str(x, "role");
            var name = role switch { "user" => L.Tr("你"), "assistant" => L.Tr("角色"), _ => role };
            return new Message(string.IsNullOrWhiteSpace(label) ? name : label,
                Str(x, "content"), role, Str(x, "status"));
        }).ToArray();

    public static FrameworkElement CreateWorkspace(ParkDatabase db, string sessionId, string initialTitle, MainWindow window, TavernSessionEditor? initial = null)
    {
        var colors = ParkTheme.Current;
        var page = new WorkspacePage();
        var titleBlock = ParkKit.SerifHeader(initialTitle, 20);
        titleBlock.MaxLines = 1;
        titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(titleBlock, initialTitle);

        var sessionMenu = new MenuFlyout();
        var headerActions = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var sessionsToggle = ParkKit.TonalToggleButton(L.Tr("会话历史"), "\uE8FD", isChecked: false);
        var modelBtn = ParkKit.TonalButton(L.Tr("模型名称"), "\uE713");
        var sessionDropBtn = ParkKit.DropDownButton(L.Tr("会话"), sessionMenu, "\uE712");
        var inspectorToggle = ParkKit.TonalToggleButton(L.Tr("工具"), "\uE736", isChecked: true);
        headerActions.Children.Add(sessionsToggle);
        headerActions.Children.Add(modelBtn);
        headerActions.Children.Add(sessionDropBtn);
        headerActions.Children.Add(inspectorToggle);

        var bodyGrid = new Grid();
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        // Left Rail: Sessions & Branches
        var sessionList = new ListView { SelectionMode = ListViewSelectionMode.Single };
        var refreshSessionsBtn = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
        var leftHeader = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 10, 8, 8) };
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        leftHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftHeader.Children.Add(new TextBlock
        {
            Text = L.Tr("会话"), FontWeight = FontWeights.SemiBold, FontSize = 13,
            Foreground = colors.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(refreshSessionsBtn, 1);
        leftHeader.Children.Add(refreshSessionsBtn);
        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftGrid.Children.Add(leftHeader);
        Grid.SetRow(sessionList, 1);
        leftGrid.Children.Add(sessionList);
        var leftPane = new Border
        {
            Background = colors.Workspace,
            BorderBrush = colors.OutlineVariant,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = leftGrid,
        };
        bodyGrid.Children.Add(leftPane);

        // Center Pane: Transcript + Inline Streaming + Composer
        var centerGrid = new Grid();
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(centerGrid, 1);
        bodyGrid.Children.Add(centerGrid);

        var messageList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            Padding = new Thickness(16, 12, 16, 12),
        };
        var transcriptOverlay = new Grid { Children = { messageList, ParkKit.PageLoading() } };
        var loadingIndicator = (ProgressRing)transcriptOverlay.Children[1];
        centerGrid.Children.Add(transcriptOverlay);

        // Inline streaming panel (never blocks history scroll!)
        var streamText = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = colors.OnSurface };
        var stopBtn = ParkKit.DangerButton(L.Tr("停止生成"), glyph: "\uE71A");
        var streamBar = new Border
        {
            Margin = new Thickness(16, 0, 16, 8),
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(12),
            Background = colors.Card,
            BorderBrush = colors.Primary,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new Grid
                    {
                        ColumnSpacing = 8,
                        ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
                        Children =
                        {
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
                                Children = { new ProgressRing { IsActive = true, Width = 16, Height = 16 }, new TextBlock { Text = L.Tr("正在生成回复…"), FontWeight = FontWeights.SemiBold } },
                            },
                            stopBtn,
                        },
                    },
                    new ScrollViewer { MaxHeight = 200, Content = streamText },
                },
            },
        };
        Grid.SetColumn(stopBtn, 1);
        Grid.SetRow(streamBar, 1);
        centerGrid.Children.Add(streamBar);

        // Composer
        var input = new TextBox
        {
            PlaceholderText = L.Tr("输入消息"),
            AcceptsReturn = true,
            MinHeight = 64,
            MaxHeight = 160,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetName(input, L.Tr("输入消息"));
        ToolTipService.SetToolTip(input, L.Tr("输入消息") + " (Ctrl+Enter)");

        var send = ParkKit.PrimaryButton(L.Tr("发送"), "\uE724");
        send.IsEnabled = false;
        var regenerateBtn = ParkKit.TonalButton(L.Tr("重新生成"), "\uE72C");
        var continueBtn = ParkKit.TonalButton(L.Tr("续写"), "\uE76C");
        regenerateBtn.Visibility = continueBtn.Visibility = Visibility.Collapsed;
        ParkKit.CompactCommands(page, 780, regenerateBtn, continueBtn);
        var msgMenu = new MenuFlyout();
        var msgActionsBtn = ParkKit.DropDownButton(L.Tr("消息操作"), msgMenu, "\uE8FD");
        msgActionsBtn.IsEnabled = false;

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Foreground = colors.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var recovery = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, Visibility = Visibility.Collapsed };
        var retrySave = ParkKit.PrimaryButton(L.Tr("重试保存"), "\uE72C");
        var copyStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = colors.OnSurfaceVariant, VerticalAlignment = VerticalAlignment.Center };
        var discard = ParkKit.DangerButton(L.Tr("放弃更改"));
        recovery.Children.Add(retrySave);
        recovery.Children.Add(ParkKit.TonalButton(L.Tr("复制"), "\uE8C8", onClick: () =>
        {
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(input.Text);
                var copied = Clipboard.SetContentWithOptions(pkg,
                    new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
                copyStatus.Text = copied ? L.Tr("已复制") : L.Tr("操作失败，请重试");
            }
            catch { copyStatus.Text = L.Tr("操作失败，请重试"); }
        }));
        recovery.Children.Add(discard);
        recovery.Children.Add(copyStatus);

        var composerBar = new Grid { ColumnSpacing = 8 };
        composerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var leftTools = new FlowWrapPanel { BalanceActions = true, HorizontalSpacing = 8, VerticalSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftTools.Children.Add(msgActionsBtn);
        leftTools.Children.Add(regenerateBtn);
        leftTools.Children.Add(continueBtn);
        leftTools.Children.Add(status);
        composerBar.Children.Add(leftTools);
        Grid.SetColumn(send, 1);
        composerBar.Children.Add(send);

        var composerFrame = new Border
        {
            Background = colors.Workspace,
            BorderBrush = colors.OutlineVariant,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 10, 16, 14),
            Child = new StackPanel { Spacing = 8, Children = { input, recovery, composerBar } },
        };
        Grid.SetRow(composerFrame, 2);
        centerGrid.Children.Add(composerFrame);

        // Right Inspector Drawer: Memory + Persona + Worldbooks
        var inspectorBody = new StackPanel { Spacing = 14, Padding = new Thickness(14, 12, 14, 24) };
        var memoryText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = colors.OnSurfaceVariant, IsTextSelectionEnabled = true };
        var personaText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = colors.OnSurfaceVariant, IsTextSelectionEnabled = true };
        var booksText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = colors.OnSurfaceVariant };
        var personaBtn = ParkKit.TonalButton(L.Tr("用户人格"), "\uE77B");
        var booksBtn = ParkKit.TonalButton(L.Tr("关联世界书"), "\uE736");
        var summaryBtn = ParkKit.TonalButton(L.Tr("生成会话摘要"), "\uE8A5");
        inspectorBody.Children.Add(ParkKit.RowGroupCard(L.Tr("用户人格"), [personaText, personaBtn]));
        inspectorBody.Children.Add(ParkKit.RowGroupCard(L.Tr("关联世界书"), [booksText, booksBtn]));
        inspectorBody.Children.Add(ParkKit.RowGroupCard(L.Tr("生成会话摘要"), [memoryText, summaryBtn]));
        var rightPane = new Border
        {
            Background = colors.Workspace,
            BorderBrush = colors.OutlineVariant,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = inspectorBody, HorizontalScrollMode = ScrollMode.Disabled },
        };
        Grid.SetColumn(rightPane, 2);
        bodyGrid.Children.Add(rightPane);

        // Use the space inside the page margins. A narrow window can show
        // either side pane on demand without squeezing the composer to zero.
        bool? railPreference = null;
        bool? inspectorPreference = null;
        bool preferRail = false;
        void ApplyPaneWidths(double width)
        {
            var scale = Math.Max(1, CoverLayoutHelper.TextScaleFactor());
            var minChat = 420 * scale;
            var showLeft = railPreference ?? width >= minChat + 548;
            var showRight = inspectorPreference ?? width >= minChat + 300;
            if (showLeft && showRight && width < minChat + 548)
            {
                showLeft = preferRail;
                showRight = !preferRail;
            }
            var paneOnly = (showLeft || showRight) && width < minChat + (showLeft ? 248 : 300);
            bodyGrid.ColumnDefinitions[0].Width = paneOnly && showLeft
                ? new GridLength(1, GridUnitType.Star) : new GridLength(showLeft ? 248 : 0);
            bodyGrid.ColumnDefinitions[1].Width = paneOnly ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            bodyGrid.ColumnDefinitions[2].Width = paneOnly && showRight
                ? new GridLength(1, GridUnitType.Star) : new GridLength(showRight ? 300 : 0);
            centerGrid.Visibility = paneOnly ? Visibility.Collapsed : Visibility.Visible;
            leftPane.Visibility = showLeft ? Visibility.Visible : Visibility.Collapsed;
            rightPane.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
            sessionsToggle.IsChecked = showLeft;
            inspectorToggle.IsChecked = showRight;
        }
        bodyGrid.SizeChanged += (_, args) => ApplyPaneWidths(args.NewSize.Width);
        sessionsToggle.Click += (_, _) =>
        {
            preferRail = sessionsToggle.IsChecked == true;
            railPreference = preferRail;
            if (preferRail && bodyGrid.ActualWidth < 420 * Math.Max(1, CoverLayoutHelper.TextScaleFactor()) + 548)
                inspectorPreference = false;
            ApplyPaneWidths(bodyGrid.ActualWidth);
        };
        inspectorToggle.Click += (_, _) =>
        {
            inspectorPreference = inspectorToggle.IsChecked == true;
            preferRail = inspectorPreference == false;
            if (!preferRail && bodyGrid.ActualWidth < 420 * Math.Max(1, CoverLayoutHelper.TextScaleFactor()) + 548)
                railPreference = false;
            ApplyPaneWidths(bodyGrid.ActualWidth);
        };

        // Session state
        TavernSessionEditor? editor = null;
        string currentSessionId = sessionId;
        string currentTitle = initialTitle;
        Message[] messages = [];
        JsonElement currentDocData = default;
        string? currentDocText = null;
        CancellationTokenSource? lifetime = null;
        CancellationTokenSource? activeGeneration = null;
        var writes = new SerialExecutor();
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        var draftVersion = 0;
        bool busy = false;
        bool suppressDraft = false;
        bool suppressSessionSelect = false;

        void ShowSaveState(bool failed, string message)
        {
            status.Foreground = failed ? colors.Error : colors.OnSurfaceVariant;
            status.Text = message;
            recovery.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            if (!failed) copyStatus.Text = "";
        }

        void RefreshMessageMenu()
        {
            int index = messageList.SelectedIndex;
            msgActionsBtn.IsEnabled = !busy && index >= 0 && index < messages.Length;
            foreach (var item in msgMenu.Items.OfType<MenuFlyoutItem>())
            {
                if (item.Tag is not string op) continue;
                item.IsEnabled = index >= 0 && index < messages.Length && (op switch
                {
                    "rollback" => index + 1 < messages.Length,
                    "alternative" => currentDocText != null &&
                        currentDocData.ValueKind == JsonValueKind.Object &&
                        currentDocData.TryGetProperty("alternatives", out var alternatives) &&
                        alternatives.ValueKind == JsonValueKind.Object &&
                        alternatives.TryGetProperty(index.ToString(System.Globalization.CultureInfo.InvariantCulture), out var variants) &&
                        variants.ValueKind == JsonValueKind.Array && variants.GetArrayLength() > 0,
                    _ => true,
                });
            }
        }

        void RenderDocument(bool scrollToEnd = false)
        {
            if (editor is null) return;
            currentDocText = editor.Document;
            using var doc = JsonDocument.Parse(currentDocText);
            currentDocData = doc.RootElement.Clone();
            messages = ReadMessages(currentDocData);
            var keep = messageList.SelectedIndex;
            messageList.ItemsSource = messages;
            if (messages.Length > 0)
            {
                messageList.SelectedIndex = scrollToEnd ? messages.Length - 1 : Math.Clamp(keep < 0 ? messages.Length - 1 : keep, 0, messages.Length - 1);
                if (scrollToEnd)
                    messageList.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (messageList.IsLoaded && messages.Length > 0)
                            messageList.ScrollIntoView(messages[^1]);
                    });
            }
            var hasAssistantTail = messages.LastOrDefault()?.Role == "assistant";
            regenerateBtn.Visibility = continueBtn.Visibility = hasAssistantTail ? Visibility.Visible : Visibility.Collapsed;
            regenerateBtn.IsEnabled = continueBtn.IsEnabled = !busy && hasAssistantTail;
            var memory = Str(currentDocData, "memory");
            memoryText.Text = string.IsNullOrWhiteSpace(memory) ? L.Tr("还没有消息") : memory;
            var persona = editor.Persona();
            personaText.Text = string.IsNullOrWhiteSpace(persona.Name) && string.IsNullOrWhiteSpace(persona.Description)
                ? L.Tr("默认") : string.Join("\n", new[] { persona.Name, persona.Description }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var bookCount = editor.Books().Length;
            booksText.Text = bookCount == 0 ? L.Tr("没有世界书词条") : $"{bookCount}";
            RefreshMessageMenu();
        }

        async Task LoadSessionRailAsync(CancellationToken ct)
        {
            try
            {
                var all = await db.TavernCatalogAsync(ct);
                if (ct.IsCancellationRequested) return;
                var sessions = all.Where(e => e.Kind == "session").OrderByDescending(e => e.UpdatedMs).ToArray();
                suppressSessionSelect = true;
                try
                {
                    sessionList.ItemsSource = sessions;
                    sessionList.SelectedItem = sessions.FirstOrDefault(s => s.Id == currentSessionId);
                }
                finally { suppressSessionSelect = false; }
            }
            catch { }
        }

        async Task<bool> FlushInputAsync()
        {
            delay.Stop();
            if (editor is not { } draftOwner) return true;
            var value = input.Text;
            var revision = draftVersion;
            retrySave.IsEnabled = discard.IsEnabled = false;
            try
            {
                await writes.RunAsync(() => draftOwner.SaveDraftAsync(value));
                if (editor != draftOwner || revision != draftVersion) return false;
                ShowSaveState(false, value.Length > 0 ? L.Tr("草稿") : "");
                return true;
            }
            catch
            {
                if (revision == draftVersion) ShowSaveState(true, L.Tr("保存失败，请重试"));
                return false;
            }
            finally
            {
                if (revision == draftVersion) retrySave.IsEnabled = discard.IsEnabled = true;
            }
        }

        async Task OpenSessionByIdAsync(string id, string title)
        {
            if (lifetime is null || busy) return;
            var ct = lifetime.Token;
            SetBusy(true);
            loadingIndicator.IsActive = true;
            loadingIndicator.Visibility = Visibility.Visible;
            TavernSessionEditor? next = null;
            try
            {
                if (editor is { IsPrivate: true } && input.Text.Length > 0 && page.XamlRoot is { } root)
                {
                    var confirm = ParkKit.CreateDialog(root, L.Tr("放弃未保存的更改？"),
                        L.Tr("无痕模式下此会话不会保存。"), primary: L.Tr("放弃更改"), close: L.Tr("继续编辑"));
                    if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                }
                if (!await FlushInputAsync() || ct.IsCancellationRequested) return;
                next = initial ?? await db.OpenTavernSessionEditorAsync(id, ct);
                initial = null;
                ct.ThrowIfCancellationRequested();
                using var doc = JsonDocument.Parse(next.Document);
                var draft = Str(doc.RootElement, "inputDraft");
                editor?.Dispose();
                editor = next;
                next = null;
                currentSessionId = id;
                currentTitle = title;
                titleBlock.Text = title;
                ToolTipService.SetToolTip(titleBlock, title);
                suppressDraft = true;
                try { input.Text = draft; }
                finally { suppressDraft = false; }
                ShowSaveState(false, input.Text.Length > 0 ? L.Tr("草稿") : "");
                RenderDocument(scrollToEnd: true);
                _ = LoadSessionRailAsync(ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch
            {
                ShowSaveState(true, L.Tr("加载失败"));
            }
            finally
            {
                next?.Dispose();
                if (!ct.IsCancellationRequested)
                {
                    suppressSessionSelect = true;
                    try { sessionList.SelectedItem = sessionList.Items.OfType<TavernEntry>().FirstOrDefault(row => row.Id == currentSessionId); }
                    finally { suppressSessionSelect = false; }
                    loadingIndicator.IsActive = false;
                    loadingIndicator.Visibility = Visibility.Collapsed;
                    SetBusy(false);
                }
            }
        }

        sessionList.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not TavernEntry entry) return;
            var row = new StackPanel { Spacing = 2, Padding = new Thickness(4, 6, 4, 6) };
            row.Children.Add(new TextBlock
            {
                Text = entry.Title, FontSize = 13,
                FontWeight = entry.Id == currentSessionId ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(new TextBlock
            {
                Text = L.Tr("{count} 条消息", new Dictionary<string, object?> { ["count"] = entry.MessageCount }),
                FontSize = 11.5, Foreground = colors.OnSurfaceVariant,
            });
            args.ItemContainer.ContentTemplate = null;
            args.ItemContainer.Content = row;
            args.Handled = true;
        };
        sessionList.SelectionChanged += async (_, _) =>
        {
            if (suppressSessionSelect || sessionList.SelectedItem is not TavernEntry entry || entry.Id == currentSessionId) return;
            if (centerGrid.Visibility == Visibility.Collapsed)
            {
                railPreference = false;
                ApplyPaneWidths(bodyGrid.ActualWidth);
            }
            await OpenSessionByIdAsync(entry.Id, entry.Title);
        };
        refreshSessionsBtn.Click += async (_, _) => { if (lifetime is not null) await LoadSessionRailAsync(lifetime.Token); };

        messageList.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not Message message) return;
            var isUser = message.Role == "user";
            var bubble = new Border
            {
                MaxWidth = 680,
                Padding = new Thickness(14, 10, 14, 10),
                CornerRadius = new CornerRadius(12),
                Background = isUser ? colors.SecondaryContainer : colors.Card,
                BorderBrush = isUser ? colors.Primary : colors.OutlineVariant,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            var stack = new StackPanel { Spacing = 6 };
            var identity = new Grid { ColumnSpacing = 8 };
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            identity.Children.Add(new PersonPicture { DisplayName = message.Sender, Width = 24, Height = 24 });
            var senderName = new TextBlock
            {
                Text = message.Sender, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Foreground = isUser ? colors.OnSecondaryContainer : colors.OnSurface,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(senderName, 1);
            identity.Children.Add(senderName);
            stack.Children.Add(identity);
            stack.Children.Add(new TextBlock
            {
                Text = message.Content, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = isUser ? colors.OnSecondaryContainer : colors.OnSurface,
                LineHeight = 21,
            });
            if (message.Status is "cancelled" or "error")
                stack.Children.Add(new TextBlock
                {
                    Text = message.Status == "error" ? L.Tr("生成失败，请检查模型连接后重试") : L.Tr("已取消"),
                    FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Foreground = message.Status == "error" ? colors.Error : colors.OnSurfaceVariant,
                });
            bubble.Child = stack;
            args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            args.ItemContainer.Padding = new Thickness(0, 4, 0, 4);
            args.ItemContainer.ContentTemplate = null;
            args.ItemContainer.Content = bubble;
            args.Handled = true;
        };
        messageList.SelectionChanged += (_, _) => RefreshMessageMenu();

        void SetBusy(bool value)
        {
            busy = value;
            sessionList.IsEnabled = refreshSessionsBtn.IsEnabled = !value;
            send.IsEnabled = !value && editor is not null && !string.IsNullOrWhiteSpace(input.Text);
            input.IsReadOnly = value || editor is null;
            regenerateBtn.IsEnabled = continueBtn.IsEnabled = !value && messages.LastOrDefault()?.Role == "assistant";
            personaBtn.IsEnabled = booksBtn.IsEnabled = summaryBtn.IsEnabled = !value;
            sessionDropBtn.IsEnabled = modelBtn.IsEnabled = !value;
            RefreshMessageMenu();
        }

        async Task RunGenerationInlineAsync(string userInput, string mode)
        {
            if (busy || editor is null || lifetime is null || page.XamlRoot is not { } root) return;
            var ct = lifetime.Token;
            var settings = AppSettings.Instance;
            var endpoint = ModelEndpoint(settings.TavernApiBase);
            var model = settings.TavernModel;
            if (!Park.Native.Bindings.ParkFfiMethods.ValidModelEndpoint(endpoint) || string.IsNullOrWhiteSpace(model))
            {
                await ParkKit.CreateDialog(root, L.Tr("模型配置无效"),
                    new TextBlock { Text = L.Tr("接口地址无效"), TextWrapping = TextWrapping.Wrap }, close: L.Tr("确定")).ShowAsync();
                await ConfigureModelAsync(root, ct);
                return;
            }
            SetBusy(true);
            var summary = mode == "summary";
            var expected = editor.Document;
            string prompt;
            var output = new StringBuilder();
            var gate = new object();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            activeGeneration = linked;
            try
            {
                var key = await ReadModelKeyAsync(endpoint, ct);
                if (summary)
                    prompt = JsonSerializer.Serialize(new[]
                    {
                        new { role = "system", content = "Summarize established events, characters, relationships and unresolved goals into concise story memory. Do not invent events." },
                        new { role = "user", content = userInput },
                    });
                else
                {
                    var terms = await TavernModelService.WorldbookTermsAsync(L.CurrentLocale, ct);
                    await editor.BeginReplyAsync(mode, userInput, ct);
                    try
                    {
                        prompt = await editor.PromptAsync(JsonSerializer.Serialize(new { contextTokens = 65536, maxTokens = settings.TavernMaxTokens }), terms, mode, ct);
                    }
                    catch
                    {
                        await editor.FinishAsync(ct.IsCancellationRequested ? "cancelled" : "error", "");
                        throw;
                    }
                    if (mode == "reply")
                    {
                        suppressDraft = true;
                        try { input.Text = ""; }
                        finally { suppressDraft = false; }
                        ShowSaveState(false, "");
                    }
                    RenderDocument(scrollToEnd: true);
                }

                streamText.Text = "";
                streamBar.Visibility = Visibility.Visible;
                stopBtn.IsEnabled = true;
                var dispatcher = streamBar.DispatcherQueue;
                var generation = AppHost.Instance.TavernModels.GenerateAsync(endpoint, model, key, prompt,
                    settings.TavernTemperature, (uint)settings.TavernMaxTokens, delta =>
                    {
                        lock (gate) output.Append(delta);
                        dispatcher.TryEnqueue(() => { lock (gate) streamText.Text = output.ToString(); });
                    }, linked.Token);
                string Snapshot() { lock (gate) return output.ToString(); }
                var checkpoint = summary ? Task.CompletedTask : Task.Run(async () =>
                {
                    try
                    {
                        while (!linked.IsCancellationRequested)
                        {
                            await Task.Delay(500, linked.Token);
                            var snapshot = Snapshot();
                            if (snapshot.Length > 0) await editor.CheckpointAsync(snapshot, linked.Token);
                        }
                    }
                    catch (OperationCanceledException) { }
                });
                var finishStatus = "complete";
                try { await generation; }
                catch { finishStatus = linked.IsCancellationRequested ? "cancelled" : "error"; }
                finally
                {
                    linked.Cancel();
                    try { await generation; } catch { }
                    try { await checkpoint; } catch { }
                    streamBar.Visibility = Visibility.Collapsed;
                }
                string complete = Snapshot();
                if (finishStatus == "complete" && string.IsNullOrWhiteSpace(complete)) finishStatus = "error";
                if (!summary)
                {
                    while (true)
                    {
                        try
                        {
                            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await editor.FinishAsync(finishStatus, complete, finish.Token);
                            break;
                        }
                        catch when (!ct.IsCancellationRequested)
                        {
                            var retry = ParkKit.CreateDialog(root, L.Tr("回复暂存于当前页面，保存失败，请重试"),
                                new ScrollViewer { MaxHeight = 300, Content = new TextBlock { Text = complete, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap } },
                                primary: L.Tr("重试"), close: L.Tr("取消"));
                            if (await retry.ShowAsync() != ContentDialogResult.Primary) break;
                        }
                    }
                    RenderDocument(scrollToEnd: true);
                    _ = LoadSessionRailAsync(ct);
                }
                if (ct.IsCancellationRequested || finishStatus == "cancelled") return;
                if (finishStatus == "error" || (summary && Encoding.UTF8.GetByteCount(complete) > 256 * 1024))
                {
                    await ParkKit.CreateDialog(root, L.Tr("生成失败，请检查模型连接后重试"), "", close: L.Tr("确定")).ShowAsync();
                }
                else if (summary)
                {
                    var preview = ParkKit.CreateDialog(root, L.Tr("生成会话摘要"),
                        new ScrollViewer { MaxHeight = 400, Content = new TextBlock { Text = complete, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
                        primary: L.Tr("保存"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
                    if (await preview.ShowAsync() == ContentDialogResult.Primary)
                    {
                        await editor.SetSummaryAsync(expected, complete, ct);
                        RenderDocument();
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch
            {
                if (!ct.IsCancellationRequested)
                    ShowSaveState(true, L.Tr("生成失败，请检查模型连接后重试"));
            }
            finally
            {
                activeGeneration = null;
                streamBar.Visibility = Visibility.Collapsed;
                SetBusy(false);
            }
        }
        stopBtn.Click += (_, _) => { stopBtn.IsEnabled = false; activeGeneration?.Cancel(); };

        async Task RunMessageCommandAsync(string op)
        {
            if (busy || editor is null || lifetime is null || page.XamlRoot is not { } root) return;
            var ct = lifetime.Token;
            var index = messageList.SelectedIndex;
            if (index < 0 || index >= messages.Length) return;
            if (op == "branch")
            {
                try
                {
                    var branchDocument = await editor.BranchAsync(index, ct);
                    using var branchDoc = JsonDocument.Parse(branchDocument);
                    window.ShowToast(L.Tr("分支已保存到酒馆"), severity: InfoBarSeverity.Success);
                    _ = LoadSessionRailAsync(ct);
                }
                catch { window.ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error); }
                return;
            }
            var expected = editor.Document;
            var text = "";
            if (op != "alternative")
            {
                var edit = op == "editMessage";
                var keep = op == "rollback";
                var field = new TextBox { Text = messages[index].Content, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 320 };
                var confirm = ParkKit.CreateDialog(root,
                    L.Tr(edit ? "编辑消息" : keep ? "回滚到此处？" : "删除消息？"),
                    edit ? new StackPanel { Spacing = 8 } : new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = L.Tr(keep ? "保留此条消息，删除后续消息。若要保留原对话，请选择从此处分支。" : "将删除此条及后续消息。"),
                    },
                    primary: L.Tr(edit ? "保存" : keep ? "回滚" : "删除"),
                    close: L.Tr("取消"),
                    defaultButton: edit ? ContentDialogButton.Primary : ContentDialogButton.Close);
                if (edit)
                {
                    AutomationProperties.SetName(field, L.Tr("编辑消息"));
                    AutomationProperties.SetIsRequiredForForm(field, true);
                    var hint = new TextBlock { Text = L.Tr("消息不能为空。"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = colors.Error };
                    AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
                    ((StackPanel)confirm.Content).Children.Add(field);
                    ((StackPanel)confirm.Content).Children.Add(hint);
                    confirm.Opened += (_, _) => field.Focus(FocusState.Keyboard);
                    void Validate()
                    {
                        var valid = !string.IsNullOrWhiteSpace(field.Text);
                        confirm.IsPrimaryButtonEnabled = valid;
                        hint.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
                    }
                    field.TextChanged += (_, _) => Validate();
                    Validate();
                }
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                text = field.Text;
            }
            try
            {
                await editor.ChangeMessageAsync(expected, index, op, text, ct);
                RenderDocument();
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await ParkKit.CreateDialog(root, L.Tr("操作失败，请重试"), "", close: L.Tr("确定")).ShowAsync();
            }
        }

        // Message actions menu
        foreach (var (label, op) in new[]
        {
            ("从此处创建分支", "branch"),
            ("编辑消息", "editMessage"),
            ("切换候选回复", "alternative"),
            ("回滚到此处", "rollback"),
            ("删除", "delete"),
        })
        {
            var item = new MenuFlyoutItem { Text = L.Tr(label), Tag = op };
            if (op == "delete") item.Foreground = colors.Error;
            item.Click += async (_, _) => await RunMessageCommandAsync(op);
            msgMenu.Items.Add(item);
        }

        // Session actions menu & buttons
        async Task OpenSummaryAsync()
        {
            if (editor is null || lifetime is null || page.XamlRoot is not { } root) return;
            var summaryInput = await SummaryInputAsync(Str(currentDocData, "memory"), messages, root);
            if (summaryInput != null) await RunGenerationInlineAsync(summaryInput, "summary");
        }
        async Task ExportSessionAsync()
        {
            if (editor is null || lifetime is null) return;
            var ct = lifetime.Token;
            try
            {
                var bytes = await editor.ExportAsync(ct);
                var picker = new FileSavePicker { SuggestedFileName = "conversation" };
                picker.FileTypeChoices.Add("JSON", [".json"]);
                InitializeWithWindow.Initialize(picker, NativeWindowHelper.GetHwnd(window));
                var dest = await picker.PickSaveFileAsync();
                ct.ThrowIfCancellationRequested();
                if (dest == null) return;
                using var tx = await dest.OpenTransactedWriteAsync();
                using var stream = tx.Stream.AsStreamForWrite();
                stream.SetLength(0);
                await stream.WriteAsync(bytes, ct);
                await stream.FlushAsync(ct);
                await tx.CommitAsync();
            }
            catch { window.ShowToast(L.Tr("操作失败，请重试"), severity: InfoBarSeverity.Error); }
        }
        modelBtn.Click += async (_, _) => { if (lifetime is not null && page.XamlRoot is { } root) await ConfigureModelAsync(root, lifetime.Token); };
        personaBtn.Click += async (_, _) => { if (editor is not null && lifetime is not null && page.XamlRoot is { } root) { await TavernSessionOptionsView.Persona(editor, root, lifetime.Token); RenderDocument(); } };
        booksBtn.Click += async (_, _) => { if (editor is not null && lifetime is not null && page.XamlRoot is { } root) { await TavernSessionOptionsView.Books(db, editor, window, root, lifetime.Token); RenderDocument(); } };
        summaryBtn.Click += async (_, _) => await OpenSummaryAsync();
        regenerateBtn.Click += async (_, _) => await RunGenerationInlineAsync("", "regenerate");
        continueBtn.Click += async (_, _) => await RunGenerationInlineAsync("", "continuation");

        void AddSessionMenu(string label, Action action)
        {
            var item = new MenuFlyoutItem { Text = L.Tr(label) };
            item.Click += (_, _) => action();
            sessionMenu.Items.Add(item);
        }
        AddSessionMenu("用户人格", () => { if (editor is not null && lifetime is not null && page.XamlRoot is { } root) _ = TavernSessionOptionsView.Persona(editor, root, lifetime.Token).ContinueWith(_ => page.DispatcherQueue.TryEnqueue(() => RenderDocument())); });
        AddSessionMenu("关联世界书", () => { if (editor is not null && lifetime is not null && page.XamlRoot is { } root) _ = TavernSessionOptionsView.Books(db, editor, window, root, lifetime.Token).ContinueWith(_ => page.DispatcherQueue.TryEnqueue(() => RenderDocument())); });
        AddSessionMenu("生成会话摘要", () => _ = OpenSummaryAsync());
        AddSessionMenu("导出会话", () => _ = ExportSessionAsync());

        // Composer events + Ctrl+Enter send
        send.Click += async (_, _) =>
        {
            var value = input.Text.Trim();
            if (value.Length > 0) await RunGenerationInlineAsync(value, "reply");
        };
        input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!ctrl) return;
            e.Handled = true;
            var value = input.Text.Trim();
            if (value.Length > 0 && !busy) await RunGenerationInlineAsync(value, "reply");
        };
        delay.Tick += async (_, _) => await FlushInputAsync();
        input.TextChanging += (_, _) => { if (!suppressDraft) draftVersion++; };
        input.TextChanged += (_, _) =>
        {
            if (suppressDraft || input.IsReadOnly) return;
            if (recovery.Visibility == Visibility.Visible) ShowSaveState(false, L.Tr("内容尚未保存。"));
            send.IsEnabled = !busy && !string.IsNullOrWhiteSpace(input.Text);
            delay.Stop();
            delay.Start();
        };
        retrySave.Click += async (_, _) =>
        {
            if (editor is null) { await OpenSessionByIdAsync(currentSessionId, currentTitle); return; }
            if (await FlushInputAsync() && input.IsLoaded && !input.IsReadOnly)
                input.Focus(FocusState.Keyboard);
        };
        var discardPromptContent = new StackPanel { Spacing = 8 };
        discardPromptContent.Children.Add(new TextBlock { Text = L.Tr("丢弃编辑草稿？"), TextWrapping = TextWrapping.Wrap });
        var discardFlyout = new Flyout { Content = discardPromptContent };
        discardPromptContent.Children.Add(new FlowWrapPanel
        {
            HorizontalSpacing = 8, VerticalSpacing = 6,
            Children =
            {
                ParkKit.TonalButton(L.Tr("取消"), onClick: discardFlyout.Hide),
                ParkKit.DangerButton(L.Tr("放弃更改"), onClick: async () =>
                {
                    discardFlyout.Hide();
                    suppressDraft = true;
                    try { input.Text = ""; }
                    finally { suppressDraft = false; }
                    ShowSaveState(false, "");
                    if (editor is not null)
                    {
                        try { await writes.RunAsync(() => editor.SaveDraftAsync("")); } catch { }
                    }
                }),
            },
        });
        discard.Flyout = discardFlyout;

        page.SetContentBody(titleBlock, headerActions, bodyGrid);

        Task<bool> RequestDraftClose() => FlushInputAsync();
        page.Loaded += async (_, _) =>
        {
            lifetime = new CancellationTokenSource();
            busy = false;
            if (page.XamlRoot is { } root)
            {
                OpenDrafts.Remove(root);
                OpenDrafts.Add(root, RequestDraftClose);
            }
            ApplyPaneWidths(bodyGrid.ActualWidth);
            await OpenSessionByIdAsync(currentSessionId, currentTitle);
        };
        page.Unloaded += (_, _) =>
        {
            delay.Stop();
            activeGeneration?.Cancel();
            if (page.XamlRoot is { } root) OpenDrafts.Remove(root);
            if (editor is { } closingEditor)
            {
                var draftSnapshot = input.Text;
                editor = null;
                PendingDisposals.Instance.Add(Task.Run(async () =>
                {
                    try { await writes.RunAsync(() => closingEditor.SaveDraftAsync(draftSnapshot)); } catch { }
                    finally { closingEditor.Dispose(); }
                }));
            }
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
        };
        return page;
    }

    private static string ModelEndpoint(string value) => value.Trim().TrimEnd('/');

    private static async Task<string> ReadModelKeyAsync(string address, CancellationToken ct)
    {
        if (!address.StartsWith("https://", StringComparison.Ordinal) ||
            address != ModelEndpoint(AppSettings.Instance.TavernApiBase)) return "";
        var saved = await SecretVault.ReadSecretAsync("tavern.connection", ct);
        if (saved is null)
        {
            var legacy = await SecretVault.ReadSecretAsync("tavern.apiKey", ct);
            return address == ModelEndpoint(AppSettings.Instance.TavernApiBase) ? legacy ?? "" : "";
        }
        using var record = JsonDocument.Parse(saved);
        return record.RootElement.GetProperty("endpoint").GetString() == address
            ? record.RootElement.GetProperty("key").GetString() ?? "" : "";
    }

    internal static async Task ConfigureModelAsync(XamlRoot root, CancellationToken ct)
    {
        var colors = ParkTheme.Current;
        var endpoint = new TextBox { Header = L.Tr("接口地址"), Text = AppSettings.Instance.TavernApiBase };
        var model = new TextBox { Header = L.Tr("模型名称"), Text = AppSettings.Instance.TavernModel };
        var key = new PasswordBox { Header = L.Tr("API 密钥") };
        var clear = new CheckBox { Content = L.Tr("清除已保存的密钥"), MinWidth = 0 };
        var modelList = new ComboBox { PlaceholderText = L.Tr("模型名称"), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch };
        modelList.SelectionChanged += (_, _) =>
        {
            if (modelList.SelectedItem is string selected && selected.Length > 0)
                model.Text = selected;
        };
        var loadModels = ParkKit.TonalButton(L.Tr("获取模型"), "\uE72C");
        var modelStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = colors.OnSurfaceVariant, Visibility = Visibility.Collapsed };
        modelStatus.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            modelStatus.Visibility = string.IsNullOrEmpty(modelStatus.Text) ? Visibility.Collapsed : Visibility.Visible);
        endpoint.TextChanged += (_, _) =>
        {
            key.Password = "";
            modelList.ItemsSource = null;
            modelList.Visibility = Visibility.Collapsed;
            modelStatus.Text = "";
            endpoint.Description = null;
            model.Description = null;
        };
        loadModels.Click += async (_, _) =>
        {
            var address = ModelEndpoint(endpoint.Text);
            if (!Park.Native.Bindings.ParkFfiMethods.ValidModelEndpoint(address))
            {
                modelStatus.Foreground = colors.Error;
                modelStatus.Text = L.Tr("接口地址无效");
                return;
            }
            var loadKey = clear.IsChecked == true ? "" : key.Password;
            if (address.StartsWith("http:", StringComparison.Ordinal) && loadKey.Length > 0)
            {
                modelStatus.Foreground = colors.Error;
                modelStatus.Text = L.Tr("HTTP 服务不能发送 API 密钥");
                return;
            }
            endpoint.IsEnabled = loadModels.IsEnabled = key.IsEnabled = clear.IsEnabled = false;
            modelStatus.Foreground = colors.OnSurfaceVariant;
            modelStatus.Text = L.Tr("加载中…");
            try
            {
                if (loadKey.Length == 0 && clear.IsChecked != true)
                    loadKey = await ReadModelKeyAsync(address, ct);
                var models = await AppHost.Instance.TavernModels.ModelsAsync(address, loadKey, ct);
                modelList.ItemsSource = models;
                modelList.Visibility = models.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                modelStatus.Text = models.Length == 0 ? L.Tr("没有可用模型") : L.Tr("已加载") + $" ({models.Length})";
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) return;
                modelStatus.Foreground = colors.Error;
                modelStatus.Text = L.Tr("获取模型失败，请检查接口地址和密钥");
            }
            catch { modelStatus.Foreground = colors.Error; modelStatus.Text = L.Tr("获取模型失败，请检查接口地址和密钥"); }
            finally { endpoint.IsEnabled = loadModels.IsEnabled = key.IsEnabled = clear.IsEnabled = true; }
        };
        var temperature = new NumberBox { Header = L.Tr("回答随机性（温度）"), Value = AppSettings.Instance.TavernTemperature, Minimum = 0, Maximum = 2, SmallChange = 0.1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var maxTokens = new NumberBox { Header = L.Tr("最大输出 Token 数"), Value = AppSettings.Instance.TavernMaxTokens, Minimum = 1, Maximum = 32768, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
        var modelPickerRow = ParkKit.SectionHeading(L.Tr("模型名称"), loadModels);
        model.Header = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(model, L.Tr("模型名称"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(modelList, L.Tr("模型名称"));
        var tuningRow = ParkKit.Fields(temperature, maxTokens);
        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                endpoint,
                new TextBlock { Text = L.Tr("HTTP 仅限本机或可信内网，会明文传输内容，不能使用 API 密钥。"), FontSize = 12, Foreground = colors.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap },
                key, clear, ParkKit.Divider(),
                modelPickerRow, model, modelList, modelStatus, tuningRow,
                new TextBlock { Text = L.Tr("酒馆需要自行配置兼容 OpenAI 的 AI 服务；对话内容会发送到所选服务。"), FontSize = 12, Foreground = colors.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap },
            },
        };
        var dialog = ParkKit.CreateDialog(root, L.Tr("AI 服务设置"),
            new ScrollViewer { MaxHeight = 480, Content = body },
            primary: L.Tr("保存"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            endpoint.Description = model.Description = null;
            var address = ModelEndpoint(endpoint.Text);
            if (!Park.Native.Bindings.ParkFfiMethods.ValidModelEndpoint(address))
            {
                args.Cancel = true;
                endpoint.Description = L.Tr("接口地址无效");
                return;
            }
            if (string.IsNullOrWhiteSpace(model.Text))
            {
                args.Cancel = true;
                model.Description = L.Tr("模型名称");
                return;
            }
            if (address.StartsWith("http:", StringComparison.Ordinal) && clear.IsChecked != true && key.Password.Length > 0)
            {
                args.Cancel = true;
                endpoint.Description = L.Tr("HTTP 服务不能发送 API 密钥");
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var selectedAddress = ModelEndpoint(endpoint.Text);
        var savedKey = clear.IsChecked == true ? "" : key.Password.Length > 0
            ? key.Password : await ReadModelKeyAsync(selectedAddress, ct);
        await SecretVault.SaveSecretAsync("tavern.connection",
            JsonSerializer.Serialize(new { endpoint = selectedAddress, key = savedKey }), ct);
        await SecretVault.SaveSecretAsync("tavern.apiKey", "", ct);
        AppSettings.Instance.TavernApiBase = selectedAddress;
        AppSettings.Instance.TavernModel = model.Text;
        AppSettings.Instance.TavernTemperature = temperature.Value is double t && double.IsFinite(t) ? t : 0.8;
        AppSettings.Instance.TavernMaxTokens = maxTokens.Value is double n && double.IsFinite(n) ? (int)Math.Round(n) : 2048;
    }

    private static async Task<string?> SummaryInputAsync(string memory, Message[] messages, XamlRoot root)
    {
        const int limit = 256 * 1024;
        var remaining = limit - Encoding.UTF8.GetByteCount(memory);
        var count = 0;
        for (var i = messages.Length - 1; i >= 0; i--)
        {
            var bytes = 3 + Encoding.UTF8.GetByteCount(messages[i].Sender) + Encoding.UTF8.GetByteCount(messages[i].Content);
            if (bytes > remaining) break;
            remaining -= bytes;
            count++;
        }
        if (count == 0 && (messages.Length != 0 || remaining < 0 || string.IsNullOrWhiteSpace(memory)))
        {
            await ParkKit.CreateDialog(root, L.Tr("生成会话摘要"),
                new TextBlock
                {
                    Text = L.Tr(messages.Length == 0 && string.IsNullOrWhiteSpace(memory)
                        ? "还没有消息" : "会话记忆和最后一条消息超出 256 KiB，请先缩短内容。"),
                    TextWrapping = TextWrapping.Wrap,
                },
                close: L.Tr("确定")).ShowAsync();
            return null;
        }
        if (count < messages.Length)
        {
            var recent = new NumberBox
            {
                Header = L.Tr("最近消息条数"), Minimum = 1, Maximum = count, Value = count,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            };
            AutomationProperties.SetName(recent, L.Tr("最近消息条数"));
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                Text = L.Tr("摘要输入上限为 256 KiB。请选择要和会话记忆一起发送的最近消息条数。"),
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(recent);
            var dialog = ParkKit.CreateDialog(root, L.Tr("生成会话摘要"), panel,
                primary: L.Tr("生成会话摘要"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
            recent.ValueChanged += (_, _) => dialog.IsPrimaryButtonEnabled =
                recent.Value >= 1 && recent.Value <= count && recent.Value == Math.Truncate(recent.Value);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !dialog.IsPrimaryButtonEnabled) return null;
            count = (int)recent.Value;
        }
        var text = new StringBuilder(memory);
        foreach (var item in messages.TakeLast(count))
            text.Append('\n').Append(item.Sender).Append(": ").Append(item.Content);
        return text.ToString();
    }
}
