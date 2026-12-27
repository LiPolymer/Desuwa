using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class BackgroundModifier : Modifier {
    public BackgroundModifier() =>
        BrushModel = new(this, () => OnPropertyChanged(nameof(Brush)), new SolidSpec(Color.FromArgb(160, 32, 32, 32)));

    internal static readonly ModelField<double> Radius = new("cornerRadius", "圆角（DIP）",
        CoreProperties.CornerRadius, 12.0, drivable: true, showInInspector: false);

    public BrushModel BrushModel { get; }
    public BrushSpec? Brush { get => BrushModel.Value; set => BrushModel.Value = value; }
    [ObservableProperty] public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BackgroundModifier>("background")
            .Catalog("背景", "外观", static () => new FluentIcon { Icon = FluentGlyph.ColorBackground, FontSize = 16 })
            .Runtime<BackgroundRuntime>()
            .Owned("brush", static model => model.BrushModel)
            .Inspector("背景", static ui => {
                ui.Owned(static m => m.BrushModel, "画刷");
                ui.Field(Radius, "圆角（DIP）");
            })
            .Field(Radius, static m => m.CornerRadius, static (m, v) => m.CornerRadius = v);
    }
}

internal sealed class BackgroundRuntime : BrushSurface, IModifierRuntime<BackgroundModifier> {
    BrushBinding? _binding;
    IDriverValues? _values;

    public Decorator Mount(BackgroundModifier model, ModifierContext context) {
        Resolver.Mount(model.BrushModel, context.Element, this);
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
