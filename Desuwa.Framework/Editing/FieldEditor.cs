using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

public static class FieldEditor {
    public static Control Create(IPropertyBinding binding, EditorBuildContext context) =>
        EditorRegistry.Create(binding, context);

    /// <summary>Creates an editor bound directly to a signal value callback (used by driver parameter rows).</summary>
    public static Control Create(ModelField p, DriverValue value, Action<DriverValue, bool> set,
        DriverSlot? units = null, IServiceProvider? services = null) {
        var initialObj = p.Type.FromSignalBoxed(value);
        bool structural = p.Hints.Choice != null || p.SignalKind == DriverValueKind.Bool;
        var binding = p.CreatePreviewBinding(initialObj, next => {
            if (p.Type.SupportsSignal)
                set(p.Type.ToSignalBoxed(next), structural);
        });
        return EditorRegistry.Create(binding, new EditorBuildContext(services, units ?? p.Slot));
    }
}
