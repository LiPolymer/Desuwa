using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BlurModifier : Modifier {
    internal const double MaxRadius = 64;

    [ObservableProperty] public partial double Radius { get; set; } = 8;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BlurModifier>("blur")
            .Catalog("高斯模糊", "外观", static () => new FluentIcon { Icon = FluentGlyph.Blur, FontSize = 16 })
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
    readonly ScrubNumber _radius;

    public BlurInspector() {
        _radius = ScrubField("模糊半径（px）", 0, BlurModifier.MaxRadius,
            static (model, value) => model.Radius = value);
        _radius.SmallChange = 1;
        _radius.LargeChange = 5;
        Content = _radius;
    }

    protected override void ShowValues(BlurModifier target) => _radius.Value = target.Radius;
}
