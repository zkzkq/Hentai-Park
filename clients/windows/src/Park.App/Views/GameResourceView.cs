using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Engine.Sources;
using Park.Library;
using Park.Native.Bindings;
using Windows.System;

namespace Park.App.Views;

internal sealed class GameResourceView : Park.App.Controls.WorkspacePage
{
    private readonly WorkItem work;
    private readonly MainWindow window;
    private readonly StackPanel offers = new() { Spacing=12 };
    private readonly StackPanel fields = new() { Spacing=10, Visibility=Visibility.Collapsed };
    private readonly TextBlock feedback = new() { FontFamily=ParkTheme.SansFont, Foreground=ParkTheme.Current.OnSurfaceVariant, TextWrapping=TextWrapping.Wrap, Visibility=Visibility.Collapsed };
    private CancellationTokenSource? lifetime;
    private GameMenu? menu;
    private GameLinks? links;
    private bool resolving;

    internal GameResourceView(WorkItem work,MainWindow window)
    {
        this.work=work;this.window=window;
        feedback.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_, _)=>feedback.Visibility=string.IsNullOrWhiteSpace(feedback.Text)?Visibility.Collapsed:Visibility.Visible);
        var body=new StackPanel { Padding=new Thickness(0,0,0,36), Spacing=16 };
        body.Children.Add(new TextBlock{Text=L.Tr("游戏资源"), FontFamily=ParkTheme.SansFont, FontSize=13, Foreground=ParkTheme.Current.OnSurfaceVariant});
        body.Children.Add(offers);body.Children.Add(fields);body.Children.Add(feedback);
        body.Children.Add(new GameDownloadRows(window,work.Source,work.Id));
        SetScrollingBody(DiscoveryTitles.Remote(ParkKit.SerifHeader(work.Title,26)),null,new ScrollViewer { Content=body }, maxWidth: 960);
        Loaded+=(_,_)=>{lifetime=new CancellationTokenSource();LoadOffers();};
        Unloaded+=(_,_)=>{lifetime?.Cancel();lifetime?.Dispose();lifetime=null;menu?.Dispose();menu=null;ClearFields();};
    }

    private async void LoadOffers()
    {
        if(lifetime is null)return;
        var token=lifetime.Token;
        offers.Children.Clear();feedback.Text="";offers.Children.Add(ParkKit.PageLoading());
        try
        {
            var fresh=await AppHost.Instance.Sources.GameMenuAsync(work.Source,work.Id,token,
                (page, ct)=>SiteReview.ShowAsync(this,window,page,ct));
            if(token.IsCancellationRequested){fresh.Dispose();return;}
            menu?.Dispose();menu=fresh;
            var editions=JsonNode.Parse(menu.Offers.Entries())!.AsArray();
            offers.Children.Clear();
            if(editions.Count==0)offers.Children.Add(ParkKit.EmptyState("\uE7FC",L.Tr("暂无游戏资源")));
            var c = ParkTheme.Current;
            foreach(var row in editions.OfType<JsonObject>())
            {
                var edition=row["id"]!.ToString();
                var title=row["title"]!.ToString();
                var cardBody = new StackPanel { Spacing = 8 };
                cardBody.Children.Add(ParkKit.SerifHeader(title.Length>0?title:edition,18));
                var metadata=new List<string>{row["version"]!.ToString(),row["size"]!.ToString()};
                foreach(var field in new[]{"platforms","languages"})
                    metadata.AddRange(row[field]!.AsArray().Select(n=>n!.ToString()));
                metadata.Add(L.Tr(row["testStatus"]!.ToString() switch{"tested"=>"原站标记已测试","untested"=>"未测试",_=>"未提供测试状态"}));
                var expired=row["expired"]!.GetValue<bool>();
                if(expired)metadata.Add(L.Tr("已失效"));
                cardBody.Children.Add(new TextBlock{Text=string.Join(" · ",metadata.Where(s=>s.Length>0)), FontFamily=ParkTheme.SansFont, FontSize=13, Foreground=c.OnSurfaceVariant, TextWrapping=TextWrapping.Wrap});
                if(row["notes"]?.ToString() is {Length:>0} notes)
                    cardBody.Children.Add(DiscoveryTitles.Remote(new TextBlock{Text=notes, FontFamily=ParkTheme.SansFont, TextWrapping=TextWrapping.Wrap, IsTextSelectionEnabled=true}));
                var channelRow = new Park.App.Controls.FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
                foreach(var channel in row["channels"]!.AsArray().OfType<JsonObject>())
                {
                    var label=channel["label"]!.ToString();
                    var button=ParkKit.TonalButton(label.Length>0?label:channel["id"]!.ToString(), "\uE896");
                    button.IsEnabled=!expired;
                    button.Click+=async (_,_)=>await Resolve(edition,channel,token);
                    channelRow.Children.Add(button);
                }
                if (channelRow.Children.Count > 0) cardBody.Children.Add(channelRow);
                offers.Children.Add(new Border
                {
                    Background = c.Card,
                    BorderBrush = c.OutlineVariant,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16, 14, 16, 14),
                    Child = cardBody,
                });
            }
        }
        catch when(token.IsCancellationRequested){}
        catch
        {
            offers.Children.Clear();feedback.Text=L.Tr("加载失败");
            offers.Children.Add(ParkKit.TonalButton(L.Tr("重试"),"\uE72C",onClick:LoadOffers));
        }
    }

    private void ClearFields()
    {
        fields.Children.Clear();fields.Visibility=Visibility.Collapsed;feedback.Text="";links?.Dispose();links=null;
    }
    private async Task Resolve(string edition,JsonObject channel,CancellationToken token)
    {
        if(resolving || menu is null || token.IsCancellationRequested)return;
        resolving=true;
        var enabledChannels = new List<Button>();
        void CollectButtons(DependencyObject node)
        {
            if (node is Button b && b.IsEnabled) enabledChannels.Add(b);
            for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                CollectButtons(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i));
        }
        CollectButtons(offers);
        foreach(var button in enabledChannels)button.IsEnabled=false;
        try
        {
            var id=channel["id"]!.ToString();
            string? reply=null;
            if(channel["requiresReply"]!.GetValue<bool>())
            {
                reply=channel["replyText"]!.ToString();
                if (!AppSettings.Instance.AllowsGameReply(work.Source))
                {
                    var permission = L.Tr("以后在此站点解锁时直接回复");
                    var remember = new CheckBox
                    {
                        Content = new TextBlock { Text = permission, TextWrapping = TextWrapping.Wrap },
                        MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remember, permission);
                    var content = new StackPanel { Spacing = 10 };
                    content.Children.Add(new TextBlock
                    {
                        Text = L.Tr("{site}要求回复后才显示下载链接。继续会用你的账号在下面的帖子里公开回复。",
                            new Dictionary<string, object?> { ["site"] = AppHost.Instance.Sources.GetSource(work.Source)?.Manifest.Name ?? work.Source }),
                        TextWrapping = TextWrapping.Wrap,
                    });
                    content.Children.Add(new TextBlock { Text = work.Title, FontFamily = ParkTheme.SansFont, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(new TextBlock { Text = reply, FontFamily = ParkTheme.SansFont, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(remember);
                    var dialog = ParkKit.CreateDialog(XamlRoot, L.Tr("回复解锁并获取链接"), content,
                        primary: L.Tr("回复并获取链接"), close: L.Tr("取消"));
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary || token.IsCancellationRequested) return;
                    if (remember.IsChecked == true) AppSettings.Instance.RememberGameReply(work.Source);
                }
            }
            ClearFields();
            var grant=await AppHost.Instance.Sources.ResolveGameAsync(menu,edition,id,reply,token,
                (page, ct)=>SiteReview.ShowAsync(this,window,page,ct));
            if(token.IsCancellationRequested){grant.Dispose();return;}
            links=grant;
            ShowLinks(new GameKey(work.Source,work.Id,edition,id),JsonNode.Parse(grant.Details())!.AsObject());
        }
        catch when(token.IsCancellationRequested){}
        catch{feedback.Text=L.Tr("加载失败");}
        finally{resolving=false;foreach(var button in enabledChannels)button.IsEnabled=true;}
    }
    private void ShowLinks(GameKey key,JsonObject info)
    {
        var c = ParkTheme.Current;
        var card = new StackPanel { Spacing = 10 };
        var footerBar = new Park.App.Controls.FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        Button MakeAction(string name,Func<Task> handler,bool primary=false,string? glyph=null)
        {
            var button=primary ? ParkKit.PrimaryButton(L.Tr(name),glyph) : ParkKit.TonalButton(L.Tr(name),glyph);
            button.Click+=async (_,_)=>{
                try{await handler();}catch{feedback.Text=L.Tr("操作失败，请重试");}
            };
            return button;
        }
        Button MakeOpen(string value,string name)=>MakeAction(name,async ()=>{
            if(!await Launcher.LaunchUriAsync(new Uri(value)))feedback.Text=L.Tr("无法打开链接，请复制后手动打开");
        }, glyph: "\uE8A7");
        var all=new List<string>{work.Title};
        void Field(string label,string text,string copy,Button? extra=null)
        {
            var line=label+": "+text;all.Add(line);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = line,
                FontFamily = ParkTheme.MonoFont,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var rowBtns = new Park.App.Controls.FlowWrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
            rowBtns.Children.Add(MakeAction(copy,()=>{GameDownloadRows.Copy(text);feedback.Text=L.Tr("已复制");return Task.CompletedTask;}, glyph: "\uE8C8"));
            if (extra is not null) rowBtns.Children.Add(extra);
            Grid.SetColumn(rowBtns, 1);
            row.Children.Add(rowBtns);
            card.Children.Add(row);
        }
        if(info["confirmRequired"]?.GetValue<bool>()==true)
        {
            card.Children.Add(new TextBlock{Text=L.Tr("请在站点页面中完成确认后继续"), FontFamily=ParkTheme.SansFont, TextWrapping=TextWrapping.Wrap});
            if(info["original"]?.ToString() is string url) footerBar.Children.Add(MakeOpen(url,"去确认"));
        }
        else
        {
            var urls=info["urls"]!.AsArray();var codes=info["extractionCodes"]!.AsArray();
            var direct=info["direct"]!.GetValue<bool>();
            for(var i=0;i<urls.Count;i++)
            {
                var url=urls[i]!.ToString();all.Add("");
                Field(L.Tr("链接 {number}",new Dictionary<string,object?>{{"number",i+1}}),url,"复制", direct ? null : MakeOpen(url,"打开链接"));
                var code=i<codes.Count && !string.IsNullOrEmpty(codes[i]?.ToString())?codes[i]!.ToString():info["extractionCode"]?.ToString();
                if(!string.IsNullOrEmpty(code))Field(L.Tr("提取码"),code,"复制提取码");
            }
            if(info["archivePassword"]?.ToString() is {Length:>0} password){all.Add("");Field(L.Tr("解压密码"),password,"复制解压密码");}
            if(direct) footerBar.Children.Add(MakeAction("直链下载",()=>{
                if(links is not null)AppHost.Instance.Downloads.QueueGame(key,work.Title,links);
                ClearFields();return Task.CompletedTask;
            }, primary: true, glyph: "\uE896"));
            footerBar.Children.Add(MakeAction("复制全部",()=>{GameDownloadRows.Copy(string.Join(Environment.NewLine,all));feedback.Text=L.Tr("已复制");return Task.CompletedTask;}, glyph: "\uE8C8"));
        }
        footerBar.Children.Add(MakeAction("完成",()=>{ClearFields();return Task.CompletedTask;}));
        card.Children.Add(footerBar);
        fields.Children.Add(new Border
        {
            Background = c.Card,
            BorderBrush = c.OutlineVariant,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 14, 16, 14),
            Child = card,
        });
        fields.Visibility = Visibility.Visible;
        fields.StartBringIntoView();
    }
}
