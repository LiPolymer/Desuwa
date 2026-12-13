using Avalonia;
using Avalonia.Input;

namespace Desuwa.Framework.Editing;

public enum GizmoActivation { Selected, Hovered, Focused, Always }

public interface IGizmo<in T> {
    void Mount(T target, GizmoContext context);
    void Unmount();
}

public readonly record struct GizmoPointer(Point Position, KeyModifiers Modifiers);

// A non-null gesture claims the pointer until exactly one Complete or Cancel.
public interface IGizmoGesture {
    void Update(GizmoPointer pointer);
    void Complete(GizmoPointer pointer);
    void Cancel();
}
