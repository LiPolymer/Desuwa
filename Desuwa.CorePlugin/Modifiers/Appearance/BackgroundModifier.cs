using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BackgroundModifier : Modifier {
    public BackgroundModifier() =>
        BrushModel = new(this, () => OnPropertyChanged(nameof(Brush)), new SolidSpec(Color.FromArgb(160, 32, 32, 32)));

    internal static readonly ModelField<double> Radius = new("cornerRadius", "圆角（DIP）", 12,
        0, AppearanceModifiers.MaxDip, Drivable: true, ShowInInspector: false);

    public BrushModel BrushModel { get; }
    public BrushSpec? Brush { get => BrushModel.Value; set => BrushModel.Value = value; }
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;
}

internal sealed class BackgroundRuntime : BrushSurface, IModifierRuntime<BackgroundModifier> {
    BrushBinding? _binding;
    IDriverValues? _values;

    public Decorator Mount(BackgroundModifier model, ModifierContext context) {
        Services = context.Services;
        _values = context.BindDrivers(_ => Update(model));
        _binding = new(model.BrushModel, context.Element, UpdateBrush, this);
        UpdateBrush();
        return this;
    }

    public void Update(BackgroundModifier model) {
        CornerRadius = new CornerRadius(_values?.Get(BackgroundModifier.Radius, model.CornerRadius) ?? model.CornerRadius);
    }

    void UpdateBrush() => Value = _binding?.Value;

    public void Unmount() {
        _binding?.Dispose();
        _binding = null;
        _values = null;
        Value = null;
    }
}

internal sealed class BackgroundInspector : AppearanceInspector<BackgroundModifier> {
    readonly BrushEditor _brush = new() { AllowAcrylic = true };
    readonly ScrubNumber _radius;

    public BackgroundInspector() {
        AutomationProperties.SetName(_brush, "背景画刷");
        _brush.Bind(BrushEditor.ValueProperty, new Binding(nameof(BackgroundModifier.Brush)) { Mode = BindingMode.TwoWay });
        _radius = Number("圆角（DIP）", static (model, value) => model.CornerRadius = value);
        Content = InspectorFieldPair.Create(_brush, new DriverField(BackgroundModifier.Radius.Id, _radius), firstLabel: "画刷");
    }

    public override void Mount(BackgroundModifier target, InspectorContext context) {
        base.Mount(target, context);
        _brush.Model = target.BrushModel;
        _brush.Context = context;
        _brush.ResolveTarget = host => host.GetLayer(target);
    }

    protected override void Detach() {
        _brush.Context = null;
        _brush.Model = null;
        _brush.ResolveTarget = null;
    }

    protected override void ShowValues(BackgroundModifier target) => _radius.Value = target.CornerRadius;
}
