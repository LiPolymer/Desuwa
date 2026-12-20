using System.Text.Json;
using Desuwa.CorePlugin.Paint;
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
            .Inspector<PaddingInspector>("内边距")
            .State(write: static (model, data) => {
                data["left"] = Validate(model.Left, "left");
                data["top"] = Validate(model.Top, "top");
                data["right"] = Validate(model.Right, "right");
                data["bottom"] = Validate(model.Bottom, "bottom");
            }, read: static (model, data) => {
                var left = Validate(CorePlugin.Required<double>(data, "left"), "left");
                var top = Validate(CorePlugin.Required<double>(data, "top"), "top");
                var right = Validate(CorePlugin.Required<double>(data, "right"), "right");
                var bottom = Validate(CorePlugin.Required<double>(data, "bottom"), "bottom");
                model.Left = left;
                model.Top = top;
                model.Right = right;
                model.Bottom = bottom;
            });
        AlignmentModifier.Register(builder);
        SizeModifier.Register(builder);
        BorderModifier.Register(builder);
        ClipModifier.Register(builder);
        ShadowModifier.Register(builder);
        builder.Modifier<BackgroundModifier>("background")
            .Catalog("背景", "外观", static () => Icon(FluentGlyph.ColorBackground))
            .Runtime<BackgroundRuntime>()
            .BrushSlot(static model => model.Brush, static (model, brush) => model.Brush = brush)
            .Inspector<BackgroundInspector>("背景")
            .State(write: static (model, data) => {
                data["brush"] = BrushState.Write(model.Brush);
                data["cornerRadius"] = Validate(model.CornerRadius, "cornerRadius");
            }, read: static (model, data) => {
                if (!data.TryGetPropertyValue("brush", out var brush))
                    throw new JsonException("Missing background brush.");
                model.Brush = BrushState.Read(brush);
                model.CornerRadius = Validate(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius");
            });
        builder.Modifier<OpacityModifier>("opacity")
            .Catalog("不透明度", "外观", static () => Icon(FluentGlyph.TransparencySquare))
            .Runtime<OpacityRuntime>()
            .Inspector<OpacityInspector>("不透明度")
            .DriveNumber("opacity", "不透明度", min: 0, max: 1, unit: "%", readBase: static model => model.Opacity,
                displayScale: 100, minAmount: -100, maxAmount: 100, defaultAmount: -0.3,
                smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#")
            .State(write: static (model, data) => data["opacity"] = Validate(model.Opacity, "opacity", 1),
                read: static (model, data) => model.Opacity = Validate(CorePlugin.Required<double>(data, "opacity"), "opacity", 1));
        FadeMaskModifier.Register(builder);
        BlurModifier.Register(builder);
        TransformModifier.Register(builder);
        VignetteModifier.Register(builder);
        ColorAdjustModifier.Register(builder);
    }

    static FluentIcon Icon(FluentGlyph symbol) => new() { Icon = symbol, FontSize = 16 };

    static double Validate(double value, string field, double maximum = MaxDip) =>
        value >= 0 && value <= maximum ? value : throw new JsonException($"Expected '{field}' between 0 and {maximum}.");
}
