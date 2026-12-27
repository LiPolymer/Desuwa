using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Assets;

public interface IResourceCatalog {
    IEnumerable<FileReference> Query(ResourceCollection.Query query);
    IEnumerable<ResourceReference> Members(Guid id);
}

/// <summary>A selection recipe, not a player. A snapshot preserves order and repeated references.</summary>
public abstract record ResourceCollection : ResourceReference {
    public const int MaxDepth = 16;
    public const int MaxItems = 65536;
    public sealed record Named(Guid Id) : ResourceCollection;
    private ResourceCollection() { }
    public sealed record Snapshot(ImmutableArray<FileReference> Items) : ResourceCollection;
    public sealed record Folder(string Path) : ResourceCollection;
    public sealed record Query(Guid? GroupId, bool Recursive = true, string? Tag = null, string? Search = null) : ResourceCollection;

    public JsonObject Encode(ResourceConstraint constraint) => EncodeMember(constraint.Id);

    internal JsonObject EncodeMember(string memberId) {
        var value = new JsonObject { ["$collection"] = memberId };
        switch (this) {
            case Named named: value["collectionId"] = named.Id.ToString("D"); break;
            case Snapshot list:
                var items = new JsonArray();
                foreach (var item in list.Items) items.Add(FileReference.Encode(item));
                value["items"] = items;
                break;
            case Folder folder: value["folder"] = folder.Path; break;
            case Query query:
                value["group"] = query.GroupId?.ToString("D");
                value["recursive"] = query.Recursive;
                value["tag"] = query.Tag;
                value["search"] = query.Search;
                break;
        }
        return value;
    }

    public static ResourceCollection Decode(JsonNode node, ResourceConstraint constraint) => DecodeMember(node, constraint.Id);

    internal static ResourceCollection DecodeMember(JsonNode node, string? expected) {
        if (node is not JsonObject obj || obj["$collection"]?.GetValue<string>() is not { Length: > 0 } id ||
            expected != null && id != expected) throw new JsonException("Invalid collection constraint.");
        if (obj.ContainsKey("collectionId")) return new Named(ReadId(obj["collectionId"]));
        if (obj["items"] is JsonArray items)
            return new Snapshot([.. items.Select(item => FileReference.Decode(item) ?? throw new JsonException("Missing collection item."))]);
        if (obj["folder"]?.GetValue<string>() is { Length: > 0 } path) return new Folder(path);
        if (!obj.ContainsKey("group")) throw new JsonException("Missing collection source.");
        return new Query(obj["group"] is { } group ? ReadId(group) : null,
            obj["recursive"]?.GetValue<bool>() ?? true, obj["tag"]?.GetValue<string>(), obj["search"]?.GetValue<string>());
    }

    static Guid ReadId(JsonNode? node) => Guid.TryParse(node?.GetValue<string>(), out var id) && id != Guid.Empty
        ? id : throw new JsonException("Invalid collection id.");

    IEnumerable<FileReference> Expand(IResourceCatalog? catalog, ResourceConstraint rule, CancellationToken token) {
        var path = new HashSet<Guid>();
        int budget = MaxItems;
        return Walk(this);

        IEnumerable<FileReference> Walk(ResourceReference reference) {
            token.ThrowIfCancellationRequested();
            if (--budget < 0) throw new InvalidDataException("集合展开超出上限。");
            if (reference is FileReference file) {
                yield return file;
                yield break;
            }
            if (reference is Named named) {
                if (catalog == null) yield break;
                if (path.Count >= MaxDepth || !path.Add(named.Id)) throw new InvalidDataException("集合嵌套过深或存在循环引用。");
                foreach (var child in catalog.Members(named.Id))
                    foreach (var member in Walk(child)) yield return member;
                path.Remove(named.Id);
                yield break;
            }
            IEnumerable<FileReference> candidates = reference switch {
                Snapshot snapshot => snapshot.Items,
                Query query => catalog?.Query(query) ?? [],
                Folder folder => rule.FolderSlot.Scan(folder.Path).Select(path => new FileReference.External(path)),
                _ => throw new InvalidDataException("集合成员不是持久化资源。")
            };
            foreach (var item in candidates) {
                token.ThrowIfCancellationRequested();
                if (--budget < 0) throw new InvalidDataException("集合展开超出上限。");
                yield return item;
            }
        }
    }

    public Task<ImmutableArray<FileReference>> ResolveAsync(ResourceConstraint constraint, IServiceProvider? services, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (this is Snapshot list) {
            int index = 0;
            while (index < list.Items.Length && constraint.Evaluate(ResourceMetadata.Describe(list.Items[index])) == ConstraintResult.Accepted) index++;
            if (index == list.Items.Length) return Task.FromResult(list.Items);
            var accepted = ImmutableArray.CreateBuilder<FileReference>(list.Items.Length);
            accepted.AddRange(list.Items, index);
            for (; index < list.Items.Length; index++) {
                token.ThrowIfCancellationRequested();
                var item = list.Items[index];
                var result = constraint.Evaluate(ResourceMetadata.Describe(item));
                if (result == ConstraintResult.Unknown) break;
                if (result == ConstraintResult.Accepted) accepted.Add(item);
            }
            if (index == list.Items.Length) return Task.FromResult(accepted.ToImmutable());
        }
        var catalog = services?.Get<IResourceCatalog>();
        return Task.Run(async () => {
            var candidates = Expand(catalog, constraint, token);
            var result = ImmutableArray.CreateBuilder<FileReference>();
            foreach (var item in candidates) {
                token.ThrowIfCancellationRequested();
                try {
                    if (await constraint.CheckAsync(item, services, token).ConfigureAwait(false) == ConstraintResult.Accepted) result.Add(item);
                } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
            return result.ToImmutable();
        }, token);
    }

    internal static void VisitFiles(ResourceConstraint member, Func<ResourceCollection?> read, Action<ResourceCollection?> write,
        Action<FileSlotType, Func<FileReference?>, Action<FileReference?>, Action<Snapshot>?> visit) {
        if (read() is Snapshot list) {
            for (int i = list.Items.Length - 1; i >= 0; i--) {
                int index = i;
                Snapshot Current() => (Snapshot)read()!;
                visit(member.Files, () => Current().Items[index], next => {
                    var items = Current().Items;
                    write(new Snapshot(next == null ? items.RemoveAt(index) : items.SetItem(index, next)));
                }, null);
            }
        } else if (read() is Folder folder) {
            visit(member.FolderSlot, () => new FileReference.External(folder.Path),
                next => write(next is FileReference.External ext ? new Folder(ext.Path) : null), write);
        }
    }

    internal ResourceCollection Remap(Func<FileReference?, FileReference?> map) => this switch {
        Snapshot list => new Snapshot([.. list.Items.Select(item => map(item)).OfType<FileReference>()]),
        Folder folder when map(new FileReference.External(folder.Path)) is FileReference.External next => new Folder(next.Path),
        _ => this
    };
}
