using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public abstract class InspectorContext {
    public abstract IReadOnlyList<Element> Selection { get; }
    public abstract IServiceProvider Services { get; }
    public abstract CancellationToken Lifetime { get; }
    public abstract bool IsFocused { get; }
    public abstract void Focus();
    public abstract bool CancelGesture();

    // The newest request owns canvas input until disposed or its inspector unmounts.
    // Resolve separately on every display; null means this host has no drawing target.
    public IDisposable RequestGizmo<T, TGizmo>(T target, Func<ElementHost, Control?> resolve)
        where T : class where TGizmo : IGizmo<T>, new() {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(resolve);
        Lifetime.ThrowIfCancellationRequested();
        return ActivateGizmo(target, new GizmoRegistration<T, TGizmo>(GizmoActivation.Always, false), resolve);
    }

    protected abstract IDisposable ActivateGizmo(object target, GizmoRegistration registration, Func<ElementHost, Control?> resolve);

    // The last canvas the user interacted with, not the monitor containing the tool window.
    public abstract IReadOnlyList<ElementHost> SelectedHosts { get; }
    public abstract Size OverlaySize { get; }
    public abstract Matrix ParentToOverlay { get; }
    public abstract event Action? PreviewChanged;
    public abstract bool IsPreviewing { get; }

    /// <summary>Optional inline f(x) button provided by the editor host for one declared driver slot.</summary>
    public virtual Control? CreateDriverButton(object target, string slotId) => null;
}
