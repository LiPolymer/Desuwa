using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

[Modifier("border", "边框", "外观")]
public sealed partial class BorderModifier : Modifier {
    internal const double MaxThickness = 256;

    static readonly PropertyType<double> ThicknessType =
        CoreProperties.Dip.WithRange(0, MaxThickness).WithStep(0.1, largeStep: 1, dragStep: 0.1).WithFormat("0.##");

    public BorderModifier() =>
        BrushModel = new(this, () => OnPropertyChanged(nameof(Brush)), new SolidSpec(Color.FromArgb(160, 255, 255, 255)));

    [Owned("brush")]
    public BrushModel BrushModel { get; }
    public BrushSpec? Brush { get => BrushModel.Value; set => BrushModel.Value = value; }

    [ModelProperty("thickness", "线宽（DIP）", Type = nameof(ThicknessType), ShowInInspector = false)]
    public partial double Thickness { get; set; } = 1.5;
    [ModelProperty("cornerRadius", "圆角（DIP）", Type = "CoreProperties.CornerRadius", ShowInInspector = false)]
    public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BorderModifier, BorderRuntime>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.BorderOutside, FontSize = 16 })
            .Inspector("边框", static ui => {
                ui.Owned(static m => m.BrushModel, "画刷");
                ui.Row(static row => {
                    row.Field(ThicknessField, "线宽（DIP）");
                    row.Field(CornerRadiusField, "圆角（DIP）");
                });
            });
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
