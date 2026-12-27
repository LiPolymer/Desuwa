using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed record WallpaperSource(FileSceneFactory? Factory, string Name, string[] Paths, bool IsPackage = false,
    CollectionSceneFactory? Collection = null) {
    internal bool IsScene => Factory == null && Collection == null && !IsPackage;
}

internal sealed record MediaReference(FileSlotType Type, FileReference Source, string Path) {
    internal bool Missing => Path.Length == 0 || !Type.Exists(Path);

    internal static MediaReference[] Collect(PluginRegistry registry, SceneDocument document, IFileResolver resolver) {
        var references = new HashSet<MediaReference>();
        registry.VisitFiles(document, slot => {
            if (slot.Value is { } source)
                references.Add(new MediaReference(slot.Type, source, resolver.Resolve(source) ?? string.Empty));
        });
        return [.. references];
    }

    internal bool Replace(PluginRegistry registry, SceneDocument document, FileReference replacement) {
        var changed = false;
        registry.VisitFiles(document, slot => {
            if ((slot.Type == Type || Type.MemberType != null && slot.Type.MemberType == Type.MemberType) && slot.Value == Source) {
                slot.Set(replacement);
                changed = true;
            }
        });
        return changed;
    }
}

internal sealed class WallpaperMedia(PluginRegistry registry, AssetLibrary assets) {
    internal IReadOnlyList<FilePickerFileType> Filters { get; } = BuildFilters(registry);

    static FilePickerFileType[] BuildFilters(PluginRegistry registry) {
        var filters = registry.FileScenes.Where(f => !f.Type.IsDirectory).Select(f => f.Type.Filter)
            .Append(new FilePickerFileType("Desuwa 壁纸包") { Patterns = ["*.desu.zip"] })
            .Append(new FilePickerFileType("Desuwa 场景") { Patterns = ["*.json"] }).ToArray();
        var all = new FilePickerFileType("壁纸素材与场景") {
            Patterns = filters.SelectMany(f => f.Patterns ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        };
        return [all, .. filters];
    }

    internal WallpaperSource Identify(string[] paths) {
        if (paths.Length == 0 || paths.Any(string.IsNullOrWhiteSpace))
            throw new IOException("请选择本地文件或文件夹。");
        if (paths.Length > 1) {
            var collection = registry.CollectionScenes.FirstOrDefault(f => paths.All(f.Constraint.Files.Accepts))
                ?? throw new IOException("请选择同一轮播类型支持的文件。");
            return new WallpaperSource(null, $"{collection.Constraint.Name}轮播", paths, Collection: collection);
        }
        var path = Path.TrimEndingDirectorySeparator(paths[0]);
        var folder = Directory.Exists(path);
        var name = folder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name))
            name = "新建壁纸";
        if (!folder && WallpaperPackage.IsPackagePath(path)) {
            var fileName = Path.GetFileName(path);
            var packageName = fileName[..^WallpaperPackage.Extension.Length];
            return new WallpaperSource(null, string.IsNullOrWhiteSpace(packageName) ? "导入的壁纸" : packageName, paths, IsPackage: true);
        }
        if (!folder && Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            return new WallpaperSource(null, name, paths);
        if (folder) {
            var collection = registry.CollectionScenes.FirstOrDefault() ?? throw new IOException("没有支持集合的壁纸插件。");
            return new WallpaperSource(null, name, paths, Collection: collection);
        }
        var factory = registry.FileScenes.FirstOrDefault(f => f.Type.Accepts(path))
            ?? throw new IOException("没有插件支持使用此文件创建壁纸。");
        return new WallpaperSource(factory, name, paths);
    }

    internal async Task<SceneDocument> CreateAsync(WallpaperSource source, bool managed, CancellationToken token) {
        var path = Path.GetFullPath(source.Paths[0]);
        if (source.Collection is { } collection) {
            var type = collection.Constraint.Files;
            var files = source.Paths;
            if (files.Length == 1) {
                var folder = new FileSlotType(type.Name, type);
                if (!managed) {
                    await folder.ValidateAsync(path, token);
                    return collection.Create(new ResourceCollection.Folder(path), source.Name);
                }
                files = await Task.Run(() => folder.Scan(path), token);
            }
            var snapshot = await AssetImport.SnapshotAsync(assets, files, type, managed ? source.Name : null, token);
            return collection.Create(snapshot, source.Name);
        }
        var factory = source.Factory ?? throw new ArgumentException("场景文件应直接导入。", nameof(source));
        await factory.Type.ValidateAsync(path, token);
        FileReference reference = managed ? await assets.ImportAsync(path, token, factory.Type) : new FileReference.External(path);
        return factory.Create(reference, source.Name);
    }
}

internal static class AssetImport {
    internal static async Task<ResourceCollection.Snapshot> SnapshotAsync(AssetLibrary assets, string[] files,
        FileSlotType type, string? groupName, CancellationToken token) {
        if (files.Length == 0) throw new IOException($"找不到可用的{type.Name}。");
        foreach (var file in files) await type.ValidateAsync(file, token);
        Guid? group = groupName == null ? null : await assets.EnsureGroupAsync(null, groupName, token);
        var items = System.Collections.Immutable.ImmutableArray.CreateBuilder<FileReference>(files.Length);
        foreach (var file in files) {
            token.ThrowIfCancellationRequested();
            items.Add(group != null ? await assets.ImportAsync(file, token, type, group) : new FileReference.External(Path.GetFullPath(file)));
        }
        return new ResourceCollection.Snapshot(items.MoveToImmutable());
    }
    internal static async Task<FileReference.Managed> ImportAsync(AssetLibrary library, string path, FileSlotType type,
        CancellationToken token, Guid? groupId = null) {
        await type.ValidateAsync(path, token);
        return await library.ImportAsync(path, token, type, groupId);
    }
}
