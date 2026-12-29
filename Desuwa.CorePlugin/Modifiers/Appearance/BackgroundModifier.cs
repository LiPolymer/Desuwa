using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

[Modifier("background", "背景", "外观")]
public sealed partial class BackgroundModifier : Modifier {
    public BackgroundModifier() =>
        BrushModel = new(this, () => OnPropertyChanged(nameof(Brush)), new SolidSpec(Color.FromArgb(160, 32, 32, 32)));

    [Owned("brush")]
    public BrushModel BrushModel { get; }
    public BrushSpec? Brush { get => BrushModel.Value; set => BrushModel.Value = value; }

    [ModelProperty("cornerRadius", "圆角（DIP）", Type = "CoreProperties.CornerRadius", Drivable = true, ShowInInspector = false)]
    public partial double CornerRadius { get; set; } = 12;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<BackgroundModifier, BackgroundRuntime>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.ColorBackground, FontSize = 16 })
            .Inspector("背景", static ui => {
                ui.Owned(static m => m.BrushModel, "画刷");
                ui.Field(CornerRadiusField, "圆角（DIP）");
            });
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
        CornerRadius = new CornerRadius(_values?.Get(BackgroundModifier.CornerRadiusField) ?? model.CornerRadius);
    }

    void UpdateBrush() => Value = _binding?.Value;

    public void Unmount() {
        _binding?.Dispose();
        _binding = null;
        _values = null;
        Value = null;
    }
}
