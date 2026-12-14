using Avalonia.Media.Imaging;

namespace Desuwa.CorePlugin.Sources.Media;

internal static class FrameSnapshot {
    internal static Bitmap Copy(Bitmap source) {
        var snapshot = new WriteableBitmap(source.PixelSize, source.Dpi, source.Format, source.AlphaFormat);
        try {
            using var dst = snapshot.Lock();
            source.CopyPixels(default, dst.Address, checked(dst.RowBytes * dst.Size.Height), dst.RowBytes);
            return snapshot;
        } catch {
            snapshot.Dispose();
            throw;
        }
    }
}
