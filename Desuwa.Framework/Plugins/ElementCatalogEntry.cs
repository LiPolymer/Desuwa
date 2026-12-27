using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Plugins;

public abstract class ElementCatalogEntry {
    internal ElementCatalogEntry(string name, string category, Func<Control>? icon) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        Name = name;
        Category = category;
        IconFactory = icon;
    }

    public string Name { get; }
    public string Category { get; }
    public virtual string? Description => null;
    public virtual Guid? PrefabId => null;
    // Each tree row and catalog button needs its own visual.
    public Func<Control>? IconFactory { get; }
    public abstract ValueTask<Element?> CreateAsync(ElementCreationContext context);
}

sealed class ElementCatalogEntry<T>(ElementRegistration registration, string name, string category, Func<Control>? icon,
    Func<ElementCreationContext, ValueTask<T?>>? creator) : ElementCatalogEntry(name, category, icon) where T : Element {
    public override async ValueTask<Element?> CreateAsync(ElementCreationContext context) {
        ArgumentNullException.ThrowIfNull(context);
        context.Lifetime.ThrowIfCancellationRequested();
        var element = creator is null ? registration.Create() : await creator(context);
        context.Lifetime.ThrowIfCancellationRequested();
        if (element is not null && element.GetType() != registration.ModelType)
            throw new InvalidOperationException($"The creator for '{registration.Id}' must return a {registration.ModelType.Name}.");
        return element;
    }
}
