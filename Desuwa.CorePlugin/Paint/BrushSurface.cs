using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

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

    internal static ExperimentalAcrylicBorder CreateAcrylicLayer(CornerRadius cornerRadius = default) => new() {
        IsHitTestVisible = false, ZIndex = int.MinValue, ClipToBounds = true,
        CornerRadius = cornerRadius, BackdropEffect = new BlurEffect { Radius = 12 }
    };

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
