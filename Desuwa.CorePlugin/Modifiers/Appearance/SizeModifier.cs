using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

[Modifier("size", "尺寸约束", "布局")]
public sealed partial class SizeModifier : Modifier {
    internal const double MinDimension = 1;
    internal const double MaxDimension = 16_384;

    static readonly PropertyType<double?> OptionalSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(MinDimension, MaxDimension), enabledDefault: 240.0);
    static readonly PropertyType<double?> OptionalMinSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(0, MaxDimension), enabledDefault: 0.0);
    static readonly PropertyType<double?> OptionalMaxSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(MinDimension, MaxDimension), enabledDefault: 480.0);

    [ModelProperty("width", "宽（DIP）", Type = nameof(OptionalSizeType), ShowInInspector = false)]
    public partial double? Width { get; set; }
    [ModelProperty("height", "高（DIP）", Type = nameof(OptionalSizeType), ShowInInspector = false)]
    public partial double? Height { get; set; }
    [ModelProperty("minWidth", "最小宽", Type = nameof(OptionalMinSizeType), ShowInInspector = false)]
    public partial double? MinWidth { get; set; }
    [ModelProperty("minHeight", "最小高", Type = nameof(OptionalMinSizeType), ShowInInspector = false)]
    public partial double? MinHeight { get; set; }
    [ModelProperty("maxWidth", "最大宽", Type = nameof(OptionalMaxSizeType), ShowInInspector = false)]
    public partial double? MaxWidth { get; set; }
    [ModelProperty("maxHeight", "最大高", Type = nameof(OptionalMaxSizeType), ShowInInspector = false)]
    public partial double? MaxHeight { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<SizeModifier, SizeRuntime>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.ArrowAutofitWidth, FontSize = 16 })
            .Gizmo<SizeGizmo>(GizmoActivation.Focused)
            .Inspector("尺寸约束", static ui => {
                ui.Row(static row => {
                    row.Field(WidthField, "宽（DIP）");
                    row.Field(HeightField, "高（DIP）");
                });
                ui.Row(static row => {
                    row.Field(MinWidthField, "最小宽");
                    row.Field(MinHeightField, "最小高");
                });
                ui.Row(static row => {
                    row.Field(MaxWidthField, "最大宽");
                    row.Field(MaxHeightField, "最大高");
                });
                ui.CustomMulti(static (_, _) => new TextBlock {
                    Text = "取消勾选表示自动，适用于网格和堆叠布局。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
            });
    }
}

internal sealed class SizeRuntime : Decorator, IModifierRuntime<SizeModifier> {
    public Decorator Mount(SizeModifier model, ModifierContext context) => this;

    public void Update(SizeModifier model) {
        var minW = model.MinWidth ?? 0;
        var maxW = model.MaxWidth is { } mw ? Math.Max(minW, mw) : double.PositiveInfinity;
        var minH = model.MinHeight ?? 0;
        var maxH = model.MaxHeight is { } mh ? Math.Max(minH, mh) : double.PositiveInfinity;
        MinWidth = minW;
        MaxWidth = maxW;
        Width = model.Width ?? double.NaN;
        MinHeight = minH;
        MaxHeight = maxH;
        Height = model.Height ?? double.NaN;
    }

    internal void Preview(double? width, double? height) {
        Width = width ?? double.NaN;
        Height = height ?? double.NaN;
    }
}
