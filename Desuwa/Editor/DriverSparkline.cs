using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.Editor;

internal sealed class DriverSparkline : Control {
    readonly double[] _samples = new double[48];
    double[]? _vertical;
    int _next, _count;
    Pen? _linePen;
    Pen? _gridPen;
    IBrush? _fillBrush;
    IBrush? _dotBrush;

    public DriverSparkline() {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => {
            _linePen = null;
            _gridPen = null;
            _fillBrush = null;
            _dotBrush = null;
            InvalidateVisual();
        };
    }

    internal void Push(DriverValue value) {
        if (value.Kind == DriverValueKind.Vector2) {
            var point = value.AsVector();
            _samples[_next] = point.X;
            (_vertical ??= new double[_samples.Length])[_next] = point.Y;
        } else {
            _vertical = null;
            _samples[_next] = value.AsNumber();
        }
        _next = (_next + 1) % _samples.Length;
        _count = Math.Min(_count + 1, _samples.Length);
        InvalidateVisual();
    }

    internal void Clear() {
        if (_count == 0 && _vertical == null)
            return;
        _next = _count = 0;
        _vertical = null;
        InvalidateVisual();
    }

    void EnsureResources() {
        if (_linePen != null)
            return;
        var accentBrush = this.TryFindResource("AccentTextFillColorPrimaryBrush", ActualThemeVariant, out var a) && a is IBrush ab
            ? ab : Brushes.DodgerBlue;
        var dividerBrush = this.TryFindResource("DividerStrokeColorDefaultBrush", ActualThemeVariant, out var d) && d is IBrush db
            ? db : new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        var accentColor = accentBrush is ISolidColorBrush solid ? solid.Color : Colors.DodgerBlue;

        _dotBrush = accentBrush;
        _linePen = new Pen(accentBrush, 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        _gridPen = new Pen(dividerBrush, 1, new DashStyle([3, 3], 0));
        _fillBrush = new LinearGradientBrush {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = {
                new GradientStop(Color.FromArgb(52, accentColor.R, accentColor.G, accentColor.B), 0),
                new GradientStop(Color.FromArgb(0, accentColor.R, accentColor.G, accentColor.B), 1)
            }
        };
    }

    void DrawTrajectory(DrawingContext context, double width, double height, double[] vertical) {
        var center = new Point(width / 2, height / 2);
        context.DrawLine(_gridPen!, new Point(center.X, 0), new Point(center.X, height));
        context.DrawLine(_gridPen!, new Point(0, center.Y), new Point(width, center.Y));
        if (_count == 0) return;
        double xMax = 1, yMax = 1;
        for (int i = 0; i < _count; i++) {
            xMax = Math.Max(xMax, Math.Abs(_samples[i]));
            yMax = Math.Max(yMax, Math.Abs(vertical[i]));
        }
        // Equal DIP scale on both axes keeps circles round; positive Y points down like the canvas.
        double scale = Math.Min((center.X - 3) / xMax, (center.Y - 3) / yMax);
        var last = center;
        for (int i = 0; i < _count; i++) {
            int index = (_next + _samples.Length - _count + i) % _samples.Length;
            var point = center + new Vector(_samples[index] * scale, vertical[index] * scale);
            if (i > 0) {
                using var fade = context.PushOpacity((double)i / _count);
                context.DrawLine(_linePen!, last, point);
            }
            last = point;
        }
        context.DrawEllipse(_dotBrush, null, last, 2.5, 2.5);
    }

    public override void Render(DrawingContext context) {
        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= 4 || height <= 4)
            return;

        EnsureResources();
        if (_vertical != null) {
            DrawTrajectory(context, width, height, _vertical);
            return;
        }
        double midY = Math.Round(height / 2) + 0.5;
        context.DrawLine(_gridPen!, new Point(0, midY), new Point(width, midY));

        if (_count < 2)
            return;

        double min = _samples[0], max = min;
        for (int i = 1; i < _count; i++) {
            min = Math.Min(min, _samples[i]);
            max = Math.Max(max, _samples[i]);
        }
        double scale = double.IsInfinity(max - min) ? 0.5 : 1;
        double range = max * scale - min * scale;
        double pad = Math.Min(3, height * 0.14);
        double usableH = Math.Max(1, height - pad * 2);
        double rightPad = 3;
        double step = Math.Max(0.1, (width - rightPad) / (_samples.Length - 1));

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        Point first = default;
        Point last = default;

        using (var lc = lineGeo.Open())
        using (var fc = fillGeo.Open()) {
            for (int i = 0; i < _count; i++) {
                double sample = _samples[(_next + _samples.Length - _count + i) % _samples.Length];
                double y = range > 0 ? (max * scale - sample * scale) / range : 0.5;
                var point = new Point(width - rightPad - (_count - i - 1) * step, pad + y * usableH);
                if (i == 0) {
                    first = point;
                    lc.BeginFigure(point, false);
                    fc.BeginFigure(new Point(point.X, height), true);
                    fc.LineTo(point);
                } else {
                    lc.LineTo(point);
                    fc.LineTo(point);
                }
                last = point;
            }
            fc.LineTo(new Point(last.X, height));
            fc.LineTo(new Point(first.X, height));
            fc.EndFigure(true);
            lc.EndFigure(false);
        }

        context.DrawGeometry(_fillBrush, null, fillGeo);
        context.DrawGeometry(null, _linePen, lineGeo);
        context.DrawEllipse(_dotBrush, null, last, 2.5, 2.5);
    }
}
