using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Avalonia.Media.Imaging;

namespace Desuwa.Services;

internal sealed record CoverKey(string Id, string Fingerprint);

internal sealed class CoverCache(string baseDirectory) {
    const int DigestSize = SHA256.HashSizeInBytes;
    const int MaxPngSize = 1024 * 1024;
    readonly string _directory = Path.GetFullPath(Path.Combine(baseDirectory, "cache", "covers"));

    internal static CoverKey Identify(string id, byte[] sceneBytes, IEnumerable<MediaReference> media, CancellationToken token,
        byte[]? overrideBytes = null, IEnumerable<byte[]>? prefabBytes = null) {
        token.ThrowIfCancellationRequested();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("Desuwa.cover.v4"u8);
        AppendNumber(sceneBytes.Length);
        hash.AppendData(sceneBytes);
        AppendNumber(overrideBytes?.Length ?? 0);
        if (overrideBytes is { Length: > 0 })
            hash.AppendData(overrideBytes);
        if (prefabBytes != null) {
            foreach (var bytes in prefabBytes) {
                AppendNumber(bytes.Length);
                hash.AppendData(bytes);
            }
        }
        foreach (var reference in media) {
            token.ThrowIfCancellationRequested();
            AppendNumber(reference.Type.IsDirectory ? 1 : 0);
            if (reference.Path.Length == 0) {
                AppendNumber(-1);
                continue;
            }
            if (!reference.Type.IsDirectory) {
                AppendFile(reference.Path);
                continue;
            }

            AppendPath(reference.Path);
            var images = reference.Type.Scan(reference.Path);
            AppendNumber(images.Length == 0 && !Directory.Exists(reference.Path) ? -1 : images.Length);
            foreach (var image in images) {
                token.ThrowIfCancellationRequested();
                AppendFile(image);
            }
        }
        token.ThrowIfCancellationRequested();
        Span<byte> digest = stackalloc byte[DigestSize];
        hash.GetHashAndReset(digest);
        return new CoverKey(id, Convert.ToHexStringLower(digest));

        void AppendNumber(long value) {
            Span<byte> bytes = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            hash.AppendData(bytes);
        }

        void AppendPath(string path) {
            AppendNumber(path.Length);
            hash.AppendData(MemoryMarshal.AsBytes(path.AsSpan()));
        }

        void AppendFile(string path) {
            AppendPath(path);
            try {
                var file = new FileInfo(path);
                if (file.Exists) {
                    AppendNumber(file.Length);
                    AppendNumber(file.LastWriteTimeUtc.Ticks);
                    return;
                }
            } catch (Exception ex) when (IsFileError(ex)) {
                // A missing or inaccessible file must not match its last readable snapshot.
            }
            AppendNumber(-1);
        }
    }

    string EntryPath(string id) => Path.Combine(_directory, $"{id}.cover");

    static bool IsCover(Bitmap bitmap) => bitmap.PixelSize is { Width: 384, Height: 216 };

    internal byte[]? ReadPng(string id) {
        try {
            using var file = File.OpenRead(EntryPath(id));
            var size = file.Length - 2 * DigestSize;
            if (size is <= 0 or > MaxPngSize)
                return null;
            file.Seek(DigestSize, SeekOrigin.Begin);
            Span<byte> stored = stackalloc byte[DigestSize];
            file.ReadExactly(stored);
            var png = new byte[size];
            file.ReadExactly(png);
            Span<byte> actual = stackalloc byte[DigestSize];
            SHA256.HashData(png, actual);
            return stored.SequenceEqual(actual) ? png : null;
        } catch (Exception ex) when (IsFileError(ex) || ex is InvalidOperationException or InvalidDataException) {
            return null;
        }
    }

    // One replaceable file per preset: fingerprint, PNG checksum, PNG. Reject stale entries
    // before reading pixels, and damaged or oversized payloads before invoking the decoder.
    internal Bitmap? Read(CoverKey key) {
        try {
            using var file = File.OpenRead(EntryPath(key.Id));
            var size = file.Length - 2 * DigestSize;
            if (size is <= 0 or > MaxPngSize)
                return null;
            Span<byte> stored = stackalloc byte[DigestSize];
            Span<byte> expected = stackalloc byte[DigestSize];
            file.ReadExactly(stored);
            Convert.FromHexString(key.Fingerprint, expected, out _, out _);
            if (!stored.SequenceEqual(expected))
                return null;

            file.ReadExactly(stored);
            var buffer = ArrayPool<byte>.Shared.Rent((int)size);
            try {
                var png = buffer.AsSpan(0, (int)size);
                file.ReadExactly(png);
                SHA256.HashData(png, expected);
                if (!stored.SequenceEqual(expected))
                    return null;
                using var stream = new MemoryStream(buffer, 0, png.Length, writable: false);
                var bitmap = new Bitmap(stream);
                if (IsCover(bitmap))
                    return bitmap;
                bitmap.Dispose();
                return null;
            } finally {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        } catch (Exception ex) when (IsFileError(ex) || ex is InvalidOperationException or InvalidDataException) {
            return null;
        }
    }

    internal bool Write(CoverKey key, Bitmap bitmap, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string? staging = null;
        try {
            if (!IsCover(bitmap))
                return false;
            Directory.CreateDirectory(_directory);
            using var encoded = new MemoryStream();
            bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
            token.ThrowIfCancellationRequested();
            var png = encoded.GetBuffer().AsSpan(0, (int)encoded.Length);
            var path = EntryPath(key.Id);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                staging = temp;
                Span<byte> digest = stackalloc byte[DigestSize];
                Convert.FromHexString(key.Fingerprint, digest, out _, out _);
                file.Write(digest);
                SHA256.HashData(png, digest);
                file.Write(digest);
                file.Write(png);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
            staging = null;
            return true;
        } catch (Exception ex) when (IsFileError(ex) || ex is InvalidOperationException or InvalidDataException) {
            // A cache failure must not disturb a usable in-memory cover or the previous entry.
            return false;
        } finally {
            if (staging != null)
                TryDelete(staging);
        }
    }

    internal void Remove(string id) => TryDelete(EntryPath(id));

    static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    static void TryDelete(string path) {
        try {
            File.Delete(path);
        } catch (Exception ex) when (IsFileError(ex)) {
            // Best-effort cleanup of this preset or our own staging file only.
        }
    }
}
