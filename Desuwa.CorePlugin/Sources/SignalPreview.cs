using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;

namespace Desuwa.CorePlugin.Sources;

internal static class SignalPreview {
    internal static void Wave(DrawingContext drawing, Rect bounds, IPen pen, ValueDriver operation,
        ReadOnlySpan<DriverValue> samples) {
        var step = bounds.Width / 31;
        var previous = default(Point);
        for (int i = 0; i < samples.Length; i++) {
            var next = new Point(bounds.Right - step * (samples.Length - 1 - i),
                bounds.Center.Y - samples[i].AsNumber() * (bounds.Height / 2 - 1));
            if (i > 0) drawing.DrawLine(pen, previous, next);
            previous = next;
        }
    }

    internal static void Envelope(DrawingContext drawing, Rect bounds, IPen pen, ValueDriver operation,
        ReadOnlySpan<DriverValue> samples) {
        double bottom = bounds.Bottom - 2;
        double height = bounds.Height - 4;
        double right = bounds.Right - 2;
        double step = (bounds.Width - 4) / 31;
        using (drawing.PushOpacity(.36)) {
            for (int i = 0; i < samples.Length; i++) {
                double x = right - i * step;
                double level = samples[^(i + 1)].AsNumber();
                drawing.DrawLine(pen, new Point(x, bottom), new Point(x, bottom - level * height));
            }
        }
        double y = bottom - samples[^1].AsNumber() * height;
        drawing.DrawLine(pen, new Point(bounds.Left, y), new Point(right, y));
        drawing.DrawEllipse(pen.Brush, null, new Point(right, y), 2, 2);
    }

    internal static void Bipolar(DrawingContext drawing, Rect bounds, IPen pen, ValueDriver operation,
        ReadOnlySpan<DriverValue> samples) {
        // Keep normalized signals at a fixed scale; larger units share a rolling peak.
        double peak = 1;
        foreach (var sample in samples) peak = Math.Max(peak, Math.Abs(sample.AsNumber()));
        var center = bounds.Center;
        var extent = samples[^1].AsNumber() / peak * bounds.Width * .5;
        using (drawing.PushOpacity(.18))
            drawing.FillRectangle(pen.Brush!, new Rect(bounds.Left, center.Y - 2, bounds.Width, 4), 2);
        drawing.FillRectangle(pen.Brush!, new Rect(center.X + Math.Min(0, extent), center.Y - 2, Math.Abs(extent), 4));
        drawing.DrawLine(pen, new Point(center.X, center.Y - 5), new Point(center.X, center.Y + 5));
    }
}
