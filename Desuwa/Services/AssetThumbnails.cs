using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;

namespace Desuwa.Services;

internal sealed class AssetThumbnails(AssetLibrary library) : IDisposable {
    static readonly SemaphoreSlim Decoders = new(3, 3);
    const long Budget = 32 * 1024 * 1024;
    readonly OrderedDictionary<AssetId, Bitmap> _idle = new();
    long _bytes;
    bool _disposed;

    internal static async Task<Bitmap?> LoadAsync(AssetLibrary library, AssetEntry entry, CancellationToken token) {
        if (library.Kind(entry) is not { } kind || library.Resolve(entry.Reference) is not { } path)
            return null;
        await Decoders.WaitAsync(token).ConfigureAwait(false);
        try {
            // A provider may do synchronous work before returning its Task.
            var bitmap = await Task.Run(() => kind.ThumbnailAsync(path, token), token).ConfigureAwait(false);
            if (token.IsCancellationRequested) {
                bitmap.Dispose();
                token.ThrowIfCancellationRequested();
            }
            return bitmap;
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException or InvalidOperationException or ArgumentException or COMException) {
            return null;
        } finally {
            Decoders.Release();
        }
    }

    // UI thread only. A bitmap belongs either to a visible tile or to the idle LRU, never both.
    internal Task<Bitmap?> RentAsync(AssetEntry entry, CancellationToken token) {
        if (!_idle.Remove(entry.Reference.AssetId, out var bitmap))
            return LoadAsync(library, entry, token);
        _bytes -= Size(bitmap);
        return Task.FromResult<Bitmap?>(bitmap);
    }

    internal void Return(AssetId id, Bitmap bitmap) {
        if (_disposed || Size(bitmap) > Budget || !_idle.TryAdd(id, bitmap)) {
            bitmap.Dispose();
            return;
        }
        _bytes += Size(bitmap);
        while (_bytes > Budget || _idle.Count > 96) {
            var oldest = _idle.GetAt(0).Value;
            _idle.RemoveAt(0);
            _bytes -= Size(oldest);
            oldest.Dispose();
        }
    }

    static long Size(Bitmap image) => 4L * image.PixelSize.Width * image.PixelSize.Height;

    public void Dispose() {
        _disposed = true;
        foreach (var bitmap in _idle.Values)
            bitmap.Dispose();
        _idle.Clear();
        _bytes = 0;
    }
}
