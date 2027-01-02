using Microsoft.UI.Xaml;
using Park.App.Controls;
using Park.App.Services;
using Park.App.Shell;
using Park.Core.Models;

namespace Park.App.Views;

internal static class ShortVideoNavigation
{
    // Capture the displayed order only when opening a card. Never page through
    // another site's results using the current site's chapter IDs or filters.
    internal static ShortVideoQueue? Snapshot(WorkItem current, IEnumerable<WorkItem> displayed)
    {
        if (current.MediaKind != "video" ||
            AppHost.Instance.Sources.GetSource(current.Source) is not { Enabled: true } source ||
            source.Manifest.Category is not ("shortvideo" or "aiDrama")) return null;
        var rows = displayed.Where(row => row.Source == current.Source && ShortVideoQueue.Visible(row))
            .DistinctBy(row => row.Uid).ToArray();
        if (!rows.Any(row => row.Uid == current.Uid)) return null;
        return new(rows, 1, null, false, [], ShortVideoQueue.Visible, null, source.Manifest.Category == "aiDrama");
    }

    internal static WorkNavigationCallbacks ForList(FrameworkElement owner, WorkNavigationCallbacks fallback,
        IEnumerable<WorkItem> displayed) => WithQueue(owner, fallback, item => Snapshot(item, displayed));

    internal static WorkNavigationCallbacks WithQueue(FrameworkElement owner, WorkNavigationCallbacks fallback,
        Func<WorkItem, ShortVideoQueue?> create)
    {
        void Open(WorkItem item, bool background)
        {
            if (MainWindow.OwnerOf(owner) is { } window && window.OwnsActivePage(owner) && create(item) is { } queue)
                window.OpenQueuedWork(item, queue, background);
            else fallback.OpenWork(item, background);
        }
        void OpenWindow(WorkItem item)
        {
            if (create(item) is { } queue) new MainWindow(item, queue).Activate();
            else fallback.OpenInNewWindow(item);
        }
        return fallback with { OpenWork = Open, OpenInNewWindow = OpenWindow };
    }
}
