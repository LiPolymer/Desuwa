using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Desuwa.Framework.Runtime;
using SkiaSharp;

namespace Desuwa.CorePlugin.Elements.Shader;

public sealed class ShaderView : Control, IElementView<ShaderElement> {
    static readonly Size DefaultSize = new(480, 300);

    ShaderElement? _element;
    ElementContext? _context;
    SKRuntimeEffect? _effect;
    double _time;
    Point _pointer = new(0.5, 0.5);
    Point _targetPointer = new(0.5, 0.5);
    bool _ticking;

    public void Mount(ShaderElement element, ElementContext context) {
        _element = element;
        _context = context;
        element.PropertyChanged += OnElementChanged;
        context.PointerChanged += OnPointerChanged;
        Compile();
        UpdateTicking();
    }

    public void Unmount() {
        StopTicking();
        if (_context != null)
            _context.PointerChanged -= OnPointerChanged;
        if (_element != null)
            _element.PropertyChanged -= OnElementChanged;
        _element = null;
        _context = null;
        DisposeEffect();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdateTicking();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        StopTicking();
        base.OnDetachedFromVisualTree(e);
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(ShaderElement.Preset) or nameof(ShaderElement.CustomCode))
            Compile();
        else if (e.PropertyName == nameof(ShaderElement.Speed))
            UpdateTicking();
        InvalidateVisual();
    }

    void OnPointerChanged() {
        _targetPointer = _context?.NormalizedPointer ?? new Point(0.5, 0.5);
        UpdateTicking();
    }

    void Compile() {
        DisposeEffect();
        if (_element is not { } element)
            return;
        var code = ShaderPresets.GetCode(element.Preset, element.CustomCode);
        var effect = SKRuntimeEffect.CreateShader(code, out var error);
        if (effect != null) {
            _effect = effect;
            element.SetCompileError(null);
        } else {
            element.SetCompileError(string.IsNullOrWhiteSpace(error) ? "着色器编译失败。" : error.Trim());
        }
    }

    void DisposeEffect() {
        _effect?.Dispose();
        _effect = null;
    }

    void UpdateTicking() {
        bool pointerMoving = Point.Distance(_pointer, _targetPointer) > 0.002;
        bool shouldTick = VisualRoot != null && _context != null && _element != null &&
            (_element.Speed > 0 || pointerMoving);
        if (shouldTick && !_ticking) {
            _ticking = true;
            _context!.FrameTick += OnFrameTick;
        } else if (!shouldTick && _ticking) {
            StopTicking();
        }
    }

    void StopTicking() {
        if (_ticking && _context != null)
            _context.FrameTick -= OnFrameTick;
        _ticking = false;
    }

    void OnFrameTick(TimeSpan delta) {
        if (_element is not { } element)
            return;
        var dt = delta.TotalSeconds;
        _time += dt * element.Speed;
        var blend = 1 - Math.Pow(1 - 0.18, dt * 60);
        _pointer = new Point(
            _pointer.X + (_targetPointer.X - _pointer.X) * blend,
            _pointer.Y + (_targetPointer.Y - _pointer.Y) * blend);
        if (element.Speed <= 0 && Point.Distance(_pointer, _targetPointer) <= 0.002) {
            _pointer = _targetPointer;
            UpdateTicking();
        }
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? DefaultSize.Width : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? DefaultSize.Height : availableSize.Height);

    public override void Render(DrawingContext context) {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0 || _element is not { } element)
            return;

        if (_effect != null) {
            context.Custom(new ShaderDrawOperation(
                bounds,
                _effect,
                (float)_time,
                new SKPoint((float)_pointer.X, (float)_pointer.Y),
                ToSkColorF(element.PrimaryColor),
                ToSkColorF(element.SecondaryColor),
                ToSkColorF(element.AccentColor),
                (float)element.Scale));
            return;
        }

        // Fallback gradient when shader compilation failed or Skia lease isn't available.
        var fallback = new LinearGradientBrush {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = {
                new GradientStop(element.PrimaryColor, 0),
                new GradientStop(element.SecondaryColor, 0.55),
                new GradientStop(element.AccentColor, 1)
            }
        };
        context.DrawRectangle(fallback, null, bounds);
    }

    static SKColorF ToSkColorF(Color color) =>
        new(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);

    sealed class ShaderDrawOperation(
        Rect bounds,
        SKRuntimeEffect effect,
        float time,
        SKPoint pointer,
        SKColorF primary,
        SKColorF secondary,
        SKColorF accent,
        float scale) : ICustomDrawOperation {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context) {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature leaseFeature)
                return;
            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var w = (float)bounds.Width;
            var h = (float)bounds.Height;
            if (w <= 0 || h <= 0)
                return;

            var uniforms = new SKRuntimeEffectUniforms(effect);
            var declared = effect.Uniforms;
            if (Contains(declared, "uTime")) uniforms["uTime"] = time;
            if (Contains(declared, "uResolution")) uniforms["uResolution"] = new SKSize(w, h);
            if (Contains(declared, "uPointer")) uniforms["uPointer"] = pointer;
            if (Contains(declared, "uPrimary")) uniforms["uPrimary"] = primary;
            if (Contains(declared, "uSecondary")) uniforms["uSecondary"] = secondary;
            if (Contains(declared, "uAccent")) uniforms["uAccent"] = accent;
            if (Contains(declared, "uScale")) uniforms["uScale"] = scale;

            using var shader = effect.ToShader(uniforms);
            using var paint = new SKPaint { Shader = shader, IsAntialias = false };
            canvas.DrawRect(0, 0, w, h, paint);
        }

        static bool Contains(IReadOnlyList<string> list, string name) {
            for (int i = 0; i < list.Count; i++) {
                if (list[i] == name)
                    return true;
            }
            return false;
        }
    }
}
