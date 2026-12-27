using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;
using SkiaSharp;

namespace Desuwa.CorePlugin.Sources.Media;

// Only immutable content crosses cursors. The UI thread owns the table and all leases.
internal sealed class ImageResourceService(IServiceProvider? services) : IImageResourceService, IDisposable {
    sealed class Entry(Task<ImageData?> load) {
        internal readonly Task<ImageData?> Load = load;
        internal int Users;
    }

    readonly record struct Key(ResourceReference Source, string? Path, long Revision, long Length);
    readonly Dictionary<Key, Entry> _entries = [];
    readonly HashSet<AnimatedBitmapPlayer> _players = [];
    bool _disposed;

    public async ValueTask<IImagePlayback?> OpenAsync(ResourceReference source, CancellationToken token = default) {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        var path = (source as FileReference)?.Resolve(services);
        if (source is FileReference && string.IsNullOrEmpty(path)) return null;
        var key = new Key(source, path, 0, 0);
        if (source is FileReference.External) {
            // External files can be replaced in place. Managed IDs and published snapshots are immutable.
            try {
                key = await Task.Run(() => {
                    var info = new FileInfo(path!);
                    return new Key(source, path, info.LastWriteTimeUtc.Ticks, info.Length);
                }, token);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                return null;
            }
            token.ThrowIfCancellationRequested();
            if (_disposed) return null;
        }
        if (!_entries.TryGetValue(key, out var entry)) {
            var reader = source.ResolveReader(services);
            if (reader == null) return null;
            entry = new(Task.Run(() => ImageData.Load(reader)));
            _entries.Add(key, entry);
        }
        entry.Users++;
        AnimatedBitmapPlayer? player = null;
        try {
            // Do not cancel the shared read when a single subscriber leaves.
            var data = await entry.Load;
            token.ThrowIfCancellationRequested();
            if (data == null || _disposed) return null;
            player = data.Encoded == null ? data.CreatePlayer() : await Task.Run(data.CreatePlayer, token);
            if (player == null) return null;
            if (_disposed || token.IsCancellationRequested) {
                player.Dispose();
                player = null;
                token.ThrowIfCancellationRequested();
                return null;
            }
            _players.Add(player);
            player.Released = current => {
                _players.Remove(current);
                Release(key, entry);
            };
            return player;
        } finally {
            if (player == null) Release(key, entry);
        }
    }

    void Release(Key key, Entry entry) {
        if (--entry.Users != 0) return;
        _entries.Remove(key);
        if (entry.Load.IsCompletedSuccessfully) entry.Load.Result?.Dispose();
    }

    public void Dispose() {
        _disposed = true;
        foreach (var player in _players.ToArray()) player.Dispose();
    }
}

internal sealed class ImageData : IDisposable {
    readonly Bitmap? _still;
    readonly SKCodecFrameInfo[]? _frames;
    internal SKData? Encoded { get; }

    ImageData(Bitmap still) => _still = still;
    ImageData(SKData encoded, SKCodecFrameInfo[] frames) => (Encoded, _frames) = (encoded, frames);

    internal static ImageData? Load(Func<Stream> open) {
        try {
            using var stream = open();
            if (stream.Length == 0 || stream.Length > Array.MaxLength) return null;
            SKData? data = SKData.Create(stream);
            try {
                using var codec = SKCodec.Create(data);
                if (codec is { FrameCount: > 1 } && codec.FrameInfo is { Length: > 1 } frames) {
                    var image = new ImageData(data, frames);
                    data = null;
                    return image;
                }
                using var encoded = data.AsStream();
                return new ImageData(new Bitmap(encoded));
            } finally {
                data?.Dispose();
            }
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                    InvalidOperationException or NotSupportedException) {
            return null;
        }
    }

    internal AnimatedBitmapPlayer? CreatePlayer() => _still != null ? new(_still) : AnimatedBitmapPlayer.Create(Encoded!, _frames!);

    public void Dispose() {
        _still?.Dispose();
        Encoded?.Dispose();
    }
}
