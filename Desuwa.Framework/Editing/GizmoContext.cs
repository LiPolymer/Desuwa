using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public abstract class GizmoContext : IPluginContext {
    public abstract ElementHost Host { get; }
    public ElementContext Element => Host.Context;
    public IServiceProvider Services => Element.Services;
    public abstract IReadOnlyList<ElementHost> Selection { get; }
    public abstract CancellationToken Lifetime { get; }

    // Coordinates are DIPs on this display's overlay. Parent is the actual layout panel.
    public abstract Control Target { get; }
    public Size TargetSize => Target.Bounds.Size;
    public abstract Size OverlaySize { get; }
    public abstract Matrix LocalToOverlay { get; }
    public abstract Matrix ParentToOverlay { get; }
    public Point ToOverlay(Point local) => local.Transform(LocalToOverlay);
    public Point ToLocal(Point overlay) => overlay.Transform(LocalToOverlay.Invert());
    public Point ToParent(Point overlay) => overlay.Transform(ParentToOverlay.Invert());
    public event Action? GeometryChanged;
    protected void RaiseGeometryChanged() => GeometryChanged?.Invoke();

    // Optional overlay content. A behavior-only gizmo just registers input callbacks.
    public Control? Visual { get; set; }
    // Set at mount when the gizmo draws its own frame instead of the layout outline.
    public bool ReplacesSelectionOutline { get; set; }
    public Func<GizmoPointer, IGizmoGesture?>? BeginGesture { get; set; }
    public Func<Key, KeyModifiers, bool>? KeyPressed { get; set; }
}
