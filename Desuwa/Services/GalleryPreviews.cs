using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed class GalleryPreviews(SceneLibrary library, AssetServices assets) {
    // Do not run third-party state readers, arrangements or modifiers just because the library is visible.
    static readonly PluginRegistry Registry = PreviewRegistry();
    static readonly SceneSerializer Serializer = new(Registry);
    readonly CoverCache _cache = new(library.BaseDirectory);
    readonly SemaphoreSlim _render = new(1, 1);
    readonly object _staleLock = new();
    readonly HashSet<string> _staleCovers = new(StringComparer.Ordinal);
    Action? _stopPreview;

    internal bool Visible { get; private set; }
    internal event Action<string?>? Invalidated;

    static PluginRegistry PreviewRegistry() {
        var loader = new PluginLoader();
        App.LoadBuiltIns(loader);
        return loader.Registry;
    }

    internal void SetVisible(bool visible) {
        if (Visible == visible)
            return;
        Visible = visible;
        Invalidate();
    }

    internal void MarkCoverStale(string id) {
        lock (_staleLock)
            _staleCovers.Add(id);
    }

    internal void Invalidate(string? id = null) {
        if (id != null)
            MarkCoverStale(id);
        Invalidated?.Invoke(id);
    }

    internal void StopPreview() => _stopPreview?.Invoke();

    internal void ClaimPreview(Action stop) {
        StopPreview();
        _stopPreview = stop;
    }

    internal void ReleasePreview(Action stop) {
        if (_stopPreview == stop)
            _stopPreview = null;
    }

    internal Task<byte[]?> ReadCoverPngAsync(string id, CancellationToken token) {
        lock (_staleLock) {
            if (_staleCovers.Contains(id))
                return Task.FromResult<byte[]?>(null);
        }
        return Task.Run(() => _cache.ReadPng(id), token);
    }

    internal async Task RemoveAsync(string id) {
        await _render.WaitAsync();
        try {
            lock (_staleLock)
                _staleCovers.Remove(id);
            await Task.Run(() => _cache.Remove(id));
        } finally {
            _render.Release();
        }
    }

    internal async Task<(Bitmap Image, bool HasMotion)> CoverAsync(string id, Decorator mount, CancellationToken token) {
        var file = new SceneFile(library.GetScenePath(id), Serializer);
        await _render.WaitAsync(token);
        try {
            var (document, overrides, scoped, key, cached) = await Task.Run(() => {
                var scene = file.Load(out var bytes) ?? throw new IOException(file.Notice ?? "找不到场景。");
                var overrideBytes = library.Overrides.ReadRawBytes(id);
                var overrideMap = library.Overrides.Load(id);
                var bundle = library.Bundles.GetBundle(id);
                var scoped = new ScopedAssetServices(bundle, assets.Library, assets.Prefabs);
                var prefabPayloads = CollectPrefabBytesForCover(scene, scoped);
                var key = CoverCache.Identify(id, bytes!, MediaReference.Collect(Registry, scene, scoped), token, overrideBytes, prefabPayloads);
                return (scene, overrideMap, scoped, key, _cache.Read(key));
            }, token);
            using var scopedLifetime = scoped;
            var hasMotion = SceneActivity.Get(document, Registry) != PresentationActivity.Static;
            if (cached != null) {
                lock (_staleLock)
                    _staleCovers.Remove(id);
                return (cached, hasMotion);
            }
            token.ThrowIfCancellationRequested();
            using var preview = await GalleryPreview.CreateAsync(document, Registry, scoped, ScenePurpose.Thumbnail, token, overrides);
            var bitmap = preview.Capture(mount);
            try {
                await Task.Run(() => _cache.Write(key, bitmap, token), token);
                lock (_staleLock)
                    _staleCovers.Remove(id);
                return (bitmap, hasMotion);
            } catch {
                bitmap.Dispose();
                throw;
            }
        } finally {
            _render.Release();
        }
    }

    static List<byte[]> CollectPrefabBytesForCover(SceneDocument document, ScopedAssetServices scoped) {
        var result = new List<byte[]>();
        var seen = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        void Scan(Desuwa.Framework.Elements.Element el) {
            if (el is Desuwa.Framework.Prefabs.PrefabElement pe && pe.PrefabId != Guid.Empty && seen.Add(pe.PrefabId))
                queue.Enqueue(pe.PrefabId);
            if (el is Desuwa.Framework.Elements.IContainer c) {
                foreach (var child in c.Children)
                    Scan(child);
            }
        }
        Scan(document.Root);
        while (queue.Count > 0) {
            var id = queue.Dequeue();
            var bytes = scoped.ReadPrefabRawBytes(id);
            if (bytes == null)
                continue;
            result.Add(bytes);
            if (scoped.Resolve(id) is { } doc)
                Scan(doc.Content.Root);
        }
        return result;
    }

    internal async Task<GalleryPreview> AnimateAsync(string id, CancellationToken token) {
        var file = new SceneFile(library.GetScenePath(id), Serializer);
        var (scene, overrides, scoped) = await Task.Run(() => (
            file.Load(out _) ?? throw new IOException(file.Notice),
            library.Overrides.Load(id),
            new ScopedAssetServices(library.Bundles.GetBundle(id), assets.Library, assets.Prefabs)), token);
        return await GalleryPreview.CreateAsync(scene, Registry, scoped, ScenePurpose.Preview, token, overrides, scoped);
    }
}

internal sealed class GalleryPreview : IDisposable {
    readonly SceneSession _session;
    readonly IDisposable? _ownedServices;
    internal Viewbox View { get; }
    internal SceneSurface Surface { get; }

    GalleryPreview(SceneSession session, IDisposable? ownedServices = null) {
        _session = session;
        _ownedServices = ownedServices;
        var surface = Surface = session.CreateSurface();
        // Preserve desktop coordinates (pins, typography, nested clipping) before scaling the whole scene.
        surface.Width = 1920;
        surface.Height = 1080;
        surface.TargetFps = 24;
        View = new Viewbox { Child = surface, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    }

    internal static async Task<GalleryPreview> CreateAsync(SceneDocument document, PluginRegistry registry,
        IServiceProvider services, ScenePurpose purpose, CancellationToken token,
        IReadOnlyDictionary<Guid, ParameterValue>? overrides = null, IDisposable? ownedServices = null) {
        token.ThrowIfCancellationRequested();
        var session = new SceneSession(document, registry, purpose, services);
        if (overrides is { Count: > 0 })
            session.VariableOverrides.ReplaceAll(overrides);
        try {
            var preview = new GalleryPreview(session, ownedServices);
            await registry.PreparePreviewAsync(session, token);
            token.ThrowIfCancellationRequested();
            return preview;
        } catch {
            session.Dispose();
            ownedServices?.Dispose();
            throw;
        }
    }

    internal RenderTargetBitmap Capture(Decorator mount) {
        var pixels = new PixelSize(384, 216);
        var bitmap = new RenderTargetBitmap(pixels);
        try {
            // Attach briefly for theme inheritance and ScrollViewer templates. The parent is transparent.
            mount.Child = View;
            var size = new Size(pixels.Width, pixels.Height);
            View.Measure(size);
            View.Arrange(new Rect(size));
            bitmap.Render(View);
            return bitmap;
        } catch {
            bitmap.Dispose();
            throw;
        } finally {
            mount.Child = null;
        }
    }

    public void Dispose() {
        View.Child = null;
        _session.Dispose();
        _ownedServices?.Dispose();
    }
}
