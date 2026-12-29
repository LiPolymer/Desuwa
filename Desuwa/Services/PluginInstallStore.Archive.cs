using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal sealed partial class PluginInstallStore {
    const int MaxPluginManifestBytes = 1024 * 1024;

    internal async Task<string> CopyPackageAsync(string source, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(Path.GetTempPath(), $"desuwa-plugin-{Guid.NewGuid():N}.zip");
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous);
        try {
            await using (output)
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return path;
        } catch {
            File.Delete(path);
            throw;
        }
    }

    internal async Task<PluginManifest> InspectAsync(string zipPath, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var archive = ZipFile.OpenRead(zipPath);
        var (manifest, _) = await IndexPluginArchiveAsync(archive, token).ConfigureAwait(false);
        return manifest;
    }

    static async Task<(PluginManifest Manifest, string Prefix)> IndexPluginArchiveAsync(ZipArchive archive,
        CancellationToken token) {
        if (archive.Entries.Count > WallpaperPackage.MaxEntries)
            throw new InvalidDataException("插件包内文件数量过多。");

        var paths = new Dictionary<string, ZipArchiveEntry>(archive.Entries.Count, StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? manifestEntry = null;
        long total = 0;
        foreach (var entry in archive.Entries) {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName;
            if (WallpaperPackage.IsUnixSymlink(entry) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"插件包不允许包含链接：{name}");
            if (entry.IsEncrypted)
                throw new InvalidDataException($"插件包不支持加密条目：{name}");
            bool directory = name.EndsWith('/');
            var path = directory ? name[..^1] : name;
            if (path.Length >= 32767 || !WallpaperPackage.IsSafeEntryName(path) || (directory && entry.Length != 0))
                throw new InvalidDataException($"插件包包含不安全路径：{name}");
            foreach (var part in path.Split('/')) {
                if (part.Length > 255 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.AsSpan().ContainsAny("<>\"|?*") || IsDeviceName(part) ||
                    part.Equals(".uninstall", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"插件包包含非法文件名：{name}");
            }
            if (!paths.TryAdd(path, entry))
                throw new InvalidDataException($"插件包包含重复路径：{name}");
            if (entry.Length is < 0 or > WallpaperPackage.MaxSingleFileBytes ||
                (total += entry.Length) > WallpaperPackage.MaxTotalBytes)
                throw new InvalidDataException($"插件包解压大小超过限制：{name}");
            if (!directory && entry.Name.Equals(PluginManifest.FileName, StringComparison.OrdinalIgnoreCase)) {
                if (manifestEntry != null || name.IndexOf('/') != name.LastIndexOf('/'))
                    throw new InvalidDataException("插件包必须且只能在根目录或单层文件夹中包含一份 plugin.json。");
                manifestEntry = entry;
            }
        }
        if (manifestEntry == null)
            throw new InvalidDataException("插件包缺少 plugin.json。");
        var prefix = manifestEntry.FullName[..(manifestEntry.FullName.LastIndexOf('/') + 1)];
        var bytes = await WallpaperPackage.ReadBoundedEntryAsync(manifestEntry, MaxPluginManifestBytes, false, token)
            .ConfigureAwait(false);
        if (bytes.Length != manifestEntry.Length)
            throw new InvalidDataException("插件包清单长度不符。");
        PluginManifest manifest;
        try {
            var offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            manifest = PluginManifest.Parse(new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset));
        } catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException) {
            throw new InvalidDataException($"插件包清单无效：{ex.Message}", ex);
        }
        if (!PluginApiVersion.IsCompatible(manifest.ParsedMinApiVersion, out var reason))
            throw new InvalidDataException(reason);

        // Explicit directory entries are optional and may follow their children in the ZIP.
        var expected = manifest.EntryAssembly ?? manifest.Id + ".dll";
        var lookup = paths.GetAlternateLookup<ReadOnlySpan<char>>();
        int assemblies = 0;
        bool found = false;
        foreach (var (path, entry) in paths) {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件包包含清单目录之外的条目：{path}");
            for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1)) {
                if (lookup.TryGetValue(path.AsSpan(0, slash), out var parent) && !parent.FullName.EndsWith('/'))
                    throw new InvalidDataException($"插件包文件与目录冲突：{parent.FullName}");
            }
            if (entry.FullName.EndsWith('/') || path.IndexOf('/', prefix.Length) >= 0 ||
                !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                continue;
            assemblies++;
            found |= entry.Name.Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        if (!found && (manifest.EntryAssembly != null || assemblies != 1))
            throw new InvalidDataException($"插件包缺少入口程序集或无法唯一确定入口：{expected}");
        return (manifest, prefix);
    }

    static async Task ExtractAsync(string zipPath, string destination, PluginManifest confirmed, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var archive = ZipFile.OpenRead(zipPath);
        var (manifest, prefix) = await IndexPluginArchiveAsync(archive, token).ConfigureAwait(false);
        if (manifest.ToJson() != confirmed.ToJson())
            throw new InvalidDataException("插件包清单已变更，请重新确认安装。");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        var buffer = new byte[81920];
        long total = 0;
        foreach (var entry in archive.Entries) {
            token.ThrowIfCancellationRequested();
            var relative = entry.FullName[prefix.Length..];
            if (relative.Length == 0)
                continue;
            var path = Path.GetFullPath(relative, root);
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件包条目超出解压目录：{entry.FullName}");
            if (relative.EndsWith('/')) {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var input = entry.Open();
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous);
            long size = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0) {
                size += read;
                total += read;
                if (size > entry.Length || total > WallpaperPackage.MaxTotalBytes)
                    throw new InvalidDataException($"插件包条目超过声明大小或解压限制：{entry.FullName}");
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
            if (size != entry.Length)
                throw new InvalidDataException($"插件包条目长度不符：{entry.FullName}");
        }
        token.ThrowIfCancellationRequested();
        PluginLoader.ResolveEntryAssemblyPath(destination, manifest);
    }
}
