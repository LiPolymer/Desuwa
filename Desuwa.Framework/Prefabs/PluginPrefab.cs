using System.Security.Cryptography;
using System.Text;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Prefabs;

/// <summary>A registry-scoped definition. Cache only serialized content; never share a mutable scene between instances.</summary>
public sealed class PluginPrefab {
    sealed record Definition(byte[] Data, Guid[] Dependencies);
    readonly Lazy<Definition> _snapshot;
    public PrefabEntryInfo Info { get; }

    internal PluginPrefab(PrefabEntryInfo info, PluginRegistry registry, Func<PluginRegistry, PrefabDocument> create) {
        Info = info;
        _snapshot = new(() => {
            var document = create(registry);
            var dependencies = new HashSet<Guid>();
            if (document is ElementPrefabDocument element)
                ContentGraph.VisitReferences(element.Content, registry, hit => {
                    if (hit.Reference.Kind == ReferenceKind.Prefab && hit.Reference.TargetId is { } id)
                        dependencies.Add(id);
                });
            return new Definition(new PrefabSerializer(registry).Serialize(document), [.. dependencies]);
        });
    }

    public static Guid IdFor(string key) {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"desuwa.prefab:{key}"));
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    public ReadOnlySpan<Guid> Dependencies => _snapshot.Value.Dependencies;
    public ReadOnlySpan<byte> Snapshot => _snapshot.Value.Data;
    public PrefabDocument Load(PrefabSerializer serializer) => serializer.Deserialize(_snapshot.Value.Data);
}

internal sealed class PrefabCatalogEntry(PrefabEntryInfo info) : ElementCatalogEntry(info.Name, "插件预置", null) {
    public override ValueTask<Element?> CreateAsync(ElementCreationContext context) {
        context.Lifetime.ThrowIfCancellationRequested();
        return ValueTask.FromResult<Element?>(new PrefabElement { Name = Name, PrefabId = info.Id });
    }
}
