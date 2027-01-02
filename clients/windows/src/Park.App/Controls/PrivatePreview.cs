using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Park.Core.Configuration;
using Park.Core.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Park.App.Controls;

internal sealed class PrivatePreviewSlot
{
    private readonly Image _target;
    private readonly UIElement? _placeholder;
    private Func<bool, CancellationToken, Task<byte[]>>? _fetch;
    private bool _forced;
    private BitmapBounds? _crop;
    private Action<bool>? _failed;
    private int _decodePixelWidth;
    private bool _subscribed;
    private bool? _loadedBlurred;
    private CancellationTokenSource? _pending;
    private int _generation;

    public PrivatePreviewSlot(Image target, UIElement? placeholder = null)
    {
        _target = target;
        _placeholder = placeholder;
        _target.Loaded += OnLoaded;
        _target.Unloaded += OnUnloaded;
    }

    public void Bind(
        Func<bool, CancellationToken, Task<byte[]>>? fetch,
        bool forced = false,
        BitmapBounds? crop = null,
        Action<bool>? failed = null,
        int decodePixelWidth = 0)
    {
        _generation++;
        _pending?.Cancel();
        _pending = null;
        _fetch = fetch;
        _forced = forced;
        _crop = crop;
        _failed = failed;
        _decodePixelWidth = decodePixelWidth;
        ClearVisual();
        if (_fetch is null)
        {
            UnsubscribePrivacy();
            return;
        }
        if (_target.IsLoaded)
        {
            SubscribePrivacy();
            _ = LoadAsync(false);
        }
    }

    public void Clear()
    {
        _generation++;
        _pending?.Cancel();
        _pending = null;
        _fetch = null;
        _failed = null;
        UnsubscribePrivacy();
        ClearVisual();
    }

    public void Refresh()
    {
        if (_target.IsLoaded && _fetch is not null) _ = LoadAsync(true);
    }

    private void ClearVisual()
    {
        _loadedBlurred = null;
        _target.Source = null;
        if (_placeholder is not null) _placeholder.Visibility = Visibility.Visible;
    }

    private void SubscribePrivacy()
    {
        if (_subscribed) return;
        _subscribed = true;
        AppSettings.Instance.CoverPrivacyChanged += OnPrivacyChanged;
    }

    private void UnsubscribePrivacy()
    {
        if (!_subscribed) return;
        _subscribed = false;
        AppSettings.Instance.CoverPrivacyChanged -= OnPrivacyChanged;
    }

    private void OnPrivacyChanged()
    {
        if (_forced || _fetch is null) return;
        _generation++;
        _pending?.Cancel();
        _pending = null;
        void Run()
        {
            if (!_subscribed || _fetch is null) return;
            var wantBlur = AppSettings.Instance.BlurCovers;
            if (_loadedBlurred != wantBlur || _target.Source is null)
            {
                ClearVisual();
                _ = LoadAsync(false);
            }
        }
        if (_target.DispatcherQueue.HasThreadAccess) Run();
        else _target.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, Run);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_fetch is null) return;
        SubscribePrivacy();
        var wantBlur = _forced || AppSettings.Instance.BlurCovers;
        // Preserve already-decoded cover across retained page / cached section re-attach
        // unless privacy blur state changed while unloaded.
        if (_target.Source is not null && _loadedBlurred == wantBlur) return;
        ClearVisual();
        _ = LoadAsync(false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribePrivacy();
        _pending?.Cancel();
        _pending = null;
    }

    private async Task LoadAsync(bool refresh)
    {
        var fetch = _fetch;
        if (fetch is null || !_target.IsLoaded) return;
        var gen = ++_generation;
        _pending?.Cancel();
        using var own = new CancellationTokenSource();
        _pending = own;
        var ct = own.Token;
        var blurred = _forced || AppSettings.Instance.BlurCovers;
        var crop = _crop;
        var decodeWidth = _decodePixelWidth;
        _failed?.Invoke(false);
        try
        {
            await PrivatePreview.LoadGate.WaitAsync(ct);
            ImageSource bitmap;
            try
            {
                ct.ThrowIfCancellationRequested();
                var bytes = await fetch(refresh, ct);
                ct.ThrowIfCancellationRequested();
                bitmap = await PrivatePreview.Decode(bytes, blurred, crop, ct, decodeWidth);
            }
            finally { PrivatePreview.LoadGate.Release(); }

            ct.ThrowIfCancellationRequested();
            if (gen != _generation || !_target.IsLoaded) return;
            if ((_forced || AppSettings.Instance.BlurCovers) != blurred)
            {
                ClearVisual();
                _ = LoadAsync(false);
                return;
            }
            _loadedBlurred = blurred;
            _target.Source = bitmap;
            if (_placeholder is not null) _placeholder.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch
        {
            if (gen == _generation && _target.IsLoaded) _failed?.Invoke(true);
        }
        finally
        {
            if (ReferenceEquals(_pending, own)) _pending = null;
        }
    }
}

/// <summary>仅用于封面和缩略预览，不改变正文、导出或缓存的文件。</summary>
internal static class PrivatePreview
{
    internal static readonly SemaphoreSlim LoadGate = new(6, 6);

    public static Action<bool> Bind(Image target,Func<bool,CancellationToken,Task<byte[]>> fetch,bool forced=false,
        UIElement? placeholder=null,BitmapBounds? crop=null,Action<bool>? failed=null,int decodePixelWidth=0)
    {
        var slot = new PrivatePreviewSlot(target, placeholder);
        slot.Bind(fetch, forced, crop, failed, decodePixelWidth);
        return refresh => { if (refresh) slot.Refresh(); else if (target.IsLoaded) slot.Bind(fetch, forced, crop, failed, decodePixelWidth); };
    }

    internal static async Task<ImageSource> Decode(byte[] bytes,bool blur,BitmapBounds? crop,CancellationToken ct,int decodePixelWidth=0){
        using var stream=new InMemoryRandomAccessStream();await stream.WriteAsync(bytes.AsBuffer());stream.Seek(0);
        ct.ThrowIfCancellationRequested();
        if(!blur&&crop==null){
            var original=new BitmapImage();
            if(decodePixelWidth>0){original.DecodePixelType=DecodePixelType.Logical;original.DecodePixelWidth=decodePixelWidth;}
            await original.SetSourceAsync(stream);
            return original;
        }
        using var output=await DecodePixelsAsync(stream,blur,crop,ct);
        var source=new SoftwareBitmapSource();await source.SetBitmapAsync(output);return source;
    }

    internal static async Task<SoftwareBitmap> DecodePixelsAsync(IRandomAccessStream stream,bool blur,BitmapBounds? crop,CancellationToken ct){
        var decoder=await BitmapDecoder.CreateAsync(stream);ct.ThrowIfCancellationRequested();
        var transform=new BitmapTransform();
        if(crop is {} box){
            if(box.Width==0||box.Height==0||(ulong)box.X+box.Width>decoder.PixelWidth||(ulong)box.Y+box.Height>decoder.PixelHeight||
                (ulong)box.Width*box.Height>4_194_304)throw new InvalidDataException();
            transform.Bounds=box;
        }else if(blur){
            var (w,h)=CoverPrivacy.Size(checked((int)decoder.PixelWidth),checked((int)decoder.PixelHeight));
            transform.ScaledWidth=(uint)w;transform.ScaledHeight=(uint)h;transform.InterpolationMode=BitmapInterpolationMode.Fant;
        }
        var image=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,transform,
            crop==null?ExifOrientationMode.RespectExifOrientation:ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage);
        if(!blur&&!ct.IsCancellationRequested)return image;
        using var owned=image;
        ct.ThrowIfCancellationRequested();
        var input=new byte[checked(image.PixelWidth*image.PixelHeight*4)];image.CopyToBuffer(input.AsBuffer());
        int pixelWidth=image.PixelWidth,pixelHeight=image.PixelHeight;
        var filtered=input.Length<=1024?CoverPrivacy.Filter(input,pixelWidth,pixelHeight):
            await Task.Run(()=>CoverPrivacy.Filter(input,pixelWidth,pixelHeight),ct);
        ct.ThrowIfCancellationRequested();
        return SoftwareBitmap.CreateCopyFromBuffer(filtered.Pixels.AsBuffer(),BitmapPixelFormat.Bgra8,filtered.Width,filtered.Height,BitmapAlphaMode.Premultiplied);
    }
}