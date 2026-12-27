using Avalonia.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

[Modifier("opacity", "不透明度", "外观")]
public sealed partial class OpacityModifier : Modifier {
    static readonly DriverSlot OpacitySlot = DriverSlot.Number("opacity", "不透明度", 0, 1, "%", displayScale: 100,
        minAmount: -100, maxAmount: 100, defaultAmount: -0.3,
        smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#");

    [ModelProperty("opacity", "不透明度", PropertyKind.Ratio, Drivable = true, ShowInInspector = false, Slot = nameof(OpacitySlot))]
    public partial double Opacity { get; set; } = 1;
}

internal sealed class OpacityRuntime : Decorator, IModifierRuntime<OpacityModifier> {
    OpacityModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(OpacityModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(OpacityModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model == null)
            return;
        Opacity = _drivers?.Get(OpacityModifier.OpacityField) ?? _model.Opacity;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
    }
}
