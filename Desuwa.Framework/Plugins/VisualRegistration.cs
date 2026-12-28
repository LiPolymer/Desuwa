using System.Collections.Immutable;
using Avalonia;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public abstract class VisualRegistration<T> : ModelRegistration<T> where T : class, IDrivable {
    private protected VisualRegistration(string id, Type type, Func<T> factory) : base(id, type, factory) { }

    public ImmutableArray<GizmoRegistration> Gizmos { get; private set; } = [];

    internal void AddGizmo<TModel, TGizmo>(GizmoActivation activation, ExperienceRequirement requirement = ExperienceRequirement.None)
        where TModel : class, T where TGizmo : IGizmo<TModel>, new() {
        if (Published)
            throw new InvalidOperationException($"Cannot add a gizmo to published registration '{Id}'.");
        Gizmos = Gizmos.Add(new GizmoRegistration<TModel, TGizmo>(activation, requirement));
    }
}

public sealed class ElementRegistration : VisualRegistration<Element> {
    internal ElementRegistration(string id, Type type, Func<Element> factory) : base(id, type, factory) { }

    public ElementCatalogEntry? Catalog { get; internal set; }
    internal Action<ElementHost>? ViewFactory { get; set; }
    internal Action<ElementHost>? PreviewFactory { get; set; }

    internal override void Prepare() {
        if (Catalog != null && ViewFactory == null)
            throw new InvalidOperationException($"Catalog element '{Id}' needs a view.");
        base.Prepare();
    }
}

public sealed class ModifierRegistration : VisualRegistration<Modifier> {
    internal ModifierRegistration(string id, Type type, Func<Modifier> factory) : base(id, type, factory) { }

    public ModifierCatalogEntry? Catalog { get; internal set; }
    internal Func<Modifier, ModifierContext, ModifierMount>? MountModifier { get; set; }
    internal List<Func<Element, string?>>? ModifierRequirements { get; set; }
    internal bool SingleModifier { get; set; }
}

public sealed class ArrangementRegistration : VisualRegistration<Arrangement> {
    internal ArrangementRegistration(string id, Type type, Func<Arrangement> factory) : base(id, type, factory) { }

    public string? ArrangementName { get; internal set; }
    public PlacementRegistration? Placement { get; internal set; }
    public ImmutableArray<GizmoRegistration> PlacementGizmos { get; internal set; } = [];
    internal Func<Arrangement, ElementContext, IArrangementPresenter>? PresenterFactory { get; set; }
    internal Action<Arrangement, Element, Point>? ChildPositioner { get; set; }

    public void PositionChild(Arrangement layout, Element child, Point position) =>
        ChildPositioner?.Invoke(layout, child, position);

    internal IArrangementPresenter CreatePresenter(Arrangement arrangement, ElementContext context) =>
        PresenterFactory?.Invoke(arrangement, context)
        ?? throw new InvalidOperationException($"No arrangement presenter registered for '{Id}'.");

    internal override void Prepare() {
        if (ArrangementName != null && PresenterFactory == null)
            throw new InvalidOperationException($"Layout '{Id}' needs a presenter.");
        base.Prepare();
        Placement?.Prepare();
    }

    internal override void Publish() {
        base.Publish();
        Placement?.Publish();
    }
}

public sealed class PlacementRegistration : ModelRegistration {
    readonly Func<Arrangement, Element, Placement> _resolve;

    internal PlacementRegistration(ArrangementRegistration owner, Type type, Func<Arrangement, Element, Placement> resolve)
        : base(owner.Id, type) => (Owner, _resolve) = (owner, resolve);

    public ArrangementRegistration Owner { get; }
    public Placement Resolve(Arrangement arrangement, Element child) => _resolve(arrangement, child);
}
