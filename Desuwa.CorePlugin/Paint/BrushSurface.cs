using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Desuwa.Graphics;
using SkiaSharp;

namespace Desuwa.CorePlugin.Paint;

/// <summary>Paints behind the decorated child without clipping it or changing its opacity.</summary>
public class BrushSurface : Decorator {
    readonly BrushResolver _resolver = new();
    internal BrushResolver Resolver => _resolver;

    public BrushSurface() => _resolver.ImageChanged += () => {
        InvalidateVisual();
        UpdateImageStatus();
    };
    IBrush? _fill;
    TopLevel? _window;
    ExperimentalAcrylicBorder? _acrylic;

    public IServiceProvider? Services {
        get => _resolver.Services;
        set {
            if (ReferenceEquals(_resolver.Services, value))
                return;
            _resolver.Services = value;
            if (VisualRoot != null && Value is ImageSpec)
                UpdatePaint(Value);
        }
    }

    public BrushSpec? Value {
        get;
        set {
            if (field == value)
                return;
            field = value;
            if (VisualRoot != null)
                UpdatePaint(value);
        }
    }

    public CornerRadius CornerRadius {
        get;
        set {
            if (field == value)
                return;
            field = value;
            if (_acrylic != null)
                _acrylic.CornerRadius = value;
            InvalidateVisual();
        }
    }

    internal void Preview(BrushSpec? value) {
        _resolver.Preview(value);
        InvalidateVisual();
    }

    public bool ImageFailed { get; private set; }
    public event Action? ImageFailedChanged;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        UpdatePaint(Value);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        UpdatePaint(null);
        base.OnDetachedFromVisualTree(e);
    }

    void UpdatePaint(BrushSpec? value) {
        var window = value is AcrylicSpec ? TopLevel.GetTopLevel(this) : null;
        if (_window != window) {
            if (_window != null)
                _window.PropertyChanged -= OnWindowChanged;
            _window = window;
            if (_window != null)
                _window.PropertyChanged += OnWindowChanged;
        }

        if (value is AcrylicSpec spec && window != null && window.ActualTransparencyLevel != WindowTransparencyLevel.None) {
            _fill = _resolver.Resolve(null, default);
            UpdateAcrylic(spec);
        } else {
            if (_acrylic != null) {
                VisualChildren.Remove(_acrylic);
                _acrylic = null;
            }
            _fill = _resolver.Resolve(value, Bounds.Size);
        }
        InvalidateVisual();
        UpdateImageStatus();
    }

    void UpdateImageStatus() {
        if (ImageFailed != _resolver.ImageFailed) {
            ImageFailed = _resolver.ImageFailed;
            ImageFailedChanged?.Invoke();
        }
    }

    void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == TopLevel.ActualTransparencyLevelProperty)
            UpdatePaint(Value);
    }

    void UpdateAcrylic(AcrylicSpec spec) {
        if (_acrylic == null) {
            // This is a visual underlay, not Decorator.Child. Blur only what's already been
            // painted inside the app, never punch through the window to the desktop.
            _acrylic = CreateAcrylicLayer(CornerRadius);
            VisualChildren.Insert(0, _acrylic);
            InvalidateMeasure();
        }
        ApplyAcrylic(_acrylic, spec);
    }

    internal static ExperimentalAcrylicBorder CreateAcrylicLayer(CornerRadius cornerRadius = default) => new AcrylicLayer {
        IsHitTestVisible = false, ZIndex = int.MinValue, ClipToBounds = true,
        CornerRadius = cornerRadius, BackdropEffect = new BlurEffect { Radius = 12 }
    };

    // Avalonia's ExperimentalAcrylicBorder syncs its material and BackdropEffect directly to
    // the compositor without overriding Render(DrawingContext), so RenderTargetBitmap.Render
    // (ImmediateRenderer) skips it completely. Replicate backdrop blur + material passes only
    // during GpuFrame.RenderSnapshot while leaving live compositor rendering untouched.
    sealed class AcrylicLayer : ExperimentalAcrylicBorder {
        public override void Render(DrawingContext context) {
            if (!GpuFrame.IsCapturing || Bounds.Width <= 0 || Bounds.Height <= 0 || Material is not { } material)
                return;
            var immutable = (ImmutableExperimentalAcrylicMaterial)material.ToImmutable();
            float sigma = BackdropEffect is BlurEffect { Radius: > 0 } blur ? (float)(blur.Radius / 3.0) : 0f;
            context.Custom(new AcrylicSnapshotOperation(new Rect(Bounds.Size), CornerRadius, immutable, sigma));
        }
    }

    sealed class AcrylicSnapshotOperation(
        Rect bounds,
        CornerRadius radius,
        ImmutableExperimentalAcrylicMaterial material,
        float sigma) : ICustomDrawOperation {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context) {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature skia)
                return;
            using var lease = skia.Lease();
            var canvas = lease.SkCanvas;
            var rect = bounds.ToSKRect();
            float maxRadius = MathF.Min(rect.Width, rect.Height) * 0.5f;
            float Clamp(double r) => Math.Clamp((float)r, 0f, maxRadius);
            using var rrect = new SKRoundRect();
            rrect.SetRectRadii(rect, [
                new SKPoint(Clamp(radius.TopLeft), Clamp(radius.TopLeft)),
                new SKPoint(Clamp(radius.TopRight), Clamp(radius.TopRight)),
                new SKPoint(Clamp(radius.BottomRight), Clamp(radius.BottomRight)),
                new SKPoint(Clamp(radius.BottomLeft), Clamp(radius.BottomLeft))
            ]);

            canvas.Save();
            canvas.ClipRoundRect(rrect, SKClipOperation.Intersect, antialias: true);
            using var blur = sigma > 0 ? SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) : null;
            if (blur != null)
                canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = rect, Backdrop = blur });

            var mc = material.MaterialColor;
            if (mc.A > 0) {
                using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(mc.R, mc.G, mc.B, mc.A) };
                canvas.DrawRoundRect(rrect, paint);
            }
            var tc = material.TintColor;
            if (tc.A > 0) {
                using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(tc.R, tc.G, tc.B, tc.A) };
                canvas.DrawRoundRect(rrect, paint);
            }

            if (blur != null)
                canvas.Restore();
            canvas.Restore();
        }

        public void Dispose() { }
    }

    internal static void ApplyAcrylic(ExperimentalAcrylicBorder border, AcrylicSpec spec) {
        var material = border.Material ??= new ExperimentalAcrylicMaterial { BackgroundSource = AcrylicBackgroundSource.None };
        material.PlatformTransparencyCompensationLevel = 0;
        material.TintColor = Color.FromRgb(spec.Tint.R, spec.Tint.G, spec.Tint.B);
        material.TintOpacity = spec.TintOpacity * spec.Tint.A / 255;
        material.MaterialOpacity = spec.MaterialOpacity;
        material.FallbackColor = spec.Fallback;

        // Skia applies visual opacity to the backdrop, but its native acrylic shader
        // draws the material separately. Mask that pass on the underlay alone.
        border.Opacity = spec.Opacity;
        if (spec.Opacity == 1)
            border.OpacityMask = null;
        else if (border.OpacityMask is SolidColorBrush mask)
            mask.Opacity = spec.Opacity;
        else
            border.OpacityMask = new SolidColorBrush(Colors.White, spec.Opacity);
    }

    protected override Size MeasureOverride(Size availableSize) {
        _acrylic?.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        _acrylic?.Arrange(new Rect(finalSize));
        if (_fill is ImageBrush)
            _fill = _resolver.Resolve(Value, finalSize);
        return base.ArrangeOverride(finalSize);
    }

    public override void Render(DrawingContext context) {
        if (_fill == null || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        var bounds = new RoundedRect(new Rect(Bounds.Size), CornerRadius);
        if (_fill is ImageBrush { Source: Bitmap bitmap } image) {
            // Avoid rasterizing a viewport-sized tile on each drag frame.
            using var clip = context.PushClip(bounds);
            using var opacity = context.PushOpacity(image.Opacity);
            context.DrawImage(bitmap, image.DestinationRect.ToPixels(Bounds.Size));
        } else {
            context.DrawRectangle(_fill, null, bounds);
        }
    }
}
