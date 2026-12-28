using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class ElementBuilder<T> : InspectableModelBuilder<T, ElementBuilder<T>> where T : Element {
    internal ElementBuilder(ElementRegistration entry) : base(entry) { }
    new ElementRegistration Entry => (ElementRegistration)base.Entry;

    public ElementBuilder<T> Catalog(string name, string category, Func<Control>? icon = null,
        Func<ElementCreationContext, ValueTask<T?>>? creator = null) {
        if (Entry.Published || Entry.Catalog is not null)
            throw new InvalidOperationException($"Cannot redefine the catalog entry for '{Entry.Id}'.");
        Entry.Catalog = new ElementCatalogEntry<T>(Entry, name, category, icon, creator);
        return this;
    }

    /// <summary>Sets the catalog icon on an already-declared catalog entry (e.g. from <see cref="ElementAttribute"/>).</summary>
    public ElementBuilder<T> Icon(Func<Control> icon) {
        ArgumentNullException.ThrowIfNull(icon);
        if (Entry.Published || Entry.Catalog is null)
            throw new InvalidOperationException($"Declare Catalog (or [Element] Name/Category) before Icon on '{Entry.Id}'.");
        Entry.Catalog.IconFactory = icon;
        return this;
    }

    /// <summary>Sets the interactive creator on an already-declared catalog entry (e.g. from <see cref="ElementAttribute"/>).</summary>
    public ElementBuilder<T> Creator(Func<ElementCreationContext, ValueTask<T?>> creator) {
        ArgumentNullException.ThrowIfNull(creator);
        if (Entry.Published || Entry.Catalog is not ElementCatalogEntry<T> entry)
            throw new InvalidOperationException($"Declare Catalog (or [Element] Name/Category) before Creator on '{Entry.Id}'.");
        entry.Creator = creator;
        return this;
    }

    public ElementBuilder<T> View<TView>() where TView : Control, new() =>
        View(static (element, _) => new TView { DataContext = element });

    public ElementBuilder<T> View(Func<T, ElementContext, Control> factory) {
        ArgumentNullException.ThrowIfNull(factory);
        if (Entry.Published || Entry.ViewFactory is not null)
            throw new InvalidOperationException($"Cannot redefine the view for '{Entry.Id}'.");
        Entry.ViewFactory = host => host.Mount(factory);
        return this;
    }

    /// <summary>Opt in to non-interactive presentation. Omit the factory only for a preview-safe runtime view.</summary>
    public ElementBuilder<T> Preview(Func<T, ElementContext, Control>? factory = null) {
        if (Entry.Published || Entry.PreviewFactory != null || Entry.ViewFactory == null)
            throw new InvalidOperationException($"Register one preview after the view for '{Entry.Id}'.");
        Entry.PreviewFactory = factory == null ? Entry.ViewFactory : host => host.Mount(factory);
        return this;
    }

    public ElementBuilder<T> Gizmo<TGizmo>(GizmoActivation activation = GizmoActivation.Selected,
        ExperienceRequirement requirement = ExperienceRequirement.None)
        where TGizmo : IGizmo<T>, new() {
        Entry.AddGizmo<T, TGizmo>(activation, requirement);
        return this;
    }
}
