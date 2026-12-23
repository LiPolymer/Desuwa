using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class ShadowModifier : Modifier {
    internal const double MaxBlur = 256;
    internal const double MaxOffset = 512;

    internal static readonly ModelField<Color> ColorField = new("color", "阴影颜色", Color.FromArgb(140, 0, 0, 0),
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Color("color", "阴影颜色"));
    internal static readonly ModelField<double> BlurRadiusField = new("blurRadius", "模糊半径", 18, 0, MaxBlur,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("blurRadius", "模糊半径", 0, MaxBlur, "DIP",
            minAmount: -MaxBlur, maxAmount: MaxBlur, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> OffsetXField = new("offsetX", "水平偏移", 0, -MaxOffset, MaxOffset,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("offsetX", "水平偏移", -MaxOffset, MaxOffset, "DIP",
            minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> OffsetYField = new("offsetY", "垂直偏移", 6, -MaxOffset, MaxOffset,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("offsetY", "垂直偏移", -MaxOffset, MaxOffset, "DIP",
            minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));

    [ObservableProperty] public partial Color Color { get; set; } = Color.FromArgb(140, 0, 0, 0);
    [ObservableProperty] public partial double BlurRadius { get; set; } = 18;
    [ObservableProperty] public partial double OffsetX { get; set; }
    [ObservableProperty] public partial double OffsetY { get; set; } = 6;
    [ObservableProperty] public partial bool BoxShadow { get; set; }
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ShadowModifier>("shadow")
            .Catalog("阴影", "外观", static () => new FluentIcon { Icon = FluentGlyph.SquareShadow, FontSize = 16 })
            .Runtime<ShadowRuntime>()
            .Inspector<ShadowInspector>("阴影")
            .Field(ColorField, static model => model.Color, static (model, value) => model.Color = value)
            .Field(BlurRadiusField, static model => model.BlurRadius, static (model, value) => model.BlurRadius = value)
            .Field(OffsetXField, static model => model.OffsetX, static (model, value) => model.OffsetX = value)
            .Field(OffsetYField, static model => model.OffsetY, static (model, value) => model.OffsetY = value)
            .State(write: static (model, data) => {
                if (model.BoxShadow) {
                    data["boxShadow"] = true;
                    data["cornerRadius"] = Validate(model.CornerRadius, "cornerRadius", 0, AppearanceModifiers.MaxDip);
                } else {
                    data.Remove("boxShadow");
                    data.Remove("cornerRadius");
                }
            }, read: static (model, data) => {
                var boxShadow = data["boxShadow"] is not null && CorePlugin.Required<bool>(data, "boxShadow");
                var cornerRadius = data["cornerRadius"] is not null
                    ? Validate(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius", 0, AppearanceModifiers.MaxDip)
                    : 12;
                model.BoxShadow = boxShadow;
                model.CornerRadius = cornerRadius;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

// DropShadowEffect forces an offscreen SaveLayer that isolates inner BackdropEffect (acrylic).
// BoxShadow paints directly onto the host canvas, keeping inner acrylic backdrops intact.
internal sealed class ShadowRuntime : Border, IModifierRuntime<ShadowModifier> {
    readonly DropShadowEffect _effect = new();
    ShadowModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(ShadowModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(ShadowModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model is not { } model)
            return;
        var color = _drivers?.Get(ShadowModifier.ColorField, model.Color) ?? model.Color;
        var blur = _drivers?.Get(ShadowModifier.BlurRadiusField, model.BlurRadius) ?? model.BlurRadius;
        var offsetX = _drivers?.Get(ShadowModifier.OffsetXField, model.OffsetX) ?? model.OffsetX;
        var offsetY = _drivers?.Get(ShadowModifier.OffsetYField, model.OffsetY) ?? model.OffsetY;

        if (model.BoxShadow) {
            Effect = null;
            CornerRadius = new CornerRadius(model.CornerRadius);
            BoxShadow = new BoxShadows(new BoxShadow {
                Color = color,
                Blur = blur,
                OffsetX = offsetX,
                OffsetY = offsetY
            });
            return;
        }

        BoxShadow = default;
        CornerRadius = default;
        _effect.Color = Color.FromRgb(color.R, color.G, color.B);
        _effect.Opacity = color.A / 255d;
        _effect.BlurRadius = blur;
        _effect.OffsetX = offsetX;
        _effect.OffsetY = offsetY;
        Effect = _effect;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
        Effect = null;
        BoxShadow = default;
        CornerRadius = default;
    }
}

internal sealed class ShadowInspector : AppearanceInspector<ShadowModifier> {
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly ToggleSwitch _boxShadow = new() { OnContent = "盒阴影", OffContent = "盒阴影", MinWidth = 0 };
    readonly ScrubNumber _blur, _offsetX, _offsetY, _cornerRadius;

    public ShadowInspector() {
        AutomationProperties.SetName(_color, "阴影颜色");
        AutomationProperties.SetName(_boxShadow, "盒阴影");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };
        _boxShadow.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.BoxShadow = _boxShadow.IsChecked == true;
        };
        _blur = Number("模糊半径（DIP）", static (model, value) => model.BlurRadius = value, ShadowModifier.MaxBlur);
        _offsetX = Number("水平偏移（DIP）", static (model, value) => model.OffsetX = value, ShadowModifier.MaxOffset, -ShadowModifier.MaxOffset);
        _offsetY = Number("垂直偏移（DIP）", static (model, value) => model.OffsetY = value, ShadowModifier.MaxOffset, -ShadowModifier.MaxOffset);
        _cornerRadius = Number("圆角", static (model, value) => model.CornerRadius = value);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                InspectorFieldPair.Create(
                    new DriverField(ShadowModifier.ColorField.Id, _color),
                    new DriverField(ShadowModifier.BlurRadiusField.Id, _blur),
                    firstLabel: "颜色"),
                InspectorFieldPair.Create(
                    new DriverField(ShadowModifier.OffsetXField.Id, _offsetX),
                    new DriverField(ShadowModifier.OffsetYField.Id, _offsetY)),
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _boxShadow, _cornerRadius } },
                new TextBlock {
                    Text = "盒阴影按圆角矩形绘制外投影，不开启离屏层，可避免破坏内层亚克力模糊。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
    }

    protected override void ShowValues(ShadowModifier target) {
        _color.Color = target.Color;
        _blur.Value = target.BlurRadius;
        _offsetX.Value = target.OffsetX;
        _offsetY.Value = target.OffsetY;
        _boxShadow.IsChecked = target.BoxShadow;
        _cornerRadius.Value = target.CornerRadius;
        _cornerRadius.IsVisible = target.BoxShadow;
    }
}
