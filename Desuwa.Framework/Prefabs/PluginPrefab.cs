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

    public ElementCatalogEntry? ElementCatalog { get; }
    public ModifierCatalogEntry? ModifierCatalog { get; }
    public bool IsListed => ElementCatalog != null || ModifierCatalog != null;

    internal PluginPrefab(PrefabBuilder builder, PluginRegistry registry) {
        Info = builder.Info;
        if (builder.Category is { } category) {
            if (Info.Kind == PrefabKind.Element)
                ElementCatalog = new PrefabCatalogEntry(Info, category, builder.IconFactory, builder.ConfigureInstance);
            else
                ModifierCatalog = new ModifierCatalogEntry(Info.Name, category, builder.IconFactory);
        }
        var create = builder.Create;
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

internal sealed class PrefabCatalogEntry(PrefabEntryInfo info, string category, Func<Avalonia.Controls.Control>? icon,
    Func<ElementCreationContext, PrefabElement, ValueTask<bool>>? configureInstance)
    : ElementCatalogEntry(info.Name, category, icon) {
    public override string? Description => info.Description;
    public override Guid? PrefabId => info.Id;
    public override async ValueTask<Element?> CreateAsync(ElementCreationContext context) {
        context.Lifetime.ThrowIfCancellationRequested();
        var instance = new PrefabElement { PrefabId = info.Id };
        if (configureInstance == null) return instance;
        bool created = await configureInstance(context, instance);
        context.Lifetime.ThrowIfCancellationRequested();
        return created ? instance : null;
    }
}
