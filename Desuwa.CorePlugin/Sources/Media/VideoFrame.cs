using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Desuwa.CorePlugin.Sources.Media;

// Owners come and go on the UI thread. A surface holds its last presented frame
// until a paced replacement, so the producer never writes through a slow or frozen view.
internal sealed class VideoFrame(PixelSize size) {
    internal WriteableBitmap Bitmap { get; } = new(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
    internal int Readers { get; private set; }
    bool _retired;

    internal void Acquire() => Readers++;

    internal void Release() {
        if (--Readers == 0 && _retired)
            Bitmap.Dispose();
    }

    internal void Retire() {
        _retired = true;
        if (Readers == 0)
            Bitmap.Dispose();
    }
}
