using Desuwa.Framework.Editing;

namespace Desuwa.Framework.Plugins;

public abstract class GizmoRegistration {
    internal GizmoRegistration(GizmoActivation activation) => Activation = activation;

    public GizmoActivation Activation { get; }
    public abstract IDisposable Mount(object target, GizmoContext context);
}

sealed class GizmoRegistration<T, TGizmo>(GizmoActivation activation)
    : GizmoRegistration(activation) where T : class where TGizmo : IGizmo<T>, new() {
    public override IDisposable Mount(object target, GizmoContext context) => new Mounted((T)target, context);

    sealed class Mounted : IDisposable {
        IGizmo<T>? _gizmo = new TGizmo();

        public Mounted(T target, GizmoContext context) {
            try {
                _gizmo.Mount(target, context);
            } catch {
                Dispose();
                throw;
            }
        }

        public void Dispose() => Interlocked.Exchange(ref _gizmo, null)?.Unmount();
    }
}
