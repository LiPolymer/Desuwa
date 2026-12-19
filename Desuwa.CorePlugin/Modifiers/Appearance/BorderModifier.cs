using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BorderModifier : Modifier {
    internal const double MaxThickness = 256;

    [ObservableProperty] public partial BrushSpec? Brush { get; set; } = new SolidSpec(Color.FromArgb(160, 255, 255, 255));
    [ObservableProperty] public partial double Thickness { get; set; } = 1.5;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BorderModifier>("border")
            .Catalog("边框", "外观", static () => new FluentIcon { Icon = FluentGlyph.BorderOutside, FontSize = 16 })
            .Runtime<BorderRuntime>()
            .BrushSlot(static model => model.Brush, static (model, brush) => model.Brush = brush)
            .Inspector<BorderInspector>("边框")
            .State(write: static (model, data) => {
                data["brush"] = BrushState.Write(model.Brush);
                data["thickness"] = Validate(model.Thickness, "thickness", MaxThickness);
                data["cornerRadius"] = Validate(model.CornerRadius, "cornerRadius", AppearanceModifiers.MaxDip);
            }, read: static (model, data) => {
                if (!data.TryGetPropertyValue("brush", out var brush))
                    throw new JsonException("Missing border brush.");
                var thickness = Validate(CorePlugin.Required<double>(data, "thickness"), "thickness", MaxThickness);
                var radius = Validate(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius", AppearanceModifiers.MaxDip);
                model.Brush = BrushState.Read(brush);
                model.Thickness = thickness;
                model.CornerRadius = radius;
            });
    }

    static double Validate(double value, string field, double maximum) =>
        value >= 0 && value <= maximum ? value : throw new JsonException($"Expected '{field}' between 0 and {maximum}.");
}

internal sealed class BorderRuntime : Decorator, IModifierRuntime<BorderModifier> {
    readonly BrushResolver _resolver = new();
    internal BrushResolver PaintSlot => _resolver;
    BrushSpec? _brush;
    IBrush? _stroke;
    double _thickness;
    double _cornerRadius;

    public Decorator Mount(BorderModifier model, ModifierContext context) {
        _resolver.Services = context.Element.Services;
        return this;
    }

    public void Update(BorderModifier model) {
        _brush = model.Brush;
        _thickness = model.Thickness;
        _cornerRadius = model.CornerRadius;
        Padding = new Thickness(_thickness);
        if (VisualRoot != null)
            _stroke = _resolver.Resolve(_brush, Bounds.Size);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        _stroke = _resolver.Resolve(_brush, Bounds.Size);
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _stroke = _resolver.Resolve(null, default);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        if (VisualRoot != null && _brush is ImageSpec)
            _stroke = _resolver.Resolve(_brush, arranged);
        return arranged;
    }

    public override void Render(DrawingContext context) {
        if (_stroke == null || _thickness <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        var half = _thickness / 2;
        var rect = new Rect(Bounds.Size).Deflate(half);
        if (rect.Width <= 0 || rect.Height <= 0)
            return;
        var radius = Math.Max(0, _cornerRadius - half);
        var pen = new Pen(_stroke, _thickness);
        context.DrawRectangle(null, pen, new RoundedRect(rect, radius));
    }

    public void Unmount() {
        _stroke = null;
        _resolver.Dispose();
    }
}

internal sealed class BorderInspector : AppearanceInspector<BorderModifier> {
    readonly BrushEditor _brush = new() { ResolveSlot = static view => (view as BorderRuntime)?.PaintSlot };
    readonly ScrubNumber _thickness, _radius;

    public BorderInspector() {
        AutomationProperties.SetName(_brush, "边框画刷");
        _brush.Bind(BrushEditor.ValueProperty, new Binding(nameof(BorderModifier.Brush)) { Mode = BindingMode.TwoWay });
        _thickness = Number("线宽（DIP）", static (model, value) => model.Thickness = value, BorderModifier.MaxThickness);
        _thickness.SmallChange = 0.1;
        _thickness.LargeChange = 1;
        _radius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "画刷" }, _brush } },
                InspectorFieldPair.Create(_thickness, _radius)
            }
        };
    }

    public override void Mount(BorderModifier target, InspectorContext context) {
        base.Mount(target, context);
        _brush.Context = context;
        _brush.ResolveTarget = host => host.GetLayer(target);
    }

    protected override void ShowValues(BorderModifier target) {
        _thickness.Value = target.Thickness;
        _radius.Value = target.CornerRadius;
    }
}
