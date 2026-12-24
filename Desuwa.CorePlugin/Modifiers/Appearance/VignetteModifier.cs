using Desuwa.Framework.Driving;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public enum VignetteMode { Tint, Vignette, Top, Bottom, Left, Right }

public sealed partial class VignetteModifier : Modifier {
    internal const double MinSoftness = 0.05;

    static readonly ModelField<string> ModeField = new("mode", "压暗模式", "Vignette",
        Choices: [
            new("Tint", "均匀压暗"),
            new("Vignette", "四周暗角"),
            new("Top", "顶部渐暗"),
            new("Bottom", "底部渐暗"),
            new("Left", "左侧渐暗"),
            new("Right", "右侧渐暗")
        ],
        ShowInInspector: false);
    internal static readonly ModelField<Color> ColorField = new("color", "压暗颜色", Colors.Black,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Color("color", "压暗颜色"));
    internal static readonly ModelField<double> IntensityField = new("intensity", "强度", 0.45, 0, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("intensity", "强度", 0, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.25, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> SoftnessField = new("softness", "柔和度", 0.6, MinSoftness, 1,
        DisplayScale: 100, Drivable: true, ShowInInspector: false,
        Active: static model => ((VignetteModifier)model).Mode != VignetteMode.Tint,
        Slot: DriverSlot.Number("softness", "柔和度", MinSoftness, 1, "%", displayScale: 100,
            minAmount: -95, maxAmount: 95, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));

    [ObservableProperty] public partial VignetteMode Mode { get; set; } = VignetteMode.Vignette;
    [ObservableProperty] public partial Color Color { get; set; } = Colors.Black;
    [ObservableProperty] public partial double Intensity { get; set; } = 0.45;
    [ObservableProperty] public partial double Softness { get; set; } = 0.6;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<VignetteModifier>("vignette")
            .Catalog("压暗与暗角", "外观", static () => new FluentIcon { Icon = FluentGlyph.BrightnessLow, FontSize = 16 })
            .Runtime<VignetteRuntime>()
            .Inspector("压暗与暗角", static ui => {
                ui.Field(ModeField);
                ui.Field(ColorField);
                ui.Field(IntensityField, "强度（%）");
                ui.Field(SoftnessField, "柔和度（%）");
            })
            .Field(ModeField,
                static model => Enum.GetName(model.Mode) ?? throw new JsonException("Invalid vignette mode."),
                static (model, value) => model.Mode = Enum.TryParse<VignetteMode>(value, out var mode) && Enum.GetName(mode) == value
                    ? mode
                    : throw new JsonException("Invalid vignette mode."))
            .Field(ColorField, static model => model.Color, static (model, value) => model.Color = value)
            .Field(IntensityField, static model => model.Intensity, static (model, value) => model.Intensity = value)
            .Field(SoftnessField, static model => model.Softness, static (model, value) => model.Softness = value,
                visible: static model => model.Mode != VignetteMode.Tint);
    }
}

internal sealed class VignetteRuntime : Decorator, IModifierRuntime<VignetteModifier> {
    readonly VignetteOverlay _overlay = new();
    VignetteModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(VignetteModifier model, ModifierContext context) {
        _model = model;
        VisualChildren.Add(_overlay);
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(VignetteModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        if (_model is not { } model)
            return;
        _overlay.Configure(
            model.Mode,
            _drivers?.Get(VignetteModifier.ColorField, model.Color) ?? model.Color,
            _drivers?.Get(VignetteModifier.IntensityField, model.Intensity) ?? model.Intensity,
            _drivers?.Get(VignetteModifier.SoftnessField, model.Softness) ?? model.Softness);
    }

    protected override Size MeasureOverride(Size availableSize) {
        _overlay.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        _overlay.Arrange(new Rect(arranged));
        return arranged;
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
        VisualChildren.Remove(_overlay);
    }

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
