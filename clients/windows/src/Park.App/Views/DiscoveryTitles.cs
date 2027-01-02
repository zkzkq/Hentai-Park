using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Park.App.Services;
using Park.App.Theme;
using Park.Core.Localization;

namespace Park.App.Views;

internal sealed class DiscoveryTitles
{
    internal sealed class TitleBinding
    {
        private PageTranslation? _page;
        private readonly TextBlock _title;
        private readonly Button? _button;
        private readonly string _source;
        private readonly string _prefix;
        internal bool Matches(string source, string prefix) => _source == source && _prefix == prefix;
        private readonly bool _machine;
        internal bool Translatable => _machine || _local != null;
        private readonly Microsoft.UI.Xaml.Documents.Run? _run;
        private string? _local;
        private bool _visible;
        private bool _viewportHooked;
        private int _tried = -1;
        private CancellationTokenSource? _pending;

        internal TitleBinding(Button? button, TextBlock title, string source, string? local, bool machine, string prefix = "")
        {
            _button = button;
            _title = title;
            _source = source;
            _prefix = prefix;
            _local = local;
            _machine = machine && source.Any(char.IsLetter) && !Uri.TryCreate(source, UriKind.Absolute, out _);
            _run = title.Inlines.FirstOrDefault() as Microsoft.UI.Xaml.Documents.Run;
            // Adding a Loaded handler can reset IsLoaded on an already realized WinUI element.
            var loaded = _title.IsLoaded;
            _title.Loaded += OnLoaded;
            _title.Unloaded += OnUnloaded;
            if (loaded) OnLoaded(_title, null!);
        }

        internal void Detach()
        {
            _title.Loaded -= OnLoaded;
            _title.Unloaded -= OnUnloaded;
            Reset();
        }

        internal void SetLocal(string? value)
        {
            _local = value;
            Display(_page?.Original == true ? _source : _local ?? _source);
            SyncViewportHook();
            _ = UpdateAsync();
        }

        internal void Refresh()
        {
            SyncViewportHook();
            _ = UpdateAsync();
        }

        private void Display(string text)
        {
            text = _prefix + text;
            if (_run != null)
            {
                if (_run.Text != text) _run.Text = text;
            }
            else
            {
                if (_title.Text == text) return;
                _title.Text = text;
            }
            if (_button != null)
            {
                AutomationProperties.SetName(_button, text);
                ToolTipService.SetToolTip(_button, text);
            }
        }

        // Only register EffectiveViewportChanged when machine translation is active,
        // avoiding hundreds of viewport-tracking registrations on idle cards and tags.
        private void SyncViewportHook()
        {
            var needViewport = _machine && _local == null && _page is { Enabled: true, Active: true };
            if (needViewport && !_viewportHooked)
            {
                _viewportHooked = true;
                // WinUI may wait until the next scroll before delivering the first viewport event.
                _visible = InViewport();
                _title.EffectiveViewportChanged += OnViewportChanged;
                if (_title.ActualWidth == 0 || _title.ActualHeight == 0)
                    _title.SizeChanged += InitialSize;
            }
            else if (!needViewport && _viewportHooked)
            {
                UnhookViewport();
            }
        }

        private bool InViewport()
        {
            if (_title.ActualWidth <= 0 || _title.ActualHeight <= 0 || _title.XamlRoot is not { } root) return false;
            var bounds = _title.TransformToVisual(null).TransformBounds(new(0, 0, _title.ActualWidth, _title.ActualHeight));
            bounds.Intersect(new Windows.Foundation.Rect(0, 0, root.Size.Width, root.Size.Height));
            for (DependencyObject? node = _title; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
                if (node is ScrollViewer scroll)
                    bounds.Intersect(scroll.TransformToVisual(null).TransformBounds(new(0, 0, scroll.ActualWidth, scroll.ActualHeight)));
            }
            return bounds.Width > 0 && bounds.Height > 0;
        }

        private void InitialSize(object sender, SizeChangedEventArgs args)
        {
            if (_title.ActualWidth <= 0 || _title.ActualHeight <= 0) return;
            _title.SizeChanged -= InitialSize;
            _visible = InViewport();
            _ = UpdateAsync();
        }

        private void UnhookViewport()
        {
            if (!_viewportHooked) return;
            _viewportHooked = false;
            _visible = false;
            _title.SizeChanged -= InitialSize;
            _title.EffectiveViewportChanged -= OnViewportChanged;
        }

        private void OnViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
        {
            var rect = args.EffectiveViewport;
            var isVisible = rect.Width > 0 && rect.Height > 0 && rect.Right > 0 && rect.Bottom > 0 &&
                            rect.Left < _title.ActualWidth && rect.Top < _title.ActualHeight;
            if (isVisible == _visible) return;
            _visible = isVisible;
            _ = UpdateAsync();
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            // Picker popups and content dialogs have a separate visual tree.
            _page = PageTranslation.Find(_title) ?? Park.App.Shell.MainWindow.OwnerOf(_title)?.CurrentTranslation;
            _page?.Bindings.Add(this);
            SyncViewportHook();
            _ = UpdateAsync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs args) => Reset();

        private void Reset()
        {
            _page?.Bindings.Remove(this);
            _page = null;
            UnhookViewport();
            _tried = -1;
            _pending?.Cancel();
            _pending = null;
        }

        private async Task UpdateAsync()
        {
            var page = _page;
            if (!_machine || _local != null || page?.Enabled != true)
            {
                _pending?.Cancel();
                _tried = -1;
                Display(_page?.Original == true ? _source : _local ?? _source);
                return;
            }
            if (!page.Active || !_visible)
            {
                _pending?.Cancel();
                _tried = -1;
                return;
            }
            var key = (L.CurrentLocale, _source);
            if (page.Cache.TryGetValue(key, out var cached)) { Display(cached); return; }
            if (_tried == page.Attempt || string.IsNullOrWhiteSpace(_source)) return;
            _tried = page.Attempt;
            _pending?.Cancel();
            using var request = new CancellationTokenSource();
            _pending = request;
            try
            {
                // Avoid sending transient rows while a list scrolls or a media overlay is recycling.
                await Task.Delay(100, request.Token);
                await Slots.WaitAsync(request.Token);
                try
                {
                    if (page.Cache.TryGetValue(key, out cached)) { Display(cached); return; }
                    var translated = await ContentTranslation.TranslateAsync(_source, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (page.Cache.Count >= 512) page.Cache.Clear();
                    page.Cache[key] = translated;
                    Display(translated);
                }
                finally { Slots.Release(); }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception)
            {
                if (!request.IsCancellationRequested) page.ReportFailure();
            }
            finally { if (ReferenceEquals(request, _pending)) _pending = null; }
        }
    }

    private static readonly SemaphoreSlim Slots = new(3);
    private static readonly ConditionalWeakTable<TextBlock, TitleBinding> Attached = new();
    internal static readonly DiscoveryTitles Shared = new();

    internal void Unbind(TextBlock title)
    {
        if (Attached.TryGetValue(title, out var existing)) existing.Detach();
        Attached.Remove(title);
    }

    // Media timers may tick at 30 Hz. Compare against the source, never the rendered translation.
    internal void SetText(TextBlock title, string text, string prefix = "")
    {
        if (Attached.TryGetValue(title, out var binding) && binding.Matches(text, prefix)) return;
        Unbind(title);
        title.Text = prefix + text;
        if (text.Length > 0) BindCore(null, title, text, null, true, prefix);
    }

    internal static TextBlock Remote(TextBlock title)
    {
        Shared.BindText(title);
        return title;
    }

    // Keep the source object in ItemsSource so filtering, selection and navigation use original values.
    internal static void BindList<T>(ListView list, Func<T, string> label)
    {
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not T item) return;
            args.ItemContainer.ContentTemplate = null;
            args.ItemContainer.Content = Remote(new TextBlock
            {
                Text = label(item), TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 8),
            });
            args.Handled = true;
        };
    }

    internal Button Reference(string text, Action open)
    {
        var button = ParkKit.TonalButton(text, onClick: open);
        var title = new TextBlock
        {
            Text = text,
            FontFamily = ParkTheme.SansFont,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = ParkTheme.Current.OnSurface,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
        };
        button.Content = title;
        Bind(button, title);
        return button;
    }

    internal void BindButton(Button button)
    {
        if (button.Content is Panel panel && panel.Children.OfType<TextBlock>().LastOrDefault() is { } label)
            Bind(button, label);
    }

    internal void BindText(TextBlock title) => Bind(null, title);

    internal void Bind(Button? button, TextBlock title) => BindCore(button, title, title.Text, null, true);

    internal Action<string?> BindTag(TextBlock title, string name, string scope, string? local)
    {
        var machine = scope.ToLowerInvariant() is "" or "tag" or "tags" or "genre" or "category" or "categories"
            or "标签" or "female" or "male" or "mixed" or "other" or "language" or "reclass";
        return BindCore(null, title, name, local, machine);
    }

    private Action<string?> BindCore(Button? button, TextBlock title, string source, string? local, bool machine, string prefix = "")
    {
        Unbind(title);
        var binding = new TitleBinding(button, title, source, local, machine, prefix);
        Attached.Add(title, binding);
        return binding.SetLocal;
    }
}
