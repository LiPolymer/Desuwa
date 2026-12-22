using Avalonia;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Plugins;

public sealed class ArrangementBuilder<T> : InspectorBuilder<T, ArrangementBuilder<T>> where T : Arrangement {
    internal ArrangementBuilder(PluginRegistration entry) : base(entry) { }

    public ArrangementBuilder<T> Catalog(string name) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Entry.Published || Entry.ArrangementName != null)
            throw new InvalidOperationException($"Cannot redefine the layout entry for '{Entry.Id}'.");
        Entry.ArrangementName = name;
        return this;
    }

    public ArrangementBuilder<T> Presenter(Func<T, IArrangementPresenter> factory) {
        ArgumentNullException.ThrowIfNull(factory);
        return Presenter((layout, _) => factory(layout));
    }

    public ArrangementBuilder<T> Presenter(Func<T, ElementContext, IArrangementPresenter> factory) {
        ArgumentNullException.ThrowIfNull(factory);
        if (Entry.Published || Entry.PresenterFactory is not null)
            throw new InvalidOperationException($"Cannot redefine the presenter for '{Entry.Id}'.");
        Entry.PresenterFactory = (layout, context) => factory((T)layout, context);
        return this;
    }

    public ArrangementBuilder<T> Gizmo<TGizmo>(GizmoActivation activation = GizmoActivation.Selected)
        where TGizmo : IGizmo<T>, new() {
        Entry.AddGizmo<T, TGizmo>(activation);
        return this;
    }

    public ArrangementBuilder<T> PlacementGizmo<TGizmo>(GizmoActivation activation = GizmoActivation.Selected)
        where TGizmo : IGizmo<T>, new() {
        Entry.AddGizmo<T, TGizmo>(activation, isPlacement: true);
        return this;
    }

    public ArrangementBuilder<T> PositionChild(Action<T, Element, Point> positionChild) {
        ArgumentNullException.ThrowIfNull(positionChild);
        if (Entry.Published || Entry.ChildPositioner is not null)
            throw new InvalidOperationException($"Cannot redefine child positioning for '{Entry.Id}'.");
        Entry.ChildPositioner = (layout, child, position) => positionChild((T)layout, child, position);
        return this;
    }

    public PlacementBuilder<TPlacement> Placement<TPlacement>(Func<T, Element, TPlacement> resolve)
        where TPlacement : Placement {
        ArgumentNullException.ThrowIfNull(resolve);
        if (Entry.Published || Entry.PlacementResolver != null)
            throw new InvalidOperationException($"Cannot redefine placement for '{Entry.Id}'.");
        Entry.PlacementResolver = (layout, child) => resolve((T)layout, child);
        return new PlacementBuilder<TPlacement>(Entry);
    }
}
