using Avalonia.Controls;

namespace Desuwa.Framework.Plugins;

public sealed class ModifierCatalogEntry {
    internal ModifierCatalogEntry(string name, string category, Func<Control>? icon) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        Name = name;
        Category = category;
        IconFactory = icon;
    }

    public string Name { get; }
    public string Category { get; }
    public Func<Control>? IconFactory { get; internal set; }
}
