using Desuwa.Framework.Driving;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;
using SkiaSharp;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class ColorAdjustModifier : Modifier {
    static readonly PropertyType<double> BipolarRatioType =
        Properties.Ratio.WithRange(-1, 1);
    static readonly PropertyType<double> DoubleRatioType =
        Properties.Ratio.WithRange(0, 2);
    static readonly PropertyType<double> HueType =
        Properties.Angle.WithRange(-180, 180, clamp: false).WithStep(5, largeStep: 15, dragStep: 0.5).WithFormat("0.#");

    internal static readonly ModelField<double> BrightnessField = new("brightness", "亮度",
        BipolarRatioType, 0.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("brightness", "亮度", -1, 1, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> ContrastField = new("contrast", "对比度",
        DoubleRatioType, 1.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("contrast", "对比度", 0, 2, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.2, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> SaturationField = new("saturation", "饱和度",
        DoubleRatioType, 1.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("saturation", "饱和度", 0, 2, "%", displayScale: 100,
            minAmount: -100, maxAmount: 100, defaultAmount: 0.25, smallChange: 5, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> HueField = new("hue", "色相",
        HueType, 0.0, drivable: true, showInInspector: false,
        slot: DriverSlot.Number("hue", "色相", -180, 180, "°", clamp: false,
            minAmount: -180, maxAmount: 180, defaultAmount: 30, smallChange: 5, largeChange: 15, dragStep: 0.5, format: "0.#"));

    [ObservableProperty] public partial double Brightness { get; set; }
    [ObservableProperty] public partial double Contrast { get; set; } = 1;
    [ObservableProperty] public partial double Saturation { get; set; } = 1;
    [ObservableProperty] public partial double Hue { get; set; }

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ColorAdjustModifier>("color-adjust")
            .Catalog("色彩调整", "外观", static () => new FluentIcon { Icon = FluentGlyph.Color, FontSize = 16 })
            .Runtime<ColorAdjustRuntime>()
            .Inspector("色彩调整", static ui => {
                ui.Field(BrightnessField, "亮度（%）");
                ui.Field(ContrastField, "对比度（%）");
                ui.Field(SaturationField, "饱和度（%）");
                ui.Field(HueField, "色相（°）");
                ui.CustomMulti(static (targets, context) => {
                    var reset = new Button { Content = "重置", HorizontalAlignment = HorizontalAlignment.Right };
                    AutomationProperties.SetName(reset, "重置色彩调整");
                    reset.Click += (_, _) => {
                        using var _ = context.EditSession?.BeginEdit("重置色彩调整");
                        foreach (var model in targets) {
                            model.Brightness = BrightnessField.DefaultValue;
                            model.Contrast = ContrastField.DefaultValue;
                            model.Saturation = SaturationField.DefaultValue;
                            model.Hue = HueField.DefaultValue;
                        }
                    };
                    return reset;
                });
            })
            .Field(BrightnessField, static model => model.Brightness, static (model, value) => model.Brightness = value)
            .Field(ContrastField, static model => model.Contrast, static (model, value) => model.Contrast = value)
            .Field(SaturationField, static model => model.Saturation, static (model, value) => model.Saturation = value)
            .Field(HueField, static model => model.Hue, static (model, value) => model.Hue = value);
    }
}

internal sealed class ColorAdjustRuntime : FilterLayer, IModifierRuntime<ColorAdjustModifier> {
    ElementContext? _element;
    ColorAdjustModifier? _model;
    IDriverValues? _drivers;
    SKColorFilter? _filter;

    public Decorator Mount(ColorAdjustModifier model, ModifierContext context) {
        _element = context.Element;
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(ColorAdjustModifier model) {
        _model = model;
        Apply();
    }

    void Apply() {
        _filter?.Dispose();
        _filter = null;
        if (_model is { } model) {
            var brightness = _drivers?.Get(ColorAdjustModifier.BrightnessField, model.Brightness) ?? model.Brightness;
            var contrast = _drivers?.Get(ColorAdjustModifier.ContrastField, model.Contrast) ?? model.Contrast;
            var saturation = _drivers?.Get(ColorAdjustModifier.SaturationField, model.Saturation) ?? model.Saturation;
            var hue = _drivers?.Get(ColorAdjustModifier.HueField, model.Hue) ?? model.Hue;
            if (brightness != 0 || contrast != 1 || saturation != 1 || hue != 0) {
                Span<float> matrix = stackalloc float[20];
                BuildColorMatrix((float)brightness, (float)contrast, (float)saturation, (float)hue, matrix);
                _filter = SKColorFilter.CreateColorMatrix(matrix);
            }
        }
        ObserveInput(_filter == null ? null : _element);
        InvalidateVisual();
    }

    public void Unmount() {
        ObserveInput(null);
        _filter?.Dispose();
        _filter = null;
        _drivers = null;
        _model = null;
        _element = null;
    }

    protected override void DrawFiltered(DrawingContext context, IBrush input, Rect bounds) {
        // Keep both layer commands and the brush in the same display list. No Skia
        // lease or UI resource crosses the draw call; nested filters get their own layer.
        context.Custom(new PushColorLayer(bounds, _filter!));
        context.DrawRectangle(input, null, bounds);
        context.Custom(PopColorLayer.Instance);
    }

    static void BuildColorMatrix(float brightness, float contrast, float saturation, float hueDegrees, Span<float> output) {
        // Rec.709 luminance weights
        const float rw = 0.2126f;
        const float gw = 0.7152f;
        const float bw = 0.0722f;

        // 1. Saturation matrix
        float invSat = 1f - saturation;
        float sr = invSat * rw;
        float sg = invSat * gw;
        float sb = invSat * bw;
        ReadOnlySpan<float> satMat = [
            sr + saturation, sg,              sb,              0, 0,
            sr,              sg + saturation, sb,              0, 0,
            sr,              sg,              sb + saturation, 0, 0,
            0,               0,               0,               1, 0
        ];

        // 2. Hue rotation matrix (W3C SVG feColorMatrix hueRotate)
        float rad = hueDegrees * (MathF.PI / 180f);
        float cos = MathF.Cos(rad);
        float sin = MathF.Sin(rad);
        ReadOnlySpan<float> hueMat = [
            rw + cos * (1 - rw) + sin * (-rw),     gw + cos * (-gw) + sin * (-gw),     bw + cos * (-bw) + sin * (1 - bw),   0, 0,
            rw + cos * (-rw) + sin * 0.143f,       gw + cos * (1 - gw) + sin * 0.140f, bw + cos * (-bw) + sin * (-0.283f),  0, 0,
            rw + cos * (-rw) + sin * (-(1 - rw)),  gw + cos * (-gw) + sin * gw,        bw + cos * (1 - bw) + sin * bw,      0, 0,
            0,                                     0,                                  0,                                   1, 0
        ];

        // 3. Contrast + Brightness matrix: out = in * contrast + 0.5 * (1 - contrast) + brightness
        float offset = 0.5f * (1f - contrast) + brightness;
        ReadOnlySpan<float> bcMat = [
            contrast, 0,        0,        0, offset,
            0,        contrast, 0,        0, offset,
            0,        0,        contrast, 0, offset,
            0,        0,        0,        1, 0
        ];

        Span<float> temp = stackalloc float[20];
        Multiply4x5(hueMat, satMat, temp);
        Multiply4x5(bcMat, temp, output);
    }

    static void Multiply4x5(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> dst) {
        for (int row = 0; row < 4; row++) {
            int r = row * 5;
            for (int col = 0; col < 4; col++) {
                dst[r + col] =
                    a[r + 0] * b[0 + col] +
                    a[r + 1] * b[5 + col] +
                    a[r + 2] * b[10 + col] +
                    a[r + 3] * b[15 + col];
            }
            dst[r + 4] =
                a[r + 0] * b[4] +
                a[r + 1] * b[9] +
                a[r + 2] * b[14] +
                a[r + 3] * b[19] +
                a[r + 4];
        }
    }

    sealed class PushColorLayer(Rect bounds, SKColorFilter filter) : ICustomDrawOperation {
        readonly SKPaint _paint = new() { ColorFilter = filter };
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context) {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature skia)
                return;
            using var lease = skia.Lease();
            lease.SkCanvas.SaveLayer(bounds.ToSKRect(), _paint);
        }

        public void Dispose() => _paint.Dispose();
    }

    sealed class PopColorLayer : ICustomDrawOperation {
        internal static readonly PopColorLayer Instance = new();
        public Rect Bounds => default;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => other == this;

        public void Render(ImmediateDrawingContext context) {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature skia)
                return;
            using var lease = skia.Lease();
            lease.SkCanvas.Restore();
        }

        public void Dispose() { }
    }
}
