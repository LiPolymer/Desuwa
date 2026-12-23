using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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

public enum ClipShape { RoundedRect, Ellipse, Capsule }

public sealed partial class ClipModifier : Modifier {
    static readonly ModelField<string> ShapeField = new("shape", "裁切形状", "rounded-rect",
        Choices: [
            new("rounded-rect", "圆角矩形"),
            new("ellipse", "椭圆"),
            new("capsule", "胶囊")
        ],
        ShowInInspector: false);
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "圆角", 12, 0, AppearanceModifiers.MaxDip,
        Drivable: true, ShowInInspector: false,
        Active: static model => ((ClipModifier)model).Shape == ClipShape.RoundedRect,
        Slot: DriverSlot.Number("cornerRadius", "圆角", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -256, maxAmount: 256, defaultAmount: 12, smallChange: 2, largeChange: 8, dragStep: 0.5, format: "0.#"));

    [ObservableProperty] public partial ClipShape Shape { get; set; } = ClipShape.RoundedRect;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ClipModifier>("clip")
            .Catalog("裁切", "外观", static () => new FluentIcon { Icon = FluentGlyph.Crop, FontSize = 16 })
            .Runtime<ClipRuntime>()
            .Inspector<ClipInspector>("裁切")
            .Field(ShapeField,
                static model => model.Shape switch {
                    ClipShape.RoundedRect => "rounded-rect",
                    ClipShape.Ellipse => "ellipse",
                    ClipShape.Capsule => "capsule",
                    _ => throw new JsonException("Invalid clip shape.")
                },
                static (model, value) => model.Shape = value switch {
                    "rounded-rect" => ClipShape.RoundedRect,
                    "ellipse" => ClipShape.Ellipse,
                    "capsule" => ClipShape.Capsule,
                    _ => throw new JsonException("Invalid clip shape.")
                })
            .Field(CornerRadiusField, static model => model.CornerRadius, static (model, value) => model.CornerRadius = value);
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

internal sealed class ClipInspector : AppearanceInspector<ClipModifier> {
    static readonly IReadOnlyList<string> ShapeLabels = ["圆角矩形", "椭圆", "胶囊"];
    readonly ComboBox _shape = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ShapeLabels };
    readonly ScrubNumber _radius;

    public ClipInspector() {
        AutomationProperties.SetName(_shape, "裁切形状");
        _shape.SelectionChanged += (_, _) => {
            if (Editing is { } target && _shape.SelectedIndex >= 0)
                target.Shape = (ClipShape)_shape.SelectedIndex;
        };
        _radius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = InspectorFieldPair.Create(_shape, new DriverField(ClipModifier.CornerRadiusField.Id, _radius), firstLabel: "形状");
    }

    protected override void ShowValues(ClipModifier target) {
        _shape.SelectedIndex = (int)target.Shape;
        _radius.Value = target.CornerRadius;
        _radius.IsEnabled = target.Shape == ClipShape.RoundedRect;
    }
}
