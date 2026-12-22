using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class OpacityModifier : Modifier {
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
        Opacity = _drivers != null ? _drivers.GetNumber("opacity", _model.Opacity) : _model.Opacity;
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
