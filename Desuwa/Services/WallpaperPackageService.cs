using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

internal sealed class WallpaperPackageService(SceneLibrary scenes, AssetLibrary assets, PrefabLibrary prefabs) {
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, MaxDepth = 256 };
    static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 256, AllowDuplicateProperties = false };
    static readonly string? AppVersion = typeof(WallpaperPackageService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(WallpaperPackageService).Assembly.GetName().Version?.ToString();

    internal Task<PackageExportPlan> InspectExportAsync(string presetId, CancellationToken token) =>
        Task.Run(() => InspectExportCore(presetId, token), token);

    PackageExportPlan InspectExportCore(string presetId, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var preset = scenes.Presets.FirstOrDefault(p => p.Id == presetId)
            ?? throw new IOException("找不到要导出的壁纸。");
        var snapshot = scenes.ReadSnapshot(presetId);
        var rootNode = ParseObject(snapshot, "场景文件无效。");
        int schemaVersion = rootNode["schemaVersion"]?.GetValue<int>()
            ?? throw new InvalidDataException("场景文件缺少版本号。");
        if (schemaVersion < 1)
            throw new InvalidDataException("场景版本号无效。");
        if (schemaVersion > SceneSerializer.CurrentVersion)
            throw new IOException($"暂不支持导出更高版本的壁纸场景（v{schemaVersion}）。");

        if (schemaVersion < SceneSerializer.CurrentVersion) {
            var serializer = new SceneSerializer(scenes.Registry);
            var upgraded = serializer.Deserialize(snapshot);
            snapshot = serializer.Serialize(upgraded);
            rootNode = ParseObject(snapshot, "升级场景格式失败。");
        }

        var sceneRoot = rootNode["root"] as JsonObject ?? throw new InvalidDataException("场景缺少根节点。");
        var plugins = new HashSet<string>(StringComparer.Ordinal);
        var managedIds = new HashSet<AssetId>();
        var externalNodes = new List<(JsonObject Node, string Path)>();
        var issues = new List<string>();
        bool hasLegacy = false;
        CollectExportReferences(sceneRoot, rootNode["variables"], plugins, managedIds, externalNodes, issues, ref hasLegacy);

        var bundle = scenes.Bundles.GetBundle(presetId);
        var collectedPrefabs = CollectPrefabs(sceneRoot, bundle, prefabs, plugins, managedIds, externalNodes, issues, ref hasLegacy);
        AssetEntry? ResolveAsset(AssetId id) =>
            bundle?.Assets.FindIncludingRemoved(id)?.Entry ?? assets.FindIncludingRemoved(id)?.Entry;
        string? ResolveAssetPath(AssetId id) =>
            bundle?.Assets.FindIncludingRemoved(id)?.Path ?? assets.FindIncludingRemoved(id)?.Path;

        var externalPaths = externalNodes.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var id in managedIds) {
            token.ThrowIfCancellationRequested();
            if (ResolveAsset(id) is not { } entry || ResolveAssetPath(id) is not { } assetPath) {
                issues.Add($"素材库中找不到引用：{id}");
                continue;
            }
            var exists = entry.IsDirectory ? Directory.Exists(assetPath) : File.Exists(assetPath);
            if (!exists)
                issues.Add($"素材缺失：{entry.Name}");
        }
        foreach (var path in externalPaths) {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path) && !Directory.Exists(path))
                issues.Add($"外部文件缺失：{path}");
        }

        var overrideCount = CountApplicableOverrides(rootNode["variables"], scenes.Overrides.Load(presetId));
        return new PackageExportPlan(preset.Name, externalPaths, issues.ToArray(), hasLegacy, overrideCount);
    }

    internal Task ExportAsync(string presetId, string destinationPath, PackageExportOptions options, CancellationToken token) =>
        Task.Run(() => ExportCoreAsync(presetId, destinationPath, options, token), token);

    async Task ExportCoreAsync(string presetId, string destinationPath, PackageExportOptions options, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var preset = scenes.Presets.FirstOrDefault(p => p.Id == presetId)
            ?? throw new IOException("找不到要导出的壁纸。");
        var snapshot = scenes.ReadSnapshot(presetId);
        var rootNode = ParseObject(snapshot, "场景文件无效。");
        int schemaVersion = rootNode["schemaVersion"]?.GetValue<int>()
            ?? throw new InvalidDataException("场景文件缺少版本号。");
        if (schemaVersion < 1)
            throw new InvalidDataException("场景版本号无效。");
        if (schemaVersion > SceneSerializer.CurrentVersion)
            throw new IOException($"暂不支持导出更高版本的壁纸场景（v{schemaVersion}）。");

        if (schemaVersion < SceneSerializer.CurrentVersion) {
            var serializer = new SceneSerializer(scenes.Registry);
            var upgraded = serializer.Deserialize(snapshot);
            snapshot = serializer.Serialize(upgraded);
            rootNode = ParseObject(snapshot, "升级场景格式失败。");
        }

        var sceneRoot = rootNode["root"] as JsonObject ?? throw new InvalidDataException("场景缺少根节点。");
        var plugins = new HashSet<string>(StringComparer.Ordinal);
        var managedIds = new HashSet<AssetId>();
        var externalNodes = new List<(JsonObject Node, string Path)>();
        var issues = new List<string>();
        bool hasLegacy = false;
        CollectExportReferences(sceneRoot, rootNode["variables"], plugins, managedIds, externalNodes, issues, ref hasLegacy);

        var bundle = scenes.Bundles.GetBundle(presetId);
        var collectedPrefabs = CollectPrefabs(sceneRoot, bundle, prefabs, plugins, managedIds, externalNodes, issues, ref hasLegacy);

        if (issues.Count != 0 && !options.AllowIncomplete)
            throw new IOException(FormatIssues("无法导出完整壁纸包：", issues));

        var fileSources = new Dictionary<string, (string Path, string Extension, long Size)>(StringComparer.OrdinalIgnoreCase);
        var albumMap = new Dictionary<string, PackageAlbum>(StringComparer.OrdinalIgnoreCase);
        var packageAssets = new List<PackageAsset>();
        var missingRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        // Gather all managed assets referenced by the scene and its prefabs (bundle-first, then global).
        foreach (var id in managedIds) {
            token.ThrowIfCancellationRequested();
            var found = bundle?.Assets.FindIncludingRemoved(id) ?? assets.FindIncludingRemoved(id);
            if (found is not { } resolved) {
                issues.Add($"缺少素材引用：{id}");
                missingRefs.Add(id.ToString("D"));
                continue;
            }
            try {
                var (entry, path) = resolved;
                var packaged = await GatherAssetAsync(id.Value, entry.Name, entry.KindId, entry.Tags, path, entry.IsDirectory,
                    slotType: null, fileSources, albumMap, token).ConfigureAwait(false);
                packageAssets.Add(packaged);
                totalBytes += packaged.Size;
                if (totalBytes > WallpaperPackage.MaxTotalBytes)
                    throw new IOException($"壁纸包素材总大小超过限制（{WallpaperPackage.FormatBytes(WallpaperPackage.MaxTotalBytes)}）。");
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
                issues.Add($"{resolved.Entry.Name}：{ex.Message}");
                missingRefs.Add(id.ToString("D"));
            }
        }

        // Snapshot external $file references into package assets without touching the source scene.
        if (externalNodes.Count != 0) {
            var document = new SceneSerializer(scenes.Registry).Deserialize(snapshot);
            var externalTypes = new Dictionary<string, FileSlotType>(StringComparer.Ordinal);
            scenes.Registry.VisitFiles(document, slot => {
                if (slot.Value is FileReference.External ext)
                    externalTypes.TryAdd(ext.Path, slot.Type);
            });
            var externalRemap = new Dictionary<string, FileReference.Managed>(StringComparer.Ordinal);
            foreach (var (node, path) in externalNodes) {
                token.ThrowIfCancellationRequested();
                if (missingRefs.Contains(path))
                    continue;
                if (!externalRemap.TryGetValue(path, out var replacement)) {
                    if (!externalTypes.TryGetValue(path, out var slotType)) {
                        issues.Add($"无法识别外部引用的类型：{path}");
                        missingRefs.Add(path);
                        continue;
                    }
                    try {
                        var full = Path.GetFullPath(path);
                        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
                        if (string.IsNullOrWhiteSpace(name))
                            name = slotType.Name;
                        var kindId = scenes.Registry.FileAssets.FirstOrDefault(k => k.Type == slotType)?.Id;
                        var newId = Guid.NewGuid();
                        var packaged = await GatherAssetAsync(newId, name, kindId, [], full, slotType.IsDirectory,
                            slotType, fileSources, albumMap, token).ConfigureAwait(false);
                        packageAssets.Add(packaged);
                        totalBytes += packaged.Size;
                        if (totalBytes > WallpaperPackage.MaxTotalBytes)
                            throw new IOException($"壁纸包素材总大小超过限制（{WallpaperPackage.FormatBytes(WallpaperPackage.MaxTotalBytes)}）。");
                        replacement = new FileReference.Managed(new AssetId(newId), packaged.Extension);
                        externalRemap.Add(path, replacement);
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
                        issues.Add($"{path}：{ex.Message}");
                        missingRefs.Add(path);
                        continue;
                    }
                }
                node.Remove("$file");
                node["$asset"] = replacement.AssetId.ToString("D");
                node["extension"] = replacement.Extension;
            }
        }

        if (issues.Count != 0 && !options.AllowIncomplete)
            throw new IOException(FormatIssues("无法导出完整壁纸包：", issues));

        VerifyNoExternalLeft(rootNode, options.AllowIncomplete ? missingRefs : null);

        if (options.BakeOverrides)
            BakeOverridesIntoVariables(rootNode["variables"], scenes.Overrides.Load(presetId));

        var packagePrefabs = new List<PackagePrefab>(collectedPrefabs.Count);
        var prefabPayloads = new List<(Guid Id, byte[] Bytes)>(collectedPrefabs.Count);
        foreach (var (prefabId, meta, prefabRoot) in collectedPrefabs) {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(prefabRoot, JsonOptions);
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            packagePrefabs.Add(new PackagePrefab(prefabId, meta.Name, meta.Kind, digest, bytes.Length));
            prefabPayloads.Add((prefabId, bytes));
        }

        var sceneBytes = JsonSerializer.SerializeToUtf8Bytes(rootNode, JsonOptions);
        var cover = options.CoverPng is { Length: > 0 and <= WallpaperPackage.MaxCoverBytes } ? options.CoverPng : null;
        var manifest = new PackageManifest(
            WallpaperPackage.FormatId,
            WallpaperPackage.CurrentFormatVersion,
            SceneSerializer.CurrentVersion,
            preset.Name,
            DateTimeOffset.UtcNow,
            AppVersion,
            cover != null,
            plugins.Order(StringComparer.Ordinal).ToArray(),
            packageAssets.ToArray(),
            albumMap.Values.OrderBy(a => a.Sha256, StringComparer.Ordinal).ToArray(),
            string.IsNullOrWhiteSpace(options.Author) ? null : options.Author.Trim(),
            string.IsNullOrWhiteSpace(options.Description) ? null : options.Description.Trim(),
            missingRefs.Count == 0 ? null : missingRefs.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            hasLegacy,
            packagePrefabs.Count == 0 ? null : packagePrefabs.ToArray());

        var destination = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = $"{destination}.{Guid.NewGuid():N}.tmp";
        try {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             bufferSize: 1, FileOptions.Asynchronous))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true)) {
                await WriteBytesEntryAsync(archive, WallpaperPackage.ManifestEntry,
                    JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions), CompressionLevel.Optimal, token).ConfigureAwait(false);
                await WriteBytesEntryAsync(archive, WallpaperPackage.SceneEntry,
                    sceneBytes, CompressionLevel.Optimal, token).ConfigureAwait(false);
                if (cover != null) {
                    await WriteBytesEntryAsync(archive, WallpaperPackage.CoverEntry,
                        cover, CompressionLevel.NoCompression, token).ConfigureAwait(false);
                }
                foreach (var (sha256, source) in fileSources.OrderBy(p => p.Key, StringComparer.Ordinal)) {
                    token.ThrowIfCancellationRequested();
                    AssetStore.EnsureNotReparsePoint(source.Path);
                    var entry = archive.CreateEntry(WallpaperPackage.FileEntryPath(sha256, source.Extension),
                        WallpaperPackage.CompressionFor(source.Extension));
                    await using var input = AssetStore.OpenRead(source.Path);
                    await using var entryStream = entry.Open();
                    await WallpaperPackage.CopyAndVerifySha256Async(input, entryStream, WallpaperPackage.MaxSingleFileBytes,
                        sha256, token).ConfigureAwait(false);
                }
                foreach (var album in manifest.Albums) {
                    token.ThrowIfCancellationRequested();
                    await WriteBytesEntryAsync(archive, WallpaperPackage.AlbumEntryPath(album.Sha256),
                        JsonSerializer.SerializeToUtf8Bytes(album, JsonOptions), CompressionLevel.Optimal, token).ConfigureAwait(false);
                }
                foreach (var (prefabId, bytes) in prefabPayloads) {
                    token.ThrowIfCancellationRequested();
                    await WriteBytesEntryAsync(archive, WallpaperPackage.PrefabEntryPath(prefabId),
                        bytes, CompressionLevel.Optimal, token).ConfigureAwait(false);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
        } finally {
            TryDeleteFile(temp);
        }
    }

    async Task<PackageAsset> GatherAssetAsync(Guid id, string name, string? kindId, string[] tags, string path,
        bool isDirectory, FileSlotType? slotType,
        Dictionary<string, (string Path, string Extension, long Size)> fileSources,
        Dictionary<string, PackageAlbum> albumMap, CancellationToken token) {
        if (!isDirectory) {
            if (!File.Exists(path))
                throw new FileNotFoundException("文件已缺失。", path);
            AssetStore.EnsureNotReparsePoint(path);
            var ext = WallpaperPackage.NormalizeExtension(Path.GetExtension(path));
            var (sha256, size) = await WallpaperPackage.ComputeFileSha256Async(path, token).ConfigureAwait(false);
            if (size > WallpaperPackage.MaxSingleFileBytes)
                throw new IOException($"文件超过单文件大小限制（{WallpaperPackage.FormatBytes(WallpaperPackage.MaxSingleFileBytes)}）。");
            fileSources.TryAdd(sha256, (path, ext, size));
            var actualExt = fileSources[sha256].Extension;
            return new PackageAsset(id, name, kindId, tags, false, sha256, actualExt, size);
        }

        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException("文件夹已缺失。");
        AssetStore.EnsureNotReparsePoint(path);
        var members = slotType != null
            ? slotType.Scan(path)
            : Directory.EnumerateFiles(path).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToArray();
        if (members.Length == 0)
            throw new IOException("文件夹为空。");

        var entries = new PackageAlbumEntry[members.Length];
        long albumSize = 0;
        for (int i = 0; i < members.Length; i++) {
            token.ThrowIfCancellationRequested();
            var member = members[i];
            AssetStore.EnsureNotReparsePoint(member);
            var ext = WallpaperPackage.NormalizeExtension(Path.GetExtension(member));
            var (sha256, size) = await WallpaperPackage.ComputeFileSha256Async(member, token).ConfigureAwait(false);
            if (size > WallpaperPackage.MaxSingleFileBytes)
                throw new IOException($"合集成员超过大小限制（{WallpaperPackage.FormatBytes(WallpaperPackage.MaxSingleFileBytes)}）。");
            fileSources.TryAdd(sha256, (member, ext, size));
            entries[i] = new PackageAlbumEntry(sha256, fileSources[sha256].Extension);
            albumSize += size;
        }
        var albumHash = WallpaperPackage.ComputeAlbumSha256(entries.Select(e => e.Sha256));
        albumMap.TryAdd(albumHash, new PackageAlbum(albumHash, entries));
        return new PackageAsset(id, name, kindId, tags, true, albumHash, string.Empty, albumSize);
    }

    internal Task<PackageInspection> InspectAsync(string packagePath, CancellationToken token) =>
        Task.Run(() => InspectCoreAsync(packagePath, token), token);

    async Task<PackageInspection> InspectCoreAsync(string packagePath, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        await using var stream = AssetStore.OpenRead(packagePath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = IndexArchive(archive);
        var manifest = await ReadManifestAsync(entries, token).ConfigureAwait(false);
        var sceneBytes = await ReadRequiredBytesAsync(entries, WallpaperPackage.SceneEntry, WallpaperPackage.MaxJsonBytes, token).ConfigureAwait(false);
        var sceneRoot = ParseObject(sceneBytes, "壁纸包中的场景文件无效。");
        ValidatePackageScene(sceneRoot, manifest);

        var missingPlugins = manifest.Plugins
            .Where(type => scenes.Registry.Find(type) == null)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Bitmap? cover = null;
        if (manifest.HasCover && entries.TryGetValue(WallpaperPackage.CoverEntry, out var coverEntry)) {
            try {
                var coverBytes = await WallpaperPackage.ReadBoundedEntryAsync(coverEntry, WallpaperPackage.MaxCoverBytes,
                    checkExpansion: false, token).ConfigureAwait(false);
                using var ms = new MemoryStream(coverBytes, writable: false);
                cover = new Bitmap(ms);
            } catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException) {
                cover?.Dispose();
                cover = null;
            }
        }

        // Compute deduplicated payload bytes across unique file digests.
        var fileSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        int fileCount = 0;
        int albumCount = 0;
        foreach (var asset in manifest.Assets) {
            if (asset.IsDirectory) {
                albumCount++;
            } else {
                fileCount++;
                fileSizes.TryAdd(asset.Sha256, asset.Size);
            }
        }
        long totalBytes = fileSizes.Values.Sum();
        // If albums reference members outside manifest.Assets, fall back to archive lengths for those entries.
        foreach (var album in manifest.Albums) {
            foreach (var member in album.Entries) {
                if (!fileSizes.ContainsKey(member.Sha256) &&
                    entries.TryGetValue(WallpaperPackage.FileEntryPath(member.Sha256, member.Extension), out var zipEntry)) {
                    fileSizes.Add(member.Sha256, zipEntry.Length);
                    totalBytes += zipEntry.Length;
                }
            }
        }

        return new PackageInspection(manifest, cover, missingPlugins, totalBytes, fileCount, albumCount);
    }

    internal Task<ScenePresetInfo> ImportAsync(string packagePath, PackageImportOptions options, CancellationToken token) =>
        Task.Run(() => ImportCoreAsync(packagePath, options, token), token);

    async Task<ScenePresetInfo> ImportCoreAsync(string packagePath, PackageImportOptions options, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        await using var stream = AssetStore.OpenRead(packagePath);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = IndexArchive(archive);
        var manifest = await ReadManifestAsync(entries, token).ConfigureAwait(false);
        var sceneBytes = await ReadRequiredBytesAsync(entries, WallpaperPackage.SceneEntry, WallpaperPackage.MaxJsonBytes, token).ConfigureAwait(false);
        var sceneNode = ParseObject(sceneBytes, "壁纸包中的场景文件无效。");
        ValidatePackageScene(sceneNode, manifest);

        // Index package file entries by SHA-256 and reject conflicting duplicate hashes.
        var fileEntries = new Dictionary<string, (ZipArchiveEntry Entry, string Extension)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, entry) in entries) {
            if (!path.StartsWith("assets/files/", StringComparison.OrdinalIgnoreCase))
                continue;
            var parts = path.Split('/');
            if (parts is not ["assets", "files", var hash, var fileName] || !WallpaperPackage.IsValidSha256(hash) ||
                !fileName.StartsWith("media", StringComparison.Ordinal))
                throw new InvalidDataException($"壁纸包包含未知文件路径：{path}");
            var ext = WallpaperPackage.NormalizeExtension(fileName["media".Length..]);
            if (!fileName.Equals("media" + ext, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"壁纸包包含无效文件名：{path}");
            if (!fileEntries.TryAdd(hash, (entry, ext)))
                throw new InvalidDataException($"壁纸包包含重复的素材摘要：{hash}");
        }

        // Collect all required file digests before writing anything to disk.
        var neededFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var albumDefs = new Dictionary<string, PackageAlbum>(StringComparer.OrdinalIgnoreCase);
        foreach (var album in manifest.Albums) {
            if (!WallpaperPackage.IsValidSha256(album.Sha256) || album.Entries == null || album.Entries.Length == 0)
                throw new InvalidDataException("壁纸包中的合集定义无效。");
            var albumBytes = await ReadRequiredBytesAsync(entries, WallpaperPackage.AlbumEntryPath(album.Sha256),
                WallpaperPackage.MaxJsonBytes, token).ConfigureAwait(false);
            var stored = JsonSerializer.Deserialize<PackageAlbum>(albumBytes)
                ?? throw new InvalidDataException("合集清单无法读取。");
            if (!stored.Sha256.Equals(album.Sha256, StringComparison.OrdinalIgnoreCase) || stored.Entries == null ||
                stored.Entries.Length != album.Entries.Length)
                throw new InvalidDataException("合集清单与主清单不一致。");
            if (!WallpaperPackage.ComputeAlbumSha256(stored.Entries.Select(e => e.Sha256))
                    .Equals(album.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("合集摘要校验失败。");
            foreach (var member in stored.Entries) {
                if (!fileEntries.ContainsKey(member.Sha256))
                    throw new InvalidDataException($"壁纸包缺少合集成员：{member.Sha256}");
                neededFiles.Add(member.Sha256);
            }
            if (!albumDefs.TryAdd(album.Sha256, stored))
                throw new InvalidDataException($"壁纸包包含重复合集：{album.Sha256}");
        }

        foreach (var asset in manifest.Assets) {
            if (asset.IsDirectory) {
                if (!albumDefs.ContainsKey(asset.Sha256))
                    throw new InvalidDataException($"壁纸包缺少合集清单：{asset.Name}");
            } else {
                if (!fileEntries.ContainsKey(asset.Sha256))
                    throw new InvalidDataException($"壁纸包缺少素材文件：{asset.Name}");
                neededFiles.Add(asset.Sha256);
            }
        }

        // Always import into an isolated scene bundle so global libraries are never polluted.
        var newSceneId = SceneLibrary.GenerateId();
        var targetBundle = scenes.Bundles.EnsureBundle(newSceneId);
        var targetAssets = targetBundle.Assets;
        var targetPrefabs = targetBundle.Prefabs;

        try {
            // Stream and SHA-256 verify each unique payload into the scene bundle's AssetStore.
            var storedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            long importedBytes = 0;
            foreach (var hash in neededFiles.Order(StringComparer.Ordinal)) {
                token.ThrowIfCancellationRequested();
                var (zipEntry, ext) = fileEntries[hash];
                var remaining = WallpaperPackage.MaxTotalBytes - importedBytes;
                if (remaining <= 0)
                    throw new IOException($"壁纸包解压大小超过限制（{WallpaperPackage.FormatBytes(WallpaperPackage.MaxTotalBytes)}）。");
                await using var input = zipEntry.Open();
                var localPath = await targetAssets.Store.StoreFileVerifiedAsync(input, ext, hash,
                    Math.Min(WallpaperPackage.MaxSingleFileBytes, remaining), token).ConfigureAwait(false);
                importedBytes += new FileInfo(localPath).Length;
                storedFiles.Add(hash, localPath);
            }

            var wallName = string.IsNullOrWhiteSpace(options.Name) ? manifest.Name : options.Name.Trim();

            // Register each logical asset in the isolated scene bundle and build remapping table.
            var remap = new Dictionary<Guid, FileReference.Managed>();
            foreach (var asset in manifest.Assets) {
                token.ThrowIfCancellationRequested();
                FileReference.Managed reference;
                if (asset.IsDirectory) {
                    var album = albumDefs[asset.Sha256];
                    var memberPaths = Array.ConvertAll(album.Entries, m => storedFiles[m.Sha256]);
                    reference = await targetAssets.ImportPackageAlbumAsync(asset.Name, memberPaths, asset.KindId, asset.Tags, null, token)
                        .ConfigureAwait(false);
                } else {
                    reference = await targetAssets.ImportPackageAssetAsync(asset.Name, storedFiles[asset.Sha256], asset.KindId, asset.Tags, null, token)
                        .ConfigureAwait(false);
                }
                remap.Add(asset.Id, reference);
            }

            // Import bundled prefabs into the scene bundle, rewriting their internal $asset IDs.
            if (manifest.Prefabs is { Length: > 0 } packagedPrefabs) {
                foreach (var p in packagedPrefabs) {
                    token.ThrowIfCancellationRequested();
                    var pBytes = await ReadRequiredBytesAsync(entries, WallpaperPackage.PrefabEntryPath(p.Id),
                        WallpaperPackage.MaxJsonBytes, token).ConfigureAwait(false);
                    var actualDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pBytes));
                    if (!actualDigest.Equals(p.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"壁纸包中的预置校验失败：{p.Name}");
                    var pRoot = ParseObject(pBytes, $"预置文件无效：{p.Name}");
                    if (pRoot["content"] != null)
                        RewriteAssetIds(pRoot["content"]!, remap);
                    targetPrefabs.SaveRaw(p.Id, p.Name, PrefabSerializer.ParseKind(p.Kind),
                        JsonSerializer.SerializeToUtf8Bytes(pRoot, JsonOptions));
                }
            }

            // Pure JSON AST rewrite preserves opaque state of uninstalled plugins.
            sceneNode["id"] = Guid.NewGuid().ToString("D");
            RewriteAssetIds(sceneNode, remap);
            var rewritten = JsonSerializer.SerializeToUtf8Bytes(sceneNode, JsonOptions);

            // Validate final scene can be parsed by SceneSerializer (unknown plugin types become IMissingModel).
            _ = new SceneSerializer(scenes.Registry).Deserialize(rewritten);
            return scenes.ImportSnapshotWithId(newSceneId, rewritten, wallName);
        } catch {
            scenes.Bundles.Delete(newSceneId);
            throw;
        }
    }

    static Dictionary<string, ZipArchiveEntry> IndexArchive(ZipArchive archive) {
        if (archive.Entries.Count > WallpaperPackage.MaxEntries)
            throw new InvalidDataException("壁纸包内文件数量过多。");
        var result = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries) {
            if (WallpaperPackage.IsUnixSymlink(entry))
                throw new InvalidDataException("壁纸包不允许包含符号链接。");
            var name = entry.FullName;
            if (entry.Name.Length == 0 && entry.Length == 0 && name.EndsWith('/')) {
                var trimmed = name.TrimEnd('/');
                if (trimmed.Length != 0 && !WallpaperPackage.IsSafeEntryName(trimmed))
                    throw new InvalidDataException($"壁纸包包含不安全路径：{name}");
                continue;
            }
            if (!WallpaperPackage.IsSafeEntryName(name))
                throw new InvalidDataException($"壁纸包包含不安全路径：{name}");
            if (!IsAllowedEntry(name))
                throw new InvalidDataException($"壁纸包包含未知条目：{name}");
            if (!result.TryAdd(name, entry))
                throw new InvalidDataException($"壁纸包包含重复条目：{name}");
        }
        return result;
    }

    static bool IsAllowedEntry(string name) =>
        name is WallpaperPackage.ManifestEntry or WallpaperPackage.SceneEntry or WallpaperPackage.CoverEntry
        || name.StartsWith("assets/files/", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("assets/albums/", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("prefabs/", StringComparison.OrdinalIgnoreCase);

    static async Task<PackageManifest> ReadManifestAsync(Dictionary<string, ZipArchiveEntry> entries, CancellationToken token) {
        var bytes = await ReadRequiredBytesAsync(entries, WallpaperPackage.ManifestEntry, WallpaperPackage.MaxJsonBytes, token)
            .ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<PackageManifest>(bytes)
            ?? throw new InvalidDataException("无法解析壁纸包清单 manifest.json。");
        if (manifest.Format != WallpaperPackage.FormatId)
            throw new InvalidDataException("不是有效的 Desuwa 壁纸包。");
        if (manifest.FormatVersion != WallpaperPackage.CurrentFormatVersion)
            throw new InvalidDataException($"不支持的壁纸包格式版本：v{manifest.FormatVersion}。");
        if (manifest.SceneSchemaVersion < 1 || manifest.SceneSchemaVersion > SceneSerializer.CurrentVersion)
            throw new InvalidDataException($"不支持的场景格式版本：v{manifest.SceneSchemaVersion}，请先更新 Desuwa。");
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Plugins == null || manifest.Assets == null || manifest.Albums == null)
            throw new InvalidDataException("壁纸包清单缺少必要字段。");
        var seenIds = new HashSet<Guid>();
        foreach (var asset in manifest.Assets) {
            if (asset == null || asset.Id == Guid.Empty || !seenIds.Add(asset.Id) ||
                string.IsNullOrWhiteSpace(asset.Name) || asset.Tags == null ||
                !WallpaperPackage.IsValidSha256(asset.Sha256) || asset.Size < 0)
                throw new InvalidDataException("壁纸包清单中的素材条目无效。");
            _ = WallpaperPackage.NormalizeExtension(asset.Extension);
        }
        return manifest;
    }

    static async Task<byte[]> ReadRequiredBytesAsync(Dictionary<string, ZipArchiveEntry> entries, string name,
        int maxBytes, CancellationToken token) {
        if (!entries.TryGetValue(name, out var entry))
            throw new InvalidDataException($"壁纸包缺少必需文件：{name}");
        return await WallpaperPackage.ReadBoundedEntryAsync(entry, maxBytes, checkExpansion: true, token).ConfigureAwait(false);
    }

    static JsonObject ParseObject(byte[] utf8, string error) {
        var node = JsonNode.Parse(utf8, documentOptions: ParseOptions) as JsonObject;
        return node ?? throw new InvalidDataException(error);
    }

    static void ValidatePackageScene(JsonObject sceneNode, PackageManifest manifest) {
        int version = sceneNode["schemaVersion"]?.GetValue<int>()
            ?? throw new InvalidDataException("壁纸包场景缺少版本号。");
        if (version < 1 || version > SceneSerializer.CurrentVersion)
            throw new InvalidDataException($"不支持的场景格式版本：v{version}。");
        if (sceneNode["root"] is not JsonObject root)
            throw new InvalidDataException("壁纸包场景缺少根节点。");

        var declared = manifest.Assets.Select(a => a.Id).ToHashSet();
        var missingAllowed = manifest.MissingAssets?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var missing = new List<string>();
        Check(root);
        Scan(sceneNode["variables"]);
        if (missing.Count != 0)
            throw new InvalidDataException(FormatIssues("壁纸包场景引用无效：", missing));

        void Check(JsonObject element) {
            CheckRecord(element);
            if (element["modifiers"] is JsonArray modifiers)
                foreach (var mod in modifiers.OfType<JsonObject>())
                    CheckRecord(mod);
            if (element["children"] is JsonArray children)
                foreach (var child in children.OfType<JsonObject>())
                    Check(child);
            if (element["arrangement"] is JsonObject arrangement)
                CheckLayout(arrangement);
            if (element["inactiveArrangements"] is JsonArray inactive)
                foreach (var layout in inactive.OfType<JsonObject>())
                    CheckLayout(layout);

            void CheckLayout(JsonObject layout) {
                CheckRecord(layout);
                if (layout["placements"] is JsonArray placements)
                    foreach (var p in placements.OfType<JsonObject>())
                        CheckRecord(p);
            }
        }

        void CheckRecord(JsonObject record) {
            Scan(record["state"]);
            Scan(record["drivers"]);
        }

        void Scan(JsonNode? node) {
            if (node is JsonArray array) {
                foreach (var item in array)
                    Scan(item);
                return;
            }
            if (node is not JsonObject obj)
                return;
            if (obj.TryGetPropertyValue("$file", out var fileNode)) {
                var filePath = fileNode is JsonValue fv && fv.TryGetValue<string>(out var rawPath) ? rawPath : null;
                if (filePath != null && (missingAllowed.Contains(filePath) || manifest.HasLegacyAssets))
                    return;
                missing.Add("包含未打包的外部文件引用（$file）");
                return;
            }
            if (obj.TryGetPropertyValue("$asset", out var idNode)) {
                if (idNode is not JsonValue v || !v.TryGetValue<string>(out var text) ||
                    !Guid.TryParse(text, out var id) || id == Guid.Empty) {
                    missing.Add("无效的 $asset 标识");
                    return;
                }
                if (!declared.Contains(id) && !missingAllowed.Contains(id.ToString("D")))
                    missing.Add($"未声明的素材 {id:D}");
                return;
            }
            foreach (var pair in obj)
                Scan(pair.Value);
        }
    }

    static void CollectExportReferences(JsonObject root, JsonNode? variables, HashSet<string> plugins, HashSet<AssetId> managed,
        List<(JsonObject Node, string Path)> external, List<string> issues, ref bool hasLegacy) {
        bool legacyFound = false;
        VisitElement(root);
        Scan(variables);
        hasLegacy = legacyFound;

        void VisitElement(JsonObject element) {
            VisitRecord(element);
            if (element["modifiers"] is JsonArray modifiers)
                foreach (var mod in modifiers.OfType<JsonObject>())
                    VisitRecord(mod);
            if (element["children"] is JsonArray children)
                foreach (var child in children.OfType<JsonObject>())
                    VisitElement(child);
            if (element["arrangement"] is JsonObject arrangement)
                VisitLayout(arrangement);
            if (element["inactiveArrangements"] is JsonArray inactive)
                foreach (var layout in inactive.OfType<JsonObject>())
                    VisitLayout(layout);

            void VisitLayout(JsonObject layout) {
                VisitRecord(layout);
                if (layout["placements"] is JsonArray placements)
                    foreach (var p in placements.OfType<JsonObject>())
                        ScanRecord(p);
            }
        }

        void ScanRecord(JsonObject record) {
            Scan(record["state"]);
            Scan(record["drivers"]);
        }

        void VisitRecord(JsonObject record) {
            var type = record["type"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(type))
                plugins.Add(type);
            if (record["$legacyAssets"]?.GetValue<bool>() == true) {
                legacyFound = true;
                issues.Add($"组件「{type ?? "未知"}」包含旧版未标记状态（需先安装对应插件升级后导出）");
                return;
            }
            ScanRecord(record);
        }

        void Scan(JsonNode? node) {
            if (node is JsonArray array) {
                foreach (var item in array)
                    Scan(item);
                return;
            }
            if (node is not JsonObject obj)
                return;
            if (obj.TryGetPropertyValue("$asset", out var assetNode)) {
                if (assetNode is JsonValue v && v.TryGetValue<string>(out var text) &&
                    Guid.TryParse(text, out var id) && id != Guid.Empty)
                    managed.Add(new AssetId(id));
                else
                    issues.Add("发现无效的 $asset 标识");
                return;
            }
            if (obj.TryGetPropertyValue("$file", out var fileNode)) {
                if (fileNode is JsonValue v && v.TryGetValue<string>(out var path) && !string.IsNullOrWhiteSpace(path))
                    external.Add((obj, path));
                else
                    issues.Add("发现无效的 $file 路径");
                return;
            }
            if (obj.ContainsKey("id") && obj["operation"] is JsonValue operation &&
                operation.TryGetValue<string>(out var operationId) && operationId != Desuwa.Framework.Driving.DriverSources.Variable)
                plugins.Add(operationId);
            foreach (var pair in obj)
                Scan(pair.Value);
        }
    }

    static void VerifyNoExternalLeft(JsonObject root, HashSet<string>? allowedMissing) {
        var remaining = new List<string>();
        Scan(root);
        if (remaining.Count != 0)
            throw new InvalidDataException("导出失败：场景中仍存在未转换的外部引用。");

        void Scan(JsonNode? node) {
            if (node is JsonArray array) {
                foreach (var item in array)
                    Scan(item);
            } else if (node is JsonObject obj) {
                if (obj.TryGetPropertyValue("$file", out var value)) {
                    var path = value is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
                    if (path == null || allowedMissing == null || !allowedMissing.Contains(path))
                        remaining.Add("$file");
                }
                foreach (var pair in obj)
                    Scan(pair.Value);
            }
        }
    }

    static List<(Guid Id, PrefabIndexRow Meta, JsonObject Root)> CollectPrefabs(
        JsonObject sceneRoot,
        SceneBundle? bundle,
        PrefabLibrary globalPrefabs,
        HashSet<string> plugins,
        HashSet<AssetId> managedIds,
        List<(JsonObject Node, string Path)> externalNodes,
        List<string> issues,
        ref bool hasLegacy) {
        var result = new List<(Guid, PrefabIndexRow, JsonObject)>();
        var seen = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        EnqueuePrefabIds(sceneRoot, seen, queue);

        while (queue.Count > 0) {
            var id = queue.Dequeue();
            var meta = bundle?.Prefabs.FindMeta(id) ?? globalPrefabs.FindMeta(id);
            var raw = bundle?.Prefabs.ReadRawBytes(id) ?? globalPrefabs.ReadRawBytes(id);
            if (meta == null || raw == null) {
                issues.Add($"缺少预置引用：{id:D}");
                continue;
            }
            JsonObject pRoot;
            try {
                pRoot = ParseObject(raw, $"预置文件无效：{meta.Name}");
            } catch (InvalidDataException ex) {
                issues.Add(ex.Message);
                continue;
            }
            if (pRoot["content"] is JsonObject content && content["root"] is JsonObject contentRoot) {
                CollectExportReferences(contentRoot, content["variables"], plugins, managedIds, externalNodes, issues, ref hasLegacy);
                EnqueuePrefabIds(contentRoot, seen, queue);
            }
            result.Add((id, meta, pRoot));
        }
        return result;
    }

    static void EnqueuePrefabIds(JsonNode? node, HashSet<Guid> seen, Queue<Guid> queue) {
        if (node is JsonArray array) {
            foreach (var item in array)
                EnqueuePrefabIds(item, seen, queue);
            return;
        }
        if (node is not JsonObject obj)
            return;
        if (obj["type"] is JsonValue typeVal && typeVal.TryGetValue<string>(out var typeId) &&
            typeId == PrefabPlugin.ElementTypeId &&
            obj["state"] is JsonObject state &&
            state["prefabId"] is JsonValue idVal && idVal.TryGetValue<string>(out var idText) &&
            Guid.TryParse(idText, out var id) && id != Guid.Empty && seen.Add(id)) {
            queue.Enqueue(id);
        }
        foreach (var pair in obj)
            EnqueuePrefabIds(pair.Value, seen, queue);
    }

    static void RewriteAssetIds(JsonNode root, Dictionary<Guid, FileReference.Managed> remap) {
        Visit(root);

        void Visit(JsonNode? node) {
            if (node is JsonArray array) {
                foreach (var item in array)
                    Visit(item);
                return;
            }
            if (node is not JsonObject obj)
                return;
            if (obj.TryGetPropertyValue("$asset", out var idNode) &&
                idNode is JsonValue v && v.TryGetValue<string>(out var text) && Guid.TryParse(text, out var oldId)) {
                if (remap.TryGetValue(oldId, out var target)) {
                    obj["$asset"] = target.AssetId.ToString("D");
                    if (obj.ContainsKey("extension"))
                        obj["extension"] = target.Extension;
                }
                return;
            }
            foreach (var pair in obj)
                Visit(pair.Value);
        }
    }

    static async Task WriteBytesEntryAsync(ZipArchive archive, string name, byte[] bytes, CompressionLevel level,
        CancellationToken token) {
        var entry = archive.CreateEntry(name, level);
        await using var stream = entry.Open();
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    static int CountApplicableOverrides(JsonNode? variablesNode, IReadOnlyDictionary<Guid, DriverValue> overrides) {
        if (overrides.Count == 0 || variablesNode is not JsonArray variables)
            return 0;
        int count = 0;
        foreach (var item in variables.OfType<JsonObject>()) {
            if (TryMatchOverride(item, overrides, out _, out _))
                count++;
        }
        return count;
    }

    static void BakeOverridesIntoVariables(JsonNode? variablesNode, IReadOnlyDictionary<Guid, DriverValue> overrides) {
        if (overrides.Count == 0 || variablesNode is not JsonArray variables)
            return;
        foreach (var item in variables.OfType<JsonObject>()) {
            if (TryMatchOverride(item, overrides, out var kind, out var value))
                item["value"] = DriverCodec.EncodeValue(value, kind);
        }
    }

    static bool TryMatchOverride(JsonObject variableObj, IReadOnlyDictionary<Guid, DriverValue> overrides,
        out DriverValueKind kind, out DriverValue value) {
        kind = default;
        value = default;
        if (variableObj["exposed"] is not JsonValue exposedVal || !exposedVal.TryGetValue<bool>(out var exposed) || !exposed)
            return false;
        if (variableObj["id"] is not JsonValue idVal || !idVal.TryGetValue<string>(out var idText) || !Guid.TryParse(idText, out var id))
            return false;
        if (!overrides.TryGetValue(id, out value))
            return false;
        if (variableObj["kind"] is not JsonValue kindVal || !kindVal.TryGetValue<string>(out var kindName))
            return false;
        try {
            kind = DriverCodec.ParseValueKind(kindName);
        } catch (JsonException) {
            return false;
        }
        return value.Kind == kind;
    }

    static string FormatIssues(string prefix, List<string> issues) {
        const int maxShown = 6;
        var summary = string.Join("\n", issues.Take(maxShown).Select(i => $"• {i}"));
        if (issues.Count > maxShown)
            summary += $"\n……以及其他 {issues.Count - maxShown} 项";
        return $"{prefix}\n{summary}";
    }

    static void TryDeleteFile(string path) {
        try {
            File.Delete(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort cleanup of our own staging file.
        }
    }
}
