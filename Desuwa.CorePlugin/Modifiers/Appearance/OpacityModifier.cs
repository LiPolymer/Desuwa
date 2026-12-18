using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class OpacityModifier : Modifier {
    [ObservableProperty] public partial double Opacity { get; set; } = 1;
}

internal sealed class OpacityRuntime : Decorator, IModifierRuntime<OpacityModifier> {
    public Decorator Mount(OpacityModifier model, ModifierContext context) => this;
    public void Update(OpacityModifier model) => Opacity = model.Opacity;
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
