using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Desuwa.CorePlugin.Sources.Media;

internal sealed class AnimatedBitmapPlayer : IDisposable {
    readonly SKData? _data;
    readonly SKCodec? _codec;
    readonly SKCodecFrameInfo[] _frames;
    readonly SKImageInfo _info;
    readonly WriteableBitmap? _writeable;
    readonly double _cycleMs;
    int _currentFrame;
    double _elapsedMs;
    bool _disposed;

    public Bitmap Bitmap { get; }
    public bool IsAnimated => _codec != null;
    public int FrameCount { get; }

    AnimatedBitmapPlayer(Bitmap staticBitmap) {
        Bitmap = staticBitmap;
        _frames = [];
        FrameCount = 1;
    }

    AnimatedBitmapPlayer(SKData data, SKCodec codec, SKCodecFrameInfo[] frames, SKImageInfo info,
        WriteableBitmap writeable) {
        _data = data;
        _codec = codec;
        _frames = frames;
        _info = info;
        _writeable = writeable;
        for (int i = 0; i < frames.Length; i++)
            _cycleMs += FrameDurationMs(i);
        Bitmap = writeable;
        FrameCount = frames.Length;
    }

    public static bool TryLoad(string path, out AnimatedBitmapPlayer? player) {
        player = null;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        byte[] bytes;
        try {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > Array.MaxLength)
                return false;
            bytes = GC.AllocateUninitializedArray<byte>((int)stream.Length);
            stream.ReadExactly(bytes);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            return false;
        }

        SKData? data = null;
        SKCodec? codec = null;
        try {
            data = SKData.CreateCopy(bytes);
            codec = SKCodec.Create(data);
            if (codec != null && codec.FrameCount > 1 && codec.Info.Width > 0 && codec.Info.Height > 0) {
                var rawFrames = codec.FrameInfo;
                if (rawFrames != null && rawFrames.Length > 1) {
                    var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    var writeable = new WriteableBitmap(
                        new PixelSize(info.Width, info.Height),
                        new Vector(96, 96),
                        PixelFormat.Bgra8888,
                        AlphaFormat.Premul);
                    var instance = new AnimatedBitmapPlayer(data, codec, rawFrames, info, writeable);
                    try {
                        instance.DecodeFrame(0);
                    } catch {
                        writeable.Dispose();
                        throw;
                    }
                    player = instance;
                    data = null;
                    codec = null;
                    return true;
                }
            }
        } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException) {
            // Fall back to standard static Bitmap loader below.
        } finally {
            codec?.Dispose();
            data?.Dispose();
        }

        try {
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new Bitmap(stream);
            player = new AnimatedBitmapPlayer(bitmap);
            return true;
        } catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException) {
            return false;
        }
    }

    public TimeSpan Remaining(double speed) => TimeSpan.FromTicks(
        (long)Math.Ceiling((FrameDurationMs(_currentFrame) - _elapsedMs) * TimeSpan.TicksPerMillisecond / speed));

    public bool Advance(TimeSpan delta, double speed) {
        if (_disposed || !IsAnimated || speed <= 0)
            return false;

        _elapsedMs += delta.TotalMilliseconds * speed;
        if (_elapsedMs < FrameDurationMs(_currentFrame))
            return false;

        // A late wakeup can span variable-length frames. Seek once, not once per missed frame.
        if (_elapsedMs >= _cycleMs)
            _elapsedMs %= _cycleMs;
        int next = _currentFrame;
        while (_elapsedMs >= FrameDurationMs(next)) {
            _elapsedMs -= FrameDurationMs(next);
            next = (next + 1) % FrameCount;
        }
        if (next == _currentFrame)
            return false;
        DecodeFrame(next);
        _currentFrame = next;
        return true;
    }

    int FrameDurationMs(int index) {
        var raw = _frames[index].Duration;
        return raw <= 10 ? 100 : raw;
    }

    void DecodeFrame(int index) {
        // Skia consumes the *undisposed* previous pixels and handles disposal itself.
        // For a seek, let the codec reconstruct the required frame from its dependencies.
        var options = index > 0 && _frames[index].RequiredFrame == _currentFrame
            ? new SKCodecOptions(index, _currentFrame)
            : new SKCodecOptions(index);
        using var pixels = _writeable!.Lock();
        _codec!.GetPixels(_info, pixels.Address, pixels.RowBytes, options);
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        Bitmap.Dispose();
        _codec?.Dispose();
        _data?.Dispose();
    }
}
