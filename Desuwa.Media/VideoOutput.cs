using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Desuwa.Graphics;

namespace Desuwa.Media;

// Created and driven by the playback thread. Software output (including stills)
// writes directly into Avalonia storage, not a second staging buffer.
internal sealed class VideoOutput(MpvContext mpv, GpuTexturePool? pool) {
    readonly Action<nint>? _draw = pool == null ? null : mpv.RenderTexture;
    internal bool IsGpu => pool != null;

    internal VideoFrame? Render(int width, int height) {
        var size = new PixelSize(width, height);
        if (pool != null) {
            var texture = pool.Render(size, _draw!);
            return texture == null ? null : new VideoFrame(texture);
        }
        var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        try {
            using var pixels = bitmap.Lock();
            mpv.RenderPixels(pixels.Address, pixels.RowBytes, width, height);
            return new VideoFrame(bitmap);
        } catch {
            bitmap.Dispose();
            throw;
        }
    }
}

// Single-owner handoff from producer to consumer; TakeBitmapAsync consumes the frame.
public sealed class VideoFrame : IDisposable {
    readonly GpuFrame? _texture;
    Bitmap? _bitmap;
    public bool IsGpu => _texture != null;

    internal VideoFrame(GpuFrame texture) => _texture = texture;
    internal VideoFrame(Bitmap bitmap) => _bitmap = bitmap;

    public ValueTask<Bitmap> TakeBitmapAsync() {
        if (_texture != null)
            return new(_texture.TakeBitmapAsync());
        var bitmap = _bitmap ?? throw new ObjectDisposedException(nameof(VideoFrame));
        _bitmap = null;
        return new(bitmap);
    }

    public void Dispose() {
        _texture?.Dispose();
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
