using System.Runtime.InteropServices;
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
    readonly byte[]? _workBuffer;
    readonly byte[]? _restoreBuffer;
    int _currentFrame;
    double _elapsedMs;
    bool _disposed;

    public Bitmap? Bitmap { get; }
    public bool IsAnimated => _codec != null;
    public int FrameCount { get; }
    public Size NaturalSize => Bitmap?.Size ?? default;

    AnimatedBitmapPlayer(Bitmap staticBitmap) {
        Bitmap = staticBitmap;
        _frames = [];
        FrameCount = 1;
    }

    AnimatedBitmapPlayer(SKData data, SKCodec codec, SKCodecFrameInfo[] frames, SKImageInfo info,
        WriteableBitmap writeable, byte[] workBuffer, byte[]? restoreBuffer) {
        _data = data;
        _codec = codec;
        _frames = frames;
        _info = info;
        _writeable = writeable;
        _workBuffer = workBuffer;
        _restoreBuffer = restoreBuffer;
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
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            bytes = memory.ToArray();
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
                    var workBuffer = new byte[info.BytesSize];
                    var needsRestore = rawFrames.Any(static f => f.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious);
                    var restoreBuffer = needsRestore ? new byte[info.BytesSize] : null;

                    var instance = new AnimatedBitmapPlayer(data, codec, rawFrames, info, writeable, workBuffer, restoreBuffer);
                    instance.DecodeFrame(0);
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

    public bool Advance(TimeSpan delta, double speed) {
        if (_disposed || _codec == null || FrameCount <= 1 || speed <= 0)
            return false;

        _elapsedMs += delta.TotalMilliseconds * speed;
        var duration = FrameDurationMs(_currentFrame);
        if (_elapsedMs < duration)
            return false;

        // Avoid decoding a long burst of frames after a hitch; step gracefully.
        _elapsedMs %= duration;
        var next = (_currentFrame + 1) % FrameCount;
        DecodeFrame(next);
        _currentFrame = next;
        return true;
    }

    int FrameDurationMs(int index) {
        var raw = _frames[index].Duration;
        return raw <= 10 ? 100 : raw;
    }

    unsafe void DecodeFrame(int index) {
        if (_codec == null || _writeable == null || _workBuffer == null)
            return;

        var frame = _frames[index];
        var req = frame.RequiredFrame;
        if (index == 0 || req < 0)
            Array.Clear(_workBuffer);

        if (frame.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious && _restoreBuffer != null)
            Buffer.BlockCopy(_workBuffer, 0, _restoreBuffer, 0, _workBuffer.Length);

        var options = req >= 0 && index > 0
            ? new SKCodecOptions(index, req)
            : new SKCodecOptions(index);

        fixed (byte* ptr = _workBuffer) {
            _codec.GetPixels(_info, (nint)ptr, _info.RowBytes, options);
        }

        using (var locked = _writeable.Lock()) {
            var dstRowBytes = locked.RowBytes;
            var srcRowBytes = _info.RowBytes;
            var copyBytes = Math.Min(srcRowBytes, dstRowBytes);
            fixed (byte* srcBase = _workBuffer) {
                var dstBase = (byte*)locked.Address;
                for (int y = 0; y < _info.Height; y++)
                    Buffer.MemoryCopy(srcBase + y * srcRowBytes, dstBase + y * dstRowBytes, dstRowBytes, copyBytes);
            }
        }

        if (frame.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious && _restoreBuffer != null) {
            Buffer.BlockCopy(_restoreBuffer, 0, _workBuffer, 0, _workBuffer.Length);
        } else if (frame.DisposalMethod == SKCodecAnimationDisposalMethod.RestoreBackgroundColor) {
            ClearRect(_workBuffer, _info, frame.FrameRect);
        }
    }

    static void ClearRect(byte[] buffer, SKImageInfo info, SKRectI rect) {
        var left = Math.Clamp(rect.Left, 0, info.Width);
        var top = Math.Clamp(rect.Top, 0, info.Height);
        var right = Math.Clamp(rect.Right, 0, info.Width);
        var bottom = Math.Clamp(rect.Bottom, 0, info.Height);
        if (right <= left || bottom <= top)
            return;
        var spanBytes = (right - left) * 4;
        var startOffset = left * 4;
        for (int y = top; y < bottom; y++)
            Array.Clear(buffer, y * info.RowBytes + startOffset, spanBytes);
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        Bitmap?.Dispose();
        _codec?.Dispose();
        _data?.Dispose();
    }
}
