using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Theme;
using Park.App.Services;
using Park.App.Shell;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using Park.Library;

namespace Park.App.Views;

internal static class AuthorPlaylistViews
{
    private static AppHost Host=>AppHost.Instance;
    private static AuthorPlaylistStore Store=>AuthorPlaylistStore.Instance;
    private static readonly Func<WorkItem,bool> Blocked=x=>Host.CurrentBlockEngine.IsBlocked(x);
    private static string Caption(AuthorPlaylist list,int seconds)=> L.Tr("第 {current} 条 / 共 {total} 条 · {time}",new Dictionary<string,object?> {
        ["current"]=list.Index+1,["total"]=list.Items.Length,["time"]=TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss")});
    private static (WorkspacePage Root,StackPanel Panel,TextBlock Status) Stage(string title)
    {
        var root=new WorkspacePage();
        var p=new StackPanel{Spacing=12,Padding=new Thickness(0,0,0,36)};
        var s=new TextBlock{FontFamily=ParkTheme.SansFont,Foreground=ParkTheme.Current.OnSurfaceVariant,TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed};
        s.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_, _)=>s.Visibility=string.IsNullOrWhiteSpace(s.Text)?Visibility.Collapsed:Visibility.Visible);
        p.Children.Add(s);
        root.SetScrollingBody(ParkKit.SerifHeader(title,26),null,new ScrollViewer{Content=p},maxWidth:960);
        return(root,p,s);
    }
    public static void ShowMenu(MainWindow window, Grid detail, Button anchor, StackPanel panel, TextBlock status,
        string source, string url, string author)
    {
        if (!window.OwnsActivePage(anchor)) return;
        var menu = new MenuFlyout();
        var play = new MenuFlyoutItem { Text = L.Tr("播放全部"), Icon = new SymbolIcon(Symbol.Play) };
        var browse = new MenuFlyoutItem { Text = L.Tr("在线浏览"), Icon = new FontIcon { Glyph = "\uE774" } };
        menu.Items.Add(play);
        menu.Items.Add(browse);
        browse.Click += (_, _) =>
        {
            if (window.OwnsActivePage(anchor)) window.OpenSource(source, link: url, returnView: detail);
        };
        play.Click += async (_, _) =>
        {
            if (!window.OwnsActivePage(anchor) || !anchor.IsEnabled) return;
            using var current = new CancellationTokenSource();
            var ct = current.Token;
            var scope = AppSettings.Instance.BeginPlaybackHistory();
            void Leave(object sender, RoutedEventArgs args) => current.Cancel();
            var cancel = ParkKit.TonalButton(L.Tr("取消"), onClick: current.Cancel);
            var progress = new FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 4 };
            progress.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
            progress.Children.Add(cancel);
            anchor.Unloaded += Leave;
            anchor.IsEnabled = false;
            panel.Children.Add(progress);
            try
            {
                var old = (await Store.LoadAsync(ct)).FirstOrDefault(x => x.Source == source && x.Url == url);
                var list = (await AuthorPlaylistStore.CollectAsync(source, url, author, old?.Current, (page, cursor, token) =>
                    Host.Sources.SearchLinkAsync(source, url, page, cursor, token,
                        (u, t) => SiteReview.ShowAsync(detail, window, u, t)), ct)).Visible(Blocked);
                if (ct.IsCancellationRequested || !window.OwnsActivePage(anchor)) return;
                if (list == null)
                {
                    status.Text = L.Tr("没有视频");
                    status.Visibility = Visibility.Visible;
                    return;
                }
                await Store.SaveAsync(list, scope, false, ct);
                if (!ct.IsCancellationRequested && window.OwnsActivePage(anchor))
                    window.NavigatePrimary(() => Queue(window, list, scope), true, detail);
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch
            {
                status.Text = L.Tr("站点加载失败，请重试");
                status.Visibility = Visibility.Visible;
            }
            finally
            {
                anchor.Unloaded -= Leave;
                anchor.IsEnabled = true;
                panel.Children.Remove(progress);
            }
        };
        menu.ShowAt(anchor);
    }
    public static FrameworkElement Shelf(MainWindow w)
    {
        var(root,p,status)=Stage(L.Tr("播放列表"));var rows=new StackPanel{Spacing=8};p.Children.Add(rows);
        CancellationTokenSource? pending=null;root.Unloaded+=(_,_)=>pending?.Cancel();
        root.Loaded+=async(_,_)=>{
            pending?.Cancel();using var current=new CancellationTokenSource();pending=current;var ct=current.Token;
            try{
                rows.Children.Clear();status.Text="";
                var listRows = new List<UIElement>();
                foreach(var row in await Store.LoadAsync(ct)){
                    var list=row.Visible(Blocked);if(list==null)continue;
                    var history=await Host.Library.GetWorkHistoryAsync(WorkItem.FromJson(list.Source,list.Items[list.Index],"video"),ct);
                    ct.ThrowIfCancellationRequested();
                    var rowBtn=new Button
                    {
                        Style=ParkTheme.SharedStyle("ParkCardButtonStyle"),
                        HorizontalAlignment=HorizontalAlignment.Stretch,
                        HorizontalContentAlignment=HorizontalAlignment.Left,
                        Padding=new Thickness(4,4,4,4),
                        Content=new StackPanel
                        {
                            Spacing=2,
                            Children=
                            {
                                new TextBlock{Text=list.Author,FontFamily=ParkTheme.SansFont,FontSize=15,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,Foreground=ParkTheme.Current.OnSurface,TextWrapping=TextWrapping.Wrap},
                                new TextBlock{Text=Caption(list,history?.Position??0),FontFamily=ParkTheme.SansFont,FontSize=12.5,Foreground=ParkTheme.Current.OnSurfaceVariant,TextWrapping=TextWrapping.Wrap},
                            }
                        }
                    };
                    rowBtn.Click+=(_,_)=>w.NavigatePrimary(()=>Queue(w,list,AppSettings.Instance.BeginPlaybackHistory()),true,root);
                    listRows.Add(rowBtn);
                }
                if(listRows.Count>0) rows.Children.Add(ParkKit.RowGroupCard(null,listRows));
                else rows.Children.Add(ParkKit.EmptyState("\uE768",L.Tr("没有播放列表")));
            }catch(Exception) when(ct.IsCancellationRequested){}catch{status.Text=L.Tr("加载失败");}
            finally{if(ReferenceEquals(pending,current))pending=null;}
        };
        return root;
    }
    private static FrameworkElement Queue(MainWindow w,AuthorPlaylist list,AppSettings.PlaybackHistoryScope scope)
    {
        var root=new ReaderSurface();
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        var top=new StackPanel{Spacing=6,Padding=new Thickness(12,8,12,4)};
        var nav=new FlowWrapPanel{HorizontalSpacing=8,VerticalSpacing=6};
        var authorLabel=new TextBlock
        {
            Text=list.Author,
            FontFamily=ParkTheme.SansFont,
            FontSize=14,
            FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground=ParkTheme.Current.OnSurface,
            VerticalAlignment=VerticalAlignment.Center,
            MaxLines=1,
            TextTrimming=TextTrimming.CharacterEllipsis,
        };
        var prev=ParkKit.CompactIconButton("\uE76B",L.Tr("上一条"));
        var next=ParkKit.CompactIconButton("\uE76C",L.Tr("下一条"));
        var pick=new ComboBox{MinWidth=180,MaxWidth=400,ItemTemplate=TranslatedChoice.Template,VerticalAlignment=VerticalAlignment.Center};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pick,list.Author);
        var retry=ParkKit.TonalButton(L.Tr("重试"),"\uE72C");retry.Visibility=Visibility.Collapsed;
        var status=new TextBlock{FontFamily=ParkTheme.SansFont,Foreground=ParkTheme.Current.OnSurfaceVariant,TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed};
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_, _)=>status.Visibility=string.IsNullOrWhiteSpace(status.Text)?Visibility.Collapsed:Visibility.Visible);
        var frame=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        var reviewHost=new Grid();
        var navHost=new ContentControl{Content=nav,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        nav.Children.Add(authorLabel);nav.Children.Add(prev);nav.Children.Add(pick);nav.Children.Add(next);nav.Children.Add(retry);
        top.Children.Add(navHost);top.Children.Add(status);top.Children.Add(reviewHost);
        Grid.SetRow(frame,1);root.Children.Add(top);root.Children.Add(frame);
        root.BindEmbeddedChrome(w, top);
        WorkItem[] items=[];bool rebinding=false;int wanted=-1;
        CancellationTokenSource? pending=null;
        void Rebind(int i){
            rebinding=true;
            try{pick.SelectedIndex=i;}finally{rebinding=false;}
            prev.IsEnabled=i>0;next.IsEnabled=i>=0&&i+1<items.Length;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(prev,i>0?items[i-1].Title:"‹");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(next,i+1<items.Length&&i>=0?items[i+1].Title:"›");
        }
        async Task Select(int i){
            if(i<0||i>=items.Length||pending!=null||!root.IsLoaded)return;
            var item=items[i];wanted=i;
            using var current=new CancellationTokenSource();pending=current;var ct=current.Token;
            navHost.IsEnabled=false;frame.Content=null;status.Text="";retry.Visibility=Visibility.Collapsed;Rebind(i);
            try{
                if(Host.CurrentBlockEngine.IsBlocked(item))throw new InvalidDataException();
                var detail=await Host.Sources.FetchDetailAsync(item.Source,item.Id,item,ct,(u, t)=>SiteReview.ShowAsync(reviewHost,w,u,t));
                if(detail.Item.Id!=item.Id||Host.CurrentBlockEngine.IsBlocked(detail))throw new InvalidDataException();
                var history=await Host.Library.GetWorkHistoryAsync(item,ct);
                var chapters=await Host.Library.GetChapterProgressAsync(item.Source,item.Id,ct);
                var target=PlaybackResolver.Resolve(detail,history,chapters);
                var updated=list with {Current=item.Id};
                await Store.SaveAsync(updated,scope,true,ct);ct.ThrowIfCancellationRequested();
                list=updated;
                void ReplaceEpisode(FrameworkElement reader){if(root.IsLoaded&&wanted==i)w.ReplaceEmbeddedPlayer(frame,reader);}
                ReplaceEpisode(MediaPlayerView.CreateMediaPlayerView(detail,target.ChapterId,target.ChapterTitle,target.PositionSeconds,w,queueScope:scope,replaceEpisode:ReplaceEpisode));
            }catch(Exception)when(ct.IsCancellationRequested){}catch{status.Text=L.Tr("站点加载失败，请重试");retry.Visibility=Visibility.Visible;}
            finally{if(ReferenceEquals(current,pending)){pending=null;navHost.IsEnabled=true;}}
        }
        prev.Click+=async(_,_)=>await Select(wanted-1);next.Click+=async(_,_)=>await Select(wanted+1);
        retry.Click+=async(_,_)=>await Select(wanted);
        pick.SelectionChanged+=async(_,_)=>{if(!rebinding&&pick.SelectedIndex!=wanted)await Select(pick.SelectedIndex);};
        root.Unloaded+=(_,_)=>{pending?.Cancel();pending=null;frame.Content=null;};
        root.Loaded+=async(_,_)=>{
            var visible=list.Visible(Blocked);
            if(visible==null){status.Text=L.Tr("没有视频");navHost.IsEnabled=false;return;}
            items=visible.Items.Select(x=>WorkItem.FromJson(list.Source,x,"video")).ToArray();
            rebinding=true;try{pick.ItemsSource=items;}finally{rebinding=false;}
            await Select(visible.Index);
        };
        return root;
    }
}
