using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.App.Theme;
using Park.Core.Localization;
using Park.Core.Models;

namespace Park.App.Views;

internal static class DetailTagSearch
{
    public static Button Chip(string label, int? count = null, Action? click = null)
    {
        var text = new TextBlock
        {
            FontFamily = ParkTheme.SansFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label });
        if (count.HasValue)
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "  " + count.Value.ToString("N0"),
                Foreground = ParkTheme.Current.OnSurfaceVariant, FontSize = 11 });
        var button = new Button
        {
            Style = ParkTheme.SharedStyle("ParkChipButtonStyle"),
            Content = text,
        };
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    public static FlowWrapPanel AddGroup(TagGroupsPanel list, string title)
    {
        var label = new TextBlock
        {
            Text = title,
            FontFamily = ParkTheme.SansFont,
            FontSize = 12.5,
            Foreground = ParkTheme.Current.OnSurfaceVariant,
            Margin = new Thickness(0, 4, 8, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        var tags = new FlowWrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4 };
        return list.AddGroup(label, tags);
    }

    public static TagGroupsPanel Groups() => new() { RowSpacing = 4 };

    public static Button? Create(WorkDetail detail,Action<string,string,System.Text.Json.Nodes.JsonObject?> search,IReadOnlyDictionary<(string,string),string> labels, Func<string, string> translate)
    {
        TagSearchSelection Selection()=>new(detail.TagGroups,detail.Item.RawJson);
        if(!Selection().Available)return null;
        var button=ParkKit.TonalButton(L.Tr("多选标签"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,L.Tr("多选标签"));
        button.Click+=async (_,_)=>{
            if(!button.IsEnabled)return;
            button.IsEnabled=false;
            try {
                var model=Selection();
                var dialog = ParkKit.CreateDialog(button.XamlRoot, L.Tr("多选标签"), new StackPanel(),
                    primary: L.Tr("搜索"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                dialog.IsPrimaryButtonEnabled = false;
                var list = Groups();
                var choices = new List<(Button Box, string Term)>();
                bool closed=false;
                var colors = ParkTheme.Current;
                void Refresh(){
                    foreach (var choice in choices)
                    {
                        var active = model.IsSelected(choice.Term);
                        choice.Box.IsEnabled = model.CanToggle(choice.Term);
                        choice.Box.Background = active ? colors.SecondaryContainer : colors.ContainerHighest;
                        choice.Box.BorderBrush = active ? colors.Primary : colors.OutlineVariant;
                        choice.Box.BorderThickness = new Thickness(1);
                        if (choice.Box.Content is TextBlock tb)
                        {
                            tb.Foreground = active ? colors.OnSecondaryContainer : colors.OnSurface;
                        }
                    }
                    dialog.IsPrimaryButtonEnabled=model.Count>=2;
                    dialog.PrimaryButtonText=L.Tr("搜索（{count}）",new Dictionary<string,object?>{{"count",model.Count}});
                }
                foreach (var group in detail.TagGroups)
                {
                    FlowWrapPanel? wrap = null;
                    foreach (var tag in group.Tags)
                    {
                        if (tag.SearchTerm is not {Length: >0} term) continue;
                        wrap ??= AddGroup(list, translate(group.Label));
                        var local = labels.GetValueOrDefault((group.Namespace, tag.Name));
                        var box = Chip(local ?? tag.Name, click: () => { if (!closed && model.Toggle(term)) Refresh(); });
                        wrap.Children.Add(box);
                        DiscoveryTitles.Shared.BindTag((TextBlock)box.Content, tag.Name, group.Namespace, local);
                        choices.Add((box, term));
                    }
                }
                Refresh();dialog.Content=new ScrollViewer{Content=list,MaxHeight=420};
                void Unload(object sender,RoutedEventArgs e){closed=true;dialog.Hide();}
                button.Unloaded+=Unload;
                ContentDialogResult result;
                try {result=await dialog.ShowAsync();} finally{button.Unloaded-=Unload;}
                if(!closed&&button.IsLoaded&&model.Result(result==ContentDialogResult.Primary) is {} query)
                    search(detail.Item.Source,query.Keyword,query.Filters);
            }catch(System.Runtime.InteropServices.COMException) when(!button.IsLoaded){ }
            finally{button.IsEnabled=true;}
        };
        return button;
    }
}
