using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Shape;

public sealed class ShapeView : Control, IElementView<ShapeElement> {
    const double DefaultSize = 160;

    readonly BrushResolver _fillResolver = new();
    internal BrushResolver FillSlot => _fillResolver;
    readonly BrushResolver _strokeResolver = new();
    internal BrushResolver StrokeSlot => _strokeResolver;

    ShapeElement? _element;
    IDriverValues? _drivers;
    BrushBinding? _fill, _stroke;
    IBrush? _fillBrush;
    IBrush? _strokeBrush;
    TopLevel? _window;
    ExperimentalAcrylicBorder? _acrylic;
    StrokeOverlay? _strokeOverlay;
    string _cachedPathData = string.Empty;
    Geometry? _cachedCustomGeometry;

    public void Mount(ShapeElement element, ElementContext context) {
        _element = element;
        _fillResolver.Mount(element.FillModel, context, this);
        _strokeResolver.Mount(element.StrokeModel, context, this);
        _strokeResolver.ImageChanged += InvalidateDisplay;
        _fill = new(element.FillModel, context, OnPaintChanged);
        _stroke = new(element.StrokeModel, context, OnPaintChanged);
        _drivers = context.BindDrivers(OnDriversUpdated);
        element.PropertyChanged += OnElementChanged;
        UpdateCustomPathCache(element.PathData);
        if (VisualRoot != null) {
            ResolveBrushes(Bounds.Size);
            UpdateAcrylicClip(Bounds.Size);
        }
        InvalidateMeasure();
        InvalidateDisplay();
    }

    public void Unmount() {
        if (_element is not null)
            _element.PropertyChanged -= OnElementChanged;
        _element = null;
        _drivers = null;
        _fill?.Dispose();
        _stroke?.Dispose();
        _fill = _stroke = null;
        Preview = null;
        _fillBrush = _fillResolver.Resolve(null, default);
        _strokeBrush = _strokeResolver.Resolve(null, default);
        ClearAcrylic();
        _fillResolver.Dispose();
        _strokeResolver.ImageChanged -= InvalidateDisplay;
        _strokeResolver.Dispose();
        _cachedPathData = string.Empty;
        _cachedCustomGeometry = null;
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null)
            return;
        if (e.PropertyName == nameof(ShapeElement.PathData))
            UpdateCustomPathCache(_element.PathData);
        if (e.PropertyName == nameof(ShapeElement.Kind) && VisualRoot != null)
            ResolveBrushes(Bounds.Size);
        if (e.PropertyName is nameof(ShapeElement.Kind) or nameof(ShapeElement.PathData) or nameof(ShapeElement.PathStretch))
            InvalidateMeasure();
        UpdateAcrylicClip(Bounds.Size);
        InvalidateDisplay();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (_element is not null)
            ResolveBrushes(Bounds.Size);
        UpdateAcrylicClip(Bounds.Size);
        InvalidateDisplay();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _fillBrush = _fillResolver.Resolve(null, default);
        _strokeBrush = _strokeResolver.Resolve(null, default);
        ClearAcrylic();
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize) {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : DefaultSize;
        var height = double.IsFinite(availableSize.Height) ? availableSize.Height : DefaultSize;
        var size = new Size(width, height);
        _acrylic?.Measure(size);
        _strokeOverlay?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        _acrylic?.Arrange(new Rect(arranged));
        _strokeOverlay?.Arrange(new Rect(arranged));
        if (_element is not null && VisualRoot != null)
            ResolveBrushes(arranged);
        UpdateAcrylicClip(arranged);
        return arranged;
    }

    void ResolveBrushes(Size size) {
        if (_element is null)
            return;
        _strokeBrush = _strokeResolver.Resolve(_stroke?.Value, size);
        bool wantsAcrylic = _fill?.Value is AcrylicSpec && _element.Kind != ShapeKind.Line;
        var window = wantsAcrylic ? TopLevel.GetTopLevel(this) : null;
        if (_window != window) {
            if (_window != null)
                _window.PropertyChanged -= OnWindowChanged;
            _window = window;
            if (_window != null)
                _window.PropertyChanged += OnWindowChanged;
        }

        if (_fill?.Value is AcrylicSpec spec && wantsAcrylic && window != null &&
            window.ActualTransparencyLevel != WindowTransparencyLevel.None) {
            _fillBrush = _fillResolver.Resolve(null, default);
            if (_acrylic == null) {
                _acrylic = BrushSurface.CreateAcrylicLayer();
                _strokeOverlay = new StrokeOverlay(this) { IsHitTestVisible = false };
                VisualChildren.Insert(0, _acrylic);
                VisualChildren.Add(_strokeOverlay);
                InvalidateMeasure();
                InvalidateArrange();
            }
            BrushSurface.ApplyAcrylic(_acrylic, spec);
            _strokeOverlay!.Stroke = _strokeBrush;
        } else {
            RemoveAcrylicVisuals();
            _fillBrush = _fillResolver.Resolve(_fill?.Value, size);
        }
    }

    void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (e.Property == TopLevel.ActualTransparencyLevelProperty && _element is not null && VisualRoot != null) {
            ResolveBrushes(Bounds.Size);
            UpdateAcrylicClip(Bounds.Size);
            InvalidateDisplay();
        }
    }

    void ClearAcrylic() {
        if (_window != null) {
            _window.PropertyChanged -= OnWindowChanged;
            _window = null;
        }
        RemoveAcrylicVisuals();
    }

    void RemoveAcrylicVisuals() {
        if (_acrylic != null) {
            VisualChildren.Remove(_acrylic);
            _acrylic = null;
        }
        if (_strokeOverlay != null) {
            _strokeOverlay.Stroke = null;
            VisualChildren.Remove(_strokeOverlay);
            _strokeOverlay = null;
        }
    }

    void InvalidateDisplay() {
        InvalidateVisual();
        _strokeOverlay?.InvalidateVisual();
    }

    void UpdateAcrylicClip(Size size) {
        if (_acrylic == null)
            return;
        if (_element is not { } element || size.Width <= 0 || size.Height <= 0) {
            _acrylic.IsVisible = false;
            return;
        }
        var clip = BuildFillGeometry(element, Preview ?? ShapePose.From(element), new Rect(size).Deflate(StrokeWidth / 2));
        _acrylic.Clip = clip;
        _acrylic.IsVisible = clip != null;
    }

    void UpdateCustomPathCache(string? pathData) {
        var text = pathData ?? string.Empty;
        if (string.Equals(_cachedPathData, text, StringComparison.Ordinal))
            return;
        _cachedPathData = text;
        TryParsePath(text, out _cachedCustomGeometry);
    }

    internal static bool TryParsePath(string text, out Geometry? geometry) {
        geometry = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        try {
            var path = Geometry.Parse(text);
            var bounds = path.Bounds;
            if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
                !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
                (bounds.Width <= 0 && bounds.Height <= 0))
                return false;
            geometry = path;
            return true;
        } catch (Exception e) when (e is InvalidDataException or FormatException or ArgumentException
            or InvalidOperationException or IndexOutOfRangeException or OverflowException) {
            return false;
        }
    }

    internal ShapePose? Preview {
        get;
        set {
            if (field == value)
                return;
            field = value;
            UpdateAcrylicClip(Bounds.Size);
            InvalidateDisplay();
        }
    }

    void OnDriversUpdated(IDriverValues values) {
        _drivers = values;
        if (_element is null)
            return;
        UpdateAcrylicClip(Bounds.Size);
        InvalidateDisplay();
    }

    double EffectiveCornerRadius(double baseRadius) =>
        Preview is not null ? baseRadius : _drivers?.Get(ShapeElement.CornerRadiusField) ?? baseRadius;

    double EffectiveStrokeThickness(double baseThickness) =>
        _drivers?.Get(ShapeElement.StrokeThicknessField) ?? baseThickness;

    void OnPaintChanged() {
        if (VisualRoot == null) return;
        ResolveBrushes(Bounds.Size);
        UpdateAcrylicClip(Bounds.Size);
        InvalidateDisplay();
    }

    double StrokeWidth => _strokeBrush != null && _element is { } shape
        ? Math.Max(0, EffectiveStrokeThickness(shape.StrokeThickness))
        : 0;
    internal Rect DrawingRect => new Rect(Bounds.Size).Deflate(StrokeWidth / 2);

    public override void Render(DrawingContext context) {
        if (_acrylic == null)
            RenderShape(context, drawFill: true, drawStroke: true);
    }

    void RenderShape(DrawingContext context, bool drawFill, bool drawStroke) {
        if (_element is not { } element || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var pose = Preview ?? ShapePose.From(element);
        var rect = DrawingRect;
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        var pen = drawStroke ? BuildPen(_strokeBrush, StrokeWidth, element.Dashed, element.DashLength, element.DashGap) : null;
        var fill = drawFill ? _fillBrush : null;
        if (fill is null && pen is null)
            return;

        switch (pose.Kind) {
            case ShapeKind.Rectangle: {
                var maxRadius = Math.Min(rect.Width, rect.Height) / 2.0;
                var radius = Math.Clamp(EffectiveCornerRadius(pose.CornerRadius), 0, maxRadius);
                context.DrawRectangle(fill, pen, new RoundedRect(rect, radius));
                break;
            }
            case ShapeKind.Ellipse:
                context.DrawEllipse(fill, pen, rect.Center, rect.Width / 2.0, rect.Height / 2.0);
                break;
            case ShapeKind.Polygon: {
                var geometry = BuildPolygon(rect, pose.Sides, fill is not null);
                context.DrawGeometry(fill, pen, geometry);
                break;
            }
            case ShapeKind.Star: {
                var sides = pose.Sides;
                var ratio = Math.Clamp(pose.InnerRadiusRatio, ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio);
                var geometry = BuildStar(rect, sides, ratio, fill is not null);
                context.DrawGeometry(fill, pen, geometry);
                break;
            }
            case ShapeKind.Line: {
                var linePen = pen ?? (fill is not null
                    ? BuildPen(fill, 2, element.Dashed, element.DashLength, element.DashGap)
                    : null);
                if (linePen is null)
                    break;
                var ray = pose.LineRay(rect);
                context.DrawLine(linePen, rect.Center - ray, rect.Center + ray);
                break;
            }
            case ShapeKind.Arc: {
                if (Math.Abs(pose.SweepAngle) >= 359.999) {
                    context.DrawEllipse(fill, pen, rect.Center, rect.Width / 2.0, rect.Height / 2.0);
                } else {
                    var geometry = BuildArc(rect, pose.StartAngle, pose.SweepAngle, fill is not null);
                    context.DrawGeometry(fill, pen, geometry);
                }
                break;
            }
            case ShapeKind.CustomPath: {
                if (_cachedCustomGeometry is null)
                    break;
                var src = _cachedCustomGeometry.Bounds;
                if (src.Width <= 0 && src.Height <= 0)
                    break;
                var matrix = ComputeStretchMatrix(src, rect, element.PathStretch);
                var cloned = _cachedCustomGeometry.Clone();
                cloned.Transform = new MatrixTransform(matrix);
                if (element.PathStretch == Stretch.UniformToFill) {
                    using (context.PushClip(new Rect(Bounds.Size)))
                        context.DrawGeometry(fill, pen, cloned);
                } else {
                    context.DrawGeometry(fill, pen, cloned);
                }
                break;
            }
        }
    }

    static IPen? BuildPen(IBrush? brush, double thickness, bool dashed, double dashLength, double dashGap) {
        if (brush is null || thickness <= 0)
            return null;
        DashStyle? dashStyle = dashed
            ? new DashStyle([Math.Max(0.5, dashLength) / thickness, Math.Max(0, dashGap) / thickness], 0)
            : null;
        return new Pen(brush, thickness, dashStyle, PenLineCap.Round, PenLineJoin.Round);
    }

    static StreamGeometry BuildPolygon(Rect rect, int sides, bool isFilled) {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        var cx = rect.Center.X;
        var cy = rect.Center.Y;
        var rx = rect.Width / 2.0;
        var ry = rect.Height / 2.0;
        var step = 2.0 * Math.PI / sides;
        var start = -Math.PI / 2.0;

        for (int i = 0; i < sides; i++) {
            var angle = start + i * step;
            var pt = new Point(cx + rx * Math.Cos(angle), cy + ry * Math.Sin(angle));
            if (i == 0)
                ctx.BeginFigure(pt, isFilled);
            else
                ctx.LineTo(pt);
        }
        ctx.EndFigure(true);
        return geometry;
    }

    static StreamGeometry BuildStar(Rect rect, int points, double innerRatio, bool isFilled) {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        var cx = rect.Center.X;
        var cy = rect.Center.Y;
        var rx = rect.Width / 2.0;
        var ry = rect.Height / 2.0;
        var total = points * 2;
        var step = Math.PI / points;
        var start = -Math.PI / 2.0;

        for (int i = 0; i < total; i++) {
            var angle = start + i * step;
            var scale = (i & 1) == 0 ? 1.0 : innerRatio;
            var pt = new Point(cx + rx * scale * Math.Cos(angle), cy + ry * scale * Math.Sin(angle));
            if (i == 0)
                ctx.BeginFigure(pt, isFilled);
            else
                ctx.LineTo(pt);
        }
        ctx.EndFigure(true);
        return geometry;
    }

    static StreamGeometry BuildArc(Rect rect, double startDeg, double sweepDeg, bool isFilled) {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        var startPt = ShapePose.EllipsePoint(rect, startDeg);
        var endPt = ShapePose.EllipsePoint(rect, startDeg + sweepDeg);

        ctx.BeginFigure(startPt, isFilled);
        ctx.ArcTo(
            endPt,
            new Size(rect.Width / 2, rect.Height / 2),
            0,
            Math.Abs(sweepDeg) > 180,
            sweepDeg >= 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
        ctx.EndFigure(false);
        return geometry;
    }

    static Matrix ComputeStretchMatrix(Rect src, Rect dst, Stretch stretch) {
        var sx = src.Width > 0 ? dst.Width / src.Width : 1.0;
        var sy = src.Height > 0 ? dst.Height / src.Height : 1.0;

        switch (stretch) {
            case Stretch.None:
                sx = 1.0;
                sy = 1.0;
                break;
            case Stretch.Fill:
                break;
            case Stretch.Uniform: {
                var s = Math.Min(sx, sy);
                sx = s;
                sy = s;
                break;
            }
            case Stretch.UniformToFill: {
                var s = Math.Max(sx, sy);
                sx = s;
                sy = s;
                break;
            }
        }

        var scaledW = src.Width * sx;
        var scaledH = src.Height * sy;
        var tx = dst.X + (dst.Width - scaledW) / 2.0 - src.X * sx;
        var ty = dst.Y + (dst.Height - scaledH) / 2.0 - src.Y * sy;
        return new Matrix(sx, 0, 0, sy, tx, ty);
    }

    Geometry? BuildFillGeometry(ShapeElement element, ShapePose pose, Rect rect) {
        if (rect.Width <= 0 || rect.Height <= 0)
            return null;
        switch (pose.Kind) {
            case ShapeKind.Rectangle: {
                var radius = Math.Clamp(EffectiveCornerRadius(pose.CornerRadius), 0, Math.Min(rect.Width, rect.Height) / 2.0);
                return new RectangleGeometry(rect, radius, radius);
            }
            case ShapeKind.Ellipse:
                return new EllipseGeometry(rect);
            case ShapeKind.Polygon:
                return BuildPolygon(rect, pose.Sides, isFilled: true);
            case ShapeKind.Star:
                return BuildStar(rect, pose.Sides,
                    Math.Clamp(pose.InnerRadiusRatio, ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio),
                    isFilled: true);
            case ShapeKind.Arc:
                return Math.Abs(pose.SweepAngle) >= 359.999
                    ? new EllipseGeometry(rect)
                    : BuildArc(rect, pose.StartAngle, pose.SweepAngle, isFilled: true);
            case ShapeKind.CustomPath: {
                if (_cachedCustomGeometry is null)
                    return null;
                var src = _cachedCustomGeometry.Bounds;
                if (src.Width <= 0 && src.Height <= 0)
                    return null;
                var cloned = _cachedCustomGeometry.Clone();
                cloned.Transform = new MatrixTransform(ComputeStretchMatrix(src, rect, element.PathStretch));
                return cloned;
            }
            default:
                return null;
        }
    }

    sealed class StrokeOverlay(ShapeView owner) : Control {
        internal static readonly StyledProperty<IBrush?> StrokeProperty =
            AvaloniaProperty.Register<StrokeOverlay, IBrush?>(nameof(Stroke));

        static StrokeOverlay() => AffectsRender<StrokeOverlay>(StrokeProperty);

        internal IBrush? Stroke {
            get => GetValue(StrokeProperty);
            set => SetValue(StrokeProperty, value);
        }

        public override void Render(DrawingContext context) => owner.RenderShape(context, drawFill: false, drawStroke: true);
    }
}
