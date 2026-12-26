using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class SizeModifier : Modifier {
    internal const double MinDimension = 1;
    internal const double MaxDimension = 16_384;

    static readonly PropertyType<double?> OptionalSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(MinDimension, MaxDimension), enabledDefault: 240.0);
    static readonly PropertyType<double?> OptionalMinSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(0, MaxDimension), enabledDefault: 0.0);
    static readonly PropertyType<double?> OptionalMaxSizeType =
        Properties.OptionalStruct(CoreProperties.Dip.WithRange(MinDimension, MaxDimension), enabledDefault: 480.0);

    internal static readonly ModelField<double?> WidthField = new("width", "宽（DIP）", OptionalSizeType, null, showInInspector: false);
    internal static readonly ModelField<double?> HeightField = new("height", "高（DIP）", OptionalSizeType, null, showInInspector: false);
    internal static readonly ModelField<double?> MinWidthField = new("minWidth", "最小宽", OptionalMinSizeType, null, showInInspector: false);
    internal static readonly ModelField<double?> MinHeightField = new("minHeight", "最小高", OptionalMinSizeType, null, showInInspector: false);
    internal static readonly ModelField<double?> MaxWidthField = new("maxWidth", "最大宽", OptionalMaxSizeType, null, showInInspector: false);
    internal static readonly ModelField<double?> MaxHeightField = new("maxHeight", "最大高", OptionalMaxSizeType, null, showInInspector: false);

    [ObservableProperty] public partial double? Width { get; set; }
    [ObservableProperty] public partial double? Height { get; set; }
    [ObservableProperty] public partial double? MinWidth { get; set; }
    [ObservableProperty] public partial double? MinHeight { get; set; }
    [ObservableProperty] public partial double? MaxWidth { get; set; }
    [ObservableProperty] public partial double? MaxHeight { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<SizeModifier>("size")
            .Catalog("尺寸约束", "布局", static () => new FluentIcon { Icon = FluentGlyph.ArrowAutofitWidth, FontSize = 16 })
            .Runtime<SizeRuntime>()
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
            })
            .Field(WidthField, static m => m.Width, static (m, v) => m.Width = v)
            .Field(HeightField, static m => m.Height, static (m, v) => m.Height = v)
            .Field(MinWidthField, static m => m.MinWidth, static (m, v) => m.MinWidth = v)
            .Field(MinHeightField, static m => m.MinHeight, static (m, v) => m.MinHeight = v)
            .Field(MaxWidthField, static m => m.MaxWidth, static (m, v) => m.MaxWidth = v)
            .Field(MaxHeightField, static m => m.MaxHeight, static (m, v) => m.MaxHeight = v);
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
