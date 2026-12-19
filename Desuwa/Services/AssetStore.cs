using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Desuwa.Services;

internal sealed class AssetStore(string baseDirectory) {
    internal string Root { get; } = Path.GetFullPath(Path.Combine(baseDirectory, "assets")) + Path.DirectorySeparatorChar;

    internal bool IsManaged(string path) =>
        Path.IsPathFullyQualified(path) && Path.GetFullPath(path).StartsWith(Root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Only accept the two relative layouts published below, never an arbitrary path from the index.
    internal string? ResolvePath(string relativePath, out bool isDirectory) {
        var parts = relativePath.Split('/');
        isDirectory = parts is ["albums", _];
        if (!isDirectory && !(parts is ["files", _, var file] && file == "media" + Path.GetExtension(file)
                && !file.AsSpan().ContainsAny('\\', ':', '\0')))
            return null;
        return parts[1].Length == SHA256.HashSizeInBytes * 2 && parts[1].All(char.IsAsciiHexDigit)
            ? Path.GetFullPath(relativePath, Root) : null;
    }

    internal Task ExportAsync(string path, string name, bool album, string destinationDirectory, CancellationToken token) =>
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
            if (!album && !safeName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                safeName += extension;
            var target = Path.Combine(destination, safeName);
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException($"目标中已存在同名文件或文件夹：{safeName}");

            // Publish complete copies only. Never hard-link exported files back to library content.
            var staging = Path.Combine(destination, $"{Guid.NewGuid():N}.tmp");
            Directory.CreateDirectory(staging);
            try {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("不能导出素材库中的链接。");
                if (album) {
                    bool copied = false;
                    foreach (var slide in Directory.EnumerateFiles(path)) {
                        token.ThrowIfCancellationRequested();
                        if ((File.GetAttributes(slide) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("不能导出素材库中的链接。");
                        await using var input = OpenRead(slide);
                        await CopyAsync(input, Path.Combine(staging, Path.GetFileName(slide)), token);
                        copied = true;
                    }
                    if (!copied)
                        throw new IOException("合集中的文件已丢失。");
                    token.ThrowIfCancellationRequested();
                    Directory.Move(staging, target);
                    return;
                }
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
        Task.Run(() => StoreFileCoreAsync(path, null, cancellationToken), cancellationToken);

    internal Task<string> StoreAlbumAsync(IReadOnlyList<string> imagePaths, CancellationToken cancellationToken) =>
        Task.Run(async () => {
            // Fixed-width digests preserve order and duplicates without depending on source names.
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var files = new string[imagePaths.Count];
            for (int i = 0; i < files.Length; i++)
                files[i] = await StoreFileCoreAsync(imagePaths[i], hash, cancellationToken);

            var album = Path.Combine(Root, "albums", Convert.ToHexStringLower(hash.GetHashAndReset()));
            await PublishAsync(album, async staging => {
                for (int i = 0; i < files.Length; i++) {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = files[i];
                    var slide = Path.Combine(staging, $"{i:D10}{Path.GetExtension(file)}");
                    if (OperatingSystem.IsWindows() && CreateHardLink(slide, file, 0))
                        continue;
                    await using var input = OpenRead(file);
                    await CopyAsync(input, slide, cancellationToken);
                }
            }, cancellationToken);
            return album;
        }, cancellationToken);

    async Task<string> StoreFileCoreAsync(string path, IncrementalHash? albumHash, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        // Keep the same read-only, writer-excluding handle across hashing and copying. A cache hit needs no disk writes.
        await using var input = OpenRead(path);
        var digest = await SHA256.HashDataAsync(input, cancellationToken);
        albumHash?.AppendData(digest);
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

    internal Task<string> StoreAlbumFromStoredAsync(IReadOnlyList<string> storedFilePaths, CancellationToken cancellationToken) =>
        Task.Run(async () => {
            if (storedFilePaths.Count == 0)
                throw new InvalidDataException("合集为空，无法导入。");
            var digests = new string[storedFilePaths.Count];
            for (int i = 0; i < storedFilePaths.Count; i++) {
                var full = Path.GetFullPath(storedFilePaths[i]);
                if (!IsManaged(full))
                    throw new IOException("合集成员不在素材库中。");
                var relative = Path.GetRelativePath(Root, full).Replace(Path.DirectorySeparatorChar, '/');
                var parts = relative.Split('/');
                if (parts is not ["files", var hash, _] || !WallpaperPackage.IsValidSha256(hash))
                    throw new IOException("合集成员路径无效。");
                digests[i] = hash;
            }
            var albumHash = WallpaperPackage.ComputeAlbumSha256(digests);
            var album = Path.Combine(Root, "albums", albumHash);
            await PublishAsync(album, async staging => {
                for (int i = 0; i < storedFilePaths.Count; i++) {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = storedFilePaths[i];
                    var slide = Path.Combine(staging, $"{i:D10}{Path.GetExtension(file)}");
                    if (OperatingSystem.IsWindows() && CreateHardLink(slide, file, 0))
                        continue;
                    await using var input = OpenRead(file);
                    await CopyAsync(input, slide, cancellationToken);
                }
            }, cancellationToken).ConfigureAwait(false);
            return album;
        }, cancellationToken);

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
            // Only an empty directory is safe to replace, including for albums.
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool CreateHardLink(string fileName, string existingFileName, nint securityAttributes);
}
