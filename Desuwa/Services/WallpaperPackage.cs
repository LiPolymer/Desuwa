using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace Desuwa.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PackageManifest(
    string Format,
    int FormatVersion,
    int SceneSchemaVersion,
    string Name,
    DateTimeOffset CreatedAt,
    string? AppVersion,
    bool HasCover,
    string[] Plugins,
    PackageAsset[] Assets,
    PackageAlbum[] Albums,
    string? Author = null,
    string? Description = null,
    string[]? MissingAssets = null,
    bool HasLegacyAssets = false,
    PackagePrefab[]? Prefabs = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PackagePrefab(
    Guid Id,
    string Name,
    string Kind,
    string Sha256,
    long Size);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PackageAsset(
    Guid Id,
    string Name,
    string? KindId,
    string[] Tags,
    bool IsDirectory,
    string Sha256,
    string Extension,
    long Size);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PackageAlbumEntry(string Sha256, string Extension);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PackageAlbum(string Sha256, PackageAlbumEntry[] Entries);

internal sealed record PackageExportOptions(
    string? Author = null,
    string? Description = null,
    byte[]? CoverPng = null,
    bool AllowIncomplete = false,
    bool BakeOverrides = false);

internal sealed record PackageExportPlan(
    string PresetName,
    string[] ExternalPaths,
    string[] MissingIssues,
    bool HasLegacyAssets,
    int OverrideCount = 0) {
    internal bool HasExternal => ExternalPaths.Length != 0;
    internal bool HasIssues => MissingIssues.Length != 0 || HasLegacyAssets;
}

internal sealed record PackageImportOptions(string? Name = null, bool CreateGroup = false);

internal sealed class PackageInspection(
    PackageManifest manifest,
    Bitmap? cover,
    string[] missingPlugins,
    long totalAssetBytes,
    int fileAssetCount,
    int albumAssetCount) : IDisposable {
    internal PackageManifest Manifest { get; } = manifest;
    internal Bitmap? Cover { get; } = cover;
    internal string[] MissingPlugins { get; } = missingPlugins;
    internal long TotalAssetBytes { get; } = totalAssetBytes;
    internal int FileAssetCount { get; } = fileAssetCount;
    internal int AlbumAssetCount { get; } = albumAssetCount;

    public void Dispose() => Cover?.Dispose();
}

internal static class WallpaperPackage {
    internal const string FormatId = "desuwa.package";
    internal const int CurrentFormatVersion = 2;
    internal const string Extension = ".desu.zip";
    internal const string ManifestEntry = "manifest.json";
    internal const string SceneEntry = "scene.json";
    internal const string CoverEntry = "cover.png";

    internal const int MaxJsonBytes = 16 * 1024 * 1024;
    internal const int MaxCoverBytes = 2 * 1024 * 1024;
    internal const long MaxSingleFileBytes = 2L * 1024 * 1024 * 1024;
    internal const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;
    internal const int MaxEntries = 10_000;
    const int MaxJsonExpansionRatio = 50;

    static readonly HashSet<string> StoredExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".png", ".jpg", ".jpeg", ".webp", ".gif",
        ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv",
        ".mpg", ".mpeg", ".ts", ".m2ts", ".mts", ".flv", ".ogv", ".3gp", ".mxf", ".ivf",
        ".mp3", ".flac", ".aac", ".ogg", ".opus"
    };

    internal static bool IsPackagePath(string path) =>
        path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    internal static string FileEntryPath(string sha256, string extension) =>
        $"assets/files/{sha256}/media{extension.ToLowerInvariant()}";

    internal static string AlbumEntryPath(string sha256) =>
        $"assets/albums/{sha256}.json";

    internal static string PrefabEntryPath(Guid id) =>
        $"prefabs/{id:D}.prefab.json";

    internal static CompressionLevel CompressionFor(string extension) =>
        StoredExtensions.Contains(extension) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;

    internal static bool IsValidSha256(string? value) =>
        value is { Length: SHA256.HashSizeInBytes * 2 } && value.All(char.IsAsciiHexDigit);

    internal static string NormalizeExtension(string? extension) {
        var ext = (extension ?? string.Empty).ToLowerInvariant();
        if (ext.Length == 0)
            return ext;
        if (!ext.StartsWith('.') || ext.Length > 16 || ext.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '\\' or ':' or '\0'))
            throw new InvalidDataException($"壁纸包包含非法文件扩展名：{extension}");
        return ext;
    }

    internal static bool IsSafeEntryName(string name) {
        if (string.IsNullOrEmpty(name) || name.StartsWith('/') || name.AsSpan().ContainsAny('\\', ':', '\0'))
            return false;
        if (name.Any(char.IsControl))
            return false;
        var parts = name.Split('/');
        foreach (var part in parts) {
            if (part.Length == 0 || part is "." or "..")
                return false;
        }
        return true;
    }

    internal static bool IsUnixSymlink(ZipArchiveEntry entry) {
        const uint fileTypeMask = 0xF000;
        const uint symlinkType = 0xA000;
        var mode = (uint)(entry.ExternalAttributes >> 16);
        return (mode & fileTypeMask) == symlinkType;
    }

    internal static string FormatBytes(long bytes) => bytes switch {
        >= 1073741824 => $"{bytes / 1073741824d:0.#} GB",
        >= 1048576 => $"{bytes / 1048576d:0.#} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };

    internal static string ComputeAlbumSha256(IEnumerable<string> memberDigests) {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> raw = stackalloc byte[SHA256.HashSizeInBytes];
        foreach (var digest in memberDigests) {
            if (!IsValidSha256(digest))
                throw new InvalidDataException("合集成员摘要无效。");
            Convert.FromHexString(digest, raw, out _, out _);
            hash.AppendData(raw);
        }
        hash.GetHashAndReset(raw);
        return Convert.ToHexStringLower(raw);
    }

    internal static async Task<byte[]> ReadBoundedEntryAsync(ZipArchiveEntry entry, int maxBytes, bool checkExpansion,
        CancellationToken token) {
        if (entry.Length > maxBytes)
            throw new InvalidDataException($"壁纸包条目过大：{entry.FullName}");
        if (checkExpansion && entry.CompressedLength > 0 && entry.Length > entry.CompressedLength * MaxJsonExpansionRatio
            && entry.Length > 1024 * 1024)
            throw new InvalidDataException($"壁纸包条目压缩异常：{entry.FullName}");

        await using var input = entry.Open();
        using var output = new MemoryStream(entry.Length > 0 && entry.Length <= maxBytes ? (int)entry.Length : 0);
        var buffer = new byte[81920];
        long total = 0;
        while (true) {
            int read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"壁纸包条目过大：{entry.FullName}");
            if (checkExpansion && entry.CompressedLength > 0 && total > entry.CompressedLength * MaxJsonExpansionRatio
                && total > 1024 * 1024)
                throw new InvalidDataException($"壁纸包条目压缩异常：{entry.FullName}");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    internal static async Task<long> CopyAndVerifySha256Async(Stream input, Stream output, long maxBytes,
        string expectedSha256, CancellationToken token) {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        while (true) {
            int read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("壁纸包中的文件超过大小限制。");
            hash.AppendData(buffer.AsSpan(0, read));
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        hash.GetHashAndReset(digest);
        var actual = Convert.ToHexStringLower(digest);
        if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("壁纸包中的文件校验失败，可能已损坏或被篡改。");
        return total;
    }

    internal static async Task<(string Sha256, long Size)> ComputeFileSha256Async(string path, CancellationToken token) {
        await using var input = AssetStore.OpenRead(path);
        var size = input.Length;
        var digest = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
        return (Convert.ToHexStringLower(digest), size);
    }
}
