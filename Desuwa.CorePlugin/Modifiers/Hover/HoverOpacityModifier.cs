using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Hover;

public sealed partial class HoverOpacityModifier : Modifier {
    internal static readonly ModelField<double> RestOpacityField = new("restOpacity", "静止不透明度", 0.2, 0, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("restOpacity", "静止不透明度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> HoverOpacityField = new("hoverOpacity", "悬浮不透明度", 0.8, 0, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("hoverOpacity", "悬浮不透明度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));

    public override PresentationActivity Activity => RestOpacity != HoverOpacity
        ? PresentationActivity.Pointer : PresentationActivity.Static;

    [ObservableProperty] public partial double RestOpacity { get; set; } = 0.2;
    [ObservableProperty] public partial double HoverOpacity { get; set; } = 0.8;
    [ObservableProperty] public partial int DurationMs { get; set; } = 200;
}

internal static class HoverModifiers {
    internal static void Register(PluginBuilder builder) {
        builder.Modifier<HoverOpacityModifier>("hover-opacity")
            .Catalog("悬浮不透明度", "交互", static () => new FluentIcon { Icon = FluentGlyph.CursorHover, FontSize = 16 })
            .SingleInstance()
            .Runtime<HoverOpacityRuntime>()
            .Field(HoverOpacityModifier.RestOpacityField, static model => model.RestOpacity, static (model, value) => model.RestOpacity = value)
            .Field(HoverOpacityModifier.HoverOpacityField, static model => model.HoverOpacity, static (model, value) => model.HoverOpacity = value)
            .State(write: static (model, data) => {
                ValidateDuration(model.DurationMs);
                data["durationMs"] = model.DurationMs;
            }, read: static (model, data) => {
                var duration = CorePlugin.Required<int>(data, "durationMs");
                ValidateDuration(duration);
                model.DurationMs = duration;
            })
            .Inspector<HoverOpacityInspector>();
        HoverTransformModifier.Register(builder);
    }

    static void ValidateDuration(int duration) {
        if (duration is < 0 or > 60_000)
            throw new JsonException("Hover duration must be between 0 and 60000 ms.");
    }
}
