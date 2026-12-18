using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Hover;

public sealed partial class HoverOpacityModifier : Modifier {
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
            .State(write: static (model, data) => {
                Validate(model.RestOpacity, model.HoverOpacity, model.DurationMs);
                data["restOpacity"] = model.RestOpacity;
                data["hoverOpacity"] = model.HoverOpacity;
                data["durationMs"] = model.DurationMs;
            }, read: static (model, data) => {
                var rest = CorePlugin.Required<double>(data, "restOpacity");
                var hover = CorePlugin.Required<double>(data, "hoverOpacity");
                var duration = CorePlugin.Required<int>(data, "durationMs");
                Validate(rest, hover, duration);
                model.RestOpacity = rest;
                model.HoverOpacity = hover;
                model.DurationMs = duration;
            })
            .Inspector<HoverOpacityInspector>();
        HoverTransformModifier.Register(builder);
    }

    static void Validate(double rest, double hover, int duration) {
        if (rest is not (>= 0 and <= 1) || hover is not (>= 0 and <= 1))
            throw new JsonException("Hover opacity values must be between 0 and 1.");
        if (duration is < 0 or > 60_000)
            throw new JsonException("Hover duration must be between 0 and 60000 ms.");
    }
}
