using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Sources;

namespace Park.App.Views;

internal static class PluginSettings
{
    internal static MenuFlyoutItem MenuItem(FrameworkElement anchor, InstalledSourceRecord source)
    {
        var item = new MenuFlyoutItem { Text = L.Tr("站点设置") };
        item.Click += async (_, _) => await ShowAsync(anchor, source);
        return item;
    }

    internal static async Task ShowAsync(FrameworkElement anchor, InstalledSourceRecord source)
    {
        if (anchor.XamlRoot is not { } root) return;
        var manager = AppHost.Instance.Sources;
        var fingerprint = source.ScriptSha256;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ParkTheme.Current.Error, Visibility = Visibility.Collapsed };
        error.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            error.Visibility = string.IsNullOrEmpty(error.Text) ? Visibility.Collapsed : Visibility.Visible);
        var fields = ParkKit.Form(root);
        var dialog = ParkKit.CreateDialog(root, source.Manifest.Name + " · " + L.Tr("站点设置"),
            new ScrollViewer { MaxHeight = 460, Content = fields }, close: L.Tr("取消"));
        var changes = new JsonObject();
        using var canceled = new CancellationTokenSource();
        dialog.Closed += (_, _) => canceled.Cancel();
        dialog.Opened += async (_, _) =>
        {
            var loading = new ProgressRing { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) };
            fields.Children.Add(loading);
            try
            {
                var manifest = await manager.ReadPluginManifestAsync(source, canceled.Token);
                canceled.Token.ThrowIfCancellationRequested();
                var current = manager.PluginSettings(source.Key);
                if (current["siteEndpointOrder"] == null &&
                    manifest.RawManifest["network"]?["legacySetting"]?.ToString() is string legacy &&
                    current[legacy]?.ToString() is string host &&
                    manifest.RawManifest["network"]?["endpoints"] is JsonArray origins)
                    current["siteEndpointOrder"] = origins.OfType<JsonObject>()
                        .FirstOrDefault(e=>e["origin"]?.ToString()=="https://"+host)?["key"]?.ToString();
                Action<string>? review = null;
                if (manifest.RawManifest["network"]?["endpoints"] is JsonArray { Count: > 1 } entries)
                    review = EndpointOrder(fields, entries, current["siteEndpointOrder"]?.ToString() ?? "", changes);
                if (source.Enabled) AddChecks(fields, [source], canceled.Token, review);
                foreach (var option in manifest.Settings.Where(o => o.Key.Length > 0 && (o.Key != "siteEndpointOrder" || review == null) && !o.Key.StartsWith("__", StringComparison.Ordinal)))
                    AddField(fields, manifest, option, current[option.Key], changes);
                if (fields.Children.Count == 1) fields.Children.Add(new TextBlock { Text = L.Tr("没有结果") });
                else
                {
                    dialog.PrimaryButtonText = L.Tr("保存");
                    dialog.DefaultButton = ContentDialogButton.Primary;
                }
            }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
            catch { error.Text = L.Tr("操作失败，请重试"); }
            finally { fields.Children.Remove(loading); fields.Children.Add(error); }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                if (changes.Count > 0)
                {
                    await manager.SavePluginSettingsAsync(source, fingerprint, changes);
                    DiscoveryFeed.InvalidateSource(source.Key);
                }
            }
            catch { args.Cancel = true; error.Text = L.Tr("保存失败，请重试"); }
            finally { dialog.IsPrimaryButtonEnabled = true; deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }

    internal static async Task DiagnoseAsync(XamlRoot root, IReadOnlyList<InstalledSourceRecord> sources)
    {
        var panel = ParkKit.Form(root);
        var dialog = ParkKit.CreateDialog(root, L.Tr("站点诊断") + " · " + sources.Count,
            new ScrollViewer { MaxHeight = 510, Content = panel }, close: L.Tr("关闭"));
        using var closed = new CancellationTokenSource();
        dialog.Closed += (_, _) => closed.Cancel();
        AddChecks(panel, sources, closed.Token, autoStart: true);
        await dialog.ShowAsync();
    }

    private static readonly Dictionary<string, string> DiagnosticLabels = new()
    {
        ["feed"] = "首页", ["ranking"] = "排行榜", ["search"] = "搜索",
        ["filters"] = "筛选", ["page2"] = "第二页", ["detail"] = "详情",
        ["cover"] = "封面", ["comments"] = "评论", ["comic"] = "漫画",
        ["novel"] = "小说", ["article"] = "图文", ["media"] = "媒体",
        ["game"] = "游戏", ["offers"] = "游戏资源", ["card"] = "角色卡",
        ["magnets"] = "磁链", ["subscription"] = "订阅", ["reverse"] = "图片反搜",
        ["speed"] = "响应测速", ["entry"] = "当前首选域名", ["OK"] = "检查通过",
        ["SKIPPED"] = "未执行", ["RESOLVED"] = "仅解析地址", ["UPLOAD_REQUIRED"] = "需要手动上传",
        ["account"] = "站点账号",
        ["NO_CREDENTIALS"] = "未配置登录凭证，已跳过检查",
        ["INVALID_CREDENTIALS"] = "登录凭证无效或已过期，请重新登录",
        ["AUTH_UNVERIFIED"] = "无法确认登录状态，请先登录后重试",
        ["LOGIN_REQUIRED"] = "需要登录",
        ["NO_SAMPLE"] = "无可用样本", ["ERROR"] = "连通性检查失败", ["CONFIG"] = "站点配置无效",
    };

    private static string DiagnosticText(string key) =>
        DiagnosticLabels.TryGetValue(key, out var label) ? L.Tr(label) : key;

    private static void AddChecks(StackPanel panel, IReadOnlyList<InstalledSourceRecord> sources, CancellationToken closed, Action<string>? review = null, bool autoStart = false)
    {
        var box = new StackPanel { Spacing = 10 };
        panel.Children.Add(box);
        if (!autoStart)
        {
            box.Margin = new Thickness(0, 6, 0, 6);
            box.Children.Add(new TextBlock { Text=L.Tr("站点诊断"),
                Style=(Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        }
        box.Children.Add(new TextBlock {
            Text = L.Tr("检查所有域名的响应时间和页面连通性"),
            Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap
        });
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        box.Children.Add(progress);
        var actions = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
        var button = ParkKit.PrimaryButton(L.Tr("开始检查"), "\uEC4A");
        button.IsEnabled = sources.Count > 0;
        actions.Children.Add(button);
        var retry = ParkKit.TonalButton(L.Tr("复查失败站点"), "\uE72C");
        retry.Visibility = Visibility.Collapsed;
        actions.Children.Add(retry);
        box.Children.Add(actions);
        var results = new StackPanel { Spacing = 10 };
        box.Children.Add(results);
        box.Children.Add(new TextBlock {
            Text = L.Tr("仅解析地址不代表已播放。检查不会自动上传图片。"),
            FontSize = 12, Foreground = ParkTheme.Current.OnSurfaceVariant, TextWrapping = TextWrapping.Wrap
        });
        CancellationTokenSource? running = null;
        var failed = new List<InstalledSourceRecord>();
        button.Click += async (_,_) => await Run(sources);
        retry.Click += async (_,_) => await Run(failed.ToArray());
        if (autoStart) box.Loaded += Begin;
        void Begin(object sender, RoutedEventArgs args)
        {
            box.Loaded -= Begin;
            _ = Run(sources);
        }

        async Task Run(IReadOnlyList<InstalledSourceRecord> targets)
        {
            if (running != null) { running.Cancel(); return; }
            if (targets.Count == 0 || closed.IsCancellationRequested) return;
            failed.Clear();
            retry.Visibility = Visibility.Collapsed;
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            progress.Value = 0;
            progress.Maximum = targets.Count;
            ParkKit.SetButtonGlyph(button, "\uE711");
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(closed);
            running = cancel;
            var options = new { all = true, speed = true, pages = true, full = true };
            results.Children.Clear();
            try
            {
                var i = 0;
                foreach (var record in targets)
                {
                    if (cancel.IsCancellationRequested) break;
                    ParkKit.SetTonalButtonLabel(button, $"{L.Tr("取消")} · {++i}/{targets.Count}");
                    var details = new StackPanel { Spacing = 8 };
                    var note = L.Tr("检查通过");
                    Button? sort = null;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(3));
                    try
                    {
                        var reply = await AppHost.Instance.Sources.DiagnoseAsync(record.Key, options, timeout.Token);
                        if (cancel.IsCancellationRequested) break;
                        static bool Passed(JsonObject route) =>
                            route["steps"] is JsonArray steps && steps.Any(s=>s?["code"]?.ToString()=="OK")
                            && steps.All(s=>s?["code"]?.ToString() is "OK" or "SKIPPED" or "RESOLVED");
                        var routes = reply.OfType<JsonObject>().ToArray();
                        if (routes.Length == 0 || routes.Any(route=>!Passed(route) &&
                            (route["steps"] as JsonArray)?.FirstOrDefault()?["code"]?.ToString() != "NO_CREDENTIALS")) failed.Add(record);
                        if (review != null && routes.Length > 1 && routes.Any(Passed) && !cancel.IsCancellationRequested)
                        {
                            var order = string.Join(",", routes.OrderByDescending(Passed)
                                .ThenBy(r => (r["steps"] as JsonArray)?.FirstOrDefault()?["ms"]?.GetValue<long>() ?? long.MaxValue)
                                .Select(r => r["key"]?.ToString()));
                            sort = ParkKit.TonalButton(L.Tr("按结果排序"), "\uE8CB");
                            sort.Click += (_,_) => review(order);
                        }
                        var steps = routes.SelectMany(r => (r["steps"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()).ToArray();
                        var auth = steps.FirstOrDefault(step => step["name"]?.ToString()=="account" || step["code"]?.ToString()=="INVALID_CREDENTIALS");
                        if (auth != null) note = DiagnosticText(auth["code"]!.ToString());
                        else if (failed.Contains(record)) note = L.Tr(steps.Any(step=>step["code"]?.ToString()=="OK") ? "部分可用" : "连通性检查失败");
                        if (steps.Any(step=>step["name"]?.ToString()!="account"))
                        {
                            foreach (var route in routes)
                            {
                                details.Children.Add(new TextBlock { Text = route["origin"]?.ToString().Replace("https://","") ?? "",
                                    TextWrapping = TextWrapping.Wrap, Foreground = ParkTheme.Current.Primary });
                                if (route["steps"] is JsonArray list)
                                    foreach (var step in list.OfType<JsonObject>())
                                    {
                                        var time = step["ms"] is {} ms ? $" · {ms} ms" : "";
                                        var text = DiagnosticText(step["code"]?.ToString() ?? "") + time;
                                        details.Children.Add(Pair(DiagnosticText(step["name"]?.ToString() ?? ""),
                                            new TextBlock { Text=text, TextWrapping=TextWrapping.Wrap, MaxWidth=190, Foreground=ParkTheme.Current.OnSurfaceVariant }));
                                    }
                            }
                            if (sort != null) details.Children.Add(sort);
                        }
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
                    catch { failed.Add(record); note = L.Tr("操作失败，请重试"); }
                    if (cancel.IsCancellationRequested) break;
                    progress.IsIndeterminate = false;
                    progress.Value = i;
                    var title = new StackPanel { Spacing = 4 };
                    title.Children.Add(new TextBlock { Text = record.Manifest.Name, TextWrapping=TextWrapping.Wrap,
                        Style=(Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
                    title.Children.Add(new TextBlock { Text = note, TextWrapping=TextWrapping.Wrap, Foreground=ParkTheme.Current.OnSurfaceVariant });
                    if (details.Children.Count == 0) results.Children.Add(title);
                    else results.Children.Add(new Expander { Header=title, Content=details, IsExpanded=targets.Count==1,
                        HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch });
                }
            }
            finally
            {
                running = null;
                if (!closed.IsCancellationRequested)
                {
                    progress.Visibility = Visibility.Collapsed;
                    if (cancel.IsCancellationRequested)
                        results.Children.Add(new TextBlock { Text=L.Tr("已取消") });
                    if (failed.Count > 0 && failed.Count < sources.Count) retry.Visibility = Visibility.Visible;
                    ParkKit.SetButtonGlyph(button, "\uEC4A");
                    ParkKit.SetTonalButtonLabel(button, L.Tr("重新检查"));
                }
            }
        }
    }

    private static Grid Pair(string label, FrameworkElement action)
    {
        var row = new Grid { ColumnSpacing=8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        row.Children.Add(new TextBlock { Text=label, TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Center });
        Grid.SetColumn(action,1);
        row.Children.Add(action);
        return row;
    }

    private static Action<string> EndpointOrder(StackPanel panel, JsonArray endpoints, string value, JsonObject changes)
    {
        var choices = endpoints.OfType<JsonObject>().ToDictionary(e=>e["key"]!.ToString(),e=>e["origin"]!.ToString().Replace("https://",""));
        var keys = value.Split(',').Concat(choices.Keys).Where(choices.ContainsKey).Distinct().ToList();
        var reset = ParkKit.TonalButton(L.Tr("恢复默认"));
        panel.Children.Add(Pair(L.Tr("访问域名"),reset));
        var list = new StackPanel { Spacing = 6 };
        panel.Children.Add(list);
        void Render()
        {
            list.Children.Clear();
            foreach (var key in keys)
            {
                var i = keys.IndexOf(key);
                var row = new StackPanel { Spacing = 4, Orientation = Orientation.Horizontal };
                void Move(string text, string glyph, int to)
                {
                    var move = ParkKit.CompactIconButton(glyph, L.Tr(text) + " " + choices[key], () => {
                        keys.RemoveAt(i);
                        keys.Insert(to,key);
                        changes["siteEndpointOrder"] = string.Join(",",keys);
                        Render();
                    });
                    move.IsEnabled = to>=0 && to<keys.Count;
                    row.Children.Add(move);
                }
                Move("上移","\uE70E",i-1);
                Move("下移","\uE70D",i+1);
                list.Children.Add(Pair($"{i+1}    {choices[key]}",row));
            }
        }
        Render();
        reset.Click += (_,_) => { keys=choices.Keys.ToList(); changes["siteEndpointOrder"]=""; Render(); };
        return order =>
        {
            keys = order.Split(',').Concat(choices.Keys).Where(choices.ContainsKey).Distinct().ToList();
            changes["siteEndpointOrder"] = string.Join(",", keys);
            Render();
        };
    }

    private static void AddField(StackPanel panel, SourceManifest manifest, FilterOptionDef option, JsonNode? current, JsonObject changes)
    {
        string Translate(string key) => L.TranslatePlugin(manifest.I18n, key);
        var key = option.Key;
        var label = Translate(option.Label);
        var definition = (manifest.RawManifest["settings"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(o => o["key"]?.ToString() == key);
        var stored = current ?? definition?["default"];
        var value = stored?.ToString() ?? option.DefaultValue;
        var choices = ((definition?["values"] ?? definition?["options"]) as JsonArray)?.OfType<JsonObject>()
            .Where(o => o["value"] is JsonValue).ToArray() ?? [];
        switch (option.Type == "text" && definition?["secret"]?.GetValue<bool>() == true ? "password" : option.Type)
        {
            case "switch":
                var toggle = new ToggleSwitch { IsOn = bool.TryParse(value, out var enabled) && enabled, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
                if (key == "managedAccount" && manifest.RawManifest["account"]?["managedAccount"]?.GetValue<bool>() == true)
                    toggle.IsEnabled = false;
                toggle.Toggled += (_, _) => changes[key] = toggle.IsOn;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, label);
                panel.Children.Add(Pair(label, toggle));
                break;
            case "select":
                var choose = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var choice in choices)
                    choose.Items.Add(new ComboBoxItem { Content = Translate(choice["label"]?.ToString() ?? ""), Tag = choice["value"] });
                choose.SelectedItem = choose.Items.OfType<ComboBoxItem>().FirstOrDefault(c => JsonNode.DeepEquals((JsonNode)c.Tag, stored));
                choose.SelectionChanged += (_, _) => { if (choose.SelectedItem is ComboBoxItem item) changes[key] = ((JsonNode)item.Tag).DeepClone(); };
                panel.Children.Add(choose);
                break;
            case "multi":
                panel.Children.Add(new TextBlock { Text = label });
                var selected = stored is JsonArray array ? (JsonArray)array.DeepClone() : new JsonArray();
                foreach (var choice in choices)
                {
                    var item = choice["value"]!;
                    var check = new CheckBox { Content = Translate(choice["label"]?.ToString() ?? ""), IsChecked = selected.Any(v => JsonNode.DeepEquals(v, item)), MinWidth = 0 };
                    check.Click += (_, _) =>
                    {
                        var existing = selected.FirstOrDefault(v => JsonNode.DeepEquals(v, item));
                        if (check.IsChecked == true && existing is null) selected.Add(item.DeepClone());
                        if (check.IsChecked != true && existing is not null) selected.Remove(existing);
                        changes[key] = selected.DeepClone();
                    };
                    panel.Children.Add(check);
                }
                break;
            case "number":
                var number = new NumberBox { Header = label, SmallChange = option.Step > 0 ? option.Step : 1,
                    Minimum = option.Minimum ?? double.MinValue, Maximum = option.Maximum ?? double.MaxValue,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
                if (double.TryParse(value, CultureInfo.InvariantCulture, out var n)) number.Value = n;
                number.ValueChanged += (_, args) => { if (double.IsFinite(args.NewValue)) changes[key] = args.NewValue; };
                panel.Children.Add(number);
                break;
            case "text":
                var text = new TextBox { Header = label, Text = value };
                text.TextChanged += (_, _) => changes[key] = text.Text;
                panel.Children.Add(text);
                break;
            case "password":
                var secret = new PasswordBox { Header = label, Password = value };
                secret.PasswordChanged += (_, _) => changes[key] = secret.Password;
                panel.Children.Add(secret);
                break;
        }
    }
}
