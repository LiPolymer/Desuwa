using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed record WallpaperSource(FileSceneFactory? Factory, string Name, string[] Paths, bool IsPackage = false);

internal sealed record MediaReference(FileSlotType Type, FileReference Source, string Path) {
    internal bool Missing => Path.Length == 0 || !Type.Exists(Path);

    internal static MediaReference[] Collect(PluginRegistry registry, Element root, AssetLibrary assets) {
        var references = new HashSet<MediaReference>();
        registry.VisitFiles(root, slot => {
            if (slot.Value is { } source)
                references.Add(new MediaReference(slot.Type, source, assets.Resolve(source) ?? string.Empty));
        });
        return [.. references];
    }

    internal bool Replace(PluginRegistry registry, Element root, FileReference replacement) {
        var changed = false;
        registry.VisitFiles(root, slot => {
            if (slot.Type == Type && slot.Value == Source) {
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
            var album = registry.FileScenes.FirstOrDefault(f => f.Type.MemberType is { } member && paths.All(member.Accepts))
                ?? throw new IOException("批量添加仅支持将同类文件制作为合集。视频、文件夹和场景请逐个添加。");
            return new WallpaperSource(album, $"{album.Type.MemberType!.Name}轮播", paths);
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
        var factory = registry.FileScenes.FirstOrDefault(f => f.Type.IsDirectory == folder && f.Type.Accepts(path))
            ?? throw new IOException("没有插件支持使用此文件创建壁纸。");
        return new WallpaperSource(factory, name, paths);
    }

    internal async Task<SceneDocument> CreateAsync(WallpaperSource source, bool managed, CancellationToken token) {
        var factory = source.Factory ?? throw new ArgumentException("场景文件应直接导入。", nameof(source));
        var path = Path.GetFullPath(source.Paths[0]);
        FileReference reference;
        if (source.Paths.Length > 1) {
            if (!managed)
                throw new IOException("多张散图需要复制到素材库。要引用原件，请选择图片文件夹。");
            reference = await AssetImport.ImportAlbumAsync(assets, source.Name, source.Paths, factory.Type.MemberType!, token);
        } else if (managed) {
            reference = await AssetImport.ImportAsync(assets, path, factory.Type, token);
        } else {
            await factory.Type.ValidateAsync(path, token);
            reference = new FileReference.External(path);
        }
        return factory.Create(reference, source.Name);
    }
}

internal static class AssetImport {

    internal static async Task<FileReference.Managed> ImportAsync(AssetLibrary library, string path, FileSlotType type,
        CancellationToken token, Guid? groupId = null) {
        if (type.IsDirectory) {
            var files = await Task.Run(() => type.Scan(path), token);
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            return await ImportAlbumCoreAsync(library, name.Length == 0 ? type.Name : name, files, type, token, groupId);
        }
        await type.ValidateAsync(path, token);
        return await library.ImportAsync(path, token, type, groupId);
    }

    internal static Task<FileReference.Managed> ImportAlbumAsync(AssetLibrary library, string name, string[] files,
        FileSlotType member, CancellationToken token, Guid? groupId = null) =>
        ImportAlbumCoreAsync(library, name, files, member, token, groupId);

    static async Task<FileReference.Managed> ImportAlbumCoreAsync(AssetLibrary library, string name, string[] files,
        FileSlotType type, CancellationToken token, Guid? groupId) {
        var member = type.MemberType ?? type;
        if (files.Length == 0)
            throw new IOException($"文件夹中没有可用的{member.Name}。");
        // A managed snapshot, unlike a live folder, must not silently drop unreadable entries.
        foreach (var file in files) {
            token.ThrowIfCancellationRequested();
            try {
                await member.ValidateAsync(file, token);
            } catch (Exception ex) when (ex is IOException or InvalidDataException) {
                throw new IOException($"无法添加 {Path.GetFileName(file)}：{ex.Message}", ex);
            }
        }
        return await library.ImportAlbumAsync(name, files, token, type, groupId);
    }
}
