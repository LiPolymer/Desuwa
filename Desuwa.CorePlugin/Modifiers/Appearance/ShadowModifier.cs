using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class ShadowModifier : Modifier {
    internal const double MaxBlur = 256;
    internal const double MaxOffset = 512;

    [ObservableProperty] public partial Color Color { get; set; } = Color.FromArgb(140, 0, 0, 0);
    [ObservableProperty] public partial double BlurRadius { get; set; } = 18;
    [ObservableProperty] public partial double OffsetX { get; set; }
    [ObservableProperty] public partial double OffsetY { get; set; } = 6;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ShadowModifier>("shadow")
            .Catalog("阴影", "外观", static () => new FASymbolIcon { Symbol = FASymbol.Copy, FontSize = 16 })
            .Runtime<ShadowRuntime>()
            .Inspector<ShadowInspector>("阴影")
            .State(write: static (model, data) => {
                data["color"] = $"#{model.Color.ToUInt32():X8}";
                data["blurRadius"] = Validate(model.BlurRadius, "blurRadius", 0, MaxBlur);
                data["offsetX"] = Validate(model.OffsetX, "offsetX", -MaxOffset, MaxOffset);
                data["offsetY"] = Validate(model.OffsetY, "offsetY", -MaxOffset, MaxOffset);
            }, read: static (model, data) => {
                var color = BrushState.ReadColor(data, "color");
                var blur = Validate(CorePlugin.Required<double>(data, "blurRadius"), "blurRadius", 0, MaxBlur);
                var offsetX = Validate(CorePlugin.Required<double>(data, "offsetX"), "offsetX", -MaxOffset, MaxOffset);
                var offsetY = Validate(CorePlugin.Required<double>(data, "offsetY"), "offsetY", -MaxOffset, MaxOffset);
                model.Color = color;
                model.BlurRadius = blur;
                model.OffsetX = offsetX;
                model.OffsetY = offsetY;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class ShadowRuntime : Decorator, IModifierRuntime<ShadowModifier> {
    readonly DropShadowEffect _effect = new();

    public Decorator Mount(ShadowModifier model, ModifierContext context) {
        Effect = _effect;
        return this;
    }

    public void Update(ShadowModifier model) {
        var c = model.Color;
        _effect.Color = Color.FromRgb(c.R, c.G, c.B);
        _effect.Opacity = c.A / 255d;
        _effect.BlurRadius = model.BlurRadius;
        _effect.OffsetX = model.OffsetX;
        _effect.OffsetY = model.OffsetY;
    }

    public void Unmount() => Effect = null;
}

internal sealed class ShadowInspector : AppearanceInspector<ShadowModifier> {
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly FANumberBox _blur, _offsetX, _offsetY;

    public ShadowInspector() {
        AutomationProperties.SetName(_color, "阴影颜色");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };
        _blur = Number("模糊半径（DIP）", static (model, value) => model.BlurRadius = value, ShadowModifier.MaxBlur);
        _offsetX = Number("水平偏移（DIP）", static (model, value) => model.OffsetX = value, ShadowModifier.MaxOffset, -ShadowModifier.MaxOffset);
        _offsetY = Number("垂直偏移（DIP）", static (model, value) => model.OffsetY = value, ShadowModifier.MaxOffset, -ShadowModifier.MaxOffset);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
            Children = {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "颜色" }, _color } },
                _blur,
                _offsetX,
                _offsetY
            }
        };
    }

    protected override void ShowValues(ShadowModifier target) {
        _color.Color = target.Color;
        _blur.Value = target.BlurRadius;
        _offsetX.Value = target.OffsetX;
        _offsetY.Value = target.OffsetY;
    }
}
