using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using Desuwa.Framework.Assets;

namespace Desuwa.CorePlugin.Sources.Media;

// The UI owns the timeline and the published image. Only one worker at a time
// touches the codec and its private, undisposed previous frame.
internal sealed class AnimatedBitmapPlayer : IImagePlayback, IThreadPoolWorkItem {
    readonly SKCodec? _codec;
    readonly SKBitmap? _pixels;
    readonly SKCodecFrameInfo[] _frames = [];
    readonly double _cycleMs;
    readonly Action? _complete;
    int _target, _submitted, _decoded;
    double _elapsedMs;
    Bitmap? _result;
    bool _busy, _disposed, _failed;

    public Bitmap Bitmap { get; private set; }
    public bool IsAnimated => _codec != null && !_failed && !_disposed;
    public int FrameCount => Math.Max(1, _frames.Length);
    public bool IsLooping { get; set; } = true;
    bool AtEnd => !IsLooping && _target == _frames.Length - 1;
    long _decodeTicks;
    public event Action<long>? FrameReady;
    internal Action<AnimatedBitmapPlayer>? Released;

    internal AnimatedBitmapPlayer(Bitmap bitmap) => Bitmap = bitmap;

    AnimatedBitmapPlayer(SKCodec codec, SKCodecFrameInfo[] frames, SKBitmap pixels, Bitmap first) {
        _codec = codec;
        _pixels = pixels;
        _frames = frames;
        _complete = Complete;
        Bitmap = first;
        for (int i = 0; i < frames.Length; i++)
            _cycleMs += FrameDurationMs(i);
    }

    // Standalone asset previews have no scene service.
    internal static AnimatedBitmapPlayer? Load(string path) {
        var data = ImageData.Load(() => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        if (data == null) return null;
        var player = data.CreatePlayer();
        if (player == null) data.Dispose();
        else player.Released = _ => data.Dispose();
        return player;
    }

    internal static AnimatedBitmapPlayer? Create(SKData data, SKCodecFrameInfo[] frames) {
        var codec = SKCodec.Create(data);
        if (codec == null) return null;
        SKBitmap? pixels = null;
        try {
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            pixels = new SKBitmap();
            if ((long)info.Width * info.Height > Array.MaxLength / 4 || !pixels.TryAllocPixels(info) ||
                Decode(codec, pixels, 0, -1) is not { } first) return null;
            var player = new AnimatedBitmapPlayer(codec, frames, pixels, first);
            codec = null;
            pixels = null;
            return player;
        } finally {
            codec?.Dispose();
            pixels?.Dispose();
        }
    }

    public TimeSpan Remaining(double speed) => !IsAnimated || speed <= 0 || AtEnd ? TimeSpan.MaxValue : TimeSpan.FromTicks(
        (long)Math.Ceiling((FrameDurationMs(_target) - _elapsedMs) * TimeSpan.TicksPerMillisecond / speed));

    public void Advance(TimeSpan delta, double speed) {
        if (!IsAnimated || speed <= 0 || AtEnd)
            return;
        _elapsedMs += delta.TotalMilliseconds * speed;
        if (_elapsedMs < FrameDurationMs(_target))
            return;
        if (IsLooping && _elapsedMs >= _cycleMs)
            _elapsedMs %= _cycleMs;
        while (_elapsedMs >= FrameDurationMs(_target)) {
            _elapsedMs -= FrameDurationMs(_target);
            _target = (_target + 1) % _frames.Length;
            if (AtEnd) {
                _elapsedMs = 0;
                break;
            }
        }
        // Late ticks replace one desired index, never queue a chain of obsolete frames.
        if (!_busy && _target != _decoded)
            Submit();
    }

    int FrameDurationMs(int index) {
        var raw = _frames[index].Duration;
        return raw <= 10 ? 100 : raw;
    }

    void Submit() {
        _busy = true;
        _submitted = _target;
        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    void IThreadPoolWorkItem.Execute() {
        int prior = _submitted > 0 && _frames[_submitted].RequiredFrame == _decoded ? _decoded : -1;
        long start = Stopwatch.GetTimestamp();
        _result = Decode(_codec!, _pixels!, _submitted, prior);
        _decodeTicks = Stopwatch.GetTimestamp() - start;
        Dispatcher.UIThread.Post(_complete!, DispatcherPriority.Render);
    }

    static Bitmap? Decode(SKCodec codec, SKBitmap pixels, int index, int prior) {
        var options = prior >= 0 ? new SKCodecOptions(index, prior) : new SKCodecOptions(index);
        var address = pixels.GetPixels();
        if (codec.GetPixels(pixels.Info, address, pixels.RowBytes, options) != SKCodecResult.Success)
            return null;
        // Snapshot before handing off: retained draw lists must never see the codec's next write.
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, address,
            new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), pixels.RowBytes);
    }

    void Complete() {
        _busy = false;
        var next = _result;
        _result = null;
        if (_disposed) {
            next?.Dispose();
            ReleaseDecoder();
            return;
        }
        if (next == null) {
            _failed = true;
            ReleaseDecoder();
            return;
        }
        _decoded = _submitted;
        var previous = Bitmap;
        Bitmap = next;
        try {
            FrameReady?.Invoke(_decodeTicks);
        } finally {
            previous.Dispose();
        }
        if (!_disposed && _target != _decoded)
            Submit();
    }

    void ReleaseDecoder() {
        _pixels?.Dispose();
        _codec?.Dispose();
    }

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        FrameReady = null;
        if (_codec != null) Bitmap.Dispose();
        if (!_busy && !_failed)
            ReleaseDecoder();
        Released?.Invoke(this);
        Released = null;
    }
}
