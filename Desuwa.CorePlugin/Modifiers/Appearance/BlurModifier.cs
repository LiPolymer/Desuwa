using System.Text.Json;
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

    [ObservableProperty] public partial double Radius { get; set; } = 8;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BlurModifier>("blur")
            .Catalog("高斯模糊", "外观", static () => new FluentIcon { Icon = FluentGlyph.Blur, FontSize = 16 })
            .Runtime<BlurRuntime>()
            .Inspector<BlurInspector>("高斯模糊")
            .DriveNumber("radius", "模糊半径", min: 0, max: MaxRadius, unit: "px",
                minAmount: -MaxRadius, maxAmount: MaxRadius, defaultAmount: 8,
                smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#")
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
    BlurModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(BlurModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(Apply);
        return this;
    }

    public void Update(BlurModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model == null)
            return;
        double radius = _drivers != null ? _drivers.GetNumber("radius", _model.Radius) : _model.Radius;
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
    readonly Decorator _driverHost = new();

    public BlurInspector() {
        _radius = ScrubField("模糊半径（px）", 0, BlurModifier.MaxRadius,
            static (model, value) => model.Radius = value);
        _radius.SmallChange = 1;
        _radius.LargeChange = 5;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 3 };
        Grid.SetColumn(_driverHost, 1);
        row.Children.Add(_radius);
        row.Children.Add(_driverHost);
        Content = row;
    }

    public override void Mount(BlurModifier target, InspectorContext context) {
        base.Mount(target, context);
        _driverHost.Child = context.CreateDriverButton(target, "radius");
    }

    protected override void Detach() => _driverHost.Child = null;
    protected override void ShowValues(BlurModifier target) => _radius.Value = target.Radius;
}
