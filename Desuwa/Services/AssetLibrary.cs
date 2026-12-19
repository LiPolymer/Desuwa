using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Framework.Assets;

namespace Desuwa.Services;

internal sealed record AssetEntry(FileReference.Managed Reference, string Name, bool IsDirectory);

internal sealed class AssetLibrary : IFileResolver {
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Row(Guid Id, string Name, string RelativePath);

    // Publish the chooser and resolver views together, only after their index is durable.
    sealed class Snapshot {
        internal readonly Dictionary<Guid, (AssetEntry Entry, string Path)> ById = [];
        internal readonly List<AssetEntry> Items = [];
        internal readonly IReadOnlyList<AssetEntry> Entries;

        internal Snapshot() => Entries = Items.AsReadOnly();
    }

    readonly AssetStore _store;
    readonly string _indexPath;
    readonly SemaphoreSlim _writer = new(1, 1);
    volatile Snapshot _snapshot;

    internal AssetLibrary(string baseDirectory) {
        _store = new AssetStore(baseDirectory);
        _indexPath = Path.Combine(_store.Root, "library.json");
        try {
            _snapshot = BuildSnapshot(ReadIndex(), allowDamaged: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            // Keep external references usable. Imports must successfully reread the full index before writing.
            _snapshot = new Snapshot();
        }
    }

    internal IReadOnlyList<AssetEntry> Entries => _snapshot.Entries;

    internal bool IsManaged(FileReference reference) => reference is FileReference.Managed
        || reference is FileReference.External file && _store.IsManaged(file.Path);

    public string? Resolve(FileReference reference) => reference switch {
        FileReference.External file => file.Path,
        FileReference.Managed asset when _snapshot.ById.TryGetValue(asset.AssetId, out var stored) => stored.Path,
        _ => null
    };

    public string DisplayName(FileReference reference) => reference switch {
        FileReference.External file => Path.GetFileName(Path.TrimEndingDirectorySeparator(file.Path)),
        FileReference.Managed asset when _snapshot.ById.TryGetValue(asset.AssetId, out var stored) => stored.Entry.Name,
        _ => "未知素材"
    };

    internal async Task<FileReference.Managed> ImportAsync(string path, CancellationToken token) {
        var stored = await _store.StoreFileAsync(path, token).ConfigureAwait(false);
        return await RegisterAsync(Path.GetFileName(path), stored, token).ConfigureAwait(false);
    }

    internal async Task<FileReference.Managed> ImportAlbumAsync(string name, IReadOnlyList<string> images, CancellationToken token) {
        var stored = await _store.StoreAlbumAsync(images, token).ConfigureAwait(false);
        return await RegisterAsync(name, stored, token).ConfigureAwait(false);
    }

    async Task<FileReference.Managed> RegisterAsync(string name, string path, CancellationToken token) {
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try {
            // Serialize read/modify/replace across app instances as well as concurrent imports.
            using var lease = new FileStream(_indexPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
            var rows = ReadIndex();
            var relativePath = Path.GetRelativePath(_store.Root, path).Replace(Path.DirectorySeparatorChar, '/');
            var existing = rows.Find(row => row?.Name == name && row.RelativePath == relativePath);
            var item = existing ?? new Row(Guid.NewGuid(), name, relativePath);
            if (existing == null)
                rows.Insert(0, item);
            var snapshot = BuildSnapshot(rows, allowDamaged: false);
            token.ThrowIfCancellationRequested();
            if (existing == null)
                SaveIndex(rows, token);
            _snapshot = snapshot;
            return snapshot.ById[item.Id].Entry.Reference;
        } catch (JsonException ex) {
            throw new IOException($"素材库索引损坏，无法添加素材。请检查：{_indexPath}", ex);
        } finally {
            _writer.Release();
        }
    }

    List<Row> ReadIndex() {
        try {
            using var input = File.Open(_indexPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<List<Row>>(input) ?? throw new JsonException();
        } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
            return [];
        }
    }

    Snapshot BuildSnapshot(List<Row> rows, bool allowDamaged) {
        var snapshot = new Snapshot();
        foreach (var row in rows) {
            if (row == null || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.Name) || row.RelativePath == null
                || snapshot.ById.ContainsKey(row.Id) || _store.ResolvePath(row.RelativePath, out var album) is not { } path) {
                if (allowDamaged)
                    continue;
                throw new JsonException();
            }
            var entry = new AssetEntry(new FileReference.Managed(row.Id, Path.GetExtension(path)), row.Name, album);
            snapshot.ById.Add(row.Id, (entry, path));
            snapshot.Items.Add(entry);
        }
        return snapshot;
    }

    void SaveIndex(List<Row> rows, CancellationToken token) {
        var temp = $"{_indexPath}.{Guid.NewGuid():N}.tmp";
        try {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, rows);
            token.ThrowIfCancellationRequested();
            File.Move(temp, _indexPath, overwrite: true);
        } finally {
            try {
                File.Delete(temp);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Best-effort cleanup of the unpublished index.
            }
        }
    }
}
