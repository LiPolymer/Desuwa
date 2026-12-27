using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

/// <summary>
/// Shared scene cover rendering, disk cache, and invalidation broadcaster used across
/// Gallery cards, DisplayTopologyView, and wallpaper package exports.
/// </summary>
internal sealed class SceneCoverService(SceneLibrary library, AssetServices assets) {
    // Do not run third-party state readers, arrangements or modifiers just because a cover is needed.
    static readonly PluginRegistry Registry = PreviewRegistry();
    static readonly SceneSerializer Serializer = new(Registry);

    readonly CoverCache _cache = new(library.BaseDirectory);
    readonly SemaphoreSlim _render = new(1, 1);
    readonly object _staleLock = new();
    readonly Dictionary<string, long> _staleVersions = new(StringComparer.Ordinal);
    long _nextStaleVersion;

    internal event Action<string?>? Invalidated;

    internal static bool PreviewError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or NotSupportedException or InvalidOperationException or ArgumentException or COMException;

    static PluginRegistry PreviewRegistry() {
        var loader = new PluginLoader();
        App.LoadBuiltIns(loader);
        return loader.Registry;
    }

    internal void MarkCoverStale(string id) {
        lock (_staleLock)
            _staleVersions[id] = ++_nextStaleVersion;
    }

    internal void Invalidate(string? id = null) {
        if (id != null)
            MarkCoverStale(id);
        Invalidated?.Invoke(id);
    }

    internal Task<byte[]?> ReadCoverPngAsync(string id, CancellationToken token) {
        lock (_staleLock) {
            if (_staleVersions.ContainsKey(id))
                return Task.FromResult<byte[]?>(null);
        }
        return Task.Run(() => _cache.ReadPng(id), token);
    }

    internal async Task RemoveAsync(string id) {
        await _render.WaitAsync();
        try {
            lock (_staleLock)
                _staleVersions.Remove(id);
            await Task.Run(() => _cache.Remove(id));
        } finally {
            _render.Release();
        }
    }

    long GetStaleVersion(string id) {
        lock (_staleLock)
            return _staleVersions.GetValueOrDefault(id);
    }

    void TryClearStale(string id, long expectedVersion) {
        if (expectedVersion == 0)
            return;
        lock (_staleLock) {
            if (_staleVersions.TryGetValue(id, out var current) && current == expectedVersion)
                _staleVersions.Remove(id);
        }
    }

    internal async Task<(Bitmap Image, bool HasMotion)> CoverAsync(string id, Decorator mount, CancellationToken token) {
        var file = new SceneFile(library.GetScenePath(id), Serializer);
        await _render.WaitAsync(token);
        try {
            var startVersion = GetStaleVersion(id);
            var (document, overrides, scoped, key, cached) = await Task.Run(async () => {
                var scene = file.Load(out var bytes) ?? throw new IOException(file.Notice ?? "找不到场景。");
                var overrideBytes = library.Overrides.ReadRawBytes(id);
                var overrideMap = library.Overrides.Load(id);
                var bundle = library.Bundles.GetBundle(id);
                var scoped = new ScopedAssetServices(bundle, assets.Library, assets.Prefabs, Registry);
                try {
                    // The thumbnail is sampled once, before its clock can run. Resolve dynamic
                    // sources on this private document so the fingerprint and first sample agree.
                    await ResolveCoverCollectionsAsync(scene, scoped, token);
                    var prefabPayloads = CollectPrefabBytesForCover(scene, scoped);
                    var key = CoverCache.Identify(id, bytes!, MediaReference.Collect(Registry, scene, scoped), token, overrideBytes, prefabPayloads);
                    return (scene, overrideMap, scoped, key, _cache.Read(key));
                } catch {
                    scoped.Dispose();
                    throw;
                }
            }, token);
            using var scopedLifetime = scoped;
            var hasMotion = SceneActivity.Get(document, Registry) != PresentationActivity.Static;
            if (cached != null) {
                TryClearStale(id, startVersion);
                return (cached, hasMotion);
            }
            token.ThrowIfCancellationRequested();
            using var preview = await GalleryPreview.CreateAsync(document, Registry, scoped, ScenePurpose.Thumbnail, token, overrides);
            var bitmap = preview.Capture(mount);
            try {
                bool written = await Task.Run(() => _cache.Write(key, bitmap, token), token);
                if (written)
                    TryClearStale(id, startVersion);
                return (bitmap, hasMotion);
            } catch {
                bitmap.Dispose();
                throw;
            }
        } finally {
            _render.Release();
        }
    }

    static async Task ResolveCoverCollectionsAsync(SceneDocument scene, ScopedAssetServices scoped, CancellationToken token) {
        List<(ModelNode Model, ModelField Field, ResourceCollection Source)>? pending = null;
        ContentGraph.Walk(scene, Registry, node => {
            if (node.Registration == null) return;
            var fields = node.Model is Driver driver ? driver.GetFields() : node.Registration.GetFields();
            foreach (var field in fields)
                if (field.Hints.Collection != null && field.IsBound && field.IsWritable &&
                    field.ReadObject(node.Model) is ResourceCollection source and not ResourceCollection.Snapshot)
                    (pending ??= []).Add((node.Model, field, source));
        });
        if (pending == null) return;
        foreach (var (model, field, source) in pending) {
            var items = await source.ResolveAsync(field.Hints.Collection!, scoped, token);
            field.WriteObject(model, new ResourceCollection.Snapshot(items));
        }
    }

    internal async Task<GalleryPreview> AnimateAsync(string id, CancellationToken token) {
        var file = new SceneFile(library.GetScenePath(id), Serializer);
        var (scene, overrides, scoped) = await Task.Run(() => (
            file.Load(out _) ?? throw new IOException(file.Notice),
            library.Overrides.Load(id),
            new ScopedAssetServices(library.Bundles.GetBundle(id), assets.Library, assets.Prefabs, Registry)), token);
        return await GalleryPreview.CreateAsync(scene, Registry, scoped, ScenePurpose.Preview, token, overrides, scoped);
    }

    static List<byte[]> CollectPrefabBytesForCover(SceneDocument document, ScopedAssetServices scoped) {
        var result = new List<byte[]>();
        var seen = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        void Scan(Desuwa.Framework.Elements.Element el) {
            if (el is Desuwa.Framework.Prefabs.PrefabElement pe && pe.PrefabId != Guid.Empty && seen.Add(pe.PrefabId))
                queue.Enqueue(pe.PrefabId);
            foreach (var modifier in el.Modifiers)
                if (modifier is Desuwa.Framework.Prefabs.PrefabModifier link && link.PrefabId != Guid.Empty && seen.Add(link.PrefabId))
                    queue.Enqueue(link.PrefabId);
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
            if (scoped.Resolve(id) is Desuwa.Framework.Prefabs.ElementPrefabDocument doc)
                Scan(doc.Content.Root);
        }
        return result;
    }
}
