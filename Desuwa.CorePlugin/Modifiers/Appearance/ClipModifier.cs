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

public enum ClipShape { RoundedRect, Ellipse, Capsule }

public sealed partial class ClipModifier : Modifier {
    static readonly PropertyType<ClipShape> ShapeType = Properties.Enum<ClipShape>(
        (ClipShape.RoundedRect, "圆角矩形"),
        (ClipShape.Ellipse, "椭圆"),
        (ClipShape.Capsule, "胶囊"));

    static readonly ModelField<ClipShape> ShapeField = new("shape", "裁切形状",
        ShapeType, ClipShape.RoundedRect, showInInspector: false);
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "圆角",
        CoreProperties.CornerRadius, 12.0,
        drivable: true, showInInspector: false,
        active: static model => ((ClipModifier)model).Shape == ClipShape.RoundedRect,
        slot: DriverSlot.Number("cornerRadius", "圆角", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -256, maxAmount: 256, defaultAmount: 12, smallChange: 2, largeChange: 8, dragStep: 0.5, format: "0.#"));

    [ObservableProperty] public partial ClipShape Shape { get; set; } = ClipShape.RoundedRect;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ClipModifier>("clip")
            .Catalog("裁切", "外观", static () => new FluentIcon { Icon = FluentGlyph.Crop, FontSize = 16 })
            .Runtime<ClipRuntime>()
            .Inspector("裁切", static ui => ui.Row(static row => {
                row.Field(ShapeField, "形状");
                row.Field(CornerRadiusField, "圆角（DIP）");
            }))
            .Field(ShapeField, static model => model.Shape, static (model, value) => model.Shape = value)
            .Field(CornerRadiusField, static model => model.CornerRadius, static (model, value) => model.CornerRadius = value,
                visible: static model => model.Shape == ClipShape.RoundedRect);
    }
}

internal sealed class ClipRuntime : Decorator, IModifierRuntime<ClipModifier> {
    ClipModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(ClipModifier model, ModifierContext context) {
        _model = model;
        ClipToBounds = true;
        _drivers = context.BindDrivers(_ => UpdateClip(Bounds.Size));
        return this;
    }

    public void Update(ClipModifier model) {
        _model = model;
        UpdateClip(Bounds.Size);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        UpdateClip(arranged);
        return arranged;
    }

    void UpdateClip(Size size) {
        if (_model is not { } model || size.Width <= 0 || size.Height <= 0) {
            Clip = null;
            return;
        }
        var cornerRadius = _drivers?.Get(ClipModifier.CornerRadiusField, model.CornerRadius) ?? model.CornerRadius;
        var rect = new Rect(size);
        Clip = model.Shape switch {
            ClipShape.Ellipse => new EllipseGeometry(rect),
            ClipShape.Capsule => Rounded(rect, Math.Min(size.Width, size.Height) / 2),
            ClipShape.RoundedRect => Rounded(rect, Math.Min(cornerRadius, Math.Min(size.Width, size.Height) / 2)),
            _ => null
        };
    }

    static Geometry? Rounded(Rect rect, double radius) =>
        radius > 0 ? new RectangleGeometry(rect, radius, radius) : null;

    public void Unmount() {
        _drivers = null;
        _model = null;
        Clip = null;
    }
}
