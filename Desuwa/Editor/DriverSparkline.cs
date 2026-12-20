using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desuwa.Editor;

internal sealed class DriverSparkline : Control {
    readonly double[] _samples = new double[48];
    int _next, _count;
    Pen? _pen;

    public DriverSparkline() {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => {
            _pen = null;
            InvalidateVisual();
        };
    }

    internal void Push(double value) {
        if (!double.IsFinite(value)) {
            Clear();
            return;
        }
        _samples[_next] = value;
        _next = (_next + 1) % _samples.Length;
        _count = Math.Min(_count + 1, _samples.Length);
        InvalidateVisual();
    }

    internal void Clear() {
        if (_count == 0) return;
        _next = _count = 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context) {
        if (_count < 2 || Bounds.Height <= 2) return;
        _pen ??= new Pen(this.TryFindResource("AccentTextFillColorPrimaryBrush", out var brush) && brush is IBrush accent
            ? accent : Brushes.DodgerBlue, 1.5);
        double min = _samples[0], max = min;
        for (int i = 1; i < _count; i++) {
            min = Math.Min(min, _samples[i]);
            max = Math.Max(max, _samples[i]);
        }
        double scale = double.IsInfinity(max - min) ? .5 : 1;
        double range = max * scale - min * scale;
        double step = Bounds.Width / (_samples.Length - 1);
        Point previous = default;
        for (int i = 0; i < _count; i++) {
            double sample = _samples[(_next + _samples.Length - _count + i) % _samples.Length];
            double y = range > 0 ? (max * scale - sample * scale) / range : 0.5;
            var point = new Point(Bounds.Width - (_count - i - 1) * step, 1 + y * (Bounds.Height - 2));
            if (i > 0) context.DrawLine(_pen, previous, point);
            previous = point;
        }
    }
}
