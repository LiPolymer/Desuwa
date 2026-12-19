using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal sealed record AssetEntry(FileReference.Managed Reference, string Name, bool IsDirectory, string? KindId,
    bool IsFavorite, string[] Tags, string Group, DateTimeOffset AddedAt, DateTimeOffset? LastUsedAt);

internal sealed record AssetEdit(string? Name = null, bool? IsFavorite = null, string[]? Tags = null, string? Group = null);

internal sealed class AssetLibrary : IFileResolver {
    // Keep the original three fields, including a plain Guid on disk, for existing catalogs.
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Row(Guid Id, string Name, string RelativePath) {
        public string? KindId { get; init; }
        public bool IsFavorite { get; init; }
        public string[] Tags { get; init; } = [];
        public string Group { get; init; } = "";
        public DateTimeOffset AddedAt { get; set; }
        public DateTimeOffset? LastUsedAt { get; init; }
        public bool Removed { get; init; }
    }

    // Tombstones still resolve for documents outside the current dependency index.
    sealed class Snapshot {
        internal readonly Dictionary<AssetId, (AssetEntry Entry, string Path, bool Removed)> ById = [];
        internal readonly List<AssetEntry> Items = [];
        internal readonly IReadOnlyList<AssetEntry> Entries;
        internal volatile bool Complete = true;

        internal Snapshot() => Entries = Items.AsReadOnly();
    }

    readonly AssetStore _store;
    readonly IReadOnlyList<FileAssetKind> _kinds;
    readonly string _indexPath;
    readonly SemaphoreSlim _writer = new(1, 1);
    volatile Snapshot _snapshot;

    internal AssetLibrary(string baseDirectory, PluginRegistry? registry = null) {
        _kinds = registry?.FileAssets ?? [];
        _store = new AssetStore(baseDirectory);
        _indexPath = Path.Combine(_store.Root, "library.json");
        try {
            _snapshot = BuildSnapshot(ReadIndex(), allowDamaged: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            _snapshot = new Snapshot { Complete = false };
        }
    }

    internal event Action? Changed;
    internal bool IsComplete => _snapshot.Complete;
    internal IReadOnlyList<AssetEntry> Entries => _snapshot.Entries;

    internal AssetEntry? Find(AssetId id) =>
        _snapshot.ById.TryGetValue(id, out var stored) && !stored.Removed ? stored.Entry : null;

    internal FileAssetKind? Kind(AssetEntry entry) {
        if (entry.KindId is { } id)
            return _kinds.FirstOrDefault(kind => kind.Id == id && kind.Type.IsDirectory == entry.IsDirectory);
        if (Resolve(entry.Reference) is not { } path)
            return null;
        return _kinds.FirstOrDefault(kind => kind.Type.IsDirectory == entry.IsDirectory && kind.Type.Accepts(path));
    }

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

    internal async Task<FileReference.Managed> ImportAsync(string path, CancellationToken token, FileSlotType? type = null) {
        var stored = await _store.StoreFileAsync(path, token).ConfigureAwait(false);
        var kind = _kinds.FirstOrDefault(k => type != null ? k.Type == type : !k.Type.IsDirectory && k.Type.Accepts(stored));
        return await RegisterAsync(Path.GetFileName(path), stored, kind?.Id, token).ConfigureAwait(false);
    }

    internal async Task<FileReference.Managed> ImportAlbumAsync(string name, IReadOnlyList<string> images,
        CancellationToken token, FileSlotType? type = null) {
        var stored = await _store.StoreAlbumAsync(images, token).ConfigureAwait(false);
        var kind = _kinds.FirstOrDefault(k => k.Type.IsDirectory &&
            (type == null || k.Type == type || k.Type.MemberType == type));
        return await RegisterAsync(name, stored, kind?.Id, token).ConfigureAwait(false);
    }

    async Task<FileReference.Managed> RegisterAsync(string name, string path, string? kindId, CancellationToken token) {
        var relative = Path.GetRelativePath(_store.Root, path).Replace(Path.DirectorySeparatorChar, '/');
        AssetId id = default;
        var snapshot = await UpdateAsync(rows => {
            // Sharing a blob does not merge independently named assets or their metadata.
            int index = -1;
            for (int i = 0; i < rows.Count; i++) {
                var candidate = rows[i];
                if (candidate.Name != name || candidate.RelativePath != relative
                    || kindId != null && candidate.KindId != null && candidate.KindId != kindId)
                    continue;
                index = i;
                if (!candidate.Removed)
                    break;
            }
            if (index >= 0) {
                var row = rows[index];
                id = new AssetId(row.Id);
                if (!row.Removed && (row.KindId != null || kindId == null))
                    return false;
                rows[index] = row with { Removed = false, KindId = row.KindId ?? kindId };
            } else {
                id = new AssetId(Guid.NewGuid());
                rows.Insert(0, new Row(id.Value, name, relative) { AddedAt = DateTimeOffset.UtcNow, KindId = kindId });
            }
            return true;
        }, token).ConfigureAwait(false);
        return snapshot.ById[id].Entry.Reference;
    }

    internal Task EditAsync(IReadOnlyCollection<AssetId> ids, AssetEdit edit, CancellationToken token) {
        var name = edit.Name?.Trim();
        if (name is "")
            throw new IOException("素材名称不能为空。");
        var tags = edit.Tags?.Select(tag => tag.Trim()).Where(tag => tag.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var group = edit.Group == null ? null : string.Join('/', edit.Group.Replace('\\', '/').Split('/',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return ChangeRowsAsync(ids, row => row with {
            Name = name ?? row.Name, IsFavorite = edit.IsFavorite ?? row.IsFavorite,
            Tags = tags ?? row.Tags, Group = group ?? row.Group
        }, token);
    }

    internal Task RemoveAsync(IReadOnlyCollection<AssetId> ids, CancellationToken token) =>
        ChangeRowsAsync(ids, row => row with { Removed = true }, token);

    internal Task MarkUsedAsync(AssetId id, CancellationToken token) => UpdateAsync(rows => {
        var index = rows.FindIndex(row => row.Id == id.Value && !row.Removed);
        if (index < 0)
            return false;
        rows[index] = rows[index] with { LastUsedAt = DateTimeOffset.UtcNow };
        return true;
    }, token);

    Task ChangeRowsAsync(IReadOnlyCollection<AssetId> ids, Func<Row, Row> change, CancellationToken token) {
        var pending = ids.ToHashSet();
        return UpdateAsync(rows => {
            bool changed = false;
            for (int i = 0; i < rows.Count && pending.Count > 0; i++) {
                var row = rows[i];
                if (!row.Removed && pending.Remove(new AssetId(row.Id))) {
                    rows[i] = change(row);
                    changed |= rows[i] != row;
                }
            }
            if (pending.Count != 0)
                throw new IOException("部分素材已不在素材库中。");
            return changed;
        }, token);
    }

    internal Task ExportAsync(AssetId id, string destinationDirectory, CancellationToken token) {
        if (!_snapshot.ById.TryGetValue(id, out var stored) || stored.Removed)
            throw new IOException("素材已不在素材库中。");
        return _store.ExportAsync(stored.Path, stored.Entry.Name, stored.Entry.IsDirectory, destinationDirectory, token);
    }

    // One read/modify/replace transaction per batch, including across running app instances.
    Task<Snapshot> UpdateAsync(Func<List<Row>, bool> update, CancellationToken token) => Task.Run(async () => {
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try {
            Directory.CreateDirectory(_store.Root);
            using var lease = await AcquireLeaseAsync(token);
            var rows = ReadIndex();
            if ((rows.Count == 0 && _snapshot.ById.Count != 0) || rows.Exists(row => row == null))
                throw new JsonException();
            var changed = update(rows);
            var snapshot = BuildSnapshot(rows, allowDamaged: false);
            token.ThrowIfCancellationRequested();
            if (changed)
                SaveIndex(rows, token);
            _snapshot = snapshot;
            if (Changed != null)
                Dispatcher.UIThread.Post(() => Changed?.Invoke());
            return snapshot;
        } catch (JsonException ex) {
            _snapshot.Complete = false;
            throw new IOException($"素材库索引损坏，无法更新。请检查：{_indexPath}", ex);
        } finally {
            _writer.Release();
        }
    }, token);

    async Task<FileStream> AcquireLeaseAsync(CancellationToken token) {
        for (int attempt = 0; ; attempt++) {
            token.ThrowIfCancellationRequested();
            try {
                return new FileStream(_indexPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1);
            } catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 11 && attempt < 100) {
                await Task.Delay(50, token);
            }
        }
    }

    List<Row> ReadIndex() {
        try {
            using var input = File.Open(_indexPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var rows = JsonSerializer.Deserialize<List<Row>>(input) ?? throw new JsonException();
            // Old rows have no individual timestamp. Use the last catalog write as an upper bound.
            DateTimeOffset? legacyTime = null;
            foreach (var row in rows) {
                if (row != null && row.AddedAt == default) {
                    legacyTime ??= new DateTimeOffset(File.GetLastWriteTimeUtc(input.SafeFileHandle));
                    row.AddedAt = legacyTime.Value;
                }
            }
            return rows;
        } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
            return [];
        }
    }

    Snapshot BuildSnapshot(List<Row> rows, bool allowDamaged) {
        var snapshot = new Snapshot();
        foreach (var row in rows) {
            if (row == null || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.Name) || row.RelativePath == null
                || row.Tags == null || Array.Exists(row.Tags, string.IsNullOrWhiteSpace) || row.Group == null
                || snapshot.ById.ContainsKey(new AssetId(row.Id)) || _store.ResolvePath(row.RelativePath, out var album) is not { } path) {
                if (!allowDamaged)
                    throw new JsonException();
                snapshot.Complete = false;
                continue;
            }
            var id = new AssetId(row.Id);
            var entry = new AssetEntry(new FileReference.Managed(id, Path.GetExtension(path)), row.Name, album,
                row.KindId, row.IsFavorite, row.Tags, row.Group, row.AddedAt, row.LastUsedAt);
            snapshot.ById.Add(id, (entry, path, row.Removed));
            if (!row.Removed)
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
