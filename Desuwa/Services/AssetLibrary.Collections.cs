using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Desuwa.Framework.Assets;

namespace Desuwa.Services;

internal sealed record AssetCollection(Guid Id, string Name, IReadOnlyList<ResourceReference> Members);

internal sealed partial class AssetLibrary {
    sealed record CollectionRow(Guid Id, string Name, JsonNode[] Members);

    internal IReadOnlyList<AssetCollection> Collections => _snapshot.Collections;
    public IEnumerable<ResourceReference> Members(Guid id) => _snapshot.ByCollection.GetValueOrDefault(id)?.Members ?? [];

    internal string Describe(ResourceCollection source) => source switch {
        ResourceCollection.Named named => _snapshot.ByCollection.GetValueOrDefault(named.Id)?.Name ?? "集合已删除",
        ResourceCollection.Query query => string.Join(" · ", new[] {
            query.GroupId == null ? "全部素材" : GroupPath(query.GroupId) is { Length: > 0 } group ? group : "分组已删除",
            query.Tag, query.Search }.Where(s => !string.IsNullOrWhiteSpace(s))),
        ResourceCollection.Folder folder => folder.Path,
        ResourceCollection.Snapshot snapshot => $"已选 {snapshot.Items.Length} 项",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    internal async Task<Guid> SaveCollectionAsync(Guid? id, string name, IReadOnlyList<ResourceReference> members, CancellationToken token) {
        name = name.Trim();
        if (name.Length is 0 or > 128) throw new IOException("请输入 1 至 128 个字符的集合名称。");
        if (members.Count > ResourceCollection.MaxItems) throw new IOException("集合成员过多。");
        var key = id ?? Guid.NewGuid();
        var items = members.ToArray();
        await UpdateAsync(catalog => {
            int index = catalog.Collections.FindIndex(row => row.Id == key);
            if (id != null && index < 0) throw new IOException("集合已删除。");
            if (catalog.Collections.Any(row => row.Id != key && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("已存在同名集合。");
            var data = new JsonNode[items.Length];
            for (int i = 0; i < items.Length; i++) {
                token.ThrowIfCancellationRequested();
                if (items[i] is null or PublishedResourceReference) throw new IOException("集合中只能保存持久化资源。");
                data[i] = ResourceReference.EncodePersistent(items[i])!;
            }
            var row = new CollectionRow(key, name, data);
            if (index < 0) catalog.Collections.Add(row);
            else catalog.Collections[index] = row;
            return true;
        }, token);
        return key;
    }

    internal Task DeleteCollectionAsync(Guid id, CancellationToken token) => UpdateAsync(catalog => {
        if (catalog.Collections.RemoveAll(row => row.Id == id) == 0) throw new IOException("集合已删除。");
        return true;
    }, token);

    // Validate the entire graph under the index write lease. An edit can deepen another root.
    static Dictionary<Guid, AssetCollection> DecodeCollections(List<CollectionRow> rows) {
        var byId = new Dictionary<Guid, AssetCollection>(rows.Count);
        if (rows.Count == 0) return byId;
        foreach (var row in rows) {
            if (row == null || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.Name) || row.Members == null)
                throw new JsonException("无效的集合记录。");
            var items = Array.ConvertAll(row.Members, node => ResourceReference.DecodePersistent(node) ?? throw new JsonException());
            if (!byId.TryAdd(row.Id, new(row.Id, row.Name, Array.AsReadOnly(items)))) throw new JsonException("集合标识重复。");
        }
        var seen = new Dictionary<Guid, (int Depth, int Count)>();
        foreach (var id in byId.Keys) Visit(id, 1);
        return byId;

        (int Depth, int Count) Visit(Guid id, int level) {
            if (level > ResourceCollection.MaxDepth) throw new IOException("集合嵌套不能超过 16 层。");
            if (seen.TryGetValue(id, out var known))
                return known.Depth > 0 ? known : throw new IOException("集合不能直接或间接引用自身。");
            if (!byId.TryGetValue(id, out var entry)) throw new IOException("引用的集合不存在，或仍有其他集合引用它。");
            seen[id] = default;
            int depth = 1, count = 0;
            foreach (var item in entry.Members) {
                if (item is ResourceCollection.Named child) {
                    var nested = Visit(child.Id, level + 1);
                    depth = Math.Max(depth, nested.Depth + 1);
                    count += nested.Count;
                }
                count++;
                if (count > ResourceCollection.MaxItems) throw new IOException("集合展开后成员过多。");
            }
            if (depth > ResourceCollection.MaxDepth) throw new IOException("集合嵌套不能超过 16 层。");
            return seen[id] = (depth, count);
        }
    }
}
