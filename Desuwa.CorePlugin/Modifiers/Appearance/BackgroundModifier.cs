using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BackgroundModifier : Modifier {
    [ObservableProperty] public partial Color Color { get; set; } = Color.FromArgb(160, 32, 32, 32);
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;
}

internal sealed class BackgroundRuntime : Border, IModifierRuntime<BackgroundModifier> {
    readonly SolidColorBrush _fill = new();

    public Decorator Mount(BackgroundModifier model, ModifierContext context) {
        Background = _fill;
        return this;
    }

    public void Update(BackgroundModifier model) {
        _fill.Color = model.Color;
        CornerRadius = new CornerRadius(model.CornerRadius);
    }
}

internal sealed class BackgroundInspector : AppearanceInspector<BackgroundModifier> {
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly FANumberBox _radius;

    public BackgroundInspector() {
        AutomationProperties.SetName(_color, "背景颜色");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } model)
                model.Color = e.NewColor;
        };
        _radius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "颜色" }, _color } },
                _radius
            }
        };
    }

    protected override void ShowValues(BackgroundModifier target) {
        _color.Color = target.Color;
        _radius.Value = target.CornerRadius;
    }
}
