using Park.App.Services;
using Park.Core.Models;

namespace Park.App.Views;

// Keep the source query and cursor independent of the directory's subsequent navigation.
internal sealed class ShortVideoQueue(
    IEnumerable<WorkItem> items, int page, string? cursor, bool hasMore,
    IEnumerable<string> previousCursors, Func<WorkItem, bool> visible,
    Func<int, string?, CancellationToken, Task<WorkPage>>? load, bool drama = false)
{
    private readonly HashSet<string> cursors = new(previousCursors, StringComparer.Ordinal);
    private readonly HashSet<string> seen = new(items.Select(item => item.Uid), StringComparer.Ordinal);
    internal List<WorkItem> Items { get; } = items.ToList();
    internal bool AutoPlay { get; set; }
    internal bool HasMore => hasMore;
    internal bool IsDrama => drama;

    internal static bool Visible(WorkItem item) =>
        item.MediaKind == "video" && !AppHost.Instance.CurrentBlockEngine.IsBlocked(item);

    internal static WorkDetail Detail(WorkItem item) =>
        new(item, "", "", [], null, item.RawJson["singleChapterId"]?.ToString() ?? "_", [], [], [], []);

    // Each translated search term has its own page counter and cursor namespace.
    // Rotate active terms so a long first result set cannot starve the others.
    internal static ShortVideoQueue FromSearch(IEnumerable<WorkItem> rows,
        IEnumerable<(string Word, WorkPage Page)> pages, bool drama,
        Func<string, int, string?, CancellationToken, Task<WorkPage>> search)
    {
        var pending = new Queue<(string Word, int Page, string? Cursor, HashSet<string> Seen)>();
        foreach (var (word, first) in pages)
        {
            if (!first.HasNext) continue;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(first.Cursor)) visited.Add(first.Cursor);
            pending.Enqueue((word, 1, first.Cursor, visited));
        }
        async Task<WorkPage> Load(int number, string? cursor, CancellationToken ct)
        {
            var term = pending.Peek();
            var result = await search(term.Word, term.Page + 1, term.Cursor, ct);
            ct.ThrowIfCancellationRequested();
            pending.Dequeue();
            if (result.HasNext && (string.IsNullOrEmpty(result.Cursor) || term.Seen.Add(result.Cursor)))
                pending.Enqueue((term.Word, term.Page + 1, result.Cursor, term.Seen));
            return result with { Cursor = null, HasNext = pending.Count > 0 };
        }
        return new(rows.Where(Visible).ToArray(), 1, null, pending.Count > 0, [], Visible, Load, drama);
    }

    internal async Task<WorkDetail?> AtAsync(int index, CancellationToken token, int direction = 0)
    {
        if (Items.Count == 0) return null;
        // A direct list click targets exactly one row. Stepping may skip rows
        // hidden after opening the queue, including blocks only found in details.
        var lastPage = page + 4;
        while (index >= 0)
        {
            token.ThrowIfCancellationRequested();
            if (index >= Items.Count) await ExtendAsync(index, lastPage, token);
            if (index >= Items.Count) return null;
            var item = Items[index];
            if (visible(item) && (direction == 0 || !AppHost.Instance.CurrentBlockEngine.IsBlocked(item)))
            {
                if (!drama) return Detail(item);
                var detail = await AppHost.Instance.Sources.FetchDetailAsync(item.Source, item.Id, item, token);
                token.ThrowIfCancellationRequested();
                if (detail.Item.Uid == item.Uid && detail.EffectiveChapters.Count > 0 &&
                    visible(item) && !AppHost.Instance.CurrentBlockEngine.IsBlocked(detail)) return detail;
            }
            if (direction == 0) return null;
            index += Math.Sign(direction);
        }
        return null;
    }

    private async Task ExtendAsync(int index, int lastPage, CancellationToken token)
    {
        // Bound empty or entirely filtered pages per gesture. Manual retry can continue.
        while (index == Items.Count && hasMore && load != null && page < lastPage)
        {
            var result = await load(page + 1, cursor, token);
            token.ThrowIfCancellationRequested();
            page++;
            cursor = result.Cursor;
            hasMore = result.HasNext && (string.IsNullOrEmpty(cursor) || cursors.Add(cursor));
            foreach (var row in result.Sections.SelectMany(section => section.Items).Concat(result.Items))
                if (row.Source == Items[0].Source && row.MediaKind == "video" && seen.Add(row.Uid) && visible(row))
                    Items.Add(row);
        }
    }
}
