using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Park.App.Controls;
using Park.Library;

namespace Park.App.Views;

internal sealed class DownloadList : ListView
{
    internal sealed record Row(FrameworkElement Content, Action Refresh);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly Func<DownloadTaskItem, Row> _build;
    private long _renderedVersion = -1;
    private bool _active;

    public DownloadList(DownloadCoordinator manager, Func<DownloadTaskItem, Row> build, Action<DownloadList> reload)
    {
        _build = build;
        SelectionMode = ListViewSelectionMode.Extended;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ItemTemplate = Park.App.Theme.ParkKit.StretchBorderTemplate;
        ContainerContentChanging += Bind;

        var dispatcher = DispatcherQueue;
        var timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(50);
        timer.IsRepeating = false;
        bool scheduled = false, structural = false;
        void Schedule(string? uid)
        {
            lock (_pending)
            {
                if (uid is null) structural = true;
                else _pending.Add(uid);
                if (scheduled) return;
                scheduled = dispatcher.TryEnqueue(() => { if (_active && IsLoaded) timer.Start(); });
            }
        }
        void Changed() => Schedule(null);
        timer.Tick += (_, _) =>
        {
            bool reset;
            string[] ids;
            lock (_pending)
            {
                reset = structural;
                ids = [.. _pending];
                _pending.Clear();
                structural = scheduled = false;
            }
            if (!_active || !IsLoaded) return;
            if (reset)
            {
                _renderedVersion = manager.Version;
                reload(this);
            }
            else RefreshProgress(ids);
        };
        void Activate()
        {
            if (_active || !IsLoaded) return;
            _active = true;
            manager.TasksChanged += Changed;
            manager.ProgressChanged += Schedule;
            if (_renderedVersion != manager.Version)
            {
                _renderedVersion = manager.Version;
                reload(this);
            }
            else
            {
                foreach (var current in _visible.Values) current.Row.Refresh();
            }
        }
        void Deactivate()
        {
            if (!_active) return;
            _active = false;
            manager.TasksChanged -= Changed;
            manager.ProgressChanged -= Schedule;
            timer.Stop();
            lock (_pending)
            {
                _pending.Clear();
                scheduled = structural = false;
            }
        }
        Loaded += (_, _) => { if (SectionLifecycle.IsActive(this)) Activate(); };
        Unloaded += (_, _) => Deactivate();
        SizeChanged += (_, args) =>
        {
            var inset = args.NewSize.Width < 720 ? 16 : 24;
            if (Math.Abs(inset - _inset) < 0.1) return;
            _inset = inset;
            foreach (var container in _visible.Values)
            {
                if (ItemsPanelRoot is not null && ContainerFromItem(container.Item) is ListViewItem item)
                    item.Padding = new Thickness(inset, 5, inset, 5);
            }
        };
        SectionLifecycle.OnActivated(this, Activate);
        SectionLifecycle.OnDeactivated(this, Deactivate);
    }

    private double _inset = 24;
    private readonly Dictionary<string, (Border Host, Row Row, DownloadTaskItem Item)> _visible = new(StringComparer.Ordinal);

    private void RefreshProgress(string[] ids)
    {
        foreach (var uid in ids)
            if (_visible.TryGetValue(uid, out var current))
                current.Row.Refresh();
    }

    private void Bind(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var box = args.ItemContainer;
        if (box.ContentTemplateRoot is not Border host)
        {
            if (!args.InRecycleQueue && args.Phase == 0) args.RegisterUpdateCallback(Bind);
            return;
        }
        if (host.Tag is string prior && _visible.TryGetValue(prior, out var old) && old.Host == host)
            _visible.Remove(prior);
        host.Child = null;
        host.Tag = null;
        if (args.InRecycleQueue || args.Item is not DownloadTaskItem task) return;
        box.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        box.Padding = new Thickness(_inset, 5, _inset, 5);
        var row = _build(task);
        _visible[task.Uid] = (host, row, task);
        host.Tag = task.Uid;
        host.Child = row.Content;
        row.Refresh();
        args.Handled = true;
    }
}
