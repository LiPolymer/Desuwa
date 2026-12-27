using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Typography;

[Modifier("typography", "字体与排版", "文本")]
public sealed partial class TypographyModifier : Modifier {
    internal const double MinFontSize = 6;
    internal const double MaxFontSize = 512;

    static readonly PropertyType<double?> OptionalFontSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(MinFontSize, MaxFontSize), enabledDefault: 16.0);
    static readonly PropertyType<FontWeight?> OptionalFontWeightType =
        Properties.OptionalStruct(CoreProperties.FontWeight, enabledDefault: Avalonia.Media.FontWeight.Normal);
    static readonly PropertyType<bool?> OptionalItalicType =
        Properties.OptionalStruct(Properties.Boolean, enabledDefault: true);

    [ModelProperty("fontFamily", "字体", Type = "CoreProperties.FontFamily", ShowInInspector = false)]
    public partial string? FontFamily { get; set; }
    [ModelProperty("fontSize", "字号（DIP）", Type = nameof(OptionalFontSizeType), ShowInInspector = false)]
    public partial double? FontSize { get; set; }
    [ModelProperty("fontWeight", "字重", Type = nameof(OptionalFontWeightType), ShowInInspector = false)]
    public partial FontWeight? FontWeight { get; set; }
    [ModelProperty("italic", "斜体", Type = nameof(OptionalItalicType), ShowInInspector = false)]
    public partial bool? Italic { get; set; }

    [Owned("foreground")]
    public BrushModel ForegroundModel { get; }
    public BrushSpec? Foreground { get => ForegroundModel.Value; set => ForegroundModel.Value = value; }

    public TypographyModifier() => ForegroundModel = new(this, () => OnPropertyChanged(nameof(Foreground)));

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<TypographyModifier, TypographyRuntime>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.TextFont, FontSize = 16 })
            .Requires<ITextElement>("仅适用于支持文本样式的组件。")
            .Inspector("字体与排版", static ui => {
                ui.Field(FontFamilyField, "字体");
                ui.Row(static row => {
                    row.Field(FontSizeField, "字号（DIP）");
                    row.Field(FontWeightField, "字重");
                });
                ui.Field(ItalicField, "斜体");
                ui.Owned(static m => m.ForegroundModel, "文字颜色");
            });
    }
}

internal sealed class TypographyRuntime : Decorator, IModifierRuntime<TypographyModifier> {
    readonly BrushResolver _resolver = new();
    internal BrushResolver PaintSlot => _resolver;
    BrushBinding? _binding;

    public Decorator Mount(TypographyModifier model, ModifierContext context) {
        _resolver.Mount(model.ForegroundModel, context.Element, this);
        _binding = new(model.ForegroundModel, context.Element, UpdateForeground, this);
        return this;
    }

    public void Update(TypographyModifier model) {
        if (!string.IsNullOrWhiteSpace(model.FontFamily))
            TextStyle.SetFontFamily(this, new FontFamily(model.FontFamily));
        else
            ClearValue(TextStyle.FontFamilyProperty);

        if (model.FontSize is { } size)
            TextStyle.SetFontSize(this, size);
        else
            ClearValue(TextStyle.FontSizeProperty);

        if (model.FontWeight is { } weight)
            TextStyle.SetFontWeight(this, weight);
        else
            ClearValue(TextStyle.FontWeightProperty);

        if (model.Italic is { } italic)
            TextStyle.SetFontStyle(this, italic ? FontStyle.Italic : FontStyle.Normal);
        else
            ClearValue(TextStyle.FontStyleProperty);
    }

    void UpdateForeground() => UpdateForeground(Bounds.Size);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateForeground(Bounds.Size);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _resolver.Resolve(null, default);
        ClearValue(TextStyle.ForegroundProperty);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        if (VisualRoot != null && _binding?.Value is ImageSpec)
            UpdateForeground(arranged);
        return arranged;
    }

    void UpdateForeground(Size size) {
        if (VisualRoot == null || _binding?.Value is not { } foreground) {
            _resolver.Resolve(null, default);
            ClearValue(TextStyle.ForegroundProperty);
            return;
        }
        var brush = _resolver.Resolve(foreground, size);
        if (brush != null)
            TextStyle.SetForeground(this, brush);
        else
            ClearValue(TextStyle.ForegroundProperty);
    }

    public void Unmount() {
        ClearValue(TextStyle.FontFamilyProperty);
        ClearValue(TextStyle.FontSizeProperty);
        ClearValue(TextStyle.FontWeightProperty);
        ClearValue(TextStyle.FontStyleProperty);
        ClearValue(TextStyle.ForegroundProperty);
        _binding?.Dispose();
        _binding = null;
        _resolver.Dispose();
    }
}
