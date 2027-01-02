using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Park.App.Services;
using Park.Core;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Runtime;
using Park.Native.Bindings;
using Windows.ApplicationModel.DataTransfer;

namespace Park.App.Views;

internal static class DetailTagMenu
{
    // Null means no usable pack. An installed pack may match none of the current tags.
    public static Task<Dictionary<(string, string), string>?> ReadLabelsAsync(WorkDetail work, CancellationToken ct = default) =>
        ReadLabelsAsync(work.Item.Source, work.TagGroups.SelectMany(group => group.Tags
            .Select(tag => new DictionaryTerm(tag.Name, group.Namespace))), ct);

    internal static async Task<Dictionary<(string, string), string>> ReadChoicesAsync(string source,
        IEnumerable<(string Key, string Label)> choices, CancellationToken ct) =>
        await ReadLabelsAsync(source, choices.Where(row => row.Key is "genre" or "category" or "categories" or "tag" or "tags")
            .Select(row => new DictionaryTerm(row.Label, row.Key)), ct).ConfigureAwait(false) ?? [];

    internal static async Task<Dictionary<(string, string), string>?> ReadLabelsAsync(string source,
        IEnumerable<DictionaryTerm> input, CancellationToken ct)
    {
        var result = new Dictionary<(string, string), string>();
        var terms = input.Distinct().ToArray();
        if (terms.Length == 0) return result;
        var locale = L.CurrentLocale;
        try
        {
            var bytes = await AppHost.Instance.Database.DictionaryAsync(source, locale, ct).ConfigureAwait(false);
            if (bytes == null) return null;
            await Task.Run(() =>
            {
                using var pack = new SearchDictionary(bytes, source, locale);
                ct.ThrowIfCancellationRequested();
                var translated = pack.Translations(terms);
                for (int i = 0; i < terms.Length; i++)
                    if (translated[i] is { } text) result[(terms[i].Namespace, terms[i].Name)] = text;
            }, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PreferenceException) { return null; }
        return result;
    }

    private sealed class TagMenuState
    {
        public required TextBlock Status;
        public required string Source;
        public required TagEntry Tag;
        public required string Scope;
        public string? Dictionary;
        public bool Subscriptions;
        public ReviewSitePage? Review;
        public MenuFlyout? Menu;
        public CancellationTokenSource? Current;
        public bool Hooked;
    }

    private static readonly ConditionalWeakTable<Button, TagMenuState> MenuStates = new();

    public static void Attach(Button button, TextBlock status, string source, TagEntry tag, string scope,
        string? dictionary, bool subscriptions, ReviewSitePage? review = null)
    {
        if (MenuStates.TryGetValue(button, out var existing))
        {
            existing.Status = status;
            existing.Source = source;
            existing.Tag = tag;
            existing.Scope = scope;
            existing.Dictionary = dictionary;
            existing.Subscriptions = subscriptions;
            existing.Review = review;
            existing.Menu = null;
            return;
        }

        var state = new TagMenuState
        {
            Status = status,
            Source = source,
            Tag = tag,
            Scope = scope,
            Dictionary = dictionary,
            Subscriptions = subscriptions,
            Review = review,
            Hooked = true,
        };
        MenuStates.Add(button, state);
        button.Unloaded += (_, _) => state.Current?.Cancel();
        button.ContextRequested += (_, args) =>
        {
            state.Menu ??= BuildMenu(button, state);
            args.Handled = true;
            var options = new FlyoutShowOptions();
            if (args.TryGetPosition(button, out var pt)) options.Position = pt;
            state.Menu.ShowAt(button, options);
        };
    }

    private static MenuFlyout BuildMenu(Button button, TagMenuState state)
    {
        var menu = new MenuFlyout();
        void Message(string text)
        {
            state.Status.Text = text;
            state.Status.Visibility = Visibility.Visible;
        }
        void Action(string label, Func<CancellationToken, Task> run)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) =>
            {
                if (state.Current != null) return;
                using var request = new CancellationTokenSource();
                state.Current = request;
                try { await run(request.Token); }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (Exception) { if (!request.IsCancellationRequested) Message(L.Tr("操作失败，请重试")); }
                finally { state.Current = null; }
            };
            menu.Items.Add(item);
        }
        Action(L.Tr("复制"), _ =>
        {
            Copy(state.Tag.Name);
            Message(Label("已复制「{label}」", state.Tag.Name));
            return Task.CompletedTask;
        });
        Action(L.Tr("翻译"), ct => TranslateAsync(button, state.Tag.Name, state.Dictionary, ct));
        if (state.Subscriptions) Action(L.Tr("订阅此标签更新"), async ct =>
        {
            var input = JsonSerializer.Serialize(new { keyword = state.Tag.Keyword, filters = state.Tag.Filters ?? new JsonObject() });
            var app = AppHost.Instance;
            var review = state.Review;
            Func<string, string, string, CancellationToken, Task<string>> normalize = review is null
                ? (key, dimension, value, token) => app.Sources.NormalizeSubscriptionAsync(key, dimension, value, token)
                : (key, dimension, value, token) => app.Sources.NormalizeSubscriptionAsync(key, dimension, value, token, review);
            var (id, added) = await Park.Library.DetailSubscriptions.SaveAsync(app.Database, state.Source, "filter", input, state.Tag.Name, normalize, ct);
            ct.ThrowIfCancellationRequested();
            Message(added ? L.Tr("已添加更新订阅") : L.Tr("该订阅目标已存在"));
            if (!added) return;
            if (!AppSettings.Instance.Incognito && !await app.Subscriptions.CheckAsync(id, state.Source, true, ct))
                Message(L.Tr("已添加更新订阅") + " · " + L.Tr("检查失败：{code}", new Dictionary<string, object?> { ["code"] = "CHECK" }));
        });
        void Block(string key, string rule) => Action(Label(key, rule), async _ =>
        {
            await AppSettings.Instance.AddBlockedTagAsync(rule);
            Message(Label("已屏蔽「{label}」，列表中将隐藏带有该标签的作品", rule));
        });
        Block("屏蔽「{label}」", state.Tag.Name);
        if (state.Scope.Length > 0) Block("仅屏蔽「{label}」", state.Scope + ":" + state.Tag.Name);
        return menu;
    }

    private static string Label(string template,string value) =>
        L.Tr(template,new Dictionary<string,object?> {["label"]=value});

    private static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private static async Task TranslateAsync(FrameworkElement owner, string original, string? dictionary, CancellationToken ct)
    {
        var body = new StackPanel { Spacing=8 };
        body.Children.Add(new TextBlock { Text=original, IsTextSelectionEnabled=true, TextWrapping=TextWrapping.Wrap });
        var result = new TextBlock { IsTextSelectionEnabled=true, TextWrapping=TextWrapping.Wrap };
        if (dictionary != null) body.Children.Add(new TextBlock { Text=L.Tr("词库译文") });
        body.Children.Add(result);
        var retry = Park.App.Theme.ParkKit.TonalButton(L.Tr("重试"), "\uE72C");
        retry.Visibility = Visibility.Collapsed;
        body.Children.Add(retry);
        var dialog = Park.App.Theme.ParkKit.CreateDialog(owner.XamlRoot, L.Tr("划词翻译"), body,
            primary: L.Tr("复制译文"), close: L.Tr("关闭"));
        dialog.IsPrimaryButtonEnabled = false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Load()
        {
            retry.Visibility=Visibility.Collapsed;
            result.Text=L.Tr("正在翻译");
            try
            {
                var text=dictionary ?? await ContentTranslation.TranslateAsync(original, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                result.Text=text;
                dialog.IsPrimaryButtonEnabled=true;
            }
            catch (Exception) { if (!lifetime.IsCancellationRequested) {result.Text=L.Tr("翻译失败，请重试");retry.Visibility=Visibility.Visible;} }
        }
        retry.Click += async (_,_) => await Load();
        bool open = false;
        dialog.Opened += async (_,_) =>
        {
            open = true;
            if (ct.IsCancellationRequested) dialog.Hide();
            else await Load();
        };
        dialog.Closed += (_,_) => open = false;
        dialog.PrimaryButtonClick += (_,args) => {args.Cancel=true;Copy(result.Text);};
        void Dismiss(object sender, RoutedEventArgs args) { if (open) dialog.Hide(); }
        owner.Unloaded += Dismiss;
        try { await dialog.ShowAsync(); }
        finally { owner.Unloaded -= Dismiss; lifetime.Cancel(); }
    }
}
