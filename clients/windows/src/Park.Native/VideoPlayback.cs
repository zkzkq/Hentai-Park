using System.Security.Cryptography.X509Certificates;
using Park.Native.Bindings;

namespace Park.Native;

/// <summary>播放器持有此对象直到离页。撤销会同时取消上游请求并注销回环地址。</summary>
public sealed class VideoPlayback : IDisposable
{
    // Keep the current route until MediaPlayer confirms the replacement opened.
    public sealed class Route(PlaybackSession session, int choice = -1, uint index = 0) : IDisposable
    {
        private PlaybackSession? active = session;
        public Uri Address { get; } = new(session.LocalUrl());
        public int Choice { get; } = choice;
        public uint Index { get; } = index;

        public void Dispose()
        {
            var old = Interlocked.Exchange(ref active, null);
            if (old == null) return;
            try { old.Revoke(); }
            finally { old.Dispose(); }
        }
    }

    private Route? current;
    private readonly VideoLines? lines;
    private readonly HostLiveGrant? liveGrant;
    private volatile bool captureCreated;
    public HostVideoLine[] Choices { get; }
    public Route Current => current ?? throw new ObjectDisposedException(nameof(VideoPlayback));
    public Uri Address => Current.Address;
    public bool HasUnusedCaptureGrant => liveGrant != null && !captureCreated;
    public bool OffersRecording => liveGrant != null;

    private VideoPlayback(PlaybackSession session)
    {
        current = new Route(session);
        Choices = [];
    }

    private VideoPlayback(VideoLines? lines, HostLiveGrant? live, Request request, CancellationToken cancellation)
    {
        this.lines = lines;
        liveGrant = live;
        Choices = lines?.HostOptions() ?? live!.HostOptions();
        current = OpenRoute(Candidates(null), request, cancellation);
    }

    public static Task<VideoPlayback> OpenAsync(ChapterKey key, bool live, string manifest, string entries,
        string cacheDirectory, SystemProxyResolver proxy, bool siteDnsFallback, SourceBrowser browser,
        CancellationToken cancellation) => Task.Run(() =>
    {
        using var request = new Request();
        using var registration = cancellation.Register(request.Cancel);
        cancellation.ThrowIfCancellationRequested();
        VideoLines? lines = null;
        HostLiveGrant? grant = null;
        try
        {
            var roots = WindowsTrust.Roots();
            if (live)
                grant = ParkFfiMethods.HostLiveLines(key, manifest, entries, cacheDirectory, proxy, roots, siteDnsFallback, browser, request);
            else
                lines = ParkFfiMethods.HostEpisodeLines(key, manifest, entries, cacheDirectory, proxy, roots, siteDnsFallback, browser, request);
            return new VideoPlayback(lines, grant, request, cancellation);
        }
        catch
        {
            lines?.Dispose();
            grant?.Dispose();
            throw;
        }
    }, cancellation);

    // On initial open try the preferred group first. Manual changes stay within
    // the selected group so an unavailable choice cannot silently change quality.
    private IEnumerable<(int Choice, uint Index)> Candidates(int? selection)
    {
        IEnumerable<int> order = selection is int selected ? [selected] :
            Enumerable.Range(0, Choices.Length).OrderByDescending(i => Choices[i].Preferred);
        foreach (var choice in order)
            foreach (var index in Choices[choice].Indices)
                yield return (choice, index);
    }

    private Route OpenRoute(IEnumerable<(int Choice, uint Index)> candidates, Request request, CancellationToken cancellation)
    {
        SourceFailure? failure = null;
        foreach (var (choice, index) in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                var session = lines?.Play(checked((int)index), request) ?? liveGrant!.Play(checked((int)index), request);
                var route = new Route(session, choice, index);
                if (!cancellation.IsCancellationRequested) return route;
                route.Dispose();
                throw new OperationCanceledException(cancellation);
            }
            catch (SourceFailure error) when (error is SourceFailure.Unavailable or SourceFailure.Network
                or SourceFailure.Connection or SourceFailure.ReceiveTimeout or SourceFailure.Unsupported or SourceFailure.AccessDenied)
            {
                failure ??= error;
            }
        }
        throw failure ?? new SourceFailure.Unsupported();
    }

    public Task<Route> PrepareAsync(int choice, CancellationToken cancellation) =>
        PrepareAsync(Candidates(choice), cancellation);

    public Task<Route>? NextAfterFailure(Route failed, bool manual, CancellationToken cancellation)
    {
        var remaining = Candidates(manual ? failed.Choice : null)
            .SkipWhile(candidate => candidate.Index != failed.Index).Skip(1).ToArray();
        return remaining.Length == 0 ? null : PrepareAsync(remaining, cancellation);
    }

    private Task<Route> PrepareAsync(IEnumerable<(int Choice, uint Index)> candidates, CancellationToken cancellation) =>
        Task.Run(() =>
        {
            using var request = new Request();
            using var registration = cancellation.Register(request.Cancel);
            return OpenRoute(candidates, request, cancellation);
        }, cancellation);

    // The player dispatcher serializes commits and transfer to background audio.
    public Route Commit(Route replacement)
    {
        var previous = Current;
        current = replacement;
        return previous;
    }

    public Task<HostLiveRecording> CreateCaptureAsync(string databaseFile, string title, string defaultDownloadDirectory,
        CancellationToken ct) => Task.Run(() =>
    {
        using var request = new Request();
        using var registration = ct.Register(request.Cancel);
        ct.ThrowIfCancellationRequested();
        using var store = ProgressStore.OpenWindowsDatabase(databaseFile);
        var result = liveGrant!.CreateHostRecording(store, Current.Index, title, defaultDownloadDirectory, request);
        captureCreated = true;
        return result;
    }, ct);

    public static Task<VideoPlayback> OpenOfflineAsync(string databaseFile, ChapterKey key, CancellationToken cancellation) =>
        OpenSessionAsync(request =>
        {
            using var store = ProgressStore.OpenWindowsDatabase(databaseFile);
            return store.OfflineVideo(key, request);
        }, cancellation);

    public static Task<VideoPlayback> OpenBundleAsync(string databaseFile, ChapterKey parent, string id, CancellationToken cancellation) =>
        OpenSessionAsync(request =>
        {
            using var store = ProgressStore.OpenWindowsDatabase(databaseFile);
            return store.OfflineBundleMedia(parent, id, request);
        }, cancellation);

    public static Task<VideoPlayback> OpenRecordingAsync(string databaseFile,string id,uint volume,CancellationToken cancellation)=>
        OpenSessionAsync(request=>{using var store=ProgressStore.OpenWindowsDatabase(databaseFile);return store.PlayRecordingVolume(id,volume,request);},cancellation);

    private static Task<VideoPlayback> OpenSessionAsync(Func<Request, PlaybackSession> open, CancellationToken cancellation) => Task.Run(() =>
    {
        using var request = new Request();
        using var registration = cancellation.Register(request.Cancel);
        cancellation.ThrowIfCancellationRequested();
        var session = open(request);
        if (!cancellation.IsCancellationRequested) return new VideoPlayback(session);
        session.Revoke();
        session.Dispose();
        throw new OperationCanceledException(cancellation);
    }, cancellation);

    public void Dispose()
    {
        lines?.Dispose();
        liveGrant?.Dispose();
        Interlocked.Exchange(ref current, null)?.Dispose();
    }
}

public static class WindowsTrust
{
    public static byte[][] Roots()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var roots = store.Certificates;
        try { return roots.Select(cert => cert.RawData).ToArray(); }
        finally { foreach (var cert in roots) cert.Dispose(); }
    }
}
