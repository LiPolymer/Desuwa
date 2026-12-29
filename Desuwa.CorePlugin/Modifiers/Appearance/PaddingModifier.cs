using Desuwa.Framework.Driving;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

[Modifier("padding", "内边距", "外观")]
public sealed partial class PaddingModifier : Modifier {
    static readonly DriverSlot LeftSlot = DriverSlot.Number("left", "左内边距", 0, AppearanceModifiers.MaxDip, "DIP",
        minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#");
    static readonly DriverSlot TopSlot = DriverSlot.Number("top", "上内边距", 0, AppearanceModifiers.MaxDip, "DIP",
        minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#");
    static readonly DriverSlot RightSlot = DriverSlot.Number("right", "右内边距", 0, AppearanceModifiers.MaxDip, "DIP",
        minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#");
    static readonly DriverSlot BottomSlot = DriverSlot.Number("bottom", "下内边距", 0, AppearanceModifiers.MaxDip, "DIP",
        minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#");

    [ModelProperty("left", "左内边距", Type = "CoreProperties.Dip", Drivable = true, ShowInInspector = false, Slot = nameof(LeftSlot))]
    public partial double Left { get; set; } = 16;
    [ModelProperty("top", "上内边距", Type = "CoreProperties.Dip", Drivable = true, ShowInInspector = false, Slot = nameof(TopSlot))]
    public partial double Top { get; set; } = 16;
    [ModelProperty("right", "右内边距", Type = "CoreProperties.Dip", Drivable = true, ShowInInspector = false, Slot = nameof(RightSlot))]
    public partial double Right { get; set; } = 16;
    [ModelProperty("bottom", "下内边距", Type = "CoreProperties.Dip", Drivable = true, ShowInInspector = false, Slot = nameof(BottomSlot))]
    public partial double Bottom { get; set; } = 16;

    internal Thickness Insets => new(Left, Top, Right, Bottom);
}

internal sealed class PaddingRuntime : Decorator, IModifierRuntime<PaddingModifier> {
    PaddingModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(PaddingModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(PaddingModifier model) {
        _model = model;
        if (_drivers != null)
            _drivers.Suspended = false;
        Apply();
    }

    internal void Preview(Thickness padding) {
        if (_drivers != null)
            _drivers.Suspended = true;
        Padding = padding;
    }

    void Apply() {
        if (_model == null)
            return;
        Padding = new Thickness(
            _drivers?.Get(PaddingModifier.LeftField) ?? _model.Left,
            _drivers?.Get(PaddingModifier.TopField) ?? _model.Top,
            _drivers?.Get(PaddingModifier.RightField) ?? _model.Right,
            _drivers?.Get(PaddingModifier.BottomField) ?? _model.Bottom);
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
    }
}
