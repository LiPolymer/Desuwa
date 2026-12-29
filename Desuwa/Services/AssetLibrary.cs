using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Plugins;
using Microsoft.Extensions.Logging;

namespace Desuwa.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AssetGroup(Guid Id, string Name, Guid? ParentId);

internal sealed record AssetEntry(FileReference.Managed Reference, string Name, string? KindId,
    bool IsFavorite, string[] Tags, Guid? GroupId, string Group, DateTimeOffset AddedAt, DateTimeOffset? LastUsedAt);

internal sealed record AssetEdit(string? Name = null, bool? IsFavorite = null, string[]? Tags = null);

internal sealed partial class AssetLibrary : IFileResolver, IResourceCatalog {
    public IEnumerable<FileReference> Query(ResourceCollection.Query query) =>
        Query(query.GroupId, query.Recursive, query.Tag, query.Search).Select(entry => entry.Reference);
    const int CatalogVersion = 1;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    record Row(Guid Id, string Name, string RelativePath) {
        public string? KindId { get; init; }
        public bool IsFavorite { get; init; }
        public string[] Tags { get; init; } = [];
        public Guid? GroupId { get; set; }
        public DateTimeOffset AddedAt { get; set; }
        public DateTimeOffset? LastUsedAt { get; init; }
        public bool Removed { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record LegacyRow(Guid Id, string Name, string RelativePath) : Row(Id, Name, RelativePath) {
        public string Group { get; init; } = "";
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Catalog(int Version, List<AssetGroup> Groups, List<Row> Assets) {
        public List<CollectionRow> Collections { get; init; } = [];
        internal readonly Dictionary<Guid, string> Paths = [];
        internal bool Damaged;

        internal int GroupIndex(Guid id) {
            var index = Groups.FindIndex(group => group.Id == id);
            return index >= 0 ? index : throw new IOException("分组已不存在。");
        }

        internal void RequireGroup(Guid? id) {
            if (id is { } key && !Paths.ContainsKey(key))
                throw new IOException("目标分组已不存在。");
        }

        // Groups can be stored in any order. Resolve each ancestor once, without recursion.
        internal void IndexGroups() {
            Paths.Clear();
            if (Groups.Count == 0)
                return;
            var byId = new Dictionary<Guid, AssetGroup>(Groups.Count);
            foreach (var group in Groups) {
                if (group == null || group.Id == Guid.Empty || !byId.TryAdd(group.Id, group))
                    throw new IOException("分组标识无效或重复。");
                if (string.IsNullOrWhiteSpace(group.Name) || group.Name != group.Name.Trim()
                    || group.Name.AsSpan().ContainsAny('/', '\\'))
                    throw new IOException("分组名称不能为空或包含 /、\\。");
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chain = new Stack<AssetGroup>();
            foreach (var group in Groups) {
                var path = "";
                Guid? id = group.Id;
                while (id is { } key) {
                    if (Paths.TryGetValue(key, out var prefix)) {
                        if (prefix.Length == 0)
                            throw new IOException("不能将分组移到自身或其子分组中。");
                        path = prefix;
                        break;
                    }
                    if (!byId.TryGetValue(key, out var node))
                        throw new IOException("目标分组已不存在。");
                    Paths.Add(key, ""); // In progress until the chain is unwound.
                    chain.Push(node);
                    id = node.ParentId;
                }
                while (chain.TryPop(out var part)) {
                    path = path.Length == 0 ? part.Name : $"{path}/{part.Name}";
                    if (!names.Add(path))
                        throw new IOException($"同一级已有名为「{part.Name}」的分组。");
                    Paths[part.Id] = path;
                }
            }
        }
    }

    // Tombstones still resolve for documents outside the current dependency index.
    sealed class Snapshot {
        internal readonly Dictionary<AssetId, (AssetEntry Entry, string Path, bool Removed)> ById = [];
        internal readonly List<AssetEntry> Items = [];
        internal readonly IReadOnlyList<AssetEntry> Entries;
        internal readonly IReadOnlyList<AssetGroup> Groups;
        internal readonly Dictionary<Guid, string> Paths;
        internal readonly IReadOnlyList<AssetCollection> Collections;
        internal readonly Dictionary<Guid, AssetCollection> ByCollection;
        internal readonly bool HasRows;
        internal volatile bool Complete;

        internal Snapshot(Catalog catalog) {
            Entries = Items.AsReadOnly();
            Groups = catalog.Groups.AsReadOnly();
            Paths = catalog.Paths;
            ByCollection = DecodeCollections(catalog.Collections);
            Collections = Array.AsReadOnly(ByCollection.Values.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray());
            HasRows = catalog.Assets.Count != 0 || Collections.Count != 0;
            Complete = !catalog.Damaged;
        }
    }

    readonly ILogger _log = AppLogging.CreateLogger<AssetLibrary>();
    readonly AssetStore _store;
    readonly IReadOnlyList<FileAssetKind> _kinds;
    readonly string _indexPath;
    readonly SemaphoreSlim _writer = new(1, 1);
    volatile Snapshot _snapshot;

    internal AssetLibrary(string baseDirectory, PluginRegistry? registry = null) {
        _kinds = registry?.FileAssets ?? [];
        BaseDirectory = Path.GetFullPath(baseDirectory);
        _store = new AssetStore(BaseDirectory);
        _indexPath = Path.Combine(_store.Root, "library.json");
        try {
            _snapshot = BuildSnapshot(ReadIndex(allowDamaged: true), allowDamaged: true);
            _log.LogInformation("Loaded asset library ({Assets} asset(s), {Groups} group(s), {Collections} collection(s), complete={Complete}).",
                _snapshot.Entries.Count, _snapshot.Groups.Count, _snapshot.Collections.Count, _snapshot.Complete);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            _log.LogWarning(ex, "Failed to load asset catalog from '{Path}'; starting with empty snapshot.", _indexPath);
            _snapshot = new Snapshot(new Catalog(CatalogVersion, [], [])) { Complete = false };
        }
    }

    internal event Action? Changed;
    internal string BaseDirectory { get; }
    internal IReadOnlyList<AssetGroup> Groups => _snapshot.Groups;
    internal string GroupPath(Guid? id) => id is { } key && _snapshot.Paths.TryGetValue(key, out var path) ? path : "";
    internal bool IsComplete => _snapshot.Complete;
    internal IReadOnlyList<AssetEntry> Entries => _snapshot.Entries;

    internal AssetStore Store => _store;

    internal IEnumerable<AssetEntry> Query(Guid? groupId, bool recursive, string? tag, string? search) {
        var snapshot = _snapshot;
        IEnumerable<AssetEntry> entries = snapshot.Entries;
        if (groupId is { } root) {
            if (!snapshot.Paths.ContainsKey(root))
                return [];
            if (recursive) {
                var children = snapshot.Groups.ToLookup(group => group.ParentId, group => group.Id);
                var included = new HashSet<Guid> { root };
                var pending = new Stack<Guid>();
                pending.Push(root);
                while (pending.TryPop(out var parent)) {
                    foreach (var child in children[parent]) {
                        included.Add(child);
                        pending.Push(child);
                    }
                }
                entries = entries.Where(entry => entry.GroupId is { } id && included.Contains(id));
            } else {
                entries = entries.Where(entry => entry.GroupId == root);
            }
        }
        if (!string.IsNullOrWhiteSpace(tag))
            entries = entries.Where(entry => entry.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(search))
            entries = entries.Where(entry => entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        return entries.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Reference.AssetId.Value);
    }

    internal AssetEntry? Find(AssetId id) =>
        _snapshot.ById.TryGetValue(id, out var stored) && !stored.Removed ? stored.Entry : null;

    internal (AssetEntry Entry, string Path)? FindIncludingRemoved(AssetId id) =>
        _snapshot.ById.TryGetValue(id, out var stored) ? (stored.Entry, stored.Path) : null;

    internal FileAssetKind? Kind(FileSlotType? type, string path) =>
        (type == null ? null : _kinds.FirstOrDefault(kind => kind.Type == type)) ??
        _kinds.FirstOrDefault(kind => kind.Type.Accepts(path));

    internal FileAssetKind? Kind(AssetEntry entry) {
        if (entry.KindId is { } id)
            return _kinds.FirstOrDefault(kind => kind.Id == id);
        if (Resolve(entry.Reference) is not { } path)
            return null;
        return Kind(null, path);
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

    internal async Task<FileReference.Managed> ImportAsync(string path, CancellationToken token,
        FileSlotType? type = null, Guid? groupId = null) {
        var stored = await _store.StoreFileAsync(path, token).ConfigureAwait(false);
        var kind = Kind(type, stored);
        return await RegisterAsync(Path.GetFileName(path), stored, kind?.Id, groupId, token).ConfigureAwait(false);
    }

    internal Task<FileReference.Managed> ImportPackageAssetAsync(string name, string storedPath, string? kindId,
        string[] tags, Guid? groupId, CancellationToken token) =>
        RegisterAsync(name, storedPath, kindId, groupId, token, SanitizeTags(tags));

    internal Task<Guid> EnsureGroupAsync(Guid? parentId, string name, CancellationToken token) =>
        EnsureGroupsAsync(parentId, [GroupName(name)], token);

    internal Task<Guid> EnsureGroupPathAsync(string parentName, string childName, CancellationToken token) =>
        EnsureGroupsAsync(null, [SafeGroupName(parentName, "导入"), SafeGroupName(childName, "壁纸")], token);

    async Task<Guid> EnsureGroupsAsync(Guid? parentId, string[] names, CancellationToken token) {
        Guid target = default;
        await UpdateAsync(catalog => {
            catalog.RequireGroup(parentId);
            bool changed = false;
            foreach (var name in names) {
                var group = catalog.Groups.Find(g => g.ParentId == parentId && g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (group == null) {
                    group = new AssetGroup(Guid.NewGuid(), name, parentId);
                    catalog.Groups.Add(group);
                    changed = true;
                }
                target = group.Id;
                parentId = target;
            }
            if (changed)
                catalog.IndexGroups();
            return changed;
        }, token).ConfigureAwait(false);
        return target;
    }

    static string SafeGroupName(string raw, string fallback) {
        var cleaned = string.Concat(raw.Trim().Select(c => c is '/' or '\\' || char.IsControl(c) ? '_' : c)).Trim();
        if (cleaned.Length == 0 || cleaned is "." or "..")
            return fallback;
        return cleaned.Length > 64 ? cleaned[..64].TrimEnd() : cleaned;
    }

    static string[] SanitizeTags(string[]? tags) => tags == null ? []
        : tags.Select(tag => tag.Trim()).Where(tag => tag.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    async Task<FileReference.Managed> RegisterAsync(string name, string path, string? kindId, Guid? groupId,
        CancellationToken token, string[]? initialTags = null) {
        var relative = Path.GetRelativePath(_store.Root, path).Replace(Path.DirectorySeparatorChar, '/');
        if (!relative.StartsWith("files/", StringComparison.Ordinal))
            throw new IOException("素材文件不在库的文件目录中。");
        AssetId id = default;
        var snapshot = await UpdateAsync(catalog => {
            catalog.RequireGroup(groupId);
            var rows = catalog.Assets;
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
                rows.Insert(0, new Row(id.Value, name, relative) {
                    AddedAt = DateTimeOffset.UtcNow, KindId = kindId, GroupId = groupId, Tags = initialTags ?? []
                });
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
        return ChangeRowsAsync(ids, row => row with {
            Name = name ?? row.Name, IsFavorite = edit.IsFavorite ?? row.IsFavorite, Tags = tags ?? row.Tags
        }, token);
    }

    internal Task MoveAssetsAsync(IReadOnlyCollection<AssetId> ids, Guid? groupId, CancellationToken token) =>
        ChangeRowsAsync(ids, row => row with { GroupId = groupId }, token, groupId);

    internal async Task<Guid> CreateGroupAsync(Guid? parentId, string name, CancellationToken token) {
        var group = new AssetGroup(Guid.NewGuid(), GroupName(name), parentId);
        await ChangeGroupsAsync(catalog => catalog.Groups.Add(group), token).ConfigureAwait(false);
        return group.Id;
    }

    internal Task RenameGroupAsync(Guid id, string name, CancellationToken token) => ChangeGroupsAsync(catalog => {
        var index = catalog.GroupIndex(id);
        catalog.Groups[index] = catalog.Groups[index] with { Name = GroupName(name) };
    }, token);

    internal Task MoveGroupAsync(Guid id, Guid? parentId, CancellationToken token) => ChangeGroupsAsync(catalog => {
        var index = catalog.GroupIndex(id);
        catalog.Groups[index] = catalog.Groups[index] with { ParentId = parentId };
    }, token);

    internal Task DeleteGroupAsync(Guid id, CancellationToken token) => ChangeGroupsAsync(catalog => {
        var groups = catalog.Groups;
        var index = catalog.GroupIndex(id);
        var parentId = groups[index].ParentId;
        groups.RemoveAt(index);
        for (int i = 0; i < groups.Count; i++) {
            if (groups[i].ParentId == id)
                groups[i] = groups[i] with { ParentId = parentId };
        }
        foreach (var row in catalog.Assets) {
            if (row.GroupId == id)
                row.GroupId = parentId;
        }
    }, token);

    static string GroupName(string name) {
        name = name.Trim();
        if (name is "." or ".." || name.Any(char.IsControl))
            throw new IOException("分组名称不能是 .、.. 或包含控制字符。");
        return name;
    }

    Task ChangeGroupsAsync(Action<Catalog> change, CancellationToken token) => UpdateAsync(catalog => {
        change(catalog);
        catalog.IndexGroups();
        return true;
    }, token);

    internal Task RemoveAsync(IReadOnlyCollection<AssetId> ids, CancellationToken token) =>
        ChangeRowsAsync(ids, row => row with { Removed = true }, token);

    internal Task MarkUsedAsync(AssetId id, CancellationToken token) => UpdateAsync(catalog => {
        var rows = catalog.Assets;
        var index = rows.FindIndex(row => row.Id == id.Value && !row.Removed);
        if (index < 0)
            return false;
        rows[index] = rows[index] with { LastUsedAt = DateTimeOffset.UtcNow };
        return true;
    }, token);

    Task ChangeRowsAsync(IReadOnlyCollection<AssetId> ids, Func<Row, Row> change, CancellationToken token,
        Guid? destination = null) {
        var pending = ids.ToHashSet();
        return UpdateAsync(catalog => {
            catalog.RequireGroup(destination);
            var rows = catalog.Assets;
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
        return _store.ExportAsync(stored.Path, stored.Entry.Name, destinationDirectory, token);
    }

    // One read/modify/replace transaction per batch, including across running app instances.
    Task<Snapshot> UpdateAsync(Func<Catalog, bool> update, CancellationToken token) => Task.Run(async () => {
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try {
            Directory.CreateDirectory(_store.Root);
            using var lease = await AcquireLeaseAsync(token);
            var catalog = ReadIndex();
            if (catalog.Assets.Count == 0 && catalog.Collections.Count == 0 && _snapshot.HasRows)
                throw new JsonException();
            var changed = update(catalog);
            var snapshot = BuildSnapshot(catalog, allowDamaged: false);
            token.ThrowIfCancellationRequested();
            if (changed)
                SaveIndex(catalog, token);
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

    Catalog ReadIndex(bool allowDamaged = false) {
        try {
            using var input = File.Open(_indexPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            // Peek past an optional UTF-8 BOM and whitespace without buffering the full index twice.
            int first;
            do {
                first = input.ReadByte();
            } while (first is 0xef or 0xbb or 0xbf or ' ' or '\t' or '\r' or '\n');
            input.Position = 0;
            var catalog = first == '[' ? Migrate(input) : JsonSerializer.Deserialize<Catalog>(input);
            if (catalog == null || catalog.Version != CatalogVersion || catalog.Groups == null || catalog.Assets == null || catalog.Collections == null)
                throw new JsonException();
            try {
                catalog.IndexGroups();
            } catch (IOException ex) {
                if (!allowDamaged)
                    throw new JsonException(ex.Message, ex);
                // A damaged hierarchy must not stop managed references from resolving.
                catalog.Groups.Clear();
                catalog.Paths.Clear();
                catalog.Damaged = true;
            }
            if (!allowDamaged && (catalog.Damaged || catalog.Assets.Exists(row =>
                row == null || row.GroupId is { } key && !catalog.Paths.ContainsKey(key))))
                throw new JsonException();
            return catalog;
        } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
            if (!allowDamaged && _snapshot.Groups.Count != 0)
                throw new JsonException();
            return new Catalog(CatalogVersion, [], []);
        }
    }

    static Catalog Migrate(FileStream input) {
        var rows = JsonSerializer.Deserialize<List<LegacyRow>>(input) ?? throw new JsonException();
        var catalog = new Catalog(CatalogVersion, [], new List<Row>(rows.Count));
        var groups = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        DateTimeOffset? legacyTime = null;
        foreach (var row in rows) {
            if (row == null || row.Group == null || row.GroupId != null) {
                catalog.Damaged = true;
                continue;
            }
            // Old rows have no individual timestamp. Use the last catalog write as an upper bound.
            if (row.AddedAt == default) {
                legacyTime ??= new DateTimeOffset(File.GetLastWriteTimeUtc(input.SafeFileHandle));
                row.AddedAt = legacyTime.Value;
            }
            row.GroupId = ResolveGroup(row.Group);
            catalog.Assets.Add(row);
        }
        return catalog;

        Guid? ResolveGroup(string group) {
            if (group.Length == 0)
                return null;
            if (groups.TryGetValue(group, out var id))
                return id;
            Guid? parent = null;
            var path = "";
            foreach (var name in group.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                path = path.Length == 0 ? name : $"{path}/{name}";
                if (!groups.TryGetValue(path, out id)) {
                    // Every reader must see the same IDs until a writer publishes the migrated catalog.
                    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
                    id = new Guid(hash.AsSpan(0, 16));
                    groups.Add(path, id);
                    catalog.Groups.Add(new AssetGroup(id, name, parent));
                }
                parent = id;
            }
            return parent;
        }
    }

    Snapshot BuildSnapshot(Catalog catalog, bool allowDamaged) {
        var snapshot = new Snapshot(catalog);
        foreach (var row in catalog.Assets) {
            if (row == null || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.Name) || row.RelativePath == null
                || row.Tags == null || Array.Exists(row.Tags, string.IsNullOrWhiteSpace)
                || snapshot.ById.ContainsKey(new AssetId(row.Id))) {
                if (!allowDamaged)
                    throw new JsonException();
                snapshot.Complete = false;
                continue;
            }
            // Keep legacy non-file rows in the catalog without exposing them as resolvable files.
            if (!row.RelativePath.StartsWith("files/", StringComparison.Ordinal))
                continue;
            if (_store.ResolvePath(row.RelativePath) is not { } path) {
                if (!allowDamaged)
                    throw new JsonException();
                snapshot.Complete = false;
                continue;
            }
            var group = "";
            if (row.GroupId is { } key && !catalog.Paths.TryGetValue(key, out group)) {
                if (!allowDamaged)
                    throw new JsonException();
                snapshot.Complete = false;
                row.GroupId = null;
                group = "";
            }
            var id = new AssetId(row.Id);
            var entry = new AssetEntry(new FileReference.Managed(id, Path.GetExtension(path)), row.Name,
                row.KindId, row.IsFavorite, row.Tags, row.GroupId, group, row.AddedAt, row.LastUsedAt);
            snapshot.ById.Add(id, (entry, path, row.Removed));
            if (!row.Removed)
                snapshot.Items.Add(entry);
        }
        return snapshot;
    }

    void SaveIndex(Catalog catalog, CancellationToken token) {
        var temp = $"{_indexPath}.{Guid.NewGuid():N}.tmp";
        try {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, catalog);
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
