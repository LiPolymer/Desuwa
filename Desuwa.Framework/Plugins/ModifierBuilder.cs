using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class ModifierBuilder<T> : InspectableModelBuilder<T, ModifierBuilder<T>> where T : Modifier {
    internal ModifierBuilder(ModifierRegistration entry) : base(entry) { }
    new ModifierRegistration Entry => (ModifierRegistration)base.Entry;

    public ModifierBuilder<T> Catalog(string name, string category, Func<Control>? icon = null) {
        if (Entry.Published || Entry.Catalog != null)
            throw new InvalidOperationException($"Cannot redefine the catalog entry for '{Entry.Id}'.");
        Entry.Catalog = new ModifierCatalogEntry(name, category, icon);
        return this;
    }

    /// <summary>Sets the catalog icon on an already-declared catalog entry (e.g. from <see cref="ModifierAttribute"/>).</summary>
    public ModifierBuilder<T> Icon(Func<Control> icon) {
        ArgumentNullException.ThrowIfNull(icon);
        if (Entry.Published || Entry.Catalog == null)
            throw new InvalidOperationException($"Declare Catalog (or [Modifier] Name/Category) before Icon on '{Entry.Id}'.");
        Entry.Catalog.IconFactory = icon;
        return this;
    }

    public ModifierBuilder<T> Runtime<TRuntime>() where TRuntime : class, IModifierRuntime<T>, new() {
        if (Entry.Published || Entry.MountModifier != null)
            throw new InvalidOperationException($"Cannot redefine the runtime for '{Entry.Id}'.");
        Entry.MountModifier = ModifierMount.Create<T, TRuntime>;
        return this;
    }

    public ModifierBuilder<T> SingleInstance() {
        if (Entry.Published || Entry.SingleModifier)
            throw new InvalidOperationException($"Cannot redefine the instance limit for '{Entry.Id}'.");
        Entry.SingleModifier = true;
        return this;
    }

    public ModifierBuilder<T> Requires<TCapability>(string reason) where TCapability : class {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (Entry.Published)
            throw new InvalidOperationException($"Cannot change requirements for '{Entry.Id}'.");
        (Entry.ModifierRequirements ??= []).Add(element => element is TCapability ? null : reason);
        return this;
    }

    public ModifierBuilder<T> Gizmo<TGizmo>(GizmoActivation activation = GizmoActivation.Selected,
        ExperienceRequirement requirement = ExperienceRequirement.None)
        where TGizmo : IGizmo<T>, new() {
        Entry.AddGizmo<T, TGizmo>(activation, requirement);
        return this;
    }
}
