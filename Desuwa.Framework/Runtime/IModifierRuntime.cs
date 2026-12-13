using Avalonia.Controls;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Runtime;

public interface IModifierRuntime<in T> where T : Modifier {
    // Return an empty, unparented wrapper, or null to act on context.Target directly.
    Decorator? Mount(T model, ModifierContext context);

    // Called immediately after Mount and for parameter changes, never for reordering.
    void Update(T model);
    void Unmount() { }
}
