using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BlurModifier : Modifier {
    internal const double MaxRadius = 64;
    internal static readonly ModelField<double> RadiusField = new("radius", "模糊半径", 8, 0, MaxRadius,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("radius", "模糊半径", 0, MaxRadius, "px",
            minAmount: -MaxRadius, maxAmount: MaxRadius, defaultAmount: 8,
            smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));

    [ObservableProperty] public partial double Radius { get; set; } = 8;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BlurModifier>("blur")
            .Catalog("高斯模糊", "外观", static () => new FluentIcon { Icon = FluentGlyph.Blur, FontSize = 16 })
            .Runtime<BlurRuntime>()
            .Inspector<BlurInspector>("高斯模糊")
            .Field(RadiusField, static model => model.Radius, static (model, value) => model.Radius = value);
    }
}

internal sealed class BlurRuntime : Decorator, IModifierRuntime<BlurModifier> {
    BlurEffect? _effect;
    BlurModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(BlurModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(BlurModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model == null)
            return;
        double radius = _drivers?.Get(BlurModifier.RadiusField, _model.Radius) ?? _model.Radius;
        if (radius <= 0) {
            Effect = null;
            return;
        }
        _effect ??= new BlurEffect();
        _effect.Radius = radius;
        if (!ReferenceEquals(Effect, _effect))
            Effect = _effect;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
        Effect = null;
    }
}

internal sealed class BlurInspector : AppearanceInspector<BlurModifier> {
    readonly ScrubNumber _radius;

    public BlurInspector() {
        _radius = ScrubField("模糊半径（px）", 0, BlurModifier.MaxRadius,
            static (model, value) => model.Radius = value);
        _radius.SmallChange = 1;
        _radius.LargeChange = 5;
        Content = new DriverField(BlurModifier.RadiusField.Id, _radius);
    }
    protected override void ShowValues(BlurModifier target) => _radius.Value = target.Radius;
}
