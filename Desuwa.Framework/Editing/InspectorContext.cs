using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

public abstract class InspectorContext : IPluginContext {
    public abstract IReadOnlyList<Element> Selection { get; }
    public virtual IReadOnlyList<SceneVariable> Variables => [];
    public abstract IServiceProvider Services { get; }
    public abstract CancellationToken Lifetime { get; }
    public abstract bool IsFocused { get; }
    public abstract void Focus();
    public abstract bool CancelGesture();

    /// <summary>Optional transaction session so scrubbing and multi-select edits merge into a single history checkpoint.</summary>
    public virtual IPropertyEditSession? EditSession => null;

    protected abstract ModelRegistration ResolveRegistration(IDrivable target);

    /// <summary>Count configured fields applicable to the current model, not individual operations.</summary>
    public int CountActiveDriverSlots(IDrivable target) {
        if (target.Drivers.Count == 0) return 0;
        var slots = ResolveRegistration(target).GetDriverSlots();
        int count = 0;
        for (int i = 0; i < slots.Count; i++) {
            var slot = slots[i];
            if (target.Drivers.Get(slot.Id).Count != 0 && slot.Active?.Invoke(target) != false)
                count++;
        }
        return count;
    }

    /// <summary>Attach an inline slot outside the initial inspector tree. Dispose before reusing the field.</summary>
    public abstract IDisposable BindDriver(DriverField field, IDrivable target);

    /// <summary>Explicitly embed declared fields in a hand-written inspector, in the requested order.</summary>
    public Control EditFields(IDrivable target, params ReadOnlySpan<ModelField> fields) {
        Lifetime.ThrowIfCancellationRequested();
        var available = target is Driver driver ? driver.GetFields() : ResolveRegistration(target).GetFields();
        var selected = new ModelField[fields.Length];
        for (int i = 0; i < fields.Length; i++) {
            var handle = fields[i];
            selected[i] = available.FirstOrDefault(f => f.Id == handle.Id && f.GetType() == handle.GetType() && f.IsWritable)
                ?? throw new ArgumentException($"Unknown editable field '{handle.Id}'.", nameof(fields));
        }
        return Embed(target, InspectorMount.CreateFields(target, selected, this, explicitSelection: true));
    }

    /// <summary>Embed a fixed child's custom, value-editor, or generated inspector for this section's lifetime.</summary>
    public Control EditOwned(OwnedModel target) {
        Lifetime.ThrowIfCancellationRequested();
        var registration = ResolveRegistration(target);
        if (registration.GetInspector(false) is { } inspector)
            return Embed(target, inspector.Mount([target], this));
        if (registration is OwnedRegistration ownedReg && target.Owner != null &&
            EditorRegistry.CreateOwnedEditor(ownedReg, target, target.Owner, Services, this) is { } editor) {
            return Embed(target, new InspectorMount(editor));
        }
        throw new InvalidOperationException($"The owned model '{registration.Id}' has no inspector or value editor.");
    }

    /// <summary>Attempts to embed a multi-target inspector for homogeneous owned children; returns null if unsupported.</summary>
    public Control? TryEditOwnedMulti<TChild>(IReadOnlyList<TChild> targets) where TChild : OwnedModel {
        Lifetime.ThrowIfCancellationRequested();
        if (targets.Count == 0) return null;
        var registration = ResolveRegistration(targets[0]);
        if (registration.GetInspector(true) is not { } inspector) return null;
        var boxed = new object[targets.Count];
        for (int i = 0; i < targets.Count; i++) boxed[i] = targets[i];
        var mount = inspector.Mount(boxed, this);
        Lifetime.Register(static state => ((InspectorMount)state!).Dispose(), mount);
        return mount.View;
    }

    Control Embed(IDrivable target, InspectorMount mount) {
        Lifetime.Register(static state => ((InspectorMount)state!).Dispose(), mount);
        if (target is OwnedModel) Visit(mount.View);
        return mount.View;

        void Visit(ILogical node) {
            if (node is DriverField field) {
                if (field.Children.Count == 1)
                    Lifetime.Register(static state => ((IDisposable)state!).Dispose(), BindDriver(field, target));
                return;
            }
            foreach (var child in node.LogicalChildren) Visit(child);
        }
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
