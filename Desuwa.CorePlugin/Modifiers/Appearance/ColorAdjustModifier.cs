using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using FluentAvalonia.UI.Controls;
using SkiaSharp;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class ColorAdjustModifier : Modifier {
    [ObservableProperty] public partial double Brightness { get; set; }
    [ObservableProperty] public partial double Contrast { get; set; } = 1;
    [ObservableProperty] public partial double Saturation { get; set; } = 1;
    [ObservableProperty] public partial double Hue { get; set; }

    internal bool IsNeutral =>
        Brightness == 0 && Contrast == 1 && Saturation == 1 && Hue == 0;

    internal static void Register(PluginBuilder builder) {
        builder.Modifier<ColorAdjustModifier>("color-adjust")
            .Catalog("色彩调整", "外观", static () => new FASymbolIcon { Symbol = FluentGlyphs.Color, FontSize = 16 })
            .Runtime<ColorAdjustRuntime>()
            .Inspector<ColorAdjustInspector>("色彩调整")
            .State(write: static (model, data) => {
                data["brightness"] = Validate(model.Brightness, "brightness", -1, 1);
                data["contrast"] = Validate(model.Contrast, "contrast", 0, 2);
                data["saturation"] = Validate(model.Saturation, "saturation", 0, 2);
                data["hue"] = Validate(model.Hue, "hue", -180, 180);
            }, read: static (model, data) => {
                var brightness = Validate(CorePlugin.Required<double>(data, "brightness"), "brightness", -1, 1);
                var contrast = Validate(CorePlugin.Required<double>(data, "contrast"), "contrast", 0, 2);
                var saturation = Validate(CorePlugin.Required<double>(data, "saturation"), "saturation", 0, 2);
                var hue = Validate(CorePlugin.Required<double>(data, "hue"), "hue", -180, 180);
                model.Brightness = brightness;
                model.Contrast = contrast;
                model.Saturation = saturation;
                model.Hue = hue;
            });
    }

    static double Validate(double value, string field, double min, double max) =>
        value >= min && value <= max ? value : throw new JsonException($"Expected '{field}' between {min} and {max}.");
}

internal sealed class ColorAdjustRuntime : FilterLayer, IModifierRuntime<ColorAdjustModifier> {
    ElementContext? _element;
    SKColorFilter? _filter;

    public Decorator Mount(ColorAdjustModifier model, ModifierContext context) {
        _element = context.Element;
        return this;
    }

    public void Update(ColorAdjustModifier model) {
        _filter?.Dispose();
        _filter = null;
        if (!model.IsNeutral) {
            Span<float> matrix = stackalloc float[20];
            BuildColorMatrix((float)model.Brightness, (float)model.Contrast, (float)model.Saturation, (float)model.Hue, matrix);
            _filter = SKColorFilter.CreateColorMatrix(matrix);
        }
        ObserveInput(_filter == null ? null : _element);
        InvalidateVisual();
    }

    public void Unmount() {
        ObserveInput(null);
        _filter?.Dispose();
        _filter = null;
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

internal sealed class ColorAdjustInspector : AppearanceInspector<ColorAdjustModifier> {
    readonly Slider _brightnessSlider, _contrastSlider, _saturationSlider, _hueSlider;
    readonly FANumberBox _brightnessNumber, _contrastNumber, _saturationNumber, _hueNumber;

    public ColorAdjustInspector() {
        (_brightnessNumber, _brightnessSlider) = MakeControl(
            "亮度", -100, 100,
            static (m, v) => m.Brightness = v / 100);
        (_contrastNumber, _contrastSlider) = MakeControl(
            "对比度（%）", 0, 200,
            static (m, v) => m.Contrast = v / 100);
        (_saturationNumber, _saturationSlider) = MakeControl(
            "饱和度（%）", 0, 200,
            static (m, v) => m.Saturation = v / 100);
        (_hueNumber, _hueSlider) = MakeControl(
            "色相（°）", -180, 180,
            static (m, v) => m.Hue = v);

        var reset = new Button {
            Content = "重置",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetName(reset, "重置色彩调整");
        reset.Click += (_, _) => {
            if (Editing is not { } target)
                return;
            target.Brightness = 0;
            target.Contrast = 1;
            target.Saturation = 1;
            target.Hue = 0;
        };

        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _brightnessNumber, _brightnessSlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _contrastNumber, _contrastSlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _saturationNumber, _saturationSlider } },
                new UniformGrid { Columns = 2, ColumnSpacing = 10, Children = { _hueNumber, _hueSlider } },
                reset
            }
        };
    }

    (FANumberBox Box, Slider Slider) MakeControl(string label, double min, double max, Action<ColorAdjustModifier, double> commit) {
        var slider = new Slider {
            Minimum = min, Maximum = max, TickFrequency = 1, IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) => {
            if (Editing is { } target)
                commit(target, e.NewValue);
        };
        var box = Number(label, commit, max, min);
        return (box, slider);
    }

    protected override void ShowValues(ColorAdjustModifier target) {
        _brightnessSlider.Value = _brightnessNumber.Value = Math.Round(target.Brightness * 100, 4);
        _contrastSlider.Value = _contrastNumber.Value = Math.Round(target.Contrast * 100, 4);
        _saturationSlider.Value = _saturationNumber.Value = Math.Round(target.Saturation * 100, 4);
        _hueSlider.Value = _hueNumber.Value = Math.Round(target.Hue, 4);
    }
}
