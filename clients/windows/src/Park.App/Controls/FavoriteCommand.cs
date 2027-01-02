using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Services;
using Park.App.Theme;
using Park.App.Shell;
using Park.Core.Configuration;
using Park.Core.Localization;
using Park.Core.Models;
using System.Text.Json.Nodes;

namespace Park.App.Controls;

internal static class FavoriteCommand
{
    internal static async Task ToggleAsync(FrameworkElement anchor, WorkItem item, WorkNavigationCallbacks navigation, bool? desiredState = null)
    {
        var owner = MainWindow.OwnerOf(anchor);
        var epoch = owner?.NoticeEpoch;
        var library = AppHost.Instance.Library;
        async Task ChangeAsync(bool add, IReadOnlyList<string>? names = null)
        {
            if (owner is not null && (owner.IsGated || owner.NoticeEpoch != epoch)) return;
            var change = await library.ChangeFavoriteWithUndoAsync(item, add, names);
            if (change is not null && owner is not null && owner.NoticeEpoch == epoch)
                owner.OfferFavoriteUndo(change, item.Title);
        }
        var isFavorite = await library.IsFavoriteAsync(item.Source, item.Id);
        if (isFavorite == desiredState) return;
        if (isFavorite)
        {
            await ChangeAsync(false);
            return;
        }
        var match = await library.SimilarFavoriteAsync(item);
        if (anchor.XamlRoot is not { } root) return;
        if (match is not null)
        {
            var source = AppHost.Instance.Sources.GetSource(match.Source)?.Manifest.Name ?? match.Source;
            var choice = await ParkKit.CreateDialog(root, L.Tr("书库中已有相似作品"), $"「{match.Title}」（{source}）",
                primary: L.Tr("仍然收藏"), secondary: L.Tr("打开已有"), close: L.Tr("取消")).ShowAsync();
            if (choice == ContentDialogResult.Secondary)
                navigation.OpenWork(WorkItem.FromJson(match.Source, new JsonObject { ["id"] = match.Id, ["title"] = match.Title }), false);
            if (choice != ContentDialogResult.Primary) return;
        }
        List<string>? names = null;
        if (AppSettings.Instance.AskCategoryOnFavorite)
        {
            var categories = await library.GetCategoriesAsync();
            if (categories.Count > 0)
            {
                var choices = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 360,
                    ItemsSource = categories.Select(c => c.Name).ToList() };
                var choice = await ParkKit.CreateDialog(root, L.Tr("收藏到"), choices,
                    primary: L.Tr("确定"), close: L.Tr("取消"), defaultButton: ContentDialogButton.Primary).ShowAsync();
                if (choice != ContentDialogResult.Primary) return;
                names = choices.SelectedItems.Cast<string>().ToList();
            }
        }
        await ChangeAsync(true, names);
    }
}
