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

// A submission holds the texture until the compositor has taken its own immutable
// GPU copy. Dropping an unsubmitted frame returns it without touching Avalonia.
public sealed class GpuFrame : IDisposable {
    GpuTexture? _texture;
    TaskCompletionSource<Bitmap>? _snapshot;

    internal GpuFrame(GpuTexture texture) => _texture = texture;

    public Task<Bitmap> TakeBitmapAsync() {
        Dispatcher.UIThread.VerifyAccess();
        var texture = _texture ?? throw new ObjectDisposedException(nameof(GpuFrame));
        if (_snapshot != null)
            throw new InvalidOperationException("Frame already submitted.");
        _snapshot = new(TaskCreationOptions.RunContinuationsAsynchronously);
        texture.Bridge.Enqueue(this);
        return _snapshot.Task;
    }

    internal void Snapshot() {
        var texture = _texture!;
        try {
            _snapshot!.SetResult(new TextureBitmap(texture.Snapshot()));
        } catch (Exception ex) when (ex is PlatformGraphicsContextLostException or InvalidOperationException or
                                     NotSupportedException or Avalonia.OpenGL.OpenGlException or
                                     System.Runtime.InteropServices.COMException or GpuException) {
            _snapshot!.SetException(new GpuException("GPU 纹理导入失败。", ex));
        } finally {
            _texture = null;
            texture.Release();
        }
    }

    public void Dispose() {
        if (_snapshot == null)
            Interlocked.Exchange(ref _texture, null)?.Release();
    }

    sealed class TextureBitmap(IBitmapImpl image) : Bitmap(image);
}
