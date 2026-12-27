using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Desuwa.Services;

internal sealed class AssetStore(string baseDirectory) {
    internal string Root { get; } = Path.GetFullPath(Path.Combine(baseDirectory, "assets")) + Path.DirectorySeparatorChar;

    internal bool IsManaged(string path) =>
        Path.IsPathFullyQualified(path) && Path.GetFullPath(path).StartsWith(Root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Only resolve the file layout published below, never an arbitrary path from the index.
    internal string? ResolvePath(string relativePath) {
        var parts = relativePath.Split('/');
        if (parts is not ["files", _, var file] || file.AsSpan().ContainsAny('\\', ':', '\0')
            || file != "media" + Path.GetExtension(file))
            return null;
        return parts[1].Length == SHA256.HashSizeInBytes * 2 && parts[1].All(char.IsAsciiHexDigit)
            ? Path.GetFullPath(relativePath, Root) : null;
    }

    internal Task ExportAsync(string path, string name, string destinationDirectory, CancellationToken token) =>
        Task.Run(async () => {
            var destination = Path.GetFullPath(destinationDirectory);
            if (IsManaged(Path.EndsInDirectorySeparator(destination) ? destination : destination + Path.DirectorySeparatorChar))
                throw new IOException("请导出到素材库以外的文件夹。");
            // Display names are arbitrary metadata, never relative paths. Preserve the playable extension.
            var invalid = Path.GetInvalidFileNameChars();
            var safeName = string.Concat(name.Select(c => c is '/' or '\\' or ':' || invalid.Contains(c) ? '_' : c)).TrimEnd(' ', '.');
            if (safeName.Length == 0)
                safeName = "素材";
            var extension = Path.GetExtension(path);
            if (!safeName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                safeName += extension;
            var target = Path.Combine(destination, safeName);
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException($"目标中已存在同名文件或文件夹：{safeName}");

            // Publish complete copies only. Never hard-link exported files back to library content.
            var staging = Path.Combine(destination, $"{Guid.NewGuid():N}.tmp");
            Directory.CreateDirectory(staging);
            try {
                EnsureNotReparsePoint(path);
                await using var source = OpenRead(path);
                var copy = Path.Combine(staging, "media");
                await CopyAsync(source, copy, token);
                token.ThrowIfCancellationRequested();
                File.Move(copy, target);
            } finally {
                if (Directory.Exists(staging))
                    DeleteStaging(staging);
            }
        }, token);

    internal Task<string> StoreFileAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => StoreFileCoreAsync(path, cancellationToken), cancellationToken);

    async Task<string> StoreFileCoreAsync(string path, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        // Keep the same read-only, writer-excluding handle across hashing and copying. A cache hit needs no disk writes.
        await using var input = OpenRead(path);
        var digest = await SHA256.HashDataAsync(input, cancellationToken);
        var directory = Path.Combine(Root, "files", Convert.ToHexStringLower(digest));
        var name = "media" + Path.GetExtension(path).ToLowerInvariant();
        await PublishAsync(directory, staging => {
            input.Position = 0;
            return CopyAsync(input, Path.Combine(staging, name), cancellationToken);
        }, cancellationToken);

        // The first publisher chooses the playable extension, even for differently named copies.
        var expected = Path.Combine(directory, name);
        if (File.Exists(expected))
            return expected;
        return Directory.EnumerateFiles(directory, "media.*").FirstOrDefault()
               ?? throw new FileNotFoundException("素材库中的文件已丢失。", directory);
    }

    internal static void EnsureNotReparsePoint(string path) {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("不能读取或导出链接文件。");
    }

    internal async Task<string> StoreFileVerifiedAsync(Stream input, string extension, string expectedSha256,
        long maxBytes, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var digest = expectedSha256.ToLowerInvariant();
        if (!WallpaperPackage.IsValidSha256(digest))
            throw new InvalidDataException("素材摘要无效。");
        var ext = WallpaperPackage.NormalizeExtension(extension);
        var directory = Path.Combine(Root, "files", digest);
        var name = "media" + ext;
        var expected = Path.Combine(directory, name);
        if (Directory.Exists(directory)) {
            var existing = File.Exists(expected) ? expected : Directory.EnumerateFiles(directory, "media.*").FirstOrDefault();
            if (existing != null) {
                // Still verify incoming payload digest so a tampered package cannot pass on cache hit.
                await WallpaperPackage.CopyAndVerifySha256Async(input, Stream.Null, maxBytes, digest, token).ConfigureAwait(false);
                return existing;
            }
        }
        await PublishAsync(directory, async staging => {
            await using var output = new FileStream(Path.Combine(staging, name), FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 1, FileOptions.Asynchronous);
            await WallpaperPackage.CopyAndVerifySha256Async(input, output, maxBytes, digest, token).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
        if (File.Exists(expected))
            return expected;
        return Directory.EnumerateFiles(directory, "media.*").FirstOrDefault()
               ?? throw new FileNotFoundException("素材库中的文件已丢失。", directory);
    }

    internal static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);

    static async Task CopyAsync(Stream input, string path, CancellationToken cancellationToken) {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 1, FileOptions.Asynchronous);
        await input.CopyToAsync(output, cancellationToken);
    }

    static async Task PublishAsync(string directory, Func<string, Task> populate, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(directory)) {
            // A user can remove the managed media but leave its hash directory behind.
            // Only an empty directory is safe to replace.
            try {
                if (Directory.EnumerateFileSystemEntries(directory).Any())
                    return;
                Directory.Delete(directory);
            } catch (DirectoryNotFoundException) {
                // A concurrent importer already reclaimed the empty directory.
            }
        }

        var staging = Path.Combine(Path.GetDirectoryName(directory)!, $"{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(staging);
        bool published = false;
        try {
            await populate(staging);
            cancellationToken.ThrowIfCancellationRequested();
            try {
                Directory.Move(staging, directory);
                published = true;
            } catch (IOException) when (Directory.Exists(directory)) {
                // Another importer published the same complete snapshot first.
            }
        } finally {
            if (!published)
                DeleteStaging(staging);
        }
    }

    static void DeleteStaging(string staging) {
        try {
            Directory.Delete(staging, recursive: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort cleanup; never remove shared, published files.
        }
    }
}
