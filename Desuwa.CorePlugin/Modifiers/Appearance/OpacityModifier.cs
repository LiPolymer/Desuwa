using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class OpacityModifier : Modifier {
    internal static readonly ModelField<double> OpacityField = new("opacity", "不透明度", 1, 0, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("opacity", "不透明度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: -0.3,
            smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));

    [ObservableProperty] public partial double Opacity { get; set; } = 1;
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
        Opacity = _drivers?.Get(OpacityModifier.OpacityField, _model.Opacity) ?? _model.Opacity;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
    }
}

internal sealed partial class OpacityInspector : AppearanceInspector<OpacityModifier> {
    public OpacityInspector() {
        InitializeComponent();
        _percent.ValueChanged += (_, e) => {
            if (Editing is { } model)
                model.Opacity = e.NewValue / 100;
        };
    }

    protected override void ShowValues(OpacityModifier target) => _percent.Value = target.Opacity * 100;
}
