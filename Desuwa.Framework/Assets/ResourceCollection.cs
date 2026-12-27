using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Assets;

public interface IResourceCatalog {
    IEnumerable<FileReference> Query(ResourceCollection.Query query);
}

/// <summary>A selection recipe, not a player. A snapshot preserves order and repeated references.</summary>
public abstract record ResourceCollection {
    private ResourceCollection() { }
    public sealed record Snapshot(ImmutableArray<FileReference> Items) : ResourceCollection;
    public sealed record Folder(string Path) : ResourceCollection;
    public sealed record Query(Guid? GroupId, bool Recursive = true, string? Tag = null, string? Search = null) : ResourceCollection;

    public JsonObject Encode(ResourceConstraint constraint) {
        var value = new JsonObject { ["$collection"] = constraint.Id };
        switch (this) {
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

    public static ResourceCollection Decode(JsonNode node, ResourceConstraint constraint) {
        if (node is not JsonObject obj || obj["$collection"]?.GetValue<string>() != constraint.Id)
            throw new JsonException("Invalid collection constraint.");
        if (obj["items"] is JsonArray items)
            return new Snapshot([.. items.Select(item => FileReference.Decode(item) ?? throw new JsonException("Missing collection item."))]);
        if (obj["folder"]?.GetValue<string>() is { Length: > 0 } path) return new Folder(path);
        if (!obj.ContainsKey("group")) throw new JsonException("Missing collection source.");
        return new Query(obj["group"] is { } id ? Guid.Parse(id.GetValue<string>()) : null,
            obj["recursive"]?.GetValue<bool>() ?? true, obj["tag"]?.GetValue<string>(), obj["search"]?.GetValue<string>());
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
            IEnumerable<FileReference> candidates = this switch {
                Snapshot snapshot => snapshot.Items,
                Query query => catalog?.Query(query) ?? [],
                Folder folder => constraint.FolderSlot.Scan(folder.Path).Select(path => new FileReference.External(path)),
                _ => throw new InvalidOperationException()
            };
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

    internal ResourceCollection Remap(Func<FileReference?, FileReference?> map) => this switch {
        Snapshot list => new Snapshot([.. list.Items.Select(item => map(item)).OfType<FileReference>()]),
        Folder folder when map(new FileReference.External(folder.Path)) is FileReference.External next => new Folder(next.Path),
        _ => this
    };
}
