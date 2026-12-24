using System;
using System.Collections.Generic;
using System.IO;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

/// <summary>
/// A scene-local isolated asset set (<c>scenes/bundles/&lt;sceneId&gt;/</c>) reusing
/// <see cref="AssetLibrary"/> and <see cref="PrefabLibrary"/> so imported wallpapers never
/// pollute the user's global libraries.
/// </summary>
internal sealed class SceneBundle {
    internal string SceneId { get; }
    internal string DirectoryPath { get; }
    internal AssetLibrary Assets { get; }
    internal PrefabLibrary Prefabs { get; }

    internal SceneBundle(string sceneId, string directoryPath, PluginRegistry registry) {
        SceneId = sceneId;
        DirectoryPath = Path.GetFullPath(directoryPath);
        Assets = new AssetLibrary(DirectoryPath, registry);
        Prefabs = new PrefabLibrary(DirectoryPath, registry);
    }
}

internal sealed class SceneBundleManager {
    readonly string _rootDir;
    readonly PluginRegistry _registry;
    readonly object _gate = new();
    readonly Dictionary<string, SceneBundle> _cache = new(StringComparer.Ordinal);

    internal SceneBundleManager(string scenesDirectory, PluginRegistry registry) {
        _rootDir = Path.Combine(Path.GetFullPath(scenesDirectory), "bundles");
        _registry = registry;
    }

    internal string GetDirectory(string sceneId) => Path.Combine(_rootDir, sceneId);

    internal SceneBundle? GetBundle(string sceneId) {
        lock (_gate) {
            if (_cache.TryGetValue(sceneId, out var existing))
                return existing;
            var dir = GetDirectory(sceneId);
            if (!Directory.Exists(dir))
                return null;
            var created = new SceneBundle(sceneId, dir, _registry);
            _cache[sceneId] = created;
            return created;
        }
    }

    internal SceneBundle EnsureBundle(string sceneId) {
        lock (_gate) {
            if (_cache.TryGetValue(sceneId, out var existing))
                return existing;
            var dir = GetDirectory(sceneId);
            Directory.CreateDirectory(dir);
            var created = new SceneBundle(sceneId, dir, _registry);
            _cache[sceneId] = created;
            return created;
        }
    }

    internal void Duplicate(string sourceId, string targetId) {
        var sourceDir = GetDirectory(sourceId);
        if (!Directory.Exists(sourceDir))
            return;
        var targetDir = GetDirectory(targetId);
        try {
            CopyDirectory(sourceDir, targetDir);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort bundle copy.
        }
    }

    internal void Delete(string sceneId) {
        lock (_gate)
            _cache.Remove(sceneId);
        var dir = GetDirectory(sceneId);
        try {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort bundle cleanup.
        }
    }

    static void CopyDirectory(string source, string destination) {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source)) {
            var target = Path.Combine(destination, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }
        foreach (var sub in Directory.EnumerateDirectories(source)) {
            var target = Path.Combine(destination, Path.GetFileName(sub));
            CopyDirectory(sub, target);
        }
    }
}
