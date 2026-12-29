using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Runtime;
using Desuwa.Graphics;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

// Keep the latest automatic still underneath a pinned cover. Both follow bundle copy/delete.
internal sealed class SceneCoverService(SceneLibrary library) {
    const int MaxEdge = 768;
    readonly ILogger _log = AppLogging.CreateLogger<SceneCoverService>();
    internal event Action<string?>? Invalidated;

    string PathFor(string id, bool pinned) {
        if (!SceneLibrary.IsSceneId(id)) throw new ArgumentException("无效的壁纸 ID。", nameof(id));
        return Path.Combine(library.Bundles.GetDirectory(id), pinned ? "cover.png" : "automatic.png");
    }

    internal static bool ImageError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or NotSupportedException or InvalidOperationException or ArgumentException or COMException;

    // Reject unreasonable dimensions before decoding an untrusted package cover.
    internal static bool IsPng(ReadOnlySpan<byte> png) => png.Length is >= 33 and <= WallpaperPackage.MaxCoverBytes &&
        png[0] == 0x89 && png[1..8].SequenceEqual("PNG\r\n\u001a\n"u8) && png[12..16].SequenceEqual("IHDR"u8) &&
        BinaryPrimitives.ReadUInt32BigEndian(png[16..]) is > 0 and <= 4096 &&
        BinaryPrimitives.ReadUInt32BigEndian(png[20..]) is > 0 and <= 4096;

    internal Task<byte[]?> ReadAsync(string id, CancellationToken token, bool automaticOnly = false) => Task.Run(() => {
        var pinned = PathFor(id, true);
        var path = !automaticOnly && File.Exists(pinned) ? pinned : PathFor(id, false);
        if (!File.Exists(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is <= 0 or > WallpaperPackage.MaxCoverBytes) return null;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return IsPng(bytes) ? bytes : null;
    }, token);

    internal async Task<Bitmap?> LoadAsync(string id, CancellationToken token, bool automaticOnly = false) {
        var bytes = await ReadAsync(id, token, automaticOnly).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (bytes == null) return null;
        using var stream = new MemoryStream(bytes, false);
        return new Bitmap(stream);
    }

    internal void RestoreAutomatic(string id) {
        File.Delete(PathFor(id, true));
        Invalidated?.Invoke(id);
    }

    internal void Seed(string id, byte[] png) {
        if (!File.Exists(PathFor(id, false))) Save(id, png, pinned: false);
    }

    internal void Save(string id, byte[] png, bool pinned) {
        if (!IsPng(png)) throw new InvalidDataException("封面无效或超过 2 MiB。");
        if (!library.Presets.Any(p => p.Id == id)) return;
        if (!pinned && File.Exists(PathFor(id, true))) return;
        var path = PathFor(id, pinned);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SceneLibrary.WriteAtomic(path, png);
        Invalidated?.Invoke(id);
    }

    internal static byte[] Encode(Bitmap image) {
        var size = image.PixelSize;
        // Bound both long edge and area so even a noisy RGBA frame fits the package budget.
        var scale = Scale(size.Width, size.Height);
        using var smaller = scale < 1 ? image.CreateScaledBitmap(Pixels(size.Width, size.Height, scale), BitmapInterpolationMode.HighQuality) : null;
        using var stream = new MemoryStream();
        (smaller ?? image).Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    static double Scale(double w, double h) => Math.Min(1, Math.Min(MaxEdge / Math.Max(w, h), Math.Sqrt(480000 / (w * h))));
    static PixelSize Pixels(double w, double h, double scale) => new(Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));

    internal static byte[] Capture(SceneSurface surface) {
        var size = surface.Bounds.Size;
        if (!surface.IsLoaded || size.Width <= 0 || size.Height <= 0 || !Ready(surface))
            throw new InvalidOperationException("壁纸画面尚未就绪，请稍后再截取。");
        double scale = Scale(size.Width, size.Height);
        using var bitmap = new RenderTargetBitmap(Pixels(size.Width, size.Height, scale), new Vector(96 * scale, 96 * scale));
        GpuFrame.RenderSnapshot(bitmap, surface);
        return Encode(bitmap);
    }

    internal static bool Ready(SceneSurface surface) {
        foreach (var host in surface.Hosts) {
            if (!host.IsEffectivelyVisible) continue;
            if (host.View is IFrameReadiness { HasFrame: false }) return false;
            if (host.Context.Element is PrefabElement prefab && surface.TryGetPrefabTarget(prefab.Id, out _, out var nested, out _) && !Ready(nested!))
                return false;
        }
        return true;
    }

    internal async Task CaptureWhenReadyAsync(string id, SceneSurface surface, Func<bool> current) {
        try {
            if (File.Exists(PathFor(id, true))) return;
            // Allow layout and asynchronous image/video presentation. Never persist a loading placeholder.
            for (int i = 0; i < 40; i++) {
                await Task.Delay(250);
                if (!surface.IsLoaded || !current()) return;
                if (!surface.IsPresenting || !Ready(surface)) continue;
                Save(id, Capture(surface), pinned: false);
                return;
            }
        } catch (Exception ex) {
            // Plugin rendering or storage failure must not interrupt desktop playback.
            _log.LogWarning(ex, "Could not capture wallpaper cover for {SceneId}", id);
        }
    }
}
