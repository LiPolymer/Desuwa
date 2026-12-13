using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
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

internal sealed class OpacityInspector : AppearanceInspector<OpacityModifier> {
    readonly Slider _slider = new() {
        Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    readonly FANumberBox _percent;

    public OpacityInspector() {
        const string label = "不透明度（%）";
        AutomationProperties.SetName(_slider, label);
        _slider.ValueChanged += (_, e) => {
            if (Editing is { } model)
                model.Opacity = e.NewValue / 100;
        };
        _percent = Number(label, static (model, value) => model.Opacity = value / 100, 100);
        Content = new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _percent, _slider } };
    }

    protected override void ShowValues(OpacityModifier target) => _slider.Value = _percent.Value = target.Opacity * 100;
}
