using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

internal static class AppearanceModifiers {
    internal const double MaxDip = 65_535;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<PaddingModifier>("padding")
            .Catalog("内边距", "外观", static () => Icon(FluentGlyph.ArrowMoveInward))
            .Runtime<PaddingRuntime>()
            .Gizmo<PaddingGizmo>(GizmoActivation.Focused)
            .Inspector("内边距", static ui => {
                ui.Row(static row => {
                    row.Field(PaddingModifier.LeftField, "左");
                    row.Field(PaddingModifier.RightField, "右");
                });
                ui.Row(static row => {
                    row.Field(PaddingModifier.TopField, "上");
                    row.Field(PaddingModifier.BottomField, "下");
                });
            })
            .Field(PaddingModifier.LeftField, static model => model.Left, static (model, value) => model.Left = value)
            .Field(PaddingModifier.TopField, static model => model.Top, static (model, value) => model.Top = value)
            .Field(PaddingModifier.RightField, static model => model.Right, static (model, value) => model.Right = value)
            .Field(PaddingModifier.BottomField, static model => model.Bottom, static (model, value) => model.Bottom = value);
        AlignmentModifier.Register(builder);
        SizeModifier.Register(builder);
        BorderModifier.Register(builder);
        ClipModifier.Register(builder);
        ShadowModifier.Register(builder);
        builder.Modifier<BackgroundModifier>("background")
            .Catalog("背景", "外观", static () => Icon(FluentGlyph.ColorBackground))
            .Runtime<BackgroundRuntime>()
            .Owned("brush", static model => model.BrushModel)
            .Inspector<BackgroundInspector>("背景")
            .Field(BackgroundModifier.Radius, static m => m.CornerRadius, static (m, v) => m.CornerRadius = v);
        builder.Modifier<OpacityModifier>("opacity")
            .Catalog("不透明度", "外观", static () => Icon(FluentGlyph.TransparencySquare))
            .Runtime<OpacityRuntime>()
            .Inspector("不透明度", static ui => ui.Field(OpacityModifier.OpacityField, "不透明度（%）"))
            .Field(OpacityModifier.OpacityField, static model => model.Opacity, static (model, value) => model.Opacity = value);
        FadeMaskModifier.Register(builder);
        BlurModifier.Register(builder);
        TransformModifier.Register(builder);
        VignetteModifier.Register(builder);
        ColorAdjustModifier.Register(builder);
    }

    static FluentIcon Icon(FluentGlyph symbol) => new() { Icon = symbol, FontSize = 16 };

}
