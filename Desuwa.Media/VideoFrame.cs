using Avalonia.Media.Imaging;
using Desuwa.Graphics;

namespace Desuwa.Media;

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
