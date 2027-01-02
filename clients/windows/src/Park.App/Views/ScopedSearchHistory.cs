using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Native.Bindings;

namespace Park.App.Views;

internal sealed class ScopedSearchHistory:StackPanel
{
    readonly string[] scope; readonly MainWindow owner;readonly string? category,source;
    readonly bool historyOnly;readonly AppSettings settings=AppSettings.Instance;
    int revision;
    public ScopedSearchHistory(MainWindow window,string? domain,string term,bool remember,string? sourceKey=null)
    {
        owner=window;category=domain;source=sourceKey;scope=sourceKey!=null?["source",sourceKey]:domain is null?["all"]:["domain",domain];
        historyOnly=string.IsNullOrWhiteSpace(term);Spacing=8;
        var initial=settings.BeginPlaybackHistory();
        bool submitted=false;
        Loaded+=(_,_)=>{
            settings.HistoryPrivacyChanged+=PrivacyChanged;
            if(remember&&!submitted&&!historyOnly){
                submitted=true;
                _=Refresh(new KeywordHistoryEdit.Remember(term),initial);
            }else _=Refresh(new KeywordHistoryEdit.Read(),settings.BeginPlaybackHistory());
        };
        Unloaded+=(_,_)=>{settings.HistoryPrivacyChanged-=PrivacyChanged;revision++;Children.Clear();};
    }
    void PrivacyChanged(){
        void Update(){revision++;Children.Clear();if(IsLoaded&&!settings.Incognito)_=Refresh(new KeywordHistoryEdit.Read(),settings.BeginPlaybackHistory());}
        if(DispatcherQueue.HasThreadAccess)Update();else DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High,Update);
    }
    async Task Refresh(KeywordHistoryEdit edit,AppSettings.PlaybackHistoryScope privacy){
        var generation=++revision;
        if(!settings.MaySavePlayback(privacy))return;
        try{
            var words=await AppHost.Instance.Database.KeywordsAsync(scope,edit,privacy);
            if(!IsLoaded||generation!=revision||!settings.MaySavePlayback(privacy))return;
            Children.Clear();
            if(!historyOnly){
                Children.Add(ParkKit.TonalButton(L.Tr("最近搜索"),"\uE81C",onClick:()=>owner.SearchAcrossSources("",category)));
                return;
            }
            if (words.Length == 0) {
                Children.Add(ParkKit.EmptyState("\uE81C", L.Tr("暂无搜索历史"), L.Tr("全局搜索、粘贴链接或输入番号 (Ctrl+K)")));
                return;
            }
            var clear=ParkKit.DangerButton(L.Tr("清空"),async ()=>{
                if (XamlRoot is not { } root) return;
                if (await ParkKit.CreateDialog(root, L.Tr("清空"), L.Tr("最近搜索"), primary: L.Tr("清空"), close: L.Tr("取消")).ShowAsync() == ContentDialogResult.Primary)
                    await Refresh(new KeywordHistoryEdit.Clear(),settings.BeginPlaybackHistory());
            }, "\uE74D");
            clear.HorizontalAlignment = HorizontalAlignment.Left;
            Children.Add(clear);
            var rows = new List<UIElement>(words.Length);
            foreach(var word in words){
                var line=new Grid{ColumnSpacing=12};
                line.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
                line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                var browse=new Button
                {
                    Style = ParkTheme.SharedStyle("ParkCardButtonStyle"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(4, 4, 4, 4),
                    Content = new TextBlock
                    {
                        Text = word,
                        FontFamily = ParkTheme.SansFont,
                        FontSize = 14,
                        Foreground = ParkTheme.Current.OnSurface,
                        TextWrapping = TextWrapping.Wrap,
                    },
                };
                browse.Click += (_, _) => _ = Replay(word);
                line.Children.Add(browse);
                var remove=ParkKit.DangerButton(L.Tr("删除"),()=>_=Refresh(new KeywordHistoryEdit.Remove(word),settings.BeginPlaybackHistory()),"\uE74D");
                remove.VerticalAlignment = VerticalAlignment.Center;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove,L.Tr("删除 {value0}",new Dictionary<string,object?>{{"value0",word}}));
                Grid.SetColumn(remove,1);line.Children.Add(remove);
                rows.Add(line);
            }
            Children.Add(ParkKit.RowGroupCard(null, rows));
        }catch(Exception) {
            if(IsLoaded&&generation==revision&&settings.MaySavePlayback(privacy)){
                Children.Clear();
                if (!historyOnly)
                {
                    owner.ShowToast(L.Tr("保存失败，请重试"), severity: InfoBarSeverity.Error);
                    Children.Add(ParkKit.TonalButton(L.Tr("最近搜索"),"\uE81C",onClick:()=>_=Refresh(edit,settings.BeginPlaybackHistory())));
                }
                else
                {
                    Children.Add(new TextBlock{Text=L.Tr("保存失败，请重试"),FontFamily=ParkTheme.SansFont,Foreground=ParkTheme.Current.Error,TextWrapping=TextWrapping.Wrap});
                    Children.Add(ParkKit.TonalButton(L.Tr("重试"),"\uE72C",onClick:()=>_=Refresh(edit,settings.BeginPlaybackHistory())));
                }
            }
        }
    }
    async Task Replay(string word){
        var permission=settings.BeginPlaybackHistory();
        if(!permission.Enabled)return;
        if(source is null){owner.SearchAcrossSources(word,category,remember:true);return;}
        try{
            await AppHost.Instance.Database.KeywordsAsync(scope,new KeywordHistoryEdit.Remember(word),permission);
            if(IsLoaded&&settings.MaySavePlayback(permission))owner.OpenSource(source,word);
        }catch(Exception){
            if(IsLoaded&&settings.MaySavePlayback(permission))owner.ShowToast(L.Tr("保存失败，请重试"),severity:InfoBarSeverity.Error);
        }
    }
}