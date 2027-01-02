using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Park.App.Views;
internal sealed class LocalBackupCatalog:StackPanel
{
    readonly MainWindow owner;
    readonly TextBlock message=new(){TextWrapping=TextWrapping.Wrap,FontSize=12.5,Foreground=ParkTheme.Current.OnSurfaceVariant,Visibility=Visibility.Collapsed};
    readonly StackPanel rows=new(){Spacing=5};
    readonly ComboBox files=new(){Header=L.Tr("本机备份"),DisplayMemberPath=nameof(LocalBackup.Name),MinWidth=200,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly Park.App.Controls.FlowWrapPanel buttons = new() { HorizontalSpacing=8, VerticalSpacing=8 };
    readonly Button refresh = ParkKit.TonalButton(L.Tr("刷新"), "\uE72C");
    readonly TextBlock empty = new() { Text = L.Tr("尚无本机备份。请创建备份或选择备份文件。"),
        TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = ParkTheme.Current.OnSurfaceVariant, Visibility = Visibility.Collapsed };
    int revision;bool busy;

    void Sync()
    {
        refresh.IsEnabled = !busy;
        files.IsEnabled = !busy && files.Items.Count > 0;
        foreach (var control in buttons.Children.OfType<Button>())
        {
            control.IsEnabled = !busy && files.SelectedItem is LocalBackup;
            control.Visibility = files.Items.Count != 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        files.Visibility = files.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    public LocalBackupCatalog(MainWindow window){
        owner=window;Spacing=10;Children.Add(empty);Children.Add(files);
        message.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            message.Visibility = string.IsNullOrEmpty(message.Text) ? Visibility.Collapsed : Visibility.Visible);
        var path=AppPaths.BackupsDir;
        var copy=ParkKit.TonalButton(L.Tr("复制"), "\uE8C8", onClick:()=>{var data=new DataPackage();data.SetText(path);Clipboard.SetContent(data);});
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copy,L.Tr("复制")+" · "+L.Tr("备份目录"));
        var openFolder = ParkKit.TonalButton(L.Tr("打开文件夹"), "\uE838", onClick: () =>
        {
            Directory.CreateDirectory(path);
            _ = Launcher.LaunchFolderPathAsync(path);
        });
        var loc = new StackPanel { Spacing = 6 };
        loc.Children.Add(new TextBlock { Text = L.Tr("备份目录"), FontSize = 12.5, Foreground = ParkTheme.Current.OnSurfaceVariant });
        loc.Children.Add(new TextBlock { Text = path, FontFamily = ParkTheme.MonoFont, FontSize = 12, Foreground = ParkTheme.Current.OnSurface, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        loc.Children.Add(new Park.App.Controls.FlowWrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6, Children = { copy, openFolder, refresh } });
        Children.Add(loc);
        files.SelectionChanged += (_,_) => Sync();
        refresh.Click += async (_, _) => await Refresh();
        buttons.Children.Add(ParkKit.PrimaryButton(L.Tr("从此备份恢复"), "\uE777", onClick:()=>_=Act("restore")));
        buttons.Children.Add(ParkKit.TonalButton(L.Tr("分享"), "\uE72D", onClick:()=>_=Act("share")));
        buttons.Children.Add(ParkKit.DangerButton(L.Tr("删除"), () => _ = Act("delete"), "\uE74D"));
        Sync();
        rows.Children.Add(buttons);Children.Add(rows);Children.Add(message);
        Loaded+=(_,_)=>_=Refresh();Unloaded+=(_,_)=>revision++;
    }
    public async Task Refresh(){
        message.Text = "";
        var rev=++revision;var id=(files.SelectedItem as LocalBackup)?.Name;
        try{
            var entries=await Task.Run(()=>LocalBackups.List(AppPaths.BackupsDir));
            if(!IsLoaded||revision!=rev)return;
            empty.Visibility = entries.Any() ? Visibility.Collapsed : Visibility.Visible;
            files.ItemsSource=entries;files.SelectedItem=entries.FirstOrDefault(f=>f.Name==id)??entries.FirstOrDefault();
            Sync();
        }catch(Exception){if(IsLoaded&&revision==rev)message.Text=L.Tr("加载失败");}
    }
    async Task Act(string kind){
        if(busy||files.SelectedItem is not LocalBackup entry)return;
        busy=true;Sync();
        try{
            if(kind=="share"){await owner.ShareFileAsync(LocalBackups.PathFor(AppPaths.BackupsDir,entry));return;}
            if(kind=="restore"){
                var restore = await ConfirmRestore(XamlRoot,entry.Name);
                if (!restore.Accepted) return;
                await MainWindow.RestoreBackupAsync(LocalBackups.PathFor(AppPaths.BackupsDir,entry), restore.Password);
            }else{
                var dialog = ParkKit.CreateDialog(XamlRoot, L.Tr("删除备份？"),
                    new TextBlock { Text = entry.Name, TextWrapping = TextWrapping.Wrap },
                    primary: L.Tr("删除"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
                if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
                await Task.Run(()=>LocalBackups.Delete(AppPaths.BackupsDir,entry));message.Text="";
            }
            await Refresh();
            if (kind == "restore" && message.Text.Length == 0) message.Text = L.Tr("恢复完成");
        }catch(Park.Native.Bindings.StorageException.InvalidBackup){message.Text=L.Tr("密码或本机密钥不匹配，或备份文件无效。");}
        catch(Exception){message.Text=L.Tr("操作失败，请重试");}
        finally{busy=false;Sync();}
    }
    // 本机列表和外部文件共用恢复确认，取消时不提交密码，自动备份和旧明文格式不传密码。
    internal static async Task<(bool Accepted, string? Password)> ConfirmRestore(XamlRoot root,string name){
        var password = new PasswordBox { Header = L.Tr("备份密码（本机或未加密备份留空）") };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = name + "\n" + L.Tr("备份会与当前数据合并：收藏与进度保留合并规则，设置会被覆盖；如果包含登录与确认状态，也会替换对应站点的当前会话。") });
        content.Children.Add(password);
        var prompt = ParkKit.CreateDialog(root, L.Tr("恢复备份？"), content,
            primary: L.Tr("从此备份恢复"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Close);
        try {
            var accepted = await prompt.ShowAsync() == ContentDialogResult.Primary;
            return (accepted, accepted && password.Password.Length > 0 ? password.Password : null);
        }
        finally { password.Password = ""; }
    }
}