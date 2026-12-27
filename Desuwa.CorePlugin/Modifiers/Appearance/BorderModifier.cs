using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BorderModifier : Modifier {
    internal const double MaxThickness = 256;

    static readonly PropertyType<double> ThicknessType =
        CoreProperties.Dip.WithRange(0, MaxThickness).WithStep(0.1, largeStep: 1, dragStep: 0.1).WithFormat("0.##");

    internal static readonly ModelField<double> ThicknessField = new("thickness", "线宽（DIP）",
        ThicknessType, 1.5, showInInspector: false);
    internal static readonly ModelField<double> CornerRadiusField = new("cornerRadius", "圆角（DIP）",
        CoreProperties.CornerRadius, 12.0, showInInspector: false);

    public BorderModifier() =>
        BrushModel = new(this, () => OnPropertyChanged(nameof(Brush)), new SolidSpec(Color.FromArgb(160, 255, 255, 255)));

    public BrushModel BrushModel { get; }
    public BrushSpec? Brush { get => BrushModel.Value; set => BrushModel.Value = value; }
    [ObservableProperty] public partial double Thickness { get; set; } = 1.5;
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BorderModifier>("border")
            .Catalog("边框", "外观", static () => new FluentIcon { Icon = FluentGlyph.BorderOutside, FontSize = 16 })
            .Runtime<BorderRuntime>()
            .Owned("brush", static model => model.BrushModel)
            .Inspector("边框", static ui => {
                ui.Owned(static m => m.BrushModel, "画刷");
                ui.Row(static row => {
                    row.Field(ThicknessField, "线宽（DIP）");
                    row.Field(CornerRadiusField, "圆角（DIP）");
                });
            })
            .Field(ThicknessField, static model => model.Thickness, static (model, value) => model.Thickness = value)
            .Field(CornerRadiusField, static model => model.CornerRadius, static (model, value) => model.CornerRadius = value);
    }
}

internal sealed class BorderRuntime : Decorator, IModifierRuntime<BorderModifier> {
    readonly BrushResolver _resolver = new();
    internal BrushResolver PaintSlot => _resolver;
    BrushBinding? _binding;
    IBrush? _stroke;
    double _thickness;
    double _cornerRadius;

    public Decorator Mount(BorderModifier model, ModifierContext context) {
        _resolver.Mount(model.BrushModel, context.Element, this);
        _binding = new(model.BrushModel, context.Element, UpdateBrush, this);
        return this;
    }

    public void Update(BorderModifier model) {
        _thickness = model.Thickness;
        _cornerRadius = model.CornerRadius;
        Padding = new Thickness(_thickness);
        InvalidateVisual();
    }

    void UpdateBrush() {
        if (VisualRoot == null)
            return;
        _stroke = _resolver.Resolve(_binding?.Value, Bounds.Size);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateBrush();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _stroke = _resolver.Resolve(null, default);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        if (VisualRoot != null && _binding?.Value is ImageSpec image)
            _stroke = _resolver.Resolve(image, arranged);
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
        _binding?.Dispose();
        _binding = null;
        _stroke = null;
        _resolver.Dispose();
    }
}
