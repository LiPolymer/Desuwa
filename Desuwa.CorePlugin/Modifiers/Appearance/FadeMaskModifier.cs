using System.Collections.Immutable;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class FadeMaskModifier : Modifier {
    static readonly ImmutableArray<ColorStop> Stops = [
        new(0, Colors.White), new(.55, Colors.White), new(1, Color.FromArgb(0, 255, 255, 255))
    ];

    [ObservableProperty] public partial BrushSpec? Mask { get; set; } = Down();

    internal static LinearSpec Down() => new(Stops, new Point(.5, 0), new Point(.5, 1));
    internal static LinearSpec Up() => new(Stops, new Point(.5, 1), new Point(.5, 0));
    internal static LinearSpec Left() => new(Stops, new Point(1, .5), new Point(0, .5));
    internal static LinearSpec Right() => new(Stops, new Point(0, .5), new Point(1, .5));
    internal static RadialSpec Edges() => new(Stops, new Point(.5, .5), new Point(.5, .5), .5, .5);

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<FadeMaskModifier>("fade-mask")
            .Catalog("渐隐蒙版", "外观", static () => new FASymbolIcon { Symbol = FASymbol.Preview, FontSize = 16 })
            .Runtime<FadeMaskRuntime>()
            .Inspector<FadeMaskInspector>("渐隐蒙版")
            .State(write: static (model, data) => data["mask"] = BrushState.Write(model.Mask),
                read: static (model, data) => {
                    if (!data.TryGetPropertyValue("mask", out var mask))
                        throw new JsonException("Missing fade mask.");
                    model.Mask = BrushState.Read(mask);
                });
    }
}

// Alpha acts on the enclosed layers, not on the wallpaper behind them.
internal sealed class FadeMaskRuntime : Decorator, IModifierRuntime<FadeMaskModifier> {
    internal BrushResolver PaintSlot { get; } = new();
    BrushSpec? _mask;

    public Decorator Mount(FadeMaskModifier model, ModifierContext context) => this;

    public void Update(FadeMaskModifier model) {
        _mask = model.Mask;
        if (VisualRoot != null)
            UpdateMask(Bounds.Size);
    }

    void UpdateMask(Size size) {
        OpacityMask = PaintSlot.Resolve(_mask, size);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateMask(Bounds.Size);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var size = base.ArrangeOverride(finalSize);
        if (VisualRoot != null && _mask is ImageSpec)
            UpdateMask(size);
        return size;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        OpacityMask = null;
        PaintSlot.Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    public void Unmount() {
        _mask = null;
        OpacityMask = null;
        PaintSlot.Dispose();
    }
}

internal sealed class FadeMaskInspector : UserControl, IInspector<FadeMaskModifier> {
    readonly BrushEditor _brush = new() { ResolveSlot = static view => (view as FadeMaskRuntime)?.PaintSlot };

    public FadeMaskInspector() {
        var presets = new UniformGrid { Columns = 3, ColumnSpacing = 6, RowSpacing = 6 };
        Add("向上", FadeMaskModifier.Up);
        Add("向下", FadeMaskModifier.Down);
        Add("四周", FadeMaskModifier.Edges);
        Add("向左", FadeMaskModifier.Left);
        Add("向右", FadeMaskModifier.Right);
        Add("清除", static () => null);
        AutomationProperties.SetName(_brush, "蒙版画刷");
        _brush.Bind(BrushEditor.ValueProperty, new Binding(nameof(FadeMaskModifier.Mask)) { Mode = BindingMode.TwoWay });
        Content = new StackPanel {
            Spacing = 8, Children = {
                new TextBlock { Text = "快速渐隐" }, presets, _brush,
                new TextBlock {
                    FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap,
                    Text = "只取画刷的透明度。点画刷后可在画布上拖动渐变端点和色标。"
                }
            }
        };

        void Add(string name, Func<BrushSpec?> create) {
            var button = new Button {
                Content = name, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            AutomationProperties.SetName(button, name == "清除" ? "清除蒙版" : $"{name}渐隐");
            button.Click += (_, _) => _brush.Value = create();
            presets.Children.Add(button);
        }
    }

    public void Mount(FadeMaskModifier target, InspectorContext context) {
        _brush.Context = context;
        _brush.ResolveTarget = host => host.GetLayer(target);
    }

    public void Unmount() {
        _brush.Context = null;
        _brush.ResolveTarget = null;
    }
}
