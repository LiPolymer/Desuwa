using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed class FadeMaskModifier : Modifier {
    static ImmutableArray<ColorStop> Stops => [
        new(0, Colors.White), new(.55, Colors.White), new(1, Color.FromArgb(0, 255, 255, 255))
    ];

    public FadeMaskModifier() => MaskModel = new(this, () => OnPropertyChanged(nameof(Mask)), Down());

    public BrushModel MaskModel { get; }
    public BrushSpec? Mask { get => MaskModel.Value; set => MaskModel.Value = value; }

    internal static LinearSpec Down() => new(Stops, new Point(.5, 0), new Point(.5, 1));
    internal static LinearSpec Up() => new(Stops, new Point(.5, 1), new Point(.5, 0));
    internal static LinearSpec Left() => new(Stops, new Point(1, .5), new Point(0, .5));
    internal static LinearSpec Right() => new(Stops, new Point(0, .5), new Point(1, .5));
    internal static RadialSpec Edges() => new(Stops, new Point(.5, .5), new Point(.5, .5), .5, .5);

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<FadeMaskModifier>("fade-mask")
            .Catalog("渐隐蒙版", "外观", static () => new FluentIcon { Icon = FluentGlyph.CircleHalfFill, FontSize = 16 })
            .Runtime<FadeMaskRuntime>()
            .Owned("mask", static model => model.MaskModel)
            .Inspector("渐隐蒙版", static ui => {
                ui.CustomMulti(static (targets, _) => BuildPresets(targets));
                ui.Owned(static m => m.MaskModel, "蒙版画刷");
                ui.CustomMulti(static (_, _) => new TextBlock {
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap,
                    Text = "只取画刷的透明度。点画刷后可在画布上拖动渐变端点和色标。"
                });
            });
    }

    static Control BuildPresets(IReadOnlyList<FadeMaskModifier> targets) {
        Button Preset(string label, string name, Func<BrushSpec?> factory) {
            var button = new Button {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(4, 5)
            };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => {
                foreach (var target in targets)
                    target.Mask = factory();
            };
            return button;
        }

        return new StackPanel {
            Spacing = 6,
            Children = {
                new TextBlock { Text = "快速渐隐" },
                new UniformGrid {
                    Columns = 3, ColumnSpacing = 6, RowSpacing = 6,
                    Children = {
                        Preset("向上", "向上渐隐", Up),
                        Preset("向下", "向下渐隐", Down),
                        Preset("四周", "四周渐隐", Edges),
                        Preset("向左", "向左渐隐", Left),
                        Preset("向右", "向右渐隐", Right),
                        Preset("清除", "清除蒙版", static () => null)
                    }
                }
            }
        };
    }
}

// Alpha acts on the enclosed layers, not on the wallpaper behind them.
internal sealed class FadeMaskRuntime : Decorator, IModifierRuntime<FadeMaskModifier> {
    internal BrushResolver PaintSlot { get; } = new();
    BrushBinding? _binding;

    public Decorator Mount(FadeMaskModifier model, ModifierContext context) {
        PaintSlot.Mount(model.MaskModel, context.Element, this);
        _binding = new(model.MaskModel, context.Element, UpdateMask, this);
        return this;
    }

    public void Update(FadeMaskModifier model) => UpdateMask();

    void UpdateMask() {
        if (VisualRoot != null)
            UpdateMask(Bounds.Size);
    }

    void UpdateMask(Size size) {
        OpacityMask = PaintSlot.Resolve(_binding?.Value, size);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateMask(Bounds.Size);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var size = base.ArrangeOverride(finalSize);
        if (VisualRoot != null && _binding?.Value is ImageSpec)
            UpdateMask(size);
        return size;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        OpacityMask = null;
        PaintSlot.Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    public void Unmount() {
        _binding?.Dispose();
        _binding = null;
        OpacityMask = null;
        PaintSlot.Dispose();
    }
}
