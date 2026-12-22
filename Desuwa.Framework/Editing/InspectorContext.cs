using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public abstract class InspectorContext : IPluginContext {
    public abstract IReadOnlyList<Element> Selection { get; }
    public abstract IServiceProvider Services { get; }
    public abstract CancellationToken Lifetime { get; }
    public abstract bool IsFocused { get; }
    public abstract void Focus();
    public abstract bool CancelGesture();

    protected abstract ModelRegistration ResolveRegistration(IDrivable target);

    /// <summary>Explicitly embed declared fields in a hand-written inspector, in the requested order.</summary>
    public Control EditFields(IDrivable target, params ReadOnlySpan<ModelField> fields) {
        Lifetime.ThrowIfCancellationRequested();
        var available = target is Driver driver ? driver.GetFields() : ResolveRegistration(target).GetFields();
        var selected = new ModelField[fields.Length];
        for (int i = 0; i < fields.Length; i++) {
            var handle = fields[i];
            selected[i] = available.FirstOrDefault(f => f.Id == handle.Id && f.GetType() == handle.GetType() && f.Setter != null)
                ?? throw new ArgumentException($"Unknown editable field '{handle.Id}'.", nameof(fields));
        }
        var mount = InspectorMount.CreateFields(target, selected, explicitSelection: true);
        Lifetime.Register(static state => ((InspectorMount)state!).Dispose(), mount);
        return mount.View;
    }

    // The newest request owns canvas input until disposed or its inspector unmounts.
    // Resolve separately on every display; null means this host has no drawing target.
    public IDisposable RequestGizmo<T, TGizmo>(T target, Func<ElementHost, Control?> resolve)
        where T : class where TGizmo : IGizmo<T>, new() {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(resolve);
        Lifetime.ThrowIfCancellationRequested();
        return ActivateGizmo(target, new GizmoRegistration<T, TGizmo>(GizmoActivation.Always), resolve);
    }

    protected abstract IDisposable ActivateGizmo(object target, GizmoRegistration registration, Func<ElementHost, Control?> resolve);

    // The last canvas the user interacted with, not the monitor containing the tool window.
    public abstract IReadOnlyList<ElementHost> SelectedHosts { get; }
    public abstract Size OverlaySize { get; }
    public abstract Matrix ParentToOverlay { get; }
    public abstract event Action? PreviewChanged;
    public abstract bool IsPreviewing { get; }
}
