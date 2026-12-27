using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Desuwa.Framework.Assets;
using SkiaSharp;

namespace Desuwa.CorePlugin.Sources.Media;

internal static class PreviewFrame {
    const int MaxDimension = 768;

    internal static Task<Bitmap> ImageAsync(string path, CancellationToken token) =>
        Task.Run(() => MediaFiles.DecodeImage(path, token, preview: true)!, token);

    internal static async Task<Bitmap> SlideshowAsync(Desuwa.Framework.Assets.ResourceCollection source,
        IServiceProvider services, CancellationToken token) {
        foreach (var file in await source.ResolveAsync(MediaFiles.Image, services, token)) {
            if (file.Resolve(services) is not { } path) continue;
            try {
                return await ImageAsync(path, token);
            } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        throw new InvalidDataException("集合中没有可读取的图片。");
    }
    static (int Width, int Height) Fit(double width, double height) {
        var scale = Math.Min(1, MaxDimension / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    internal static Bitmap DecodeFirst(SKCodec codec, SKImageInfo info, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var (width, height) = Fit(info.Width, info.Height);
        var target = info.WithSize(width, height);
        if (info.Width != width || info.Height != height) {
            // Use native subsampling when supported. Some codecs only decode at full size.
            var size = codec.GetScaledDimensions((float)MaxDimension / Math.Max(info.Width, info.Height));
            info = info.WithSize(size.Width, size.Height);
        }

        var frame = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try {
            using var buffer = frame.Lock();
            if (info.Width == width && info.Height == height) {
                ReadPixels(codec, info, buffer.Address, buffer.RowBytes);
            } else {
                using var decoded = new SKBitmap();
                if (!decoded.TryAllocPixels(info))
                    throw new InvalidDataException("内存不足，无法载入此图片。");
                ReadPixels(codec, info, decoded.GetPixels(), decoded.RowBytes);
                token.ThrowIfCancellationRequested();
                using var source = decoded.PeekPixels();
                using var destination = new SKPixmap(target, buffer.Address, buffer.RowBytes);
                if (!source.ScalePixels(destination, new SKSamplingOptions(SKFilterMode.Linear)))
                    throw new InvalidDataException("无法缩放图片。");
            }
            token.ThrowIfCancellationRequested();
            return frame;
        } catch {
            frame.Dispose();
            throw;
        }
    }

    static void ReadPixels(SKCodec codec, SKImageInfo info, nint pixels, int stride) {
        if (codec.GetPixels(info, pixels, stride, new SKCodecOptions(0)) != SKCodecResult.Success)
            throw new InvalidDataException("图片数据不完整或已损坏。");
    }
}
