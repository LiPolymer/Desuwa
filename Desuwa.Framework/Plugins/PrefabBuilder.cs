using Avalonia.Controls;
using Desuwa.Framework.Prefabs;

namespace Desuwa.Framework.Plugins;

/// <summary>Definitions without a catalog entry can be referenced but are not offered for insertion.</summary>
public sealed class PrefabBuilder {
    readonly PluginBuilder _owner;
    internal PrefabEntryInfo Info { get; }
    internal Func<PluginRegistry, PrefabDocument> Create { get; }
    internal string? Category { get; private set; }
    internal Func<Control>? IconFactory { get; private set; }
    public Guid Id => Info.Id;

    internal PrefabBuilder(PluginBuilder owner, PrefabEntryInfo info, Func<PluginRegistry, PrefabDocument> create) {
        _owner = owner;
        Info = info;
        Create = create;
    }

    public PrefabBuilder Catalog(string category, Func<Control>? icon = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        if (_owner.Published || Category != null)
            throw new InvalidOperationException($"Cannot redefine the catalog entry for '{Info.PluginKey}'.");
        Category = category;
        IconFactory = icon;
        return this;
    }
}
