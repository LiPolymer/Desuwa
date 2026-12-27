using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Plugins;

/// <summary>Definitions without a catalog entry can be referenced but are not offered for insertion.</summary>
public sealed class PrefabBuilder {
    readonly PluginBuilder _owner;
    internal PrefabEntryInfo Info { get; }
    internal Func<PluginRegistry, PrefabDocument> Create { get; }
    internal string? Category { get; private set; }
    internal Func<Control>? IconFactory { get; private set; }
    internal Func<ElementCreationContext, PrefabElement, ValueTask<bool>>? ConfigureInstance { get; private set; }
    public Guid Id => Info.Id;

    internal PrefabBuilder(PluginBuilder owner, PrefabEntryInfo info, Func<PluginRegistry, PrefabDocument> create) {
        _owner = owner;
        Info = info;
        Create = create;
    }

    public PrefabBuilder Catalog(string category, Func<Control>? icon = null,
        Func<ElementCreationContext, PrefabElement, ValueTask<bool>>? configureInstance = null) {
        if (configureInstance != null && Info.Kind != PrefabKind.Element)
            throw new InvalidOperationException("Only element prefabs support interactive creation.");
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        if (_owner.Published || Category != null)
            throw new InvalidOperationException($"Cannot redefine the catalog entry for '{Info.PluginKey}'.");
        Category = category;
        IconFactory = icon;
        ConfigureInstance = configureInstance;
        return this;
    }
}
