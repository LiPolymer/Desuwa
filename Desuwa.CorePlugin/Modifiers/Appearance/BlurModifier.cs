using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BlurModifier : Modifier {
    internal const double MaxRadius = 64;

    [ObservableProperty] public partial double Radius { get; set; } = 8;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BlurModifier>("blur")
            .Catalog("高斯模糊", "外观", static () => new FASymbolIcon { Symbol = FASymbol.ImageEdit, FontSize = 16 })
            .Runtime<BlurRuntime>()
            .Inspector<BlurInspector>("高斯模糊")
            .State(write: static (model, data) => data["radius"] = ValidateRadius(model.Radius),
                read: static (model, data) => model.Radius = ValidateRadius(CorePlugin.Required<double>(data, "radius")));
    }

    static double ValidateRadius(double value) =>
        value >= 0 && value <= MaxRadius
            ? value
            : throw new JsonException($"Expected 'radius' between 0 and {MaxRadius}.");
}

internal sealed class BlurRuntime : Decorator, IModifierRuntime<BlurModifier> {
    BlurEffect? _effect;

    public Decorator Mount(BlurModifier model, ModifierContext context) => this;

    public void Update(BlurModifier model) {
        if (model.Radius <= 0) {
            Effect = null;
            return;
        }
        _effect ??= new BlurEffect();
        _effect.Radius = model.Radius;
        if (!ReferenceEquals(Effect, _effect))
            Effect = _effect;
    }

    public void Unmount() => Effect = null;
}

internal sealed class BlurInspector : AppearanceInspector<BlurModifier> {
    readonly Slider _slider = new() {
        Minimum = 0, Maximum = BlurModifier.MaxRadius, TickFrequency = 1, IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    readonly FANumberBox _radius;

    public BlurInspector() {
        const string label = "模糊半径（px）";
        AutomationProperties.SetName(_slider, label);
        _slider.ValueChanged += (_, e) => {
            if (Editing is { } model)
                model.Radius = e.NewValue;
        };
        _radius = Number(label, static (model, value) => model.Radius = value, BlurModifier.MaxRadius);
        Content = new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _radius, _slider } };
    }

    protected override void ShowValues(BlurModifier target) => _slider.Value = _radius.Value = target.Radius;
}
