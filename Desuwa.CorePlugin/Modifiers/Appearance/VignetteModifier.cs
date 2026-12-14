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

public enum VignetteMode { Tint, Vignette, Top, Bottom, Left, Right }

public sealed partial class VignetteModifier : Modifier {
    internal const double MinSoftness = 0.05;

    [ObservableProperty] public partial VignetteMode Mode { get; set; } = VignetteMode.Vignette;
    [ObservableProperty] public partial Color Color { get; set; } = Colors.Black;
    [ObservableProperty] public partial double Intensity { get; set; } = 0.45;
    [ObservableProperty] public partial double Softness { get; set; } = 0.6;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<VignetteModifier>("vignette")
            .Catalog("压暗与暗角", "外观", static () => new FASymbolIcon { Symbol = FASymbol.DarkTheme, FontSize = 16 })
            .Runtime<VignetteRuntime>()
            .Inspector<VignetteInspector>("压暗与暗角")
            .State(write: static (model, data) => {
                data["mode"] = Enum.GetName(model.Mode)
                    ?? throw new JsonException("Invalid vignette mode.");
                data["color"] = $"#{model.Color.ToUInt32():X8}";
                data["intensity"] = Validate(model.Intensity, "intensity", 0, 1);
                data["softness"] = Validate(model.Softness, "softness", MinSoftness, 1);
            }, read: static (model, data) => {
                var modeName = CorePlugin.Required<string>(data, "mode");
                if (!Enum.TryParse<VignetteMode>(modeName, out var mode) || Enum.GetName(mode) != modeName)
                    throw new JsonException("Invalid vignette mode.");
                var color = BrushState.ReadColor(data, "color");
                var intensity = Validate(CorePlugin.Required<double>(data, "intensity"), "intensity", 0, 1);
                var softness = Validate(CorePlugin.Required<double>(data, "softness"), "softness", MinSoftness, 1);
                model.Mode = mode;
                model.Color = color;
                model.Intensity = intensity;
                model.Softness = softness;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class VignetteRuntime : Decorator, IModifierRuntime<VignetteModifier> {
    readonly VignetteOverlay _overlay = new();

    public Decorator Mount(VignetteModifier model, ModifierContext context) {
        VisualChildren.Add(_overlay);
        return this;
    }

    public void Update(VignetteModifier model) =>
        _overlay.Configure(model.Mode, model.Color, model.Intensity, model.Softness);

    protected override Size MeasureOverride(Size availableSize) {
        _overlay.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        _overlay.Arrange(new Rect(arranged));
        return arranged;
    }

    public void Unmount() => VisualChildren.Remove(_overlay);

    sealed class VignetteOverlay : Control {
        readonly SolidColorBrush _solidBrush = new();
        readonly RadialGradientBrush _radialBrush = new() {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.70710678, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.70710678, RelativeUnit.Relative),
            GradientStops = {
                new GradientStop(Colors.Transparent, 0),
                new GradientStop(Colors.Black, 1)
            }
        };
        readonly LinearGradientBrush _linearBrush = new() {
            GradientStops = {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Colors.Transparent, 1)
            }
        };

        IBrush? _activeBrush;

        public VignetteOverlay() {
            IsHitTestVisible = false;
            ZIndex = int.MaxValue;
        }

        public void Configure(VignetteMode mode, Color color, double intensity, double softness) {
            var clampedIntensity = Math.Clamp(intensity, 0, 1);
            var clampedSoftness = Math.Clamp(softness, VignetteModifier.MinSoftness, 1);
            var alpha = (byte)Math.Round(color.A * clampedIntensity);

            if (alpha == 0 || clampedIntensity <= 0) {
                _activeBrush = null;
                InvalidateVisual();
                return;
            }

            var edge = Color.FromArgb(alpha, color.R, color.G, color.B);
            var transparent = Color.FromArgb(0, color.R, color.G, color.B);

            switch (mode) {
                case VignetteMode.Tint:
                    _solidBrush.Color = edge;
                    _activeBrush = _solidBrush;
                    break;

                case VignetteMode.Vignette:
                    _radialBrush.GradientStops[0].Color = transparent;
                    _radialBrush.GradientStops[0].Offset = Math.Clamp(1.0 - clampedSoftness, 0.0, 0.95);
                    _radialBrush.GradientStops[1].Color = edge;
                    _radialBrush.GradientStops[1].Offset = 1.0;
                    _activeBrush = _radialBrush;
                    break;

                case VignetteMode.Top:
                    ConfigureLinear(new RelativePoint(0.5, 0, RelativeUnit.Relative),
                        new RelativePoint(0.5, 1, RelativeUnit.Relative), edge, transparent, clampedSoftness);
                    break;

                case VignetteMode.Bottom:
                    ConfigureLinear(new RelativePoint(0.5, 1, RelativeUnit.Relative),
                        new RelativePoint(0.5, 0, RelativeUnit.Relative), edge, transparent, clampedSoftness);
                    break;

                case VignetteMode.Left:
                    ConfigureLinear(new RelativePoint(0, 0.5, RelativeUnit.Relative),
                        new RelativePoint(1, 0.5, RelativeUnit.Relative), edge, transparent, clampedSoftness);
                    break;

                case VignetteMode.Right:
                    ConfigureLinear(new RelativePoint(1, 0.5, RelativeUnit.Relative),
                        new RelativePoint(0, 0.5, RelativeUnit.Relative), edge, transparent, clampedSoftness);
                    break;
            }

            InvalidateVisual();
        }

        void ConfigureLinear(RelativePoint start, RelativePoint end, Color edge, Color transparent, double softness) {
            _linearBrush.StartPoint = start;
            _linearBrush.EndPoint = end;
            _linearBrush.GradientStops[0].Color = edge;
            _linearBrush.GradientStops[0].Offset = 0;
            _linearBrush.GradientStops[1].Color = transparent;
            _linearBrush.GradientStops[1].Offset = softness;
            _activeBrush = _linearBrush;
        }

        public override void Render(DrawingContext context) {
            if (_activeBrush == null || Bounds.Width <= 0 || Bounds.Height <= 0)
                return;
            context.FillRectangle(_activeBrush, new Rect(Bounds.Size));
        }
    }
}

internal sealed class VignetteInspector : AppearanceInspector<VignetteModifier> {
    static readonly (VignetteMode Mode, string Label)[] Modes = [
        (VignetteMode.Tint, "均匀压暗"),
        (VignetteMode.Vignette, "四周暗角"),
        (VignetteMode.Top, "顶部渐暗"),
        (VignetteMode.Bottom, "底部渐暗"),
        (VignetteMode.Left, "左侧渐暗"),
        (VignetteMode.Right, "右侧渐暗"),
    ];

    readonly ComboBox _mode = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = Modes.Select(static m => m.Label).ToArray()
    };
    readonly ColorPicker _color = new() {
        IsAlphaEnabled = true, IsAlphaVisible = true, IsHexInputVisible = true,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly Slider _intensitySlider = new() {
        Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    readonly FANumberBox _intensityNumber;
    readonly Slider _softnessSlider = new() {
        Minimum = 5, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    readonly FANumberBox _softnessNumber;
    readonly Control _softnessRow;

    public VignetteInspector() {
        AutomationProperties.SetName(_mode, "压暗模式");
        _mode.SelectionChanged += (_, _) => {
            if (Editing is { } target && _mode.SelectedIndex is >= 0 and < 6)
                target.Mode = Modes[_mode.SelectedIndex].Mode;
        };

        AutomationProperties.SetName(_color, "压暗颜色");
        _color.ColorChanged += (_, e) => {
            if (Editing is { } target)
                target.Color = e.NewColor;
        };

        const string intensityLabel = "强度（%）";
        AutomationProperties.SetName(_intensitySlider, intensityLabel);
        _intensitySlider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                target.Intensity = e.NewValue / 100;
        };
        _intensityNumber = Number(intensityLabel, static (model, value) => model.Intensity = value / 100, 100);

        const string softnessLabel = "柔和度（%）";
        AutomationProperties.SetName(_softnessSlider, softnessLabel);
        _softnessSlider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                target.Softness = e.NewValue / 100;
        };
        _softnessNumber = Number(softnessLabel, static (model, value) => model.Softness = value / 100, 100, 5);

        _softnessRow = new UniformGrid {
            Columns = 2, ColumnSpacing = 10,
            Children = { _softnessNumber, _softnessSlider }
        };

        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid {
                    Columns = 2, ColumnSpacing = 10,
                    Children = {
                        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "模式" }, _mode } },
                        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "颜色" }, _color } }
                    }
                },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _intensityNumber, _intensitySlider } },
                _softnessRow
            }
        };
    }

    protected override void ShowValues(VignetteModifier target) {
        _mode.SelectedIndex = Array.FindIndex(Modes, m => m.Mode == target.Mode);
        _color.Color = target.Color;
        _intensitySlider.Value = _intensityNumber.Value = target.Intensity * 100;
        _softnessSlider.Value = _softnessNumber.Value = target.Softness * 100;
        _softnessRow.IsVisible = target.Mode != VignetteMode.Tint;
    }
}
