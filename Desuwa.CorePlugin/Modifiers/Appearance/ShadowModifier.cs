using System.Text.Json;
using Avalonia;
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
    [ObservableProperty] public partial bool BoxShadow { get; set; }
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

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
                if (model.BoxShadow) {
                    data["boxShadow"] = true;
                    data["cornerRadius"] = Validate(model.CornerRadius, "cornerRadius", 0, AppearanceModifiers.MaxDip);
                } else {
                    data.Remove("boxShadow");
                    data.Remove("cornerRadius");
                }
            }, read: static (model, data) => {
                var color = BrushState.ReadColor(data, "color");
                var blur = Validate(CorePlugin.Required<double>(data, "blurRadius"), "blurRadius", 0, MaxBlur);
                var offsetX = Validate(CorePlugin.Required<double>(data, "offsetX"), "offsetX", -MaxOffset, MaxOffset);
                var offsetY = Validate(CorePlugin.Required<double>(data, "offsetY"), "offsetY", -MaxOffset, MaxOffset);
                var boxShadow = data["boxShadow"] is not null && CorePlugin.Required<bool>(data, "boxShadow");
                var cornerRadius = data["cornerRadius"] is not null
                    ? Validate(CorePlugin.Required<double>(data, "cornerRadius"), "cornerRadius", 0, AppearanceModifiers.MaxDip)
                    : 12;
                model.Color = color;
                model.BlurRadius = blur;
                model.OffsetX = offsetX;
                model.OffsetY = offsetY;
                model.BoxShadow = boxShadow;
                model.CornerRadius = cornerRadius;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

// DropShadowEffect forces an offscreen SaveLayer that isolates inner BackdropEffect (acrylic).
// BoxShadow paints directly onto the host canvas, keeping inner acrylic backdrops intact.
internal sealed class ShadowRuntime : Border, IModifierRuntime<ShadowModifier> {
    readonly DropShadowEffect _effect = new();

    public Decorator Mount(ShadowModifier model, ModifierContext context) => this;

    public void Update(ShadowModifier model) {
        if (model.BoxShadow) {
            Effect = null;
            CornerRadius = new CornerRadius(model.CornerRadius);
            BoxShadow = new BoxShadows(new BoxShadow {
                Color = model.Color,
                Blur = model.BlurRadius,
                OffsetX = model.OffsetX,
                OffsetY = model.OffsetY
            });
            return;
        }

        BoxShadow = default;
        CornerRadius = default;
        var c = model.Color;
        _effect.Color = Color.FromRgb(c.R, c.G, c.B);
        _effect.Opacity = c.A / 255d;
        _effect.BlurRadius = model.BlurRadius;
        _effect.OffsetX = model.OffsetX;
        _effect.OffsetY = model.OffsetY;
        Effect = _effect;
    }

    public void Unmount() {
        Effect = null;
        BoxShadow = default;
        CornerRadius = default;
    }
}

internal sealed class ShadowInspector : AppearanceInspector<ShadowModifier> {
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly ToggleSwitch _boxShadow = new() { OnContent = "开启", OffContent = "关闭" };
    readonly FANumberBox _blur, _offsetX, _offsetY, _cornerRadius;

    public ShadowInspector() {
        AutomationProperties.SetName(_color, "阴影颜色");
        AutomationProperties.SetName(_boxShadow, "盒阴影");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };
        _boxShadow.IsCheckedChanged += (_, _) => {
            if (Editing is { } target)
                target.BoxShadow = _boxShadow.IsChecked == true;
        };
        _blur = Number("模糊半径（DIP）", static (model, value) => model.BlurRadius = value, ShadowModifier.MaxBlur);
        _offsetX = Number("水平偏移（DIP）", static (model, value) => model.OffsetX = value, ShadowModifier.MaxOffset, -ShadowModifier.MaxOffset);
        _offsetY = Number("垂直偏移（DIP）", static (model, value) => model.OffsetY = value, ShadowModifier.MaxOffset, -ShadowModifier.MaxOffset);
        _cornerRadius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
                    Children = {
                        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "颜色" }, _color } },
                        _blur,
                        _offsetX,
                        _offsetY
                    }
                },
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = {
                        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "盒阴影" }, _boxShadow } },
                        _cornerRadius
                    }
                },
                new TextBlock {
                    Text = "盒阴影按圆角矩形绘制外投影，不开启离屏层，可避免破坏内层亚克力模糊。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
    }

    protected override void ShowValues(ShadowModifier target) {
        _color.Color = target.Color;
        _blur.Value = target.BlurRadius;
        _offsetX.Value = target.OffsetX;
        _offsetY.Value = target.OffsetY;
        _boxShadow.IsChecked = target.BoxShadow;
        _cornerRadius.Value = target.CornerRadius;
        _cornerRadius.IsVisible = target.BoxShadow;
    }
}
