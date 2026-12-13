using System.Text.Json;
using Avalonia;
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

public enum ClipShape { RoundedRect, Ellipse, Capsule }

public sealed partial class ClipModifier : Modifier {
    [ObservableProperty] public partial ClipShape Shape { get; set; } = ClipShape.RoundedRect;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ClipModifier>("clip")
            .Catalog("裁切", "外观", static () => new FASymbolIcon { Symbol = FASymbol.Crop, FontSize = 16 })
            .Runtime<ClipRuntime>()
            .Inspector<ClipInspector>("裁切")
            .State(write: static (model, data) => {
                data["shape"] = model.Shape switch {
                    ClipShape.RoundedRect => "rounded-rect",
                    ClipShape.Ellipse => "ellipse",
                    ClipShape.Capsule => "capsule",
                    _ => throw new JsonException("Invalid clip shape.")
                };
                data["cornerRadius"] = ValidateRadius(model.CornerRadius);
            }, read: static (model, data) => {
                var shape = CorePlugin.Required<string>(data, "shape") switch {
                    "rounded-rect" => ClipShape.RoundedRect,
                    "ellipse" => ClipShape.Ellipse,
                    "capsule" => ClipShape.Capsule,
                    _ => throw new JsonException("Invalid clip shape.")
                };
                var radius = ValidateRadius(CorePlugin.Required<double>(data, "cornerRadius"));
                model.Shape = shape;
                model.CornerRadius = radius;
            });
    }

    static double ValidateRadius(double value) =>
        value >= 0 && value <= AppearanceModifiers.MaxDip
            ? value
            : throw new JsonException($"Expected 'cornerRadius' between 0 and {AppearanceModifiers.MaxDip}.");
}

internal sealed class ClipRuntime : Decorator, IModifierRuntime<ClipModifier> {
    ClipShape _shape;
    double _cornerRadius;

    public Decorator Mount(ClipModifier model, ModifierContext context) {
        ClipToBounds = true;
        return this;
    }

    public void Update(ClipModifier model) {
        _shape = model.Shape;
        _cornerRadius = model.CornerRadius;
        UpdateClip(Bounds.Size);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        UpdateClip(arranged);
        return arranged;
    }

    void UpdateClip(Size size) {
        if (size.Width <= 0 || size.Height <= 0) {
            Clip = null;
            return;
        }
        var rect = new Rect(size);
        Clip = _shape switch {
            ClipShape.Ellipse => new EllipseGeometry(rect),
            ClipShape.Capsule => Rounded(rect, Math.Min(size.Width, size.Height) / 2),
            ClipShape.RoundedRect => Rounded(rect, Math.Min(_cornerRadius, Math.Min(size.Width, size.Height) / 2)),
            _ => null
        };
    }

    static Geometry? Rounded(Rect rect, double radius) =>
        radius > 0 ? new RectangleGeometry(rect, radius, radius) : null;

    public void Unmount() => Clip = null;
}

internal sealed class ClipInspector : AppearanceInspector<ClipModifier> {
    static readonly IReadOnlyList<string> ShapeLabels = ["圆角矩形", "椭圆", "胶囊"];
    readonly ComboBox _shape = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ShapeLabels };
    readonly FANumberBox _radius;

    public ClipInspector() {
        AutomationProperties.SetName(_shape, "裁切形状");
        _shape.SelectionChanged += (_, _) => {
            if (Editing is { } target && _shape.SelectedIndex >= 0)
                target.Shape = (ClipShape)_shape.SelectedIndex;
        };
        _radius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "形状" }, _shape } },
                _radius
            }
        };
    }

    protected override void ShowValues(ClipModifier target) {
        _shape.SelectedIndex = (int)target.Shape;
        _radius.Value = target.CornerRadius;
        _radius.IsEnabled = target.Shape == ClipShape.RoundedRect;
    }
}
