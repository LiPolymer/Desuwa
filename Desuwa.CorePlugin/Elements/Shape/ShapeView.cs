using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Shape;

public sealed class ShapeView : Control, IElementView<ShapeElement> {
    const double DefaultSize = 160;

    readonly BrushResolver _fillResolver = new();
    internal BrushResolver FillSlot => _fillResolver;
    readonly BrushResolver _strokeResolver = new();
    internal BrushResolver StrokeSlot => _strokeResolver;

    ShapeElement? _element;
    IBrush? _fillBrush;
    IBrush? _strokeBrush;
    string _cachedPathData = string.Empty;
    Geometry? _cachedCustomGeometry;

    public void Mount(ShapeElement element, ElementContext context) {
        _element = element;
        element.PropertyChanged += OnElementChanged;
        UpdateCustomPathCache(element.PathData);
        if (VisualRoot != null)
            ResolveBrushes(Bounds.Size);
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void Unmount() {
        if (_element is not null)
            _element.PropertyChanged -= OnElementChanged;
        _element = null;
        _fillBrush = _fillResolver.Resolve(null, default);
        _strokeBrush = _strokeResolver.Resolve(null, default);
        _fillResolver.Dispose();
        _strokeResolver.Dispose();
        _cachedPathData = string.Empty;
        _cachedCustomGeometry = null;
    }

    void OnElementChanged(object? sender, PropertyChangedEventArgs e) {
        if (_element is null)
            return;
        if (e.PropertyName == nameof(ShapeElement.PathData))
            UpdateCustomPathCache(_element.PathData);
        if (e.PropertyName is nameof(ShapeElement.Fill) or nameof(ShapeElement.Stroke) && VisualRoot != null)
            ResolveBrushes(Bounds.Size);
        if (e.PropertyName is nameof(ShapeElement.Kind) or nameof(ShapeElement.PathData) or nameof(ShapeElement.PathStretch))
            InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) {
        base.OnAttachedToVisualTree(e);
        if (_element is not null)
            ResolveBrushes(Bounds.Size);
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _fillBrush = _fillResolver.Resolve(null, default);
        _strokeBrush = _strokeResolver.Resolve(null, default);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize) {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : DefaultSize;
        var height = double.IsFinite(availableSize.Height) ? availableSize.Height : DefaultSize;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        var arranged = base.ArrangeOverride(finalSize);
        if (_element is not null && VisualRoot != null)
            ResolveBrushes(arranged);
        return arranged;
    }

    void ResolveBrushes(Size size) {
        if (_element is null)
            return;
        _fillBrush = _fillResolver.Resolve(_element.Fill, size);
        _strokeBrush = _strokeResolver.Resolve(_element.Stroke, size);
    }

    void UpdateCustomPathCache(string? pathData) {
        var text = pathData ?? string.Empty;
        if (string.Equals(_cachedPathData, text, StringComparison.Ordinal))
            return;
        _cachedPathData = text;
        if (string.IsNullOrWhiteSpace(text)) {
            _cachedCustomGeometry = null;
            return;
        }
        try {
            _cachedCustomGeometry = Geometry.Parse(text);
        } catch {
            _cachedCustomGeometry = null;
        }
    }

    public override void Render(DrawingContext context) {
        if (_element is not { } element || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var hasStroke = _strokeBrush is not null && element.StrokeThickness > 0;
        var strokeThickness = hasStroke ? element.StrokeThickness : 0;
        var rect = new Rect(Bounds.Size).Deflate(strokeThickness / 2.0);
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        var pen = BuildPen(_strokeBrush, strokeThickness, element.Dashed, element.DashLength, element.DashGap);
        var fill = _fillBrush;

        switch (element.Kind) {
            case ShapeKind.Rectangle: {
                var maxRadius = Math.Min(rect.Width, rect.Height) / 2.0;
                var radius = Math.Clamp(element.CornerRadius, 0, maxRadius);
                context.DrawRectangle(fill, pen, new RoundedRect(rect, radius));
                break;
            }
            case ShapeKind.Ellipse:
                context.DrawEllipse(fill, pen, rect.Center, rect.Width / 2.0, rect.Height / 2.0);
                break;
            case ShapeKind.Polygon: {
                var geometry = BuildPolygon(rect, Math.Clamp(element.Sides, ShapeElement.MinSides, ShapeElement.MaxSides), fill is not null);
                context.DrawGeometry(fill, pen, geometry);
                break;
            }
            case ShapeKind.Star: {
                var sides = Math.Clamp(element.Sides, ShapeElement.MinSides, ShapeElement.MaxSides);
                var ratio = Math.Clamp(element.InnerRadiusRatio, ShapeElement.MinInnerRadiusRatio, ShapeElement.MaxInnerRadiusRatio);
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
                var rad = element.LineAngle * (Math.PI / 180.0);
                var dx = Math.Cos(rad);
                var dy = Math.Sin(rad);
                var tx = Math.Abs(dx) > 1e-9 ? (rect.Width / 2.0) / Math.Abs(dx) : double.PositiveInfinity;
                var ty = Math.Abs(dy) > 1e-9 ? (rect.Height / 2.0) / Math.Abs(dy) : double.PositiveInfinity;
                var t = Math.Min(tx, ty);
                var center = rect.Center;
                var p1 = new Point(center.X - dx * t, center.Y - dy * t);
                var p2 = new Point(center.X + dx * t, center.Y + dy * t);
                context.DrawLine(linePen, p1, p2);
                break;
            }
            case ShapeKind.Arc: {
                if (Math.Abs(element.SweepAngle) >= 359.999) {
                    context.DrawEllipse(fill, pen, rect.Center, rect.Width / 2.0, rect.Height / 2.0);
                } else {
                    var geometry = BuildArc(rect, element.StartAngle, element.SweepAngle, fill is not null);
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
        var cx = rect.Center.X;
        var cy = rect.Center.Y;
        var rx = rect.Width / 2.0;
        var ry = rect.Height / 2.0;
        var startRad = startDeg * (Math.PI / 180.0);
        var endRad = (startDeg + sweepDeg) * (Math.PI / 180.0);
        var startPt = new Point(cx + rx * Math.Cos(startRad), cy + ry * Math.Sin(startRad));
        var endPt = new Point(cx + rx * Math.Cos(endRad), cy + ry * Math.Sin(endRad));

        ctx.BeginFigure(startPt, isFilled);
        ctx.ArcTo(
            endPt,
            new Size(rx, ry),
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
}
