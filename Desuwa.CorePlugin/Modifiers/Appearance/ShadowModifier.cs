using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class ShadowModifier : Modifier {
    internal const double MaxBlur = 256;
    internal const double MaxOffset = 512;

    static readonly PropertyType<double> BlurType =
        CoreProperties.Dip.WithRange(0, MaxBlur).WithStep(1, largeStep: 5, dragStep: 0.25).WithFormat("0.#");
    static readonly PropertyType<double> OffsetType =
        Properties.Number.WithRange(-MaxOffset, MaxOffset).WithStep(1, largeStep: 5, dragStep: 0.25).WithUnit("DIP").WithFormat("0.#");

    internal static readonly ModelField<Color> ColorField = new("color", "阴影颜色",
        Properties.Color, Color.FromArgb(140, 0, 0, 0),
        drivable: true, showInInspector: false,
        slot: DriverSlot.Color("color", "阴影颜色"));
    internal static readonly ModelField<double> BlurRadiusField = new("blurRadius", "模糊半径",
        BlurType, 18.0,
        drivable: true, showInInspector: false,
        slot: DriverSlot.Number("blurRadius", "模糊半径", 0, MaxBlur, "DIP",
            minAmount: -MaxBlur, maxAmount: MaxBlur, defaultAmount: 12, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> OffsetXField = new("offsetX", "水平偏移",
        OffsetType, 0.0,
        drivable: true, showInInspector: false,
        slot: DriverSlot.Number("offsetX", "水平偏移", -MaxOffset, MaxOffset, "DIP",
            minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<double> OffsetYField = new("offsetY", "垂直偏移",
        OffsetType, 6.0,
        drivable: true, showInInspector: false,
        slot: DriverSlot.Number("offsetY", "垂直偏移", -MaxOffset, MaxOffset, "DIP",
            minAmount: -MaxOffset, maxAmount: MaxOffset, defaultAmount: 8, smallChange: 1, largeChange: 5, dragStep: 0.25, format: "0.#"));
    internal static readonly ModelField<bool> BoxShadowField = new("boxShadow", "盒阴影",
        Properties.Boolean, false, showInInspector: false);
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "圆角",
        CoreProperties.CornerRadius, 12.0, showInInspector: false);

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
            .Inspector("阴影", static ui => {
                ui.Row(static row => {
                    row.Field(ColorField, "颜色");
                    row.Field(BlurRadiusField, "模糊半径（DIP）");
                });
                ui.Row(static row => {
                    row.Field(OffsetXField, "水平偏移（DIP）");
                    row.Field(OffsetYField, "垂直偏移（DIP）");
                });
                ui.Row(static row => {
                    row.Field(BoxShadowField, "盒阴影");
                    row.Field(CornerRadiusField, "圆角");
                });
                ui.CustomMulti(static (_, _) => new TextBlock {
                    Text = "盒阴影按圆角矩形绘制外投影，不开启离屏层，可避免破坏内层亚克力模糊。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
            })
            .Field(ColorField, static model => model.Color, static (model, value) => model.Color = value)
            .Field(BlurRadiusField, static model => model.BlurRadius, static (model, value) => model.BlurRadius = value)
            .Field(OffsetXField, static model => model.OffsetX, static (model, value) => model.OffsetX = value)
            .Field(OffsetYField, static model => model.OffsetY, static (model, value) => model.OffsetY = value)
            .Field(BoxShadowField, static model => model.BoxShadow, static (model, value) => model.BoxShadow = value)
            .Field(CornerRadiusField, static model => model.CornerRadius, static (model, value) => model.CornerRadius = value,
                when: static model => model.BoxShadow);
    }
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
