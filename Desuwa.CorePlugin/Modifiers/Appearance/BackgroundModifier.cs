using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BackgroundModifier : Modifier {
    [ObservableProperty] public partial BrushSpec? Brush { get; set; } = new SolidSpec(Color.FromArgb(160, 32, 32, 32));
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;
}

internal sealed class BackgroundRuntime : BrushSurface, IModifierRuntime<BackgroundModifier> {
    public Decorator Mount(BackgroundModifier model, ModifierContext context) => this;

    public void Update(BackgroundModifier model) {
        Value = model.Brush;
        CornerRadius = new CornerRadius(model.CornerRadius);
    }
}

internal sealed class BackgroundInspector : AppearanceInspector<BackgroundModifier> {
    readonly BrushEditor _brush = new() { AllowAcrylic = true };
    readonly FANumberBox _radius;

    public BackgroundInspector() {
        AutomationProperties.SetName(_brush, "背景画刷");
        _brush.Bind(BrushEditor.ValueProperty, new Binding(nameof(BackgroundModifier.Brush)) { Mode = BindingMode.TwoWay });
        _radius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "画刷" }, _brush } },
                _radius
            }
        };
    }

    public override void Mount(BackgroundModifier target, InspectorContext context) {
        base.Mount(target, context);
        _brush.Context = context;
        _brush.ResolveTarget = host => host.GetLayer(target);
    }

    protected override void ShowValues(BackgroundModifier target) => _radius.Value = target.CornerRadius;
}
