using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Vortice;

namespace Desuwa.Graphics;

public sealed class GpuException(string message, Exception? inner = null) : Exception(message, inner);

// This is the only boundary that uses Avalonia's unstable platform-image API.
// A CompositionSurfaceVisual would bypass VisualBrush's drawing-command recorder.
public sealed class GpuBridge {
    internal const string HandleType = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
    readonly CompositionCustomVisual _queue;
    readonly ICompositionGpuInterop _interop;
    internal IExternalObjectsRenderInterfaceContextFeature Images { get; }
    internal Luid Adapter { get; }
    internal bool Lost => _interop.IsLost;

    GpuBridge(Compositor compositor, ICompositionGpuInterop interop, IExternalObjectsRenderInterfaceContextFeature images) {
        _queue = compositor.CreateCustomVisual(new RenderQueue());
        _interop = interop;
        Images = images;
        Adapter = Luid.FromInt64(BitConverter.ToInt64(interop.DeviceLuid!));
    }

    public static async ValueTask<GpuBridge?> TryCreateAsync(Compositor compositor) {
        try {
            if (!OperatingSystem.IsWindows() || await compositor.TryGetCompositionGpuInterop() is not { DeviceLuid.Length: 8 } gpu ||
                !gpu.SupportedImageHandleTypes.Contains(HandleType) ||
                !gpu.GetSynchronizationCapabilities(HandleType).HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex))
                return null;
            var feature = await compositor.TryGetRenderInterfaceFeature(typeof(IExternalObjectsRenderInterfaceContextFeature));
            return feature is IExternalObjectsRenderInterfaceContextFeature images && !gpu.IsLost
                ? new GpuBridge(compositor, gpu, images) : null;
        } catch (PlatformGraphicsContextLostException) {
            return null;
        }
    }

    internal void Enqueue(GpuFrame frame) => _queue.SendHandlerMessage(frame);

    internal void Retire(IPlatformRenderInterfaceImportedImage image) {
        if (Dispatcher.UIThread.CheckAccess())
            _queue.SendHandlerMessage(image);
        else
            Dispatcher.UIThread.Post(() => _queue.SendHandlerMessage(image));
    }

    // Handler messages run as compositor jobs, before drawing, with no visual attached.
    sealed class RenderQueue : CompositionCustomVisualHandler {
        public override void OnMessage(object message) {
            if (message is GpuFrame frame)
                frame.Snapshot();
            else
                ((IPlatformRenderInterfaceImportedImage)message).Dispose();
        }

        public override void OnRender(ImmediateDrawingContext drawingContext) { }
    }
}

// A displayed bitmap keeps the source texture available for on-demand still capture.
public sealed class GpuFrame : IDisposable {
    GpuTexture? _texture;
    TaskCompletionSource<Bitmap>? _snapshot;

    internal GpuFrame(GpuTexture texture) => _texture = texture;

    public Task<Bitmap> TakeBitmapAsync() {
        Dispatcher.UIThread.VerifyAccess();
        var texture = _texture ?? throw new ObjectDisposedException(nameof(GpuFrame));
        if (_snapshot != null)
            throw new InvalidOperationException("Frame already submitted.");
        var snapshot = _snapshot = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            texture.Bridge.Enqueue(this);
        } catch (Exception ex) {
            snapshot.TrySetException(new GpuException("无法提交 GPU 视频帧。", ex));
            Interlocked.Exchange(ref _texture, null)?.Release();
        }
        return snapshot.Task;
    }

    internal void Snapshot() {
        var texture = Interlocked.Exchange(ref _texture, null);
        if (texture == null)
            return;
        try {
            var bitmap = new TextureBitmap(texture.Snapshot(), texture);
            texture.Presented = true;
            texture = null; // ownership moved to the bitmap
            if (!_snapshot!.TrySetResult(bitmap))
                bitmap.Dispose();
        } catch (Exception ex) {
            // Avalonia logs and swallows handler exceptions. Always settle the waiting consumer here.
            _snapshot!.TrySetException(new GpuException("GPU 纹理导入失败。", ex));
        } finally {
            texture?.Release();
        }
    }

    public void Dispose() {
        if (_snapshot == null)
            Interlocked.Exchange(ref _texture, null)?.Release();
    }

    sealed class TextureBitmap(IBitmapImpl image, GpuTexture texture) : Bitmap(image) {
        GpuTexture? _source = texture;
        internal Bitmap Readback() => (_source ?? throw new ObjectDisposedException(nameof(TextureBitmap))).Readback();

        public override void Dispose() {
            Interlocked.Exchange(ref _source, null)?.Release();
            base.Dispose();
        }
    }

    [ThreadStatic] static Dictionary<Bitmap, Bitmap>? _capture;

    public static bool IsCapturing => _capture != null;

    public static void RenderSnapshot(RenderTargetBitmap target, Visual visual) {
        var previous = _capture;
        var copies = _capture = new();
        try {
            if (target.Dpi == new Vector(96, 96)) {
                target.Render(visual);
                return;
            }
            // Work around Avalonia #22834: on non-96 DPI RenderTargetBitmaps, DrawingContextImpl
            // re-applies _postTransform after RestoreCanvas (e.g. Border.BoxShadow), double-scaling
            // descendants. Render at 96 DPI (1:1 DIP) where _postTransform is absent, then blit.
            var size = target.Size;
            var fullSize = new PixelSize(
                Math.Max(1, (int)Math.Ceiling(size.Width)),
                Math.Max(1, (int)Math.Ceiling(size.Height)));
            using var full = new RenderTargetBitmap(fullSize, new Vector(96, 96));
            full.Render(visual);
            using var drawing = target.CreateDrawingContext();
            using (drawing.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                drawing.DrawImage(full, new Rect(0, 0, size.Width, size.Height), new Rect(0, 0, size.Width, size.Height));
        } finally {
            _capture = previous;
            foreach (var copy in copies.Values) copy.Dispose();
        }
    }

    public static Bitmap ForDrawing(Bitmap bitmap) {
        if (_capture == null || bitmap is not TextureBitmap texture) return bitmap;
        if (!_capture.TryGetValue(bitmap, out var copy))
            _capture.Add(bitmap, copy = texture.Readback());
        return copy;
    }
}
